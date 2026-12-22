// © José Martínez - ITIA DIGITAL. All rights reserved.

using Billing.FiscalInventory.Domain.InventoryBatches;
using FluentValidation;

namespace Billing.FiscalInventory.Application.InventoryBatches.RegisterInventoryBatch;

/// <summary>Checks the shape of <see cref="RegisterInventoryBatchCommand"/>. What needs stored data is a business rule, checked by the handler.</summary>
internal sealed class RegisterInventoryBatchValidator : AbstractValidator<RegisterInventoryBatchCommand>
{
    public RegisterInventoryBatchValidator()
    {
        // The domain trims the name before it measures it, so the validator measures the trimmed text too.
        RuleFor(command => command.BatchKey)
            .Cascade(CascadeMode.Stop)
            .NotEmpty()
            .Must(name => BatchPlan.IsKey(name?.Trim()))
            .WithMessage(InventoryBatchErrors.InvalidBatchKey.Message);
    }
}
