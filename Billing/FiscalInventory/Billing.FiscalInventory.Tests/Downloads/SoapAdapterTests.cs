using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Billing.FiscalInventory.Adapters.Sat;
using Billing.FiscalInventory.Domain.InventoryBatches;
using Fiscalapi.Credentials.Core;
using Fiscalapi.XmlDownloader.Common.Http;
using Xunit;

namespace Billing.FiscalInventory.Tests.Downloads;

public sealed class SoapAdapterTests
{
    private sealed class SatServiceFixture : HttpMessageHandler
    {
        internal readonly Guid Folio = Guid.NewGuid();
        internal readonly List<string> Actions = [];
        internal string Count = "1";
        internal string State = "3";
        internal string VerificationCode = "5000";
        internal int TokenExpiresInMinutes = 5;
        internal readonly byte[] Package = Samples.Zip("metadata.txt", Samples.Metadata(Samples.Plan, Guid.NewGuid(), 1));
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var action = request.Headers.GetValues("SOAPAction").Single();
            Actions.Add(action);
            Assert.EndsWith(".sat.gob.mx", request.RequestUri!.Host);
            var body = await request.Content!.ReadAsStringAsync(ct);
            Assert.DoesNotContain("PRIVATE KEY", body);
            Assert.NotNull(XDocument.Parse(body).Descendants().SingleOrDefault(x => x.Name.LocalName == "Signature"));
            if (action != ServiceEndpoints.AuthAction) Assert.Equal("WRAP access_token=\"fixture-token\"", request.Headers.GetValues("Authorization").Single());
            var header = "";
            string response;
            switch (action)
            {
                case ServiceEndpoints.AuthAction:
                    CheckAuthenticationSignature(body);
                    header = $"""
                        <o:Security xmlns:o="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd">
                        <u:Timestamp xmlns:u="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd" u:Id="_0"><u:Created>{DateTime.UtcNow.AddMinutes(-1):O}</u:Created><u:Expires>{DateTime.UtcNow.AddMinutes(TokenExpiresInMinutes):O}</u:Expires></u:Timestamp></o:Security>
                        """;
                    response = """<AutenticaResponse xmlns="http://DescargaMasivaTerceros.gob.mx"><AutenticaResult>fixture-token</AutenticaResult></AutenticaResponse>""";
                    break;
                case ServiceEndpoints.RequestIssuedAction:
                    response = $"""<SolicitaDescargaEmitidosResponse xmlns="http://DescargaMasivaTerceros.sat.gob.mx"><SolicitaDescargaEmitidosResult CodEstatus="5000" IdSolicitud="{Folio}"/></SolicitaDescargaEmitidosResponse>""";
                    break;
                case ServiceEndpoints.RequestReceivedAction:
                    response = $"""<SolicitaDescargaRecibidosResponse xmlns="http://DescargaMasivaTerceros.sat.gob.mx"><SolicitaDescargaRecibidosResult CodEstatus="5000" IdSolicitud="{Folio}"/></SolicitaDescargaRecibidosResponse>""";
                    break;
                case ServiceEndpoints.VerifyAction:
                    response = $"""<VerificaSolicitudDescargaResponse xmlns="http://DescargaMasivaTerceros.sat.gob.mx"><VerificaSolicitudDescargaResult CodEstatus="{VerificationCode}" EstadoSolicitud="{State}" CodigoEstadoSolicitud="5000" NumeroCFDIs="{Count}"><IdsPaquetes>package-01</IdsPaquetes></VerificaSolicitudDescargaResult></VerificaSolicitudDescargaResponse>""";
                    break;
                case ServiceEndpoints.DownloadAction:
                    header = """<h:respuesta xmlns:h="http://DescargaMasivaTerceros.sat.gob.mx" CodEstatus="5000" Mensaje="Aceptada"/>""";
                    response = $"""<RespuestaDescargaMasivaTercerosSalida xmlns="http://DescargaMasivaTerceros.sat.gob.mx"><Paquete>{Convert.ToBase64String(Package)}</Paquete></RespuestaDescargaMasivaTercerosSalida>""";
                    break;
                default: throw new InvalidOperationException("Unexpected SOAP operation.");
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"""<s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/"><s:Header>{header}</s:Header><s:Body>{response}</s:Body></s:Envelope>""", Encoding.UTF8, "text/xml") };
        }
    }

    private const string Utility = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd";

    private sealed class TimestampSignature(XmlDocument document, XmlElement timestamp) : SignedXml(document)
    {
        public override XmlElement? GetIdElement(XmlDocument? doc, string id) =>
            timestamp.GetAttribute("Id", Utility) == id ? timestamp : base.GetIdElement(doc, id);
    }

    private static void CheckAuthenticationSignature(string xml)
    {
        const string Security = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd";
        var document = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        document.LoadXml(xml);
        var timestamp = (XmlElement)document.GetElementsByTagName("Timestamp", Utility)[0]!;
        var binaryToken = (XmlElement)document.GetElementsByTagName("BinarySecurityToken", Security)[0]!;
        var reference = (XmlElement)document.GetElementsByTagName("Reference", Security)[0]!;
        Assert.Equal("#" + binaryToken.GetAttribute("Id", Utility), reference.GetAttribute("URI"));
        using var cert = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(binaryToken.InnerText));
        var validator = new TimestampSignature(document, timestamp);
        validator.LoadXml((XmlElement)document.GetElementsByTagName("Signature", SignedXml.XmlDsigNamespaceUrl)[0]!);
        var signedReference = Assert.IsType<Reference>(Assert.Single(validator.SignedInfo!.References.Cast<object>()));
        Assert.Equal("#" + timestamp.GetAttribute("Id", Utility), signedReference.Uri);
        Assert.True(validator.CheckSignature(cert, verifySignatureOnly: true));
    }

    private sealed class CredentialFiles : IDisposable
    {
        private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory();
        internal Dictionary<string, string> HerokuConfig => new()
        {
            ["SAT_EFIRMA_CERT_BASE64"] = Convert.ToBase64String(File.ReadAllBytes(Path.Combine(dir.FullName, "test.cer"))),
            ["SAT_EFIRMA_KEY_BASE64"] = Convert.ToBase64String(File.ReadAllBytes(Path.Combine(dir.FullName, "test.key"))),
            ["SAT_EFIRMA_PASSWORD"] = Password
        };
        internal string PasswordFile => Path.Combine(dir.FullName, "password");
        internal string Password { get; } = "  " + Guid.NewGuid() + "  ";

        internal CredentialFiles()
        {
            using var rsa = RSA.Create(2048);
            var subject = new X500DistinguishedNameBuilder();
            subject.AddCommonName("Synthetic taxpayer");
            subject.Add("2.5.4.45", Samples.Owner);
            using var cert = new CertificateRequest(subject.Build(), rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
                .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(7));
            File.WriteAllBytes(Path.Combine(dir.FullName, "test.cer"), cert.RawData);
            File.WriteAllBytes(Path.Combine(dir.FullName, "test.key"), rsa.ExportEncryptedPkcs8PrivateKey(Password,
                new(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 10000)));
            File.WriteAllText(PasswordFile, Password + "\r\n");
        }

        internal Credential Load(string rfc = Samples.Owner) =>
            SatGateway.LoadCredential(rfc, Path.Combine(dir.FullName, "test.cer"), Path.Combine(dir.FullName, "test.key"), PasswordFile);

        public void Dispose() => dir.Delete(true);
    }

    [Fact]
    public void Credentials_require_matching_rfc_and_one_verbatim_password_line()
    {
        using var files = new CredentialFiles();
        Assert.Throws<InvalidDataException>(() => files.Load(Samples.Partner));
        using var working = files.Load();
        File.WriteAllText(files.PasswordFile, "\r\n\r\nContraseña Fiel: " + files.Password + "\r\n");
        using var labelled = files.Load();
        File.WriteAllText(files.PasswordFile, "Contraseña FIEL: ");
        Assert.Throws<InvalidDataException>(() => files.Load());
        File.WriteAllText(files.PasswordFile, files.Password + "\nsecond-line");
        Assert.Throws<InvalidDataException>(() => files.Load());
    }

    [Fact]
    public async Task Authenticates_locally_and_roundtrips_the_four_sat_operations()
    {
        using var files = new CredentialFiles();
        var config = files.HerokuConfig;
        using var credential = SatGateway.LoadConfiguredCredential(Samples.Owner, name => config.GetValueOrDefault(name));
        config.Remove("SAT_EFIRMA_PASSWORD");
        Assert.Throws<InvalidDataException>(() => SatGateway.LoadConfiguredCredential(Samples.Owner, name => config.GetValueOrDefault(name)));
        var fixture = new SatServiceFixture();
        using var client = new HttpClient(fixture);
        var sat = new SatGateway(client, credential);
        var ct = TestContext.Current.CancellationToken;
        var submitted = await sat.Submit(Samples.Plan, ct);
        Assert.Equal(fixture.Folio, submitted.Id);
        var verified = await sat.Verify(fixture.Folio.ToString(), ct);
        Assert.Equal(("5000", "5000", 3, 1), (verified.Code, verified.RequestCode, verified.State, verified.Count));
        var zip = await sat.Download(Assert.Single(verified.Packages), ct);
        Assert.Equal(fixture.Package, zip);
        Assert.Single(SatArchive.Read(zip, Samples.Plan));
        var received = await sat.Submit(Samples.Plan with { Role = InvoiceRole.Received }, ct);
        Assert.Equal(fixture.Folio, received.Id);
        Assert.Equal([ServiceEndpoints.AuthAction, ServiceEndpoints.RequestIssuedAction, ServiceEndpoints.VerifyAction,
            ServiceEndpoints.DownloadAction, ServiceEndpoints.RequestReceivedAction], fixture.Actions);
    }

    [Fact]
    public async Task Preserves_sat_error_code_and_requires_state_and_completed_count_on_success()
    {
        using var files = new CredentialFiles();
        using var credential = files.Load();
        var fixture = new SatServiceFixture { VerificationCode = "5003", State = "" };
        using var client = new HttpClient(fixture);
        var sat = new SatGateway(client, credential);
        var ct = TestContext.Current.CancellationToken;
        var folio = fixture.Folio.ToString();
        Assert.Equal("5003", (await sat.Verify(folio, ct)).Code);
        fixture.VerificationCode = "5000";
        await Assert.ThrowsAsync<InvalidDataException>(() => sat.Verify(folio, ct));
        fixture.State = "3";
        fixture.Count = "";
        await Assert.ThrowsAsync<InvalidDataException>(() => sat.Verify(folio, ct));
    }

    [Fact]
    public async Task Expired_token_response_stops_before_submitting()
    {
        using var files = new CredentialFiles();
        using var credential = files.Load();
        var fixture = new SatServiceFixture { TokenExpiresInMinutes = -1 };
        using var client = new HttpClient(fixture);
        var sat = new SatGateway(client, credential);
        await Assert.ThrowsAsync<IOException>(() => sat.Submit(Samples.Plan, TestContext.Current.CancellationToken));
        Assert.Equal([ServiceEndpoints.AuthAction], fixture.Actions);
    }
}
