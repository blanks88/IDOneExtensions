// © José Martínez - ITIA DIGITAL. All rights reserved.

using Billing.FiscalInventory.Domain.InventoryBatches;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Billing.FiscalInventory.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps <see cref="InventoryBatch"/>: only what the conventions of the base cannot know. The table prefix,
/// the identifier and tenant conversions, the version token and the query filters come from the base.
/// </summary>
internal sealed class InventoryBatchConfiguration : IEntityTypeConfiguration<InventoryBatch>
{
    public void Configure(EntityTypeBuilder<InventoryBatch> builder)
    {
        builder.Property(x => x.PackageList).HasMaxLength(int.MaxValue);
        builder.HasIndex(x => new { x.TenantId, x.BatchKey }).IsUnique();
        builder.Property(inventoryBatch => inventoryBatch.BatchKey).HasMaxLength(InventoryBatch.KeyMaxLength);
    }
}
