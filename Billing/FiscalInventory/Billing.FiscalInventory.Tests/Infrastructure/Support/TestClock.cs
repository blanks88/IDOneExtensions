// © José Martínez - ITIA DIGITAL. All rights reserved.

namespace Billing.FiscalInventory.Tests.Infrastructure.Support;

/// <summary>A clock that only moves when a test moves it.</summary>
internal sealed class TestClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}
