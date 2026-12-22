// © José Martínez - ITIA DIGITAL. All rights reserved.

using ItiaMX.Domain;

namespace Billing.FiscalInventory.Domain.InventoryBatches;

/// <summary>Tracks the SAT request, its packages and the completeness of one fiscal inventory batch.</summary>
public sealed class InventoryBatch : AggregateRoot<InventoryBatchId>, ITenantOwned
{
    /// <summary>Maximum length of the canonical batch key.</summary>
    public const int KeyMaxLength = 200;

    /// <summary>Reserved for EF Core.</summary>
    private InventoryBatch()
    {
    }

    private InventoryBatch(InventoryBatchId id, string batchKey)
        : base(id)
    {
        BatchKey = batchKey;
    }

    /// <summary>Identifies the taxpayer, cutoff, period, role, effect and package kind.</summary>
    public string BatchKey { get; private set; } = null!;

    public string State { get; private set; } = "Planned";
    public string? RequestId { get; private set; }
    public int? ExpectedCount { get; private set; }
    public string? PackageList { get; private set; }
    public string? Diagnostic { get; private set; }

    public void BeginSubmission()
    {
        if (State != "Planned") throw new InvalidOperationException("El lote ya inició.");
        State = "Submitting";
        Diagnostic = "Envío sin folio confirmado. Recuperar el folio SAT con adopt antes de solicitar otros lotes.";
    }

    public void Acknowledge(Guid requestId)
    {
        if (State != "Submitting" || requestId == Guid.Empty)
            throw new InvalidOperationException("Folio o estado inválido.");
        RequestId = requestId.ToString("D");
        State = "Pending";
        Diagnostic = null;
    }

    public void Ready(int count, IReadOnlyCollection<string> packages)
    {
        if (State != "Pending" || count < 0 || (count > 0 && packages.Count == 0) ||
            packages.Any(string.IsNullOrWhiteSpace) || packages.Any(id => id.Contains('\n')))
            throw new InvalidOperationException("Paquetes SAT inconsistentes.");
        ExpectedCount = count == 0 && packages.Count > 0 ? null : count;
        PackageList = string.Join('\n', packages.Distinct(StringComparer.Ordinal));
        State = "Ready";
        Diagnostic = null;
    }

    public void Complete(int actual)
    {
        if (State != "Ready" || (ExpectedCount.HasValue && actual != ExpectedCount) || (ExpectedCount is null && actual == 0))
            throw new InvalidOperationException("La cobertura no coincide con NumeroCFDIs.");
        State = "Complete";
        Diagnostic = null;
    }

    public void NoteAttempt(string? diagnostic)
    {
        if (State is not ("Pending" or "Ready"))
            throw new InvalidOperationException("Sólo se registra seguimiento de folios confirmados.");
        Diagnostic = diagnostic;
    }

    public void Fail(string diagnostic)
    {
        Diagnostic = diagnostic;
        State = "Failed";
    }

    public void Retry()
    {
        if (State != "Failed") throw new InvalidOperationException("Sólo se reintentan lotes fallidos.");
        State = "Planned";
        RequestId = null;
        ExpectedCount = null;
        PackageList = null;
        Diagnostic = null;
    }

    /// <inheritdoc />
    public TenantId TenantId { get; private set; }

    /// <summary>Registers the batch before submission to the SAT.</summary>
    /// <param name="batchKey">Canonical batch key.</param>
    /// <returns>The registered batch, or <see cref="InventoryBatchErrors.InvalidBatchKey"/>.</returns>
    public static Result<InventoryBatch> Register(string batchKey)
    {
        Result<string> normalizedKey = NormalizeKey(batchKey);

        if (normalizedKey.IsFailure)
        {
            return normalizedKey.Error;
        }

        return new InventoryBatch(InventoryBatchId.New(), normalizedKey.Value);
    }

    private static Result<string> NormalizeKey(string batchKey)
    {
        if (string.IsNullOrWhiteSpace(batchKey))
        {
            return InventoryBatchErrors.InvalidBatchKey;
        }

        string trimmed = batchKey.Trim();

        return !BatchPlan.IsKey(trimmed) ? InventoryBatchErrors.InvalidBatchKey : trimmed;
    }
}
