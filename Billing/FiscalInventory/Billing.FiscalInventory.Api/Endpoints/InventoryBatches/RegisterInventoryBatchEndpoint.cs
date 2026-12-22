// © José Martínez - ITIA DIGITAL. All rights reserved.

using Billing.FiscalInventory.Application.InventoryBatches.RegisterInventoryBatch;
using Billing.FiscalInventory.Domain.InventoryBatches;
using ItiaMX.Api;
using ItiaMX.Domain;
using ItiaMX.Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Billing.FiscalInventory.Api.Endpoints.InventoryBatches;

/// <summary>
/// <c>POST /api/v1/inventory-batches</c>: registers an inventory batch. Answers 201 with the <c>Location</c> of the
/// new inventory batch and its identifier as <c>{ "id": ... }</c>.
/// </summary>
internal sealed class RegisterInventoryBatchEndpoint : IEndpoint
{
    public void Map(IEndpointRouteBuilder routes)
        => routes
            .MapPost("/inventory-batches", async (Request request, ISender sender, CancellationToken cancellationToken) =>
            {
                RegisterInventoryBatchCommand command = new(request.BatchKey);
                Result<InventoryBatchId> result = await sender.Send(command, cancellationToken);

                // The Location is the route of the endpoint named GetInventoryBatch (GetInventoryBatchEndpoint), under the group the base maps it in.
                return result.ToCreated("GetInventoryBatch", id => new { id = id.Value });
            })
            .WithName("RegisterInventoryBatch")
            .WithTags("FiscalInventory")
            .Produces<CreatedResponse<InventoryBatchId>>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest);

    /// <summary>The body of the request.</summary>
    /// <param name="BatchKey">Canonical key for the taxpayer, cutoff, period, role, effect and package kind.</param>
    internal sealed record Request(string BatchKey);
}
