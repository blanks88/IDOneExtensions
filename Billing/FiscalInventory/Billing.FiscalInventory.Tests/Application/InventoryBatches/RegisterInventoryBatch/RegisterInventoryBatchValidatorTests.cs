// © José Martínez - ITIA DIGITAL. All rights reserved.

using Billing.FiscalInventory.Application.InventoryBatches.RegisterInventoryBatch;
using Billing.FiscalInventory.Domain.InventoryBatches;
using FluentValidation.Results;
using Xunit;

namespace Billing.FiscalInventory.Tests.Application.InventoryBatches.RegisterInventoryBatch;

public sealed class RegisterInventoryBatchValidatorTests
{
    private readonly RegisterInventoryBatchValidator _validator = new();

    [Fact]
    public void A_command_with_a_name_is_valid()
    {
        ValidationResult result = _validator.Validate(new RegisterInventoryBatchCommand("AAA010101AAA/2026-01-31/2026-01-01/2026-01-31/Issued/I/Metadata"));

        Assert.True(result.IsValid);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_missing_name_is_invalid(string? name)
    {
        ValidationResult result = _validator.Validate(new RegisterInventoryBatchCommand(name!));

        ValidationFailure failure = Assert.Single(result.Errors);
        Assert.Equal("BatchKey", failure.PropertyName);
        Assert.Equal("NotEmptyValidator", failure.ErrorCode);
    }

    [Fact]
    public void A_name_longer_than_the_domain_allows_is_invalid_with_the_message_of_the_domain()
    {
        ValidationResult result = _validator.Validate(new RegisterInventoryBatchCommand(new string('x', InventoryBatch.KeyMaxLength + 1)));

        ValidationFailure failure = Assert.Single(result.Errors);
        Assert.Equal("BatchKey", failure.PropertyName);
        Assert.Equal(InventoryBatchErrors.InvalidBatchKey.Message, failure.ErrorMessage);
    }
}
