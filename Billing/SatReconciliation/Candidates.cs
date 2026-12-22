using Npgsql;

namespace Billing.SatReconciliation;

public record Candidate(long InvoiceId, long CompanyId, long CfdiKey, string Company, string Customer, string Folio,
    decimal Amount, string Currency, Stamp Stamp, DateTime? StampUpdatedAt);

internal static class Candidates
{
    // Rails timestamps are UTC without time zone. The lower bound is fixed across years.
    internal const string Eligibility = """
        i.created_at >= (timestamp '2026-01-01' at time zone 'America/Mexico_City' at time zone 'UTC')
        AND i.created_at <= (clock_timestamp() at time zone 'UTC')
        AND i.company_id IS NOT NULL
        AND ((i.status = 1 AND (
            NULLIF(BTRIM(f.uuid), '') IS NOT NULL OR f.status = 2
            OR f."fechaTimbrado" IS NOT NULL OR f.sat_observation IS NOT NULL
            OR NULLIF(BTRIM(f.cancelation_url), '') IS NOT NULL
            OR (f.id IS NULL AND (
              EXISTS (
                SELECT 1 FROM sat_reconciliation_items tracked
                WHERE tracked.invoice_id = i.id
                  AND tracked.details->>'company_id' = i.company_id::text
                  AND NULLIF(BTRIM(tracked.details->>'uuid'), '') IS NOT NULL
              )
              OR (i.company_id::text, i.id::text) IN (
                SELECT h.audited_changes->>'company_id', h.audited_changes->>'stampable_id'
                FROM audits h
                WHERE h.auditable_type = 'Fiscal::Cfdi'
                  AND h.created_at >= (timestamp '2026-01-01' AT TIME ZONE 'America/Mexico_City' AT TIME ZONE 'UTC')
                  AND h.audited_changes->>'stampable_type' = 'Sales::Invoice'
                  AND NULLIF(BTRIM(h.audited_changes->>'uuid'), '') IS NOT NULL
              )
            ))
          )) OR f.status IN (3, 4) OR (f.status = 0 AND NULLIF(BTRIM(f.uuid), '') IS NOT NULL)
             OR (NULLIF(BTRIM(f.uuid), '') IS NOT NULL AND EXISTS (
                 SELECT 1 FROM fiscal_cfdis peer WHERE peer.stampable_type='Sales::Invoice'
                   AND peer.stampable_id=i.id AND peer.company_id=i.company_id AND peer.status IN (0,3,4)))
             OR EXISTS (SELECT 1 FROM audits a WHERE a.auditable_type='Fiscal::Cfdi'
                 AND a.auditable_id=f.id AND (a.audited_changes->'status'->>1 IN ('3','4','cancellation_requested','cancellation_denied')
                    OR a.audited_changes->>'status' IN ('3','4','cancellation_requested','cancellation_denied'))))
        """;

    public static async Task<List<Candidate>> Load(NpgsqlConnection db, long report, DateOnly day, CancellationToken token)
    {
        using var cmd = new NpgsqlCommand($"""
            SELECT i.id, i.company_id, coalesce(f.id,0), coalesce(co.title,'Sin empresa'),
                   coalesce((SELECT NULLIF(BTRIM(t.name), '') FROM fiscal_taxpayers t
                    WHERE t.fiscalable_type = 'Portfolio::Client' AND t.fiscalable_id = cl.id
                    ORDER BY t.updated_at DESC, t.id DESC LIMIT 1), cl.title, 'Sin cliente'),
                   concat(s.title,i.folio), coalesce(i.total,0),
                   coalesce(cur.iso_title,'Sin moneda'), upper(trim(coalesce(f.uuid,''))),
                   upper(trim(coalesce(f.re,''))), upper(trim(coalesce(f.rr,''))),
                   trim(coalesce(f.total,'')), right(coalesce(f."selloCFD",''),8), f.status, f.sat_observation::text, i.status, f.updated_at
            FROM sales_invoices i
            LEFT JOIN fiscal_cfdis f ON f.stampable_type='Sales::Invoice' AND f.stampable_id=i.id AND f.company_id=i.company_id
            LEFT JOIN companies co ON co.id=i.company_id
            LEFT JOIN portfolio_clients cl ON cl.id=i.portfolio_client_id
            LEFT JOIN exchange_rates er ON er.id=i.exchange_rate_id
            LEFT JOIN currencies cur ON cur.id=er.currency_id
            LEFT JOIN sales_series s ON s.id=i.sales_serie_id
            WHERE {Eligibility}
              AND i.created_at < ((@day::date + 1)::timestamp at time zone 'America/Mexico_City' at time zone 'UTC')
              AND NOT EXISTS (SELECT 1 FROM sat_reconciliation_items item WHERE item.report_id=@report
                              AND item.invoice_id=i.id AND item.cfdi_key=coalesce(f.id,0))
            ORDER BY i.id, f.id
            """, db);
        cmd.Parameters.AddWithValue("report", report);
        cmd.Parameters.AddWithValue("day", day);
        using var data = await cmd.ExecuteReaderAsync(token);
        var candidates = new List<Candidate>();
        while (await data.ReadAsync(token))
        {
            var uuid = data.GetString(8);
            var fullyCanceled = !data.IsDBNull(13) && data.GetInt32(13) == 0 && !data.IsDBNull(15) && data.GetInt32(15) == 1;
            if (fullyCanceled && !data.IsDBNull(14) && Observation.FromStored(data.GetString(14), uuid)?.State == "Cancelado")
                continue;
            candidates.Add(new(data.GetInt64(0), data.GetInt64(1), data.GetInt64(2), data.GetString(3), data.GetString(4),
                data.GetString(5), data.GetDecimal(6), data.GetString(7), new(uuid,
                data.GetString(9), data.GetString(10), data.GetString(11), data.GetString(12)),
                data.IsDBNull(16) ? null : data.GetDateTime(16)));
        }
        return candidates;
    }
}
