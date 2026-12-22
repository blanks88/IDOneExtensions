// © José Martínez - ITIA DIGITAL. All rights reserved.

using Billing.FiscalInventory.Domain.InventoryBatches;
using ItiaMX.Application;
using ItiaMX.Domain;

namespace Billing.FiscalInventory.Application.InventoryBatches.RegisterInventoryBatch;

/// <summary>
/// Registers an inventory batch and adds it. The pipeline saves it when this handler returns success.
/// </summary>
internal sealed class RegisterInventoryBatchHandler(IInventoryBatchRepository repository) : ICommandHandler<RegisterInventoryBatchCommand, InventoryBatchId>
{
    public Task<Result<InventoryBatchId>> Handle(RegisterInventoryBatchCommand request, CancellationToken cancellationToken)
    {
        Result<InventoryBatch> inventoryBatch = InventoryBatch.Register(request.BatchKey);

        if (inventoryBatch.IsFailure)
        {
            return Task.FromResult<Result<InventoryBatchId>>(inventoryBatch.Error);
        }

        repository.Add(inventoryBatch.Value);

        return Task.FromResult<Result<InventoryBatchId>>(inventoryBatch.Value.Id);
    }
}
