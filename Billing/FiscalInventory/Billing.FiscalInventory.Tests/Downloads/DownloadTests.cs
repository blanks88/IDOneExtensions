using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Billing.FiscalInventory.Adapters.Sat;
using Billing.FiscalInventory.Application.Downloads;
using Billing.FiscalInventory.Domain.InventoryBatches;
using Billing.FiscalInventory.Host;
using Billing.FiscalInventory.Infrastructure.Persistence;
using Billing.FiscalInventory.Tests.Infrastructure.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Billing.FiscalInventory.Tests.Downloads;

internal static class Samples
{
    public const string Owner = "AAA010101AAA";
    public const string Partner = "BBB010101BBB";
    public static BatchPlan Plan => BatchPlan.For2026(Owner, new(2026, 1, 31)).First();
    public static string Metadata(BatchPlan p, Guid uuid, int state)
    {
        var (issuer, receiver) = Parties(p);
        return $"Uuid~RfcEmisor~NombreEmisor~RfcReceptor~NombreReceptor~RfcPac~FechaEmision~FechaCertificacionSat~Monto~EfectoComprobante~Estatus~FechaCancelacion\n{uuid}~{issuer}~Emisor~{receiver}~Receptor~PAC010101AAA~2026-01-20 12:00:00~2026-01-20 12:00:01~33.50~{p.Effect}~{state}~{(state == 0 ? "2026-02-01 12:00:00" : "")}\n";
    }
    public static string Xml(BatchPlan p, Guid uuid)
    {
        var (issuer, receiver) = Parties(p);
        return $"""
            <cfdi:Comprobante xmlns:cfdi="http://www.sat.gob.mx/cfd/4" Fecha="2026-01-20T12:00:00" Total="33.50" Moneda="USD" Serie="A" Folio="25" TipoDeComprobante="{p.Effect}"><cfdi:Emisor Rfc="{issuer}"/><cfdi:Receptor Rfc="{receiver}"/><cfdi:Complemento><t:TimbreFiscalDigital xmlns:t="http://www.sat.gob.mx/TimbreFiscalDigital" UUID="{uuid}"/></cfdi:Complemento></cfdi:Comprobante>
            """;
    }
    private static (string, string) Parties(BatchPlan p) => p.Role == InvoiceRole.Issued ? (Owner, Partner) : (Partner, Owner);
    public static byte[] Zip(string name, string contents)
    {
        using var bytes = new MemoryStream();
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, true))
        using (var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(false))) writer.Write(contents);
        return bytes.ToArray();
    }
}

internal sealed class SimulatedSat : ISatGateway
{
    public int Submissions, Downloads;
    public bool LostSubmission;
    public int Count = 1;
    public byte[] Zip = [];
    public Task<Submission> Submit(BatchPlan plan, CancellationToken ct)
    {
        Submissions++;
        return LostSubmission ? throw new IOException() : Task.FromResult(new Submission("5000", Guid.NewGuid()));
    }
    public Task<Verification> Verify(string id, CancellationToken ct) =>
        Task.FromResult(new Verification("5000", "5000", 3, Count, ["package-01"]));
    public Task<byte[]> Download(string id, CancellationToken ct) { Downloads++; return Task.FromResult(Zip); }
}

public sealed class DownloadTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Plans_cover_every_day_and_explicit_sat_state_including_december()
    {
        var plans = BatchPlan.For2026(Samples.Owner, new(2026, 12, 31)).ToArray();
        Assert.Equal(96, plans.Length);
        Assert.Equal(plans.Length, plans.Select(p => p.Key).Distinct().Count());
        Assert.All(plans, p => Assert.Equal(p.Kind == PackageKind.Xml && p.Role == InvoiceRole.Received ? "Vigente" : "Todos", p.RequestedState));
        Assert.DoesNotContain(plans, p => p.Start.Year != 2026 || p.End.Year != 2026);
    }

    [Theory]
    [InlineData(InvoiceRole.Issued, PackageKind.Xml)]
    [InlineData(InvoiceRole.Received, PackageKind.Xml)]
    [InlineData(InvoiceRole.Received, PackageKind.Metadata)]
    public void Range_request_preserves_its_signature_scope_and_filters(InvoiceRole role, PackageKind kind)
    {
        var plan = Samples.Plan with { Role = role, Kind = kind, Effect = "E" };
        using var key = RSA.Create(2048);
        using var cert = new CertificateRequest("CN=Fixture", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(1));
        var soap = XDocument.Parse(SatGateway.SignedQuery(plan, cert, key));
        var body = soap.Root!.Elements().Single(n => n.Name.LocalName == "Body");
        var operation = body.Elements().Single();
        var query = operation.Elements().Single();
        Assert.Equal(role == InvoiceRole.Received ? "SolicitaDescargaRecibidos" : "SolicitaDescargaEmitidos", operation.Name.LocalName);
        Assert.Equal(plan.RequestedState, query.Attribute("EstadoComprobante")!.Value);
        Assert.Equal("2026-01-31T23:59:59", query.Attribute("FechaFinal")!.Value);
        Assert.Equal("E", query.Attribute("TipoComprobante")!.Value);
        Assert.Equal(plan.Rfc, query.Attribute(role == InvoiceRole.Received ? "RfcReceptor" : "RfcEmisor")!.Value);
        Assert.Equal(new System.Numerics.BigInteger(cert.GetSerialNumber(), isUnsigned: true).ToString(),
            query.Descendants().Single(n => n.Name.LocalName == "X509SerialNumber").Value);
        var doc = new XmlDocument { PreserveWhitespace = true };
        doc.LoadXml(operation.ToString(SaveOptions.DisableFormatting));
        var signed = new SignedXml(doc);
        signed.LoadXml((XmlElement)doc.GetElementsByTagName("Signature", SignedXml.XmlDsigNamespaceUrl)[0]!);
        Assert.True(signed.CheckSignature(cert, verifySignatureOnly: true));
    }

    [Fact]
    public async Task Lost_receipt_does_not_auto_resubmit_and_adopt_resumes_the_same_batch()
    {
        var plan = Samples.Plan;
        var sat = new SimulatedSat { LostSubmission = true, Zip = Samples.Zip("m.txt", Samples.Metadata(plan, Guid.NewGuid(), 0)) };
        await using var host = await FiscalInventoryTestHost.CreateAsync();
        async Task<string> Advance()
        {
            await using var scope = host.CreateScope();
            return await new BatchRunner(scope.ServiceProvider.GetRequiredService<FiscalInventoryDbContext>(), sat).Advance(plan, Ct);
        }
        await Assert.ThrowsAsync<IOException>(Advance);
        Assert.Equal("Submitting", await Advance());
        await using (var scope = host.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FiscalInventoryDbContext>();
            (await db.InventoryBatches.SingleAsync(Ct)).Acknowledge(Guid.NewGuid());
            await db.SaveChangesAsync(Ct);
        }
        Assert.Equal("Complete", await Advance());
        Assert.Equal("Complete", await Advance());
        Assert.Equal(1, sat.Submissions);
        Assert.Equal(1, sat.Downloads);
    }

    [Fact]
    public async Task A_count_mismatch_keeps_archived_bytes_but_cannot_close_coverage()
    {
        var plan = Samples.Plan;
        var sat = new SimulatedSat { Count = 2, Zip = Samples.Zip("m.txt", Samples.Metadata(plan, Guid.NewGuid(), 1)) };
        await using var host = await FiscalInventoryTestHost.CreateAsync();
        await using var scope = host.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FiscalInventoryDbContext>();
        var runner = new BatchRunner(db, sat);
        Assert.Equal("Pending", await runner.Advance(plan, Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.Advance(plan, Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.Advance(plan, Ct));
        Assert.Equal(1, sat.Downloads);
        Assert.Equal("Ready", (await db.InventoryBatches.SingleAsync(Ct)).State);
        Assert.Equal(1, await db.InventoryPackages.CountAsync(Ct));
    }

    [Fact]
    public void Supplemental_third_party_metadata_is_not_counted_as_another_invoice()
    {
        var plan = Samples.Plan with { Role = InvoiceRole.Received };
        var uuid = Guid.NewGuid();
        var data = $"Uuid~RfcACuentaTerceros~NombreACuentaTerceros\n{uuid}~CCC010101CCC~Tercero\n";
        Assert.Empty(SatArchive.Read(Samples.Zip("terceros.txt", data), plan));
    }

    [Fact]
    public void Foreign_or_malformed_evidence_cannot_close_coverage()
    {
        var plan = Samples.Plan;
        var text = Samples.Metadata(plan, Guid.NewGuid(), 1);
        Assert.Throws<InvalidDataException>(() => SatArchive.Read(Samples.Zip("rows.txt", text.Replace(Samples.Owner, Samples.Partner)), plan).ToList());
        Assert.Throws<InvalidDataException>(() => SatArchive.Read(Samples.Zip("rows.txt", text.Replace("~1~", "~9~")), plan).ToList());
        Assert.Throws<InvalidDataException>(() => SatArchive.Read(Samples.Zip("rows.xml", text), plan).ToList());
    }
}
