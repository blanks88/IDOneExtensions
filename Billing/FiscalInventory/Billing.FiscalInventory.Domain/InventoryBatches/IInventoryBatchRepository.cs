// © José Martínez - ITIA DIGITAL. All rights reserved.

using ItiaMX.Domain;

namespace Billing.FiscalInventory.Domain.InventoryBatches;

/// <summary>The port through which use cases load and add inventory-batches.</summary>
public interface IInventoryBatchRepository : IRepository<InventoryBatch, InventoryBatchId>;
