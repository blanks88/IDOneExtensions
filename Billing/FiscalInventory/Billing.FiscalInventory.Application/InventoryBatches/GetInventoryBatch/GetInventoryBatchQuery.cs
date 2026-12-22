// © José Martínez - ITIA DIGITAL. All rights reserved.

using Billing.FiscalInventory.Domain.InventoryBatches;
using ItiaMX.Application;
using ItiaMX.Domain;

namespace Billing.FiscalInventory.Application.InventoryBatches.GetInventoryBatch;

/// <summary>Reads one inventory batch.</summary>
/// <param name="Id">The inventory batch.</param>
[Operation("FiscalInventory.GetInventoryBatch", AccessRole.Operator, AccessRole.Manager)]
public sealed record GetInventoryBatchQuery(InventoryBatchId Id) : IQuery<InventoryBatchDetails>;
