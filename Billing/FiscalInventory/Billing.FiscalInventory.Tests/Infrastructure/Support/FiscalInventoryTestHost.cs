// © José Martínez - ITIA DIGITAL. All rights reserved.

using System.Reflection;
using Billing.FiscalInventory.Application.InventoryBatches.RegisterInventoryBatch;
using Billing.FiscalInventory.Domain.InventoryBatches;
using Billing.FiscalInventory.Infrastructure.Persistence;
using ItiaMX.Application;
using ItiaMX.Domain;
using ItiaMX.Mediator;
using ItiaMX.Persistence;
using ItiaMX.Persistence.SQLite;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Billing.FiscalInventory.Tests.Infrastructure.Support;

/// <summary>
/// The module on the real pipeline, wired the way a host wires it: <c>AddItiaMXApplication</c>,
/// <c>AddItiaMXPersistence</c> with SQLite and <c>AddModuleDbContext</c>, on the real container
/// with scope and build validation. Only the clock and who makes the request are fakes.
/// </summary>
/// <remarks>
/// The database is a named in-memory one with a shared cache, kept alive by one open connection,
/// so every scope works on a connection of its own over the same data, like two requests do.
/// </remarks>
internal sealed class FiscalInventoryTestHost : IAsyncDisposable
{
    /// <summary>The instant the clock of every host starts at.</summary>
    public static readonly DateTimeOffset Start = new(2026, 11, 28, 9, 0, 0, TimeSpan.Zero);

    // The Api assembly of the module holds no command, query, handler or mapping, so these three are the whole module here.
    private static readonly Assembly[] ModuleAssemblies =
    [
        typeof(InventoryBatch).Assembly,
        typeof(RegisterInventoryBatchCommand).Assembly,
        typeof(FiscalInventoryDbContext).Assembly,
    ];

    private readonly SqliteConnection _keepAlive;
    private readonly ServiceProvider _services;

    private FiscalInventoryTestHost()
    {
        string connectionString = $"Data Source=file:{Guid.NewGuid():N}?mode=memory&cache=shared";
        _keepAlive = new SqliteConnection(connectionString);
        _keepAlive.Open();

        ServiceCollection services = new();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<TimeProvider>(Clock);
        services.AddScoped<ICurrentUser>(_ => new FakeCurrentUser(UserId));
        services.AddScoped<ICurrentTenant>(_ => new FakeCurrentTenant(Tenant));

        services.AddItiaMXApplication(ModuleAssemblies);
        services.AddItiaMXPersistence(persistence => persistence.UseItiaMXSqlite(_ => connectionString));
        services.AddModuleDbContext<FiscalInventoryDbContext>(ModuleAssemblies);

        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    /// <summary>The clock of the host. It starts at <see cref="Start"/> and moves only when a test moves it.</summary>
    public TestClock Clock { get; } = new(Start);

    /// <summary>The user the next request runs as.</summary>
    public string? UserId { get; set; } = "ana";

    /// <summary>The tenant session the next request runs in: System, unless a test picks another node.</summary>
    public TenantNode Tenant { get; set; } = TenantNode.System;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Builds the host and creates the tables of the module in its empty database.</summary>
    public static async Task<FiscalInventoryTestHost> CreateAsync()
    {
        FiscalInventoryTestHost host = new();

        await using AsyncServiceScope scope = host.CreateScope();
        FiscalInventoryDbContext context = scope.ServiceProvider.GetRequiredService<FiscalInventoryDbContext>();
        await context.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(Ct);

        return host;
    }

    /// <summary>Opens a scope, which is what a request is to the container.</summary>
    public AsyncServiceScope CreateScope() => _services.CreateAsyncScope();

    /// <summary>Sends a command or a query the way an endpoint does: once, in a scope of its own.</summary>
    public async Task<TResponse> Send<TResponse>(IRequest<TResponse> request)
    {
        await using AsyncServiceScope scope = CreateScope();

        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(request, Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        await _keepAlive.DisposeAsync();
    }
}
