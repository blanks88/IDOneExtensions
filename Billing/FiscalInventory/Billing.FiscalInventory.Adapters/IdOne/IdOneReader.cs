using System.Data;
using System.Globalization;
using Billing.FiscalInventory.Domain.InventoryBatches;
using Npgsql;

namespace Billing.FiscalInventory.Adapters.IdOne;

internal sealed record LocalInvoice(InvoiceRole Role, Guid? Uuid, string Reference, string? Folio, string Effect,
    string? Issuer, string? Receiver, decimal? Amount, string? Currency, int? Status, DateTime Registered,
    string? Document, decimal? StampAmount, bool HasStampRecord, bool AdvanceApplication, int? SalesStatus);

internal static class IdOneReader
{
    // Comparar UUID conocidos también fuera del corte local. Los exclusivos de IDOne se seleccionan por alta en Rails (UTC).
    private const string Query = """
        WITH owned AS (
          SELECT DISTINCT fiscalable_id AS company_id FROM fiscal_taxpayers
          WHERE fiscalable_type='Company' AND upper(trim(rfc))=@rfc
        ), documents AS (
          SELECT 'Sales::Invoice' AS kind, i.id, i.company_id, i.sales_serie_id, i.folio, i.exchange_rate_id,
                 i.total, i.created_at, 'I' AS effect, false AS advance, i.status AS sales_status
          FROM sales_invoices i JOIN owned o ON o.company_id=i.company_id
          UNION ALL
          SELECT 'Finance::Movement', m.id, a.accountable_id, m.sales_serie_id, m.folio, m.exchange_rate_id,
                 coalesce(m.total,m.amount), m.created_at, 'E', m.movement_type=10, NULL::integer
          FROM finance_movements m JOIN finance_accounts a ON a.id=m.finance_account_id AND a.accountable_type='Company'
          JOIN owned o ON o.company_id=a.accountable_id
          WHERE m.movement_type IN (6,10)
        ), stamps AS (
          SELECT f.* FROM fiscal_cfdis f JOIN owned o ON o.company_id=f.company_id
          WHERE f.stampable_type IN ('Sales::Invoice','Finance::Movement')
        ), src AS (
          SELECT 'Issued' AS role, f.uuid, coalesce('fiscal_cfdis/' || f.id, d.kind || '/' || d.id) AS reference,
                 concat(s.title,d.folio) AS folio, coalesce(d.effect,'I') AS effect,
                 CASE WHEN f.id IS NULL THEN @rfc ELSE f.re END AS issuer, f.rr AS receiver,
                 d.total::text AS amount, c.iso_title AS currency, f.status, coalesce(d.created_at,f.created_at) AS created_at,
                 d.kind || '/' || d.id AS document, f.total AS stamp_amount, f.id IS NOT NULL AS has_stamp_record,
                 coalesce(d.advance,false) AS advance, d.sales_status
          FROM documents d FULL JOIN stamps f ON f.stampable_type=d.kind AND f.stampable_id=d.id AND f.company_id=d.company_id
          LEFT JOIN sales_series s ON s.id=d.sales_serie_id
          LEFT JOIN exchange_rates e ON e.id=d.exchange_rate_id
          LEFT JOIN currencies c ON c.id=e.currency_id
          WHERE d.id IS NOT NULL OR f.stampable_type='Sales::Invoice'
          UNION ALL
          SELECT 'Received', v.uuid, 'fiscal_vouchers/' || v.id, concat(v.serie,v.folio), upper(trim(v.tipo_comprobante)),
                 i.rfc, r.rfc, v.total::text, c.iso_title, NULL::integer, v.created_at,
                 v.fiscal_attachable_type || '/' || v.fiscal_attachable_id, NULL::text, true, false, NULL::integer
          FROM fiscal_vouchers v
          JOIN fiscal_taxpayers r ON r.id=v.receptor_taxpayer_id AND upper(trim(r.rfc))=@rfc
          LEFT JOIN fiscal_taxpayers i ON i.id=v.issuer_taxpayer_id
          LEFT JOIN exchange_rates e ON e.id=v.exchange_rate_id
          LEFT JOIN currencies c ON c.id=e.currency_id
          WHERE upper(trim(v.tipo_comprobante)) IN ('I','E')
        )
        SELECT * FROM src WHERE (created_at >= @start AND created_at < @stop)
           OR (role='Issued' AND lower(trim(uuid)) = ANY(@issued))
           OR (role='Received' AND lower(trim(uuid)) = ANY(@received)) ORDER BY role, reference
        """;

    internal static async Task<List<LocalInvoice>> Read(string connection, string rfc, DateOnly cutoff, (InvoiceRole Role, Guid Uuid)[] uuids, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await using (var readOnly = new NpgsqlCommand("SET TRANSACTION READ ONLY", db, tx)) await readOnly.ExecuteNonQueryAsync(ct);
        await using (var company = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM fiscal_taxpayers WHERE fiscalable_type='Company' AND upper(trim(rfc))=@rfc)", db, tx))
        {
            company.Parameters.AddWithValue("rfc", rfc);
            if (await company.ExecuteScalarAsync(ct) is not true)
                throw new InvalidOperationException("El RFC emisor no corresponde a una empresa de esta base IDOne.");
        }
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Mexico_City");
        DateTime Boundary(DateOnly date) => DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue), zone), DateTimeKind.Unspecified);
        await using var cmd = new NpgsqlCommand(Query, db, tx) { CommandTimeout = 180 };
        cmd.Parameters.AddWithValue("rfc", rfc);
        cmd.Parameters.AddWithValue("start", Boundary(new(2026, 1, 1)));
        cmd.Parameters.AddWithValue("stop", Boundary(cutoff.AddDays(1)));
        cmd.Parameters.AddWithValue("issued", uuids.Where(k => k.Role == InvoiceRole.Issued).Select(k => k.Uuid.ToString("D")).ToArray());
        cmd.Parameters.AddWithValue("received", uuids.Where(k => k.Role == InvoiceRole.Received).Select(k => k.Uuid.ToString("D")).ToArray());
        List<LocalInvoice> result = [];
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            string? Field(int i) => reader.IsDBNull(i) ? null : reader.GetString(i).Trim();
            decimal? Money(int i) => decimal.TryParse(Field(i), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var amount) ? amount : null;
            while (await reader.ReadAsync(ct))
                result.Add(new(Enum.Parse<InvoiceRole>(reader.GetString(0)), Guid.TryParseExact(Field(1), "D", out var uuid) && uuid != Guid.Empty ? uuid : null,
                    reader.GetString(2), Field(3), reader.GetString(4), Field(5)?.ToUpperInvariant(), Field(6)?.ToUpperInvariant(),
                    Money(7),
                    Field(8)?.ToUpperInvariant(), reader.IsDBNull(9) ? null : reader.GetInt32(9), reader.GetDateTime(10),
                    Field(11), Money(12), reader.GetBoolean(13), reader.GetBoolean(14), reader.IsDBNull(15) ? null : reader.GetInt32(15)));
        }
        await tx.CommitAsync(ct);
        return result;
    }
}
