// © José Martínez - ITIA DIGITAL. All rights reserved.

using Billing.FiscalInventory.Application.InventoryBatches.RegisterInventoryBatch;
using Billing.FiscalInventory.Domain.InventoryBatches;
using Billing.FiscalInventory.Tests.Domain.Support;
using ItiaMX.Domain;
using Xunit;

namespace Billing.FiscalInventory.Tests.Application.InventoryBatches.RegisterInventoryBatch;

public sealed class RegisterInventoryBatchHandlerTests
{
    private readonly InMemoryInventoryBatchRepository _repository = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_registered_inventoryBatch_is_added_and_its_identifier_returned()
    {
        RegisterInventoryBatchHandler handler = new(_repository);

        Result<InventoryBatchId> result = await handler.Handle(new RegisterInventoryBatchCommand("AAA010101AAA/2026-01-31/2026-01-01/2026-01-31/Issued/I/Metadata"), Ct);

        InventoryBatch added = Assert.Single(_repository.Stored);
        Assert.Equal(added.Id, result.Value);
        Assert.Equal("AAA010101AAA/2026-01-31/2026-01-01/2026-01-31/Issued/I/Metadata", added.BatchKey);
    }

    [Fact]
    public async Task A_inventoryBatch_the_domain_rejects_is_not_added()
    {
        RegisterInventoryBatchHandler handler = new(_repository);

        Result<InventoryBatchId> result = await handler.Handle(new RegisterInventoryBatchCommand(" "), Ct);

        Assert.Same(InventoryBatchErrors.InvalidBatchKey, result.Error);
        Assert.Empty(_repository.Stored);
    }
}
