// © José Martínez - ITIA DIGITAL. All rights reserved.

using ItiaMX.Domain;

namespace Billing.FiscalInventory.Domain.InventoryPackages;

/// <summary>Identifies a <see cref="InventoryPackage"/>.</summary>
/// <param name="Value">The underlying value.</param>
public readonly record struct InventoryPackageId(Guid Value) : IComparable<InventoryPackageId>, IGuidIdentifier<InventoryPackageId>
{
    /// <inheritdoc />
    public static InventoryPackageId From(Guid value) => new(value);

    /// <summary>Generates the identifier of a new inventory package.</summary>
    /// <returns>A new, unique identifier.</returns>
    public static InventoryPackageId New() => GuidIdentifier.New<InventoryPackageId>();

    /// <summary>Orders identifiers by their underlying value.</summary>
    /// <param name="other">The identifier to compare with.</param>
    /// <returns>A negative number, zero or a positive number, as in <see cref="Guid.CompareTo(Guid)"/>.</returns>
    public int CompareTo(InventoryPackageId other) => Value.CompareTo(other.Value);
}
