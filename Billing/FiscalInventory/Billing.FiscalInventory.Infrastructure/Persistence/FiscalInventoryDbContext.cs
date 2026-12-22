using Billing.FiscalInventory.Domain.InventoryPackages;

// © José Martínez - ITIA DIGITAL. All rights reserved.

using Billing.FiscalInventory.Domain.InventoryBatches;
using ItiaMX.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Billing.FiscalInventory.Infrastructure.Persistence;

/// <summary>
/// The context of the FiscalInventory module: it owns the <c>FiscalInventory_*</c> tables. It is the only public
/// type of this project, so the module class can register it.
/// </summary>
/// <remarks>
/// The mapping of each aggregate lives in its class under <c>Configurations</c>; the base applies
/// its conventions on top of them. Repositories write through this context and query handlers read
/// from it without tracking. Nothing here saves: the unit of work of the command does.
/// </remarks>
/// <param name="options">The options built by the host for this context.</param>
public sealed class FiscalInventoryDbContext(DbContextOptions<FiscalInventoryDbContext> options) : ModuleDbContext(options)
{
    /// <summary>The inventory-batches, stored in <c>FiscalInventory_InventoryBatches</c>.</summary>
    public DbSet<InventoryBatch> InventoryBatches => Set<InventoryBatch>();
    public DbSet<InventoryPackage> InventoryPackages => Set<InventoryPackage>();

}
