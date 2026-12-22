// © José Martínez - ITIA DIGITAL. All rights reserved.

using ItiaMX.Application;

using ItiaMX.Domain;

namespace Billing.FiscalInventory.Tests.Infrastructure.Support;

/// <summary>The user a test runs a request as.</summary>
internal sealed class FakeCurrentUser(string? id) : ICurrentUser
{
    public IReadOnlyCollection<AccessRole> Roles => [AccessRole.Admin];

    public string? Id => id;

    public bool IsAuthenticated => id is not null;
}
