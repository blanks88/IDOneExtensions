// © José Martínez - ITIA DIGITAL. All rights reserved.

using System.Reflection;
using Billing.FiscalInventory.Infrastructure.Persistence;
using Billing.FiscalInventory.Architecture.Tests.Support;
using ItiaMX.ArchitectureRules;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace Billing.FiscalInventory.Architecture.Tests;

/// <summary>
/// The module FiscalInventory against every architecture rule: the rules of its assemblies, the rules of
/// its EF Core model as the host builds it on SQLite, and the rules of the routes the host maps.
/// </summary>
/// <param name="host">The host that wires the module, started once for the class.</param>
public sealed class FiscalInventoryModuleTests(BillingHost host) : IClassFixture<BillingHost>
{
    /// <summary>
    /// The four assemblies of the module, loaded by name: the names of the layers stay when the
    /// aggregates and use cases of the module change.
    /// </summary>
    private static readonly ModuleLayout FiscalInventory = new(
        "FiscalInventory",
        Domain: Layer("Domain"),
        Application: Layer("Application"),
        Infrastructure: Layer("Infrastructure"),
        Api: Layer("Api"));

    /// <summary>Every rule of the assemblies.</summary>
    public static TheoryData<string> ModuleRuleIds => new(ModuleRules.All.Select(rule => rule.Id));

    [Theory]
    [MemberData(nameof(ModuleRuleIds))]
    public void The_assemblies_of_the_module_satisfy_the_rule(string ruleId)
    {
        ArchitectureRule rule = ModuleRules.All.Single(candidate => candidate.Id == ruleId);

        IReadOnlyList<string> violations = rule.Check(FiscalInventory, [FiscalInventory]);

        Assert.Empty(violations);
    }

    [Fact]
    public void The_model_of_the_module_built_on_sqlite_satisfies_every_model_rule()
    {
        (IModel model, string? provider) = host.ModelOf<FiscalInventoryDbContext>();

        IReadOnlyList<string> violations = ModuleModelRules.Check(model, FiscalInventory.Name);

        Assert.Equal(BillingHost.SqliteProvider, provider);
        Assert.Empty(violations);
    }

    [Fact]
    public void The_routes_the_host_maps_for_the_module_satisfy_every_route_rule()
    {
        IReadOnlyList<string> violations = EndpointRules.Check(host.RoutesOf(FiscalInventory.Api));

        Assert.Empty(violations);
    }

    private static Assembly Layer(string layer) => Assembly.Load($"Billing.FiscalInventory.{layer}");
}
