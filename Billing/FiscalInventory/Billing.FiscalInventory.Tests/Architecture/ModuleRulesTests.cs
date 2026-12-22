// © José Martínez - ITIA DIGITAL. All rights reserved.

using System.Reflection;
using ItiaMX.ArchitectureRules;
using Xunit;

namespace Billing.FiscalInventory.Tests.Architecture;

/// <summary>
/// The rules of the assemblies of the module, checked on the module alone: a quick check while the
/// module is written. The architecture tests of the solution check them again, and add the rules of
/// the model and of the routes the host maps.
/// </summary>
public sealed class ModuleRulesTests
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
    public static TheoryData<string> RuleIds => new(ModuleRules.All.Select(rule => rule.Id));

    [Theory]
    [MemberData(nameof(RuleIds))]
    public void The_assemblies_of_the_module_satisfy_the_rule(string ruleId)
    {
        ArchitectureRule rule = ModuleRules.All.Single(candidate => candidate.Id == ruleId);

        IReadOnlyList<string> violations = rule.Check(FiscalInventory, [FiscalInventory]);

        Assert.Empty(violations);
    }

    private static Assembly Layer(string layer) => Assembly.Load($"Billing.FiscalInventory.{layer}");
}
