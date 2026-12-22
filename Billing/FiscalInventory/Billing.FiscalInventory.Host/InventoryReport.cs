using Billing.FiscalInventory.Adapters.Sat;
using Billing.FiscalInventory.Adapters.IdOne;
using System.Globalization;
using System.Text;
using Billing.FiscalInventory.Domain.InventoryBatches;
using Billing.FiscalInventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Billing.FiscalInventory.Host;

internal sealed record ReportMetrics(int Batches, int SatKeys, int SatOnly, int LocalOnly, int InvalidLocal,
    int DuplicateLocalKeys, int Rows, int ExceptionRows);

internal static class InventoryReport
{
    internal static async Task<ReportMetrics> Create(FiscalInventoryDbContext db, string connection, BatchPlan[] plans,
        string path, CancellationToken ct, bool metadataOnly = false)
    {
        if (plans.Length == 0) throw new InvalidOperationException("Faltan los lotes del corte.");
        var expected = BatchPlan.For2026(plans[0].Rfc, plans[0].Cutoff)
            .Where(p => !metadataOnly || p.Kind == PackageKind.Metadata).ToHashSet();
        if (metadataOnly) plans = plans.Where(p => p.Kind == PackageKind.Metadata).ToArray();
        if (plans.Length != expected.Count || !expected.SetEquals(plans))
            throw new InvalidOperationException("Cobertura incompleta para el RFC, los roles y el periodo solicitados.");

        Dictionary<(InvoiceRole, Guid), SatInvoice> meta = [], xml = [];
        foreach (var plan in plans)
        {
            var batch = await db.InventoryBatches.AsNoTracking().SingleOrDefaultAsync(b => b.BatchKey == plan.Key, ct);
            if (batch?.State != "Complete")
                throw new InvalidOperationException($"Cobertura incompleta: {plan.Key} ({batch?.State ?? "sin iniciar"}).");
            var inventory = plan.Kind == PackageKind.Metadata ? meta : xml;
            foreach (var id in batch.PackageList!.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var zip = await db.InventoryPackages.AsNoTracking().Where(p => p.BatchId == batch.Id && p.PackageId == id)
                    .Select(p => EF.Property<byte[]>(p, "Zip")).SingleAsync(ct);
                foreach (var row in SatArchive.Read(zip, plan))
                    if (!inventory.TryAdd((plan.Role, row.Uuid), row) && inventory[(plan.Role, row.Uuid)] != row)
                        throw new InvalidDataException($"El UUID {row.Uuid} presenta versiones incompatibles.");
            }
        }
        var keys = meta.Keys.Union(xml.Keys).ToArray();
        var locals = await IdOneReader.Read(connection, plans[0].Rfc, plans[0].Cutoff, keys, ct);
        return Write(path, meta, xml, locals, plans.Length, metadataOnly);
    }

    private static ReportMetrics Write(string path, Dictionary<(InvoiceRole, Guid), SatInvoice> meta,
        Dictionary<(InvoiceRole, Guid), SatInvoice> xml, List<LocalInvoice> locals, int batches, bool metadataOnly)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            var satKeys = meta.Keys.Union(xml.Keys).ToHashSet();
            var localByKey = locals.Where(l => l.Uuid.HasValue).ToLookup(l => (l.Role, l.Uuid!.Value));
            var missingUuid = locals.Where(l => !l.Uuid.HasValue).ToArray();
            var rows = 0;
            var exceptions = 0;
            using (var output = new StreamWriter(new FileStream(temporary, options), new UTF8Encoding(true)))
            {
                output.WriteLine("Rol,UUID,Resultado,Tipo SAT,Estado SAT,Fecha emisión SAT,Fecha cancelación SAT,Total SAT,Moneda XML,XML,RFC emisor SAT,RFC receptor SAT,Folio XML,Registro IDOne,Folio IDOne,Tipo IDOne,Total IDOne,Moneda IDOne,Estado fiscal IDOne,Fecha registro IDOne UTC,Documento IDOne,Total timbre IDOne,RFC emisor IDOne,RFC receptor IDOne,Nombre emisor SAT,Nombre receptor SAT,Estado comercial de la venta IDOne");
                var keys = satKeys.Union(localByKey.Select(g => g.Key)).OrderBy(k => k.Item1).ThenBy(k => k.Item2);
                foreach (var key in keys)
                {
                    meta.TryGetValue(key, out var sat);
                    xml.TryGetValue(key, out var document);
                    var matches = localByKey[key].ToArray();
                    foreach (var local in matches.DefaultIfEmpty())
                    {
                        rows++;
                        if (Row(output, key.Item1, key.Item2, sat, document, local, matches.Length > 1, metadataOnly)) exceptions++;
                    }
                }
                foreach (var local in missingUuid) Row(output, local.Role, null, null, null, local, false, metadataOnly);
            }
            File.Move(temporary, path, overwrite: true);
            return new(batches, satKeys.Count, satKeys.Count(k => !localByKey.Contains(k)),
                localByKey.Count(g => !satKeys.Contains(g.Key)), missingUuid.Length, localByKey.Count(g => g.Count() > 1),
                rows + missingUuid.Length, exceptions + missingUuid.Length);
        }
        finally { File.Delete(temporary); }
    }

    private static bool Row(TextWriter output, InvoiceRole role, Guid? id, SatInvoice? metadata, SatInvoice? xml, LocalInvoice? local, bool duplicate, bool metadataOnly)
    {
        var sat = metadata ?? xml;
        var flags = new List<string>();
        if (local is { HasStampRecord: false })
            flags.Add(local.AdvanceApplication ? "Aplicación de anticipo sin registro CFDI" : "Documento local sin registro CFDI");
        else if (id is null) flags.Add("UUID local ausente o inválido");
        else if (sat is null) flags.Add("Sólo IDOne en el periodo de emisión consultado");
        if (local is null) flags.Add("Sólo SAT");
        if (local is { Role: InvoiceRole.Issued, Document: null }) flags.Add("CFDI sin documento de origen vinculado");
        if (duplicate) flags.Add("UUID duplicado en IDOne");
        if (xml is not null && metadata is null) flags.Add("XML sin metadata");
        if (xml is not null && metadata is not null &&
            (xml.Effect != metadata.Effect || xml.Amount != metadata.Amount || xml.IssuedAt != metadata.IssuedAt || xml.Issuer != metadata.Issuer || xml.Receiver != metadata.Receiver))
            flags.Add("XML y metadata difieren");
        var unavailable = role == InvoiceRole.Received && metadata?.State == "Cancelado";
        if (!metadataOnly && sat is not null && xml is null && !unavailable) flags.Add("XML esperado ausente");
        if (sat is not null && local is not null)
        {
            if (sat.Effect != local.Effect) flags.Add("Tipo diferente");
            if (sat.Amount != local.Amount) flags.Add("Total diferente o faltante");
            if (role == InvoiceRole.Issued && sat.Amount != local.StampAmount) flags.Add("Total del timbre IDOne diferente o faltante");
            if (sat.Issuer != local.Issuer || sat.Receiver != local.Receiver) flags.Add("RFC diferente o faltante");
            if (xml is not null && xml.Currency != local.Currency) flags.Add("Moneda diferente o faltante");
            if (!string.IsNullOrEmpty(xml?.Folio) && local.Folio != xml.Folio) flags.Add("Folio diferente o faltante");
            if (metadata is not null && role == InvoiceRole.Issued)
            {
                if (local.SalesStatus == 1 && metadata.State == "Vigente")
                    flags.Add("Venta cancelada en IDOne y CFDI vigente en SAT");
                if (local.Status is 3) flags.Add(metadata.State == "Cancelado" ? "Cancelación confirmada por SAT, pendiente en IDOne" : "Cancelación en seguimiento");
                else if (local.Status == 0 && metadata.State != "Cancelado" || local.Status != 0 && metadata.State == "Cancelado")
                    flags.Add("Estado de cancelación diferente");
                else if (local.Status is not (0 or 2 or 4)) flags.Add("Revisar estado fiscal local");
            }
        }
        string? localState = local?.Status switch { 0 => "Cancelado", 1 => "Generado", 2 => "Timbrado", 3 => "Cancelación solicitada", 4 => "Cancelación denegada", _ => null };
        string? salesState = local?.SalesStatus switch
        {
            0 => "En espera", 1 => "Cancelada", 2 => "Pagada", 3 => "Aprobada",
            int unknown => $"Desconocido ({unknown})", null => null
        };
        string?[] columns = [role == InvoiceRole.Issued ? "Emitido" : "Recibido", id?.ToString("D"),
            flags.Count > 0 ? string.Join(" | ", flags) : metadataOnly ? "Coincide en los campos de metadatos comparados" : "Coincide en campos comparables",
            sat?.Effect, metadata?.State, Timestamp(sat?.IssuedAt), Timestamp(metadata?.CancelledAt), Number(sat?.Amount), xml?.Currency,
            xml is not null ? "Archivado" : unavailable ? "SAT sólo entrega metadata" :
                metadataOnly ? "Sin evaluar en este corte de metadatos" : sat is null ? "" : "Faltante",
            sat?.Issuer, sat?.Receiver, xml?.Folio, local?.Reference, local?.Folio, local?.Effect, Number(local?.Amount), local?.Currency,
            localState, Timestamp(local?.Registered), local?.Document, Number(local?.StampAmount), local?.Issuer, local?.Receiver, metadata?.IssuerName ?? xml?.IssuerName, metadata?.ReceiverName ?? xml?.ReceiverName, salesState];
        output.WriteLine(string.Join(',', columns.Select(Escape)));
        return flags.Count > 0;
    }

    private static string? Timestamp(DateTime? date) => date?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    private static string? Number(decimal? value) => value?.ToString(CultureInfo.InvariantCulture);
    private static string Escape(string? value)
    {
        var text = value ?? "";
        if (text.TrimStart() is [ ('=' or '+' or '-' or '@'), .. ] || text.StartsWith('\t') || text.StartsWith('\r')) text = "'" + text;
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }
}
