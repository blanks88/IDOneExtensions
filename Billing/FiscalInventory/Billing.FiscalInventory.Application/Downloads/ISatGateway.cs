using Billing.FiscalInventory.Domain.InventoryBatches;

namespace Billing.FiscalInventory.Application.Downloads;

public sealed record Submission(string Code, Guid? Id);
public sealed record Verification(string Code, string? RequestCode, int State, int Count, IReadOnlyList<string> Packages);

public interface ISatGateway
{
    Task<Submission> Submit(BatchPlan plan, CancellationToken ct);
    Task<Verification> Verify(string requestId, CancellationToken ct);
    Task<byte[]> Download(string packageId, CancellationToken ct);
}
