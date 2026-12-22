// © José Martínez - ITIA DIGITAL. All rights reserved.

namespace Billing.FiscalInventory.Application.InventoryBatches.GetInventoryBatch;

/// <summary>
/// Everything a client reads about one inventory batch. It carries plain values only, never a type of the
/// domain, so it is a contract of its own.
/// </summary>
/// <param name="Id">The identifier of the inventory batch.</param>
/// <param name="BatchKey">Canonical key for the fiscal inventory request.</param>
/// <param name="Version">The version of the inventory batch, which grows by one every time it changes.</param>
/// <param name="CreatedAt">When it was registered.</param>
/// <param name="CreatedBy">The user that registered it, when there was one.</param>
/// <param name="UpdatedAt">When it last changed, if it ever did.</param>
/// <param name="UpdatedBy">The user that last changed it, when there was one.</param>
public sealed record InventoryBatchDetails(
    Guid Id,
    string BatchKey,
    long Version,
    DateTimeOffset CreatedAt,
    string? CreatedBy,
    DateTimeOffset? UpdatedAt,
    string? UpdatedBy,
    string State = "Planned",
    string? RequestId = null,
    int? ExpectedCount = null,
    string? Diagnostic = null);
