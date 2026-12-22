using Billing.FiscalInventory.Application.Downloads;
using Billing.FiscalInventory.Domain.InventoryBatches;
using Billing.FiscalInventory.Host;
using Billing.FiscalInventory.Infrastructure.Persistence;
using Billing.FiscalInventory.Tests.Infrastructure.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Billing.FiscalInventory.Tests.Downloads;

public sealed class WorkerRecoveryTests
{
    private sealed class RecoverableGateway : ISatGateway
    {
        internal Dictionary<string, BatchPlan> Requests { get; } = [];
        internal HashSet<string> FailVerification { get; } = [];
        internal HashSet<string> FailDownload { get; } = [];
        internal List<string> Downloads { get; } = [];
        internal bool LoseSubmission;
        internal int Submissions;

        public Task<Submission> Submit(BatchPlan plan, CancellationToken ct)
        {
            Submissions++;
            if (LoseSubmission) throw new HttpRequestException("untrusted transport details");
            var request = Guid.NewGuid();
            Requests.Add(request.ToString("D"), plan);
            return Task.FromResult(new Submission("5000", request));
        }

        public Task<Verification> Verify(string requestId, CancellationToken ct)
        {
            if (FailVerification.Contains(requestId)) throw new TaskCanceledException("untrusted timeout details");
            return Task.FromResult(new Verification("5000", "5000", 3, 2, [requestId + "/1", requestId + "/2"]));
        }

        public Task<byte[]> Download(string id, CancellationToken ct)
        {
            Downloads.Add(id);
            if (FailDownload.Contains(id)) return Task.FromResult<byte[]>([1, 2, 3]);
            var plan = Requests[id[..id.IndexOf('/')]];
            return Task.FromResult(Samples.Zip("sat.txt", Samples.Metadata(plan, Guid.NewGuid(), 1)));
        }
    }

    [Fact]
    public async Task Independent_folios_resume_and_valid_packages_survive_an_ambiguous_submission()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await FiscalInventoryTestHost.CreateAsync();
        await using var scope = host.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FiscalInventoryDbContext>();
        var sat = new RecoverableGateway();
        var runner = new BatchRunner(db, sat);
        var plans = BatchPlan.For2026(Samples.Owner, new(2026, 1, 31)).Where(p => p.Kind == PackageKind.Metadata).ToArray();
        var unrelated = plans[3] with { Kind = PackageKind.Xml };
        foreach (var p in plans.Take(3)) Assert.Equal("Pending", await runner.Advance(p, ct));
        var ids = plans.Take(3).Select(p => sat.Requests.Single(k => k.Value == p).Key).ToArray();
        sat.FailVerification.Add(ids[0]);
        sat.FailDownload.Add(ids[1] + "/1");
        sat.LoseSubmission = true;
        using var log = new StringWriter();

        Assert.Equal(1, await runner.Sync([.. plans, unrelated], log, ct));
        Assert.Equal(4, sat.Submissions);
        Assert.Equal(3, await db.InventoryPackages.CountAsync(ct));
        Assert.DoesNotContain("untrusted", log.ToString());
        var failed = await db.InventoryBatches.AsNoTracking().SingleAsync(b => b.BatchKey == plans[1].Key, ct);
        Assert.Equal("Ready", failed.State);
        Assert.Contains("índice: 1 de 2", failed.Diagnostic);
        Assert.Contains("verificar el folio", (await db.InventoryBatches.AsNoTracking().SingleAsync(b => b.BatchKey == plans[0].Key, ct)).Diagnostic);
        Assert.Equal("Complete", (await db.InventoryBatches.AsNoTracking().SingleAsync(b => b.BatchKey == plans[2].Key, ct)).State);
        Assert.Equal(1, await runner.Sync([unrelated], log, ct));
        Assert.Equal(4, sat.Submissions);

        sat.FailVerification.Clear();
        sat.FailDownload.Clear();
        Assert.Equal(1, await runner.Sync([.. plans, unrelated], log, ct));
        Assert.Equal(4, sat.Submissions);
        Assert.Equal(1, sat.Downloads.Count(id => id == ids[1] + "/2"));
        Assert.Equal(2, sat.Downloads.Count(id => id == ids[1] + "/1"));
        Assert.Equal(6, await db.InventoryPackages.CountAsync(ct));
        Assert.Equal(3, await db.InventoryBatches.CountAsync(b => b.State == "Complete" && b.Diagnostic == null, ct));
        Assert.Equal(1, await db.InventoryBatches.CountAsync(b => b.State == "Submitting", ct));
    }
}
