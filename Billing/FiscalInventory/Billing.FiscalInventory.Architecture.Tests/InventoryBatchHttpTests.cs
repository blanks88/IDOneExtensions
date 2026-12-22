// © José Martínez - ITIA DIGITAL. All rights reserved.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Billing.FiscalInventory.Architecture.Tests.Support;
using Xunit;

namespace Billing.FiscalInventory.Architecture.Tests;

public sealed class InventoryBatchHttpTests(BillingHost host) : IClassFixture<BillingHost>
{
    private const string Route = "/api/v1/inventory-batches";
    private const string BatchKey = "AAA010101AAA/2026-01-31/2026-01-01/2026-01-31/Issued/I/Metadata";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Creates_and_reads_the_persisted_batch_at_its_location()
    {
        using var client = OperatorClient();
        using var created = await client.PostAsJsonAsync(Route, new { batchKey = BatchKey }, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var payload = await created.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var id = payload.GetProperty("id").GetGuid();
        Assert.NotEqual(Guid.Empty, id);
        var location = Assert.IsType<Uri>(created.Headers.Location);
        Assert.Equal($"{Route}/{id}", new Uri(client.BaseAddress!, location).AbsolutePath);

        using var found = await client.GetAsync(location, Ct);
        Assert.Equal(HttpStatusCode.OK, found.StatusCode);
        var details = await found.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(id, details.GetProperty("id").GetGuid());
        Assert.Equal(BatchKey, details.GetProperty("batchKey").GetString());
        Assert.Equal("Planned", details.GetProperty("state").GetString());
        Assert.Equal("fixture-operator", details.GetProperty("createdBy").GetString());
    }

    [Fact]
    public async Task An_invalid_batch_key_returns_a_validation_problem()
    {
        using var client = OperatorClient();
        using var result = await client.PostAsJsonAsync(Route, new { batchKey = "not-a-fiscal-batch" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, result.StatusCode);
        Assert.Equal("application/problem+json", result.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task A_missing_batch_returns_a_not_found_problem()
    {
        using var client = OperatorClient();
        using var result = await client.GetAsync($"{Route}/{Guid.NewGuid()}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, result.StatusCode);
        Assert.Equal("application/problem+json", result.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Anonymous_callers_cannot_register_a_batch()
    {
        using var client = host.CreateClient();
        using var result = await client.PostAsJsonAsync(Route, new { batchKey = BatchKey }, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, result.StatusCode);
    }

    private HttpClient OperatorClient()
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Add("X-Fixture-Operator", "1");
        return client;
    }
}
