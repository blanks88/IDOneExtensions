using Billing.FiscalInventory.Domain.InventoryPackages;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Billing.FiscalInventory.Infrastructure.Persistence.Configurations;

internal sealed class InventoryPackageConfiguration : IEntityTypeConfiguration<InventoryPackage>
{
    public void Configure(EntityTypeBuilder<InventoryPackage> builder)
    {
        builder.Property<byte[]>("Zip").IsRequired();
        builder.HasIndex(x => new { x.TenantId, x.BatchId, x.PackageId }).IsUnique();
    }
}
