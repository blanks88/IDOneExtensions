// © José Martínez - ITIA DIGITAL. All rights reserved.

using Billing.FiscalInventory.Domain.InventoryBatches;

namespace Billing.FiscalInventory.Tests.Domain.Support;

/// <summary>
/// An inventory batch repository that keeps its inventory-batches in a list. It cannot save: whatever a handler does
/// to an inventory batch is only visible on the instance it loaded.
/// </summary>
internal sealed class InMemoryInventoryBatchRepository : IInventoryBatchRepository
{
    private readonly List<InventoryBatch> _stored = [];

    /// <summary>Every inventory batch added, in the order they were added.</summary>
    public IReadOnlyList<InventoryBatch> Stored => _stored;

    public Task<InventoryBatch?> FindAsync(InventoryBatchId id, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(_stored.SingleOrDefault(inventoryBatch => inventoryBatch.Id == id));
    }

    public void Add(InventoryBatch aggregate)
    {
        _stored.Add(aggregate);
    }
}
