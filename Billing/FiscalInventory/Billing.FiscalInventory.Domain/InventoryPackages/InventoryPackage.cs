using Billing.FiscalInventory.Domain.InventoryBatches;
using ItiaMX.Domain;

namespace Billing.FiscalInventory.Domain.InventoryPackages;

public sealed class InventoryPackage : AggregateRoot<InventoryPackageId>, ITenantOwned
{
    private InventoryPackage() { }

    public InventoryPackage(InventoryBatchId batchId, string packageId, byte[] bytes)
        : base(InventoryPackageId.New())
    {
        BatchId = batchId;
        PackageId = packageId;
        Zip = bytes.ToArray();
    }

    public TenantId TenantId { get; private set; }
    public InventoryBatchId BatchId { get; private set; }
    public string PackageId { get; private set; } = "";
    private byte[] Zip { get; set; } = [];
}
