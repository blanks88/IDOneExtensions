// © José Martínez - ITIA DIGITAL. All rights reserved.

using Billing.FiscalInventory.Domain.InventoryBatches;
using ItiaMX.Domain;
using Xunit;

namespace Billing.FiscalInventory.Tests.Domain.InventoryBatches;

public sealed class InventoryBatchTests
{
    [Fact]
    public void A_registered_inventoryBatch_has_a_new_identifier_and_its_trimmed_name()
    {
        Result<InventoryBatch> registered = InventoryBatch.Register("  AAA010101AAA/2026-01-31/2026-01-01/2026-01-31/Issued/I/Metadata ");

        Assert.True(registered.IsSuccess);
        Assert.NotEqual(Guid.Empty, registered.Value.Id.Value);
        Assert.Equal("AAA010101AAA/2026-01-31/2026-01-01/2026-01-31/Issued/I/Metadata", registered.Value.BatchKey);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_inventoryBatch_without_a_name_is_not_registered(string? name)
    {
        Result<InventoryBatch> registered = InventoryBatch.Register(name!);

        Assert.Same(InventoryBatchErrors.InvalidBatchKey, registered.Error);
    }

    [Fact]
    public void Arbitrary_text_is_rejected_at_any_length()
    {
        Result<InventoryBatch> longest = InventoryBatch.Register($" {new string('x', InventoryBatch.KeyMaxLength)} ");
        Result<InventoryBatch> tooLong = InventoryBatch.Register(new string('x', InventoryBatch.KeyMaxLength + 1));

        Assert.Same(InventoryBatchErrors.InvalidBatchKey, longest.Error);
        Assert.Same(InventoryBatchErrors.InvalidBatchKey, tooLong.Error);
    }
}
