// © José Martínez - ITIA DIGITAL. All rights reserved.

using Billing.FiscalInventory.Application.InventoryBatches.GetInventoryBatch;
using Billing.FiscalInventory.Domain.InventoryBatches;
using ItiaMX.Api;
using ItiaMX.Domain;
using ItiaMX.Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Billing.FiscalInventory.Api.Endpoints.InventoryBatches;

/// <summary>
/// <c>GET /api/v1/inventory-batches/{id}</c>: reads one inventory batch with its version and its audit data. Answers 200.
/// </summary>
internal sealed class GetInventoryBatchEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder routes)
        => routes
            .MapGet("/inventory-batches/{id:guid}", async (Guid id, ISender sender, CancellationToken cancellationToken) =>
            {
                GetInventoryBatchQuery query = new(InventoryBatchId.From(id));
                Result<InventoryBatchDetails> result = await sender.Send(query, cancellationToken);

                return result.ToOk();
            })
            .WithName("GetInventoryBatch")
            .WithTags("FiscalInventory")
            .Produces<InventoryBatchDetails>()
            .ProducesProblem(StatusCodes.Status404NotFound);
}
