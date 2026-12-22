using Billing.FiscalInventory.Adapters.Sat;
using Billing.FiscalInventory.Application.Downloads;
using Billing.FiscalInventory.Domain.InventoryBatches;
using Billing.FiscalInventory.Domain.InventoryPackages;
using Billing.FiscalInventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Billing.FiscalInventory.Host;

internal sealed class BatchRunner(FiscalInventoryDbContext db, ISatGateway sat)
{
    internal async Task<int> Sync(BatchPlan[] plans, TextWriter output, CancellationToken ct)
    {
        var prefix = plans[0].Rfc + "/";
        var states = await db.InventoryBatches.AsNoTracking().Where(b => b.BatchKey.StartsWith(prefix))
            .Select(b => new { b.BatchKey, b.State }).ToDictionaryAsync(b => b.BatchKey, b => b.State, ct);
        var blockedBy = states.FirstOrDefault(k => k.Value == "Submitting").Key;
        var errors = 0;
        var pending = 0;
        // Recuperar paquetes de folios conocidos antes de iniciar otras solicitudes.
        foreach (var plan in plans.OrderBy(p => states.GetValueOrDefault(p.Key) is null or "Planned"))
        {
            ct.ThrowIfCancellationRequested();
            if (blockedBy is not null && states.GetValueOrDefault(plan.Key) is (null or "Planned"))
            {
                output.WriteLine($"{plan.Key} Planned. Envío diferido por folio sin confirmar en {blockedBy}.");
                errors++;
                continue;
            }

            try
            {
                var state = await Advance(plan, ct);
                var detail = db.InventoryBatches.Local.Single(b => b.BatchKey == plan.Key).Diagnostic;
                output.WriteLine($"{plan.Key} {state} {detail}".TrimEnd());
                if (state == "Submitting") blockedBy = plan.Key;
                if (state is "Failed" or "Submitting") errors++;
                else if (state != "Complete") pending++;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && IsBatchError(ex))
            {
                db.ChangeTracker.Clear();
                var batch = await db.InventoryBatches.SingleAsync(b => b.BatchKey == plan.Key, ct);
                if (batch.State == "Submitting") blockedBy = plan.Key;
                else if (batch.State is "Ready" or "Pending")
                {
                    var diagnostic = ex is BatchAttemptException attempt ? attempt.Message :
                        batch.State == "Ready" ? "No se pudo validar la cobertura de paquetes. Se conserva el folio." :
                        "No se pudo verificar el folio. Se reintentará en la siguiente corrida.";
                    batch.NoteAttempt(diagnostic);
                    await db.SaveChangesAsync(ct);
                }
                else throw;
                output.WriteLine($"{plan.Key} {batch.State} {batch.Diagnostic}");
                errors++;
            }
            finally { db.ChangeTracker.Clear(); }
        }
        output.WriteLine($"Lotes: {plans.Length}; pendientes: {pending}; requieren revisión: {errors}.");
        return errors > 0 ? 1 : pending > 0 ? 3 : 0;
    }

    private sealed class BatchAttemptException(string message) : IOException(message);
    private static bool IsBatchError(Exception error) => error is IOException or InvalidDataException or InvalidOperationException
        or HttpRequestException or OperationCanceledException or TimeoutException or FormatException or System.Xml.XmlException
        or ArgumentException or OverflowException;
    private static string Code(string? code) =>
        code is { Length: 3 or 4 } && code.All(char.IsAsciiDigit) ? code : "desconocido";

    internal async Task<string> Advance(BatchPlan plan, CancellationToken ct)
    {
        var batch = await db.InventoryBatches.SingleOrDefaultAsync(b => b.BatchKey == plan.Key, ct);
        if (batch is null)
        {
            batch = InventoryBatch.Register(plan.Key).Value;
            db.InventoryBatches.Add(batch);
        }
        if (batch.State == "Planned")
        {
            batch.BeginSubmission();
            await db.SaveChangesAsync(ct); // Persistir antes de la llamada: una respuesta perdida no autoriza repetir el envío.
            var receipt = await sat.Submit(plan, ct);
            if (Code(receipt.Code) == "desconocido") throw new InvalidDataException("Respuesta SAT no reconocida.");
            if (receipt.Code != "5000") batch.Fail($"Solicitud SAT {Code(receipt.Code)}");
            else if (receipt.Id.HasValue && receipt.Id.Value != Guid.Empty) batch.Acknowledge(receipt.Id.Value);
            await db.SaveChangesAsync(ct);
            return batch.State;
        }
        if (batch.State == "Pending")
        {
            var verification = await sat.Verify(batch.RequestId!, ct);
            if (verification.Code != "5000") throw new BatchAttemptException($"Verificación SAT {Code(verification.Code)}. Se conserva el folio.");
            if (verification.RequestCode == "5004" && verification.State == 3 &&
                verification.Count == 0 && verification.Packages.Count == 0) batch.Ready(0, []);
            else if (verification.State is 1 or 2)
            {
                if (batch.Diagnostic is not null)
                {
                    batch.NoteAttempt(null);
                    await db.SaveChangesAsync(ct);
                }
                return batch.State;
            }
            else if (verification.State == 3 && verification.RequestCode == "5000")
                batch.Ready(verification.Count, verification.Packages);
            else batch.Fail($"Estado SAT {verification.State}, código {Code(verification.RequestCode)}");
            await db.SaveChangesAsync(ct);
        }
        if (batch.State == "Ready")
        {
            var uuids = new Dictionary<Guid, SatInvoice>();
            var failedPackages = 0;
            var firstFailed = 0;
            var index = 0;
            foreach (var id in batch.PackageList!.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                index++;
                var stored = await db.InventoryPackages.AsNoTracking().Where(p => p.BatchId == batch.Id && p.PackageId == id)
                    .Select(p => EF.Property<byte[]>(p, "Zip")).SingleOrDefaultAsync(ct);
                byte[] zip;
                var contents = new Dictionary<Guid, SatInvoice>();
                try
                {
                    zip = stored ?? await sat.Download(id, ct);
                    foreach (var invoice in SatArchive.Read(zip, plan))
                        if (!contents.TryAdd(invoice.Uuid, invoice) && contents[invoice.Uuid] != invoice)
                            throw new InvalidDataException("Un UUID contiene datos SAT incompatibles.");
                }
                catch (Exception ex) when (!ct.IsCancellationRequested && IsBatchError(ex))
                {
                    if (failedPackages++ == 0) firstFailed = index;
                    continue;
                }
                // Sólo un paquete completo aporta filas al conteo del lote.
                if (contents.Values.Any(invoice => uuids.TryGetValue(invoice.Uuid, out var prior) && prior != invoice))
                {
                    if (failedPackages++ == 0) firstFailed = index;
                }
                else
                {
                    foreach (var invoice in contents.Values) uuids.TryAdd(invoice.Uuid, invoice);
                }
                if (stored is null)
                {
                    var archived = new InventoryPackage(batch.Id, id, zip);
                    db.InventoryPackages.Add(archived);
                    await db.SaveChangesAsync(ct);
                    db.Entry(archived).State = EntityState.Detached;
                }
            }
            if (failedPackages > 0)
                throw new BatchAttemptException($"Descarga o validación pendiente en {failedPackages} paquete(s); primer índice: {firstFailed} de {index}. Se conservan los paquetes válidos.");
            batch.Complete(uuids.Count);
            await db.SaveChangesAsync(ct);
        }
        return batch.State;
    }
}
