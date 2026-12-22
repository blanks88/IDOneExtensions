// © José Martínez - ITIA DIGITAL. All rights reserved.

using System.Reflection;
using Billing.FiscalInventory.Application.InventoryBatches.RegisterInventoryBatch;
using Billing.FiscalInventory.Domain.InventoryBatches;
using Billing.FiscalInventory.Infrastructure.Persistence;
using ItiaMX.Api;
using ItiaMX.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Billing.FiscalInventory.Api;

/// <summary>
/// The FiscalInventory module, as a host adds it: <c>AddItiaMX(b =&gt; b.AddModule&lt;FiscalInventoryModule&gt;())</c>.
/// It names the four assemblies of the module, where the base discovers its use cases, validators,
/// domain services and endpoints, and it registers the context of the module.
/// </summary>
/// <remarks>
/// It is the only type of the Api project that touches Infrastructure: endpoints only send
/// commands and queries.
/// </remarks>
public sealed class FiscalInventoryModule : IModule
{
    private static readonly Assembly[] ModuleAssemblies =
    [
        typeof(InventoryBatch).Assembly,
        typeof(RegisterInventoryBatchCommand).Assembly,
        typeof(FiscalInventoryDbContext).Assembly,
        typeof(FiscalInventoryModule).Assembly,
    ];

    /// <inheritdoc />
    public string Name => "FiscalInventory";

    /// <inheritdoc />
    public IReadOnlyList<Assembly> Assemblies => ModuleAssemblies;

    /// <inheritdoc />
    /// <remarks>
    /// Registers <see cref="FiscalInventoryDbContext"/>, pooled, with the repositories next to it. Its
    /// commands may write to that context only.
    /// </remarks>
    public void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDbContext<FiscalInventoryDbContext>(ModuleAssemblies);
    }
}
