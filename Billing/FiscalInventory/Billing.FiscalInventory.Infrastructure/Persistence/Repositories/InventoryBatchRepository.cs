// © José Martínez - ITIA DIGITAL. All rights reserved.

using Billing.FiscalInventory.Domain.InventoryBatches;
using ItiaMX.Persistence;

namespace Billing.FiscalInventory.Infrastructure.Persistence.Repositories;

/// <summary>
/// Stores inventory-batches. Loading by identifier and adding come from the base; the lookups the domain
/// declares in <see cref="IInventoryBatchRepository"/> go here.
/// </summary>
/// <param name="context">The context of the current scope.</param>
internal sealed class InventoryBatchRepository(FiscalInventoryDbContext context)
    : Repository<FiscalInventoryDbContext, InventoryBatch, InventoryBatchId>(context), IInventoryBatchRepository;
