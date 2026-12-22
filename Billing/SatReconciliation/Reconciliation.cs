using System.Text.Json;
using Npgsql;

namespace Billing.SatReconciliation;

public sealed class Reconciliation(NpgsqlConnection db, SatLookup sat)
{
    private NpgsqlCommand Command(string sql, params (string Name, object Value)[] args)
    {
        var cmd = new NpgsqlCommand(sql, db);
        foreach (var arg in args) cmd.Parameters.AddWithValue(arg.Name, arg.Value);
        return cmd;
    }

    public async Task Run(DateOnly through, CancellationToken token)
    {
        // Session lock survives per-case commits and is released on process death.
        using var acquire = Command("select pg_try_advisory_lock(614209, 1)");
        if (!(bool)(await acquire.ExecuteScalarAsync(token))!) throw new InvalidOperationException("Ya hay una conciliación en curso.");
        try
        {
            using var next = Command("""
                select coalesce(min(business_date) filter(where completed_at is null),
                                max(business_date)+1, @day) from sat_reconciliation_reports
                """, ("day", through));
            var start = (DateOnly)(await next.ExecuteScalarAsync(token))!;
            for (var day = start; day <= through; day = day.AddDays(1)) await RunDay(day, token);
        }
        finally
        {
            using var release = Command("select pg_advisory_unlock(614209, 1)");
            await release.ExecuteScalarAsync(CancellationToken.None);
        }
    }

    private async Task RunDay(DateOnly day, CancellationToken token)
    {
        using var open = Command("""
            insert into sat_reconciliation_reports(business_date) values (@day)
            on conflict(business_date) do update set business_date=excluded.business_date
            where sat_reconciliation_reports.completed_at is null returning id
            """, ("day", day));
        if (await open.ExecuteScalarAsync(token) is not long report) return;
        var cases = await Candidates.Load(db, report, day, token);
        foreach (var row in cases)
        {
            // Database time orders results even when the application hosts have different clocks.
            var started = await DatabaseTime(token);
            var lookup = row.CfdiKey == 0 ? new Lookup(null, "Falta el CFDI asociado.") :
                await sat.Consult(row.Stamp, started, token);
            if (lookup.Verified is { } verified)
                lookup = lookup with { Verified = verified with { ObservedAt = await DatabaseTime(token) } };
            await Apply(report, row, started, lookup, token);
        }
        using var tx = await db.BeginTransactionAsync(token);
        // Only the trusted numeric report ID is serialized, never tax or customer data.
        var handler = $"--- !ruby/object:SatCancellationReportDelivery\nreport_id: {report}\n";
        using var finish = Command("""
            update sat_reconciliation_reports set completed_at=now() at time zone 'UTC' where id=@id;
            insert into delayed_jobs(priority,handler,run_at,created_at,updated_at)
            values(21,@handler,now() at time zone 'UTC',now() at time zone 'UTC',now() at time zone 'UTC')
            """, ("id", report), ("handler", handler));
        await finish.ExecuteNonQueryAsync(token);
        await tx.CommitAsync(token);
        Console.WriteLine($"Informe {day:yyyy-MM-dd} en cola. Casos procesados en esta ejecución: {cases.Count}.");
    }

    private async Task<DateTimeOffset> DatabaseTime(CancellationToken token)
    {
        using var clock = Command("select clock_timestamp()");
        return new DateTimeOffset((DateTime)(await clock.ExecuteScalarAsync(token))!);
    }

    private async Task Apply(long report, Candidate row, DateTimeOffset started, Lookup lookup, CancellationToken token)
    {
        using var tx = await db.BeginTransactionAsync(token);
        Observation? previous = null;
        int? before = null;
        int? after = null;
        int? commercialBefore = null;
        int? commercialAfter = null;
        var verified = lookup.Verified;
        var error = lookup.Error;
        if (row.CfdiKey != 0)
        {
            using var check = Command($"""
                select f.status, f.sat_observation::text,
                    case when f.sat_last_attempt_uuid=@uuid then f.sat_last_attempt_at at time zone 'UTC' end, i.status
                from (select * from sales_invoices where id=@invoice and company_id=@company for update) i
                join fiscal_cfdis f on f.stampable_type='Sales::Invoice' and f.stampable_id=i.id and f.company_id=i.company_id
                where f.updated_at=@snapshot and f.id=@cfdi and {Candidates.Eligibility}
                  and upper(trim(coalesce(f.uuid,'')))=@uuid and upper(trim(coalesce(f.re,'')))=@re
                  and upper(trim(coalesce(f.rr,'')))=@rr and trim(coalesce(f.total,''))=@total
                  and right(coalesce(f."selloCFD",''),8)=@seal
                for update of f
                """, ("snapshot", row.StampUpdatedAt!.Value), ("invoice", row.InvoiceId), ("company", row.CompanyId), ("cfdi", row.CfdiKey), ("uuid", row.Stamp.Uuid),
                ("re", row.Stamp.Issuer), ("rr", row.Stamp.Receiver), ("total", row.Stamp.Total), ("seal", row.Stamp.Seal));
            bool current;
            DateTimeOffset? lastAttempt = null;
            using (var data = await check.ExecuteReaderAsync(token))
            {
                current = await data.ReadAsync(token);
                if (current)
                {
                    before = data.IsDBNull(0) ? null : data.GetInt32(0);
                    after = before;
                    commercialBefore = commercialAfter = data.IsDBNull(3) ? null : data.GetInt32(3);
                    previous = data.IsDBNull(1) ? null : Observation.FromStored(data.GetString(1), row.Stamp.Uuid);
                    if (!data.IsDBNull(2)) lastAttempt = data.GetFieldValue<DateTimeOffset>(2);
                }
            }
            if (!current)
            {
                verified = null;
                error = "El comprobante cambió durante la consulta. Revisar en la siguiente corrida.";
            }
            else if (lastAttempt >= started || previous?.ObservedAt >= started)
            {
                verified = null;
                error = "Se descartó una consulta anterior al último resultado guardado para este UUID.";
            }
            else
            {
                bool canceled = verified?.State == "Cancelado";
                bool rejected = verified?.State == "Vigente" &&
                    string.Equals(verified.RequestStatus, "Solicitud rechazada", StringComparison.OrdinalIgnoreCase);
                if (canceled) after = 0;
                if (rejected) after = 4;
                using var update = Command("""
                    update fiscal_cfdis set sat_last_attempt_at=@started at time zone 'UTC', sat_last_attempt_uuid=@uuid,
                      sat_last_error=nullif(@error,''), sat_observation=coalesce(nullif(@obs,'')::jsonb,sat_observation),
                      status=case when @reconcile then @status else status end,
                      updated_at=case when @reconcile then clock_timestamp() at time zone 'UTC' else updated_at end
                    where id=@id
                    """, ("id", row.CfdiKey), ("started", started), ("uuid", row.Stamp.Uuid), ("error", error ?? ""),
                    ("obs", verified == null ? "" : JsonSerializer.Serialize(verified, Observation.Json)), ("reconcile", before != after), ("status", after ?? 0));
                await update.ExecuteNonQueryAsync(token);
                if (before != after)
                    await AuditStatus("Fiscal::Cfdi", row.CfdiKey, before, after!.Value, report, token);

                if (rejected && commercialBefore == 1)
                    commercialAfter = await PreviousActiveStatus(row.InvoiceId, token);
                else if (canceled && commercialBefore != 1 && await AllStampsCanceled(row, token))
                    commercialAfter = 1;

                if (commercialAfter != commercialBefore)
                {
                    using var invoice = Command("""
                        update sales_invoices set status=@status, updated_at=clock_timestamp() at time zone 'UTC'
                        where id=@invoice and company_id=@company
                        """, ("status", commercialAfter!.Value), ("invoice", row.InvoiceId), ("company", row.CompanyId));
                    await invoice.ExecuteNonQueryAsync(token);
                    await AuditStatus("Sales::Invoice", row.InvoiceId, commercialBefore, commercialAfter.Value, report, token);
                }
            }
        }

        bool changed = verified != null && (previous == null || before != after || commercialBefore != commercialAfter ||
            (verified.State, verified.RequestStatus, verified.Cancelability) !=
            (previous.State, previous.RequestStatus, previous.Cancelability));
        var details = new { row.CompanyId, row.Company, row.Customer, row.Folio, row.Amount, row.Currency, row.Stamp.Uuid,
            Observation = verified ?? previous, AttemptedAt = started, Error = error, Before = before, After = after, CommercialBefore = commercialBefore, CommercialAfter = commercialAfter, Changed = changed };
        using var record = Command("""
            insert into sat_reconciliation_items(report_id,invoice_id,cfdi_key,details) values(@report,@invoice,@cfdi,@details::jsonb)
            """, ("report", report), ("invoice", row.InvoiceId), ("cfdi", row.CfdiKey), ("details", JsonSerializer.Serialize(details, Observation.Json)));
        await record.ExecuteNonQueryAsync(token);
        await tx.CommitAsync(token);
    }

    private async Task<bool> AllStampsCanceled(Candidate row, CancellationToken token)
    {
        using var stamps = Command("""
            select uuid, status, sat_observation::text from fiscal_cfdis
            where stampable_type='Sales::Invoice' and stampable_id=@invoice and company_id=@company and id<>@id
            for update
            """, ("invoice", row.InvoiceId), ("company", row.CompanyId), ("id", row.CfdiKey));
        using var data = await stamps.ExecuteReaderAsync(token);
        while (await data.ReadAsync(token))
        {
            if (data.IsDBNull(0) || data.IsDBNull(1) || data.GetInt32(1) != 0 || data.IsDBNull(2) ||
                Observation.FromStored(data.GetString(2), data.GetString(0).Trim())?.State != "Cancelado")
                return false;
        }
        return true;
    }

    private async Task<int> PreviousActiveStatus(long invoiceId, CancellationToken token)
    {
        using var audit = Command("""
            select audited_changes->'status'->>0 from audits
            where auditable_type='Sales::Invoice' and auditable_id=@id
              and audited_changes->'status'->>1 in ('1','canceled')
            order by version desc nulls last, id desc limit 1
            """, ("id", invoiceId));
        return await audit.ExecuteScalarAsync(token) switch
        {
            "2" or "paid" => 2,
            "3" or "approved" => 3,
            _ => 0
        };
    }

    private async Task AuditStatus(string type, long id, int? before, int after, long report, CancellationToken token)
    {
        using var audit = Command("""
            insert into audits(auditable_type,auditable_id,action,audited_changes,version,comment,created_at)
            select @type,@id,'update',cast(@changes as jsonb),coalesce(max(version),0)+1,
                'Conciliación nocturna SAT · informe ' || @report::text,now() at time zone 'UTC'
            from audits where auditable_type=@type and auditable_id=@id
            """, ("type", type), ("id", id), ("changes", JsonSerializer.Serialize(new { status = new int?[] { before, after } })),
            ("report", report));
        await audit.ExecuteNonQueryAsync(token);
    }
}
