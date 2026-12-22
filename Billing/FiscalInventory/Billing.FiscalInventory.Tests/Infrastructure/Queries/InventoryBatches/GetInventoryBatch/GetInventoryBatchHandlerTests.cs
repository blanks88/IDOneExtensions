// © José Martínez - ITIA DIGITAL. All rights reserved.

using Billing.FiscalInventory.Application.InventoryBatches.GetInventoryBatch;
using Billing.FiscalInventory.Application.InventoryBatches.RegisterInventoryBatch;
using Billing.FiscalInventory.Domain.InventoryBatches;
using Billing.FiscalInventory.Tests.Infrastructure.Support;
using ItiaMX.Domain;
using Xunit;

namespace Billing.FiscalInventory.Tests.Infrastructure.Queries.InventoryBatches.GetInventoryBatch;

/// <summary>
/// The handler of <see cref="GetInventoryBatchQuery"/>, on the real pipeline: what a client reads about one
/// inventory batch, and which inventory-batches it cannot read.
/// </summary>
public sealed class GetInventoryBatchHandlerTests
{
    private static readonly TenantId North = TenantId.From(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"));
    private static readonly TenantId South = TenantId.From(Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002"));

    [Fact]
    public async Task A_inventoryBatch_that_was_just_registered_is_read_with_version_one_and_the_stamps_of_its_creation()
    {
        await using FiscalInventoryTestHost host = await FiscalInventoryTestHost.CreateAsync();
        Result<InventoryBatchId> registered = await host.Send(new RegisterInventoryBatchCommand("AAA010101AAA/2026-01-31/2026-01-01/2026-01-31/Issued/I/Metadata"));

        Result<InventoryBatchDetails> found = await host.Send(new GetInventoryBatchQuery(registered.Value));

        Assert.Equal(
            new InventoryBatchDetails(
                registered.Value.Value,
                "AAA010101AAA/2026-01-31/2026-01-01/2026-01-31/Issued/I/Metadata",
                Version: 1,
                CreatedAt: FiscalInventoryTestHost.Start,
                CreatedBy: "ana",
                UpdatedAt: null,
                UpdatedBy: null),
            found.Value);
    }

    [Fact]
    public async Task A_inventoryBatch_that_does_not_exist_is_not_found()
    {
        await using FiscalInventoryTestHost host = await FiscalInventoryTestHost.CreateAsync();

        Result<InventoryBatchDetails> found = await host.Send(new GetInventoryBatchQuery(InventoryBatchId.New()));

        Assert.Same(InventoryBatchErrors.NotFound, found.Error);
    }

    [Fact]
    public async Task A_inventoryBatch_of_another_tenant_is_not_found()
    {
        await using FiscalInventoryTestHost host = await FiscalInventoryTestHost.CreateAsync();
        host.Tenant = TenantNode.Tenant(North);
        Result<InventoryBatchId> registered = await host.Send(new RegisterInventoryBatchCommand("AAA010101AAA/2026-01-31/2026-01-01/2026-01-31/Issued/I/Metadata"));

        host.Tenant = TenantNode.Tenant(South);
        Result<InventoryBatchDetails> found = await host.Send(new GetInventoryBatchQuery(registered.Value));

        Assert.Same(InventoryBatchErrors.NotFound, found.Error);
    }
}
