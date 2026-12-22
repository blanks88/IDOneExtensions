// © José Martínez - ITIA DIGITAL. All rights reserved.

using ItiaMX.Domain;

namespace Billing.FiscalInventory.Domain.InventoryBatches;

/// <summary>Identifies a <see cref="InventoryBatch"/>.</summary>
/// <param name="Value">The underlying value.</param>
public readonly record struct InventoryBatchId(Guid Value) : IComparable<InventoryBatchId>, IGuidIdentifier<InventoryBatchId>
{
    /// <inheritdoc />
    public static InventoryBatchId From(Guid value) => new(value);

    /// <summary>Generates the identifier of a new inventory batch.</summary>
    /// <returns>A new, unique identifier.</returns>
    public static InventoryBatchId New() => GuidIdentifier.New<InventoryBatchId>();

    /// <summary>Orders identifiers by their underlying value.</summary>
    /// <param name="other">The identifier to compare with.</param>
    /// <returns>A negative number, zero or a positive number, as in <see cref="Guid.CompareTo(Guid)"/>.</returns>
    public int CompareTo(InventoryBatchId other) => Value.CompareTo(other.Value);
}
