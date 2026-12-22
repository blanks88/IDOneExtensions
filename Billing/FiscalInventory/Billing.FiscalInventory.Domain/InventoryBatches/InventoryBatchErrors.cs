// © José Martínez - ITIA DIGITAL. All rights reserved.

using ItiaMX.Domain;

namespace Billing.FiscalInventory.Domain.InventoryBatches;

/// <summary>
/// Every expected failure of an inventory batch, in one place. The codes follow
/// <c>FiscalInventory.InventoryBatch.&lt;Reason&gt;</c> and are a contract with the clients of the API.
/// </summary>
public static class InventoryBatchErrors
{
    /// <summary>No inventory batch has the identifier.</summary>
    public static readonly Error NotFound = Error.NotFound(
        "FiscalInventory.InventoryBatch.NotFound",
        "The inventoryBatch does not exist.");

    /// <summary>The key does not identify a supported fiscal inventory request.</summary>
    public static readonly Error InvalidBatchKey = Error.Failure(
        "FiscalInventory.InventoryBatch.InvalidBatchKey",
        "Invalid RFC, period, role, effect or format for an inventory batch.");
}
