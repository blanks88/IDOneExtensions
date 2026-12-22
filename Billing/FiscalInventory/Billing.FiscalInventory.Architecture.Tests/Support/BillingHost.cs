// © José Martínez - ITIA DIGITAL. All rights reserved.

using System.Reflection;
using System.Security.Claims;
using Billing.FiscalInventory.Api;
using Billing.FiscalInventory.Infrastructure.Persistence;
using ItiaMX.Api;
using ItiaMX.ArchitectureRules;
using ItiaMX.Persistence;
using ItiaMX.Persistence.SQLite;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Billing.FiscalInventory.Architecture.Tests.Support;

public sealed class BillingHost : IAsyncLifetime
{
    /// <summary>The provider the host builds every module context with.</summary>
    public const string SqliteProvider = "Microsoft.EntityFrameworkCore.Sqlite";

    private readonly SqliteConnection _database = new($"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False");
    private WebApplication? _app;

    public HttpClient CreateClient() => App.GetTestClient();

    private WebApplication App => _app ?? throw new InvalidOperationException("The host has not started.");

    /// <summary>One descriptor per route and HTTP method the host maps for the endpoints declared in <paramref name="api"/>.</summary>
    /// <param name="api">The Api assembly of a module.</param>
    /// <returns>The routes of the endpoints of that assembly.</returns>
    public IReadOnlyList<EndpointDescriptor> RoutesOf(Assembly api)
    {
        return MappedRoutes.OfHost(App.Services.GetRequiredService<EndpointDataSource>(), api);
    }

    /// <summary>The context of a module as a request scope of the host gets it, with the provider it was built on.</summary>
    /// <typeparam name="TContext">The context of the module.</typeparam>
    /// <returns>The model of the context and the name of its database provider.</returns>
    public (IModel Model, string? Provider) ModelOf<TContext>()
        where TContext : DbContext
    {
        using IServiceScope scope = App.Services.CreateScope();
        TContext context = scope.ServiceProvider.GetRequiredService<TContext>();

        return (context.Model, context.Database.ProviderName);
    }

    /// <inheritdoc />
    public async ValueTask InitializeAsync()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();

        builder.AddItiaMX(itiaMX => itiaMX.AddModule<FiscalInventoryModule>());
        builder.Services.AddItiaMXPersistence(persistence => persistence.UseItiaMXSqlite(_ => _database.ConnectionString));
        await _database.OpenAsync(TestContext.Current.CancellationToken);

        _app = builder.Build();
        _app.Use((context, next) =>
        {
            if (context.Request.Headers.ContainsKey("X-Fixture-Operator"))
                context.User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim("sub", "fixture-operator"), new Claim("roles", "operator")], "Test"));
            return next(context);
        });
        _app.UseItiaMX();
        _app.MapItiaMX();

        await using var scope = _app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<FiscalInventoryDbContext>().Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
        await _app.StartAsync(TestContext.Current.CancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
        await _database.DisposeAsync();
    }
}
