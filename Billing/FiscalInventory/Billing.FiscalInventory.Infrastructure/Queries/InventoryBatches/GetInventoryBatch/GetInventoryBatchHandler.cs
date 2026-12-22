// © José Martínez - ITIA DIGITAL. All rights reserved.

using Billing.FiscalInventory.Application.InventoryBatches.GetInventoryBatch;
using Billing.FiscalInventory.Domain.InventoryBatches;
using Billing.FiscalInventory.Infrastructure.Persistence;
using ItiaMX.Application;
using ItiaMX.Domain;
using Microsoft.EntityFrameworkCore;

namespace Billing.FiscalInventory.Infrastructure.Queries.InventoryBatches.GetInventoryBatch;

/// <summary>
/// Reads one inventory batch straight into its DTO: without tracking, without the repository and without
/// loading the aggregate.
/// </summary>
/// <param name="context">The context of the module, used only to read.</param>
internal sealed class GetInventoryBatchHandler(FiscalInventoryDbContext context) : IQueryHandler<GetInventoryBatchQuery, InventoryBatchDetails>
{
    public async Task<Result<InventoryBatchDetails>> Handle(GetInventoryBatchQuery request, CancellationToken cancellationToken)
    {
        InventoryBatchDetails? details = await context.InventoryBatches
            .AsNoTracking()
            .Where(inventoryBatch => inventoryBatch.Id == request.Id)
            .Select(inventoryBatch => new InventoryBatchDetails(
                inventoryBatch.Id.Value,
                inventoryBatch.BatchKey,
                inventoryBatch.Version,
                inventoryBatch.CreatedAt,
                inventoryBatch.CreatedBy,
                inventoryBatch.UpdatedAt,
                inventoryBatch.UpdatedBy,
                inventoryBatch.State, inventoryBatch.RequestId, inventoryBatch.ExpectedCount, inventoryBatch.Diagnostic))
            .SingleOrDefaultAsync(cancellationToken);

        if (details is null)
        {
            return InventoryBatchErrors.NotFound;
        }

        return details;
    }
}
