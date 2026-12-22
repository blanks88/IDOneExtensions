// © José Martínez - ITIA DIGITAL. All rights reserved.

using Billing.FiscalInventory.Domain.InventoryBatches;
using ItiaMX.Application;
using ItiaMX.Domain;

namespace Billing.FiscalInventory.Application.InventoryBatches.RegisterInventoryBatch;

/// <summary>Registers a new inventory batch and returns its identifier.</summary>
/// <param name="BatchKey">Canonical key for the taxpayer, cutoff, period, role, effect and package kind.</param>
[Operation("FiscalInventory.RegisterInventoryBatch", AccessRole.Operator, AccessRole.Manager)]
public sealed record RegisterInventoryBatchCommand(string BatchKey) : ICommand<InventoryBatchId>;
