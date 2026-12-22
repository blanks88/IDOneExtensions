// © José Martínez - ITIA DIGITAL. All rights reserved.

using ItiaMX.Application;
using ItiaMX.Domain;

namespace Billing.FiscalInventory.Tests.Infrastructure.Support;

/// <summary>
/// The tenant session a test runs a request in: a node of the hierarchy, System by default, as in a
/// host without the multi-tenancy vertical.
/// </summary>
internal sealed class FakeCurrentTenant(TenantNode node) : ICurrentTenant
{
    public IReadOnlyCollection<AccessRole> Roles => [AccessRole.Admin];

    public bool HasSession => true;

    public TenantId Id => node.Id;

    public TenantLevel Level => node.Level;

    public TenantId TopId => node.TopId;
}
