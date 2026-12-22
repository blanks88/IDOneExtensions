using Billing.FiscalInventory.Application.Downloads;
using System.Net.Http.Headers;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Billing.FiscalInventory.Domain.InventoryBatches;
using Fiscalapi.Credentials.Core;
using Fiscalapi.XmlDownloader.Auth;
using Fiscalapi.XmlDownloader.Auth.Models;
using Fiscalapi.XmlDownloader.Common.Http;
using Fiscalapi.XmlDownloader.Download;
using Fiscalapi.XmlDownloader.Verify;
using Microsoft.Extensions.Logging.Abstractions;

namespace Billing.FiscalInventory.Adapters.Sat;

internal sealed class SatGateway(HttpClient http, Credential credential) : ISatGateway
{
    private const string Contract = "http://DescargaMasivaTerceros.sat.gob.mx";
    private static readonly XNamespace Soap = "http://schemas.xmlsoap.org/soap/envelope/";
    private static readonly ServiceEndpoints Endpoints = ServiceEndpoints.Cfdi();
    private readonly AuthService auth = new(http, NullLogger<AuthService>.Instance);
    private readonly VerifyService verify = new(http, NullLogger<VerifyService>.Instance);
    private readonly DownloadService download = new(http, NullLogger<DownloadService>.Instance);
    private Token? token;

    internal static Credential LoadConfiguredCredential(string rfc, Func<string, string?> read)
    {
        string Required(string name) => read(name) is { Length: > 0 } value
            ? value : throw new InvalidDataException($"Falta {name}.");
        if (read("SAT_EFIRMA_CERT_BASE64") != null || read("SAT_EFIRMA_KEY_BASE64") != null || read("SAT_EFIRMA_PASSWORD") != null)
            return CreateCredential(rfc, Required("SAT_EFIRMA_CERT_BASE64"), Required("SAT_EFIRMA_KEY_BASE64"), Required("SAT_EFIRMA_PASSWORD"));

        return LoadCredential(rfc, Required("SAT_EFIRMA_CERT_PATH"), Required("SAT_EFIRMA_KEY_PATH"), Required("SAT_EFIRMA_PASSWORD_FILE"));
    }

    internal static Credential LoadCredential(string rfc, string cerPath, string keyPath, string passwordPath)
    {
        var lines = File.ReadLines(passwordPath).Where(line => line.Length != 0).Take(2).ToArray();
        if (lines.Length != 1)
            throw new InvalidDataException("Se requiere una sola línea no vacía en el archivo de contraseña.");
        const string label = "Contraseña FIEL: ";
        var password = lines[0].StartsWith(label, StringComparison.OrdinalIgnoreCase) ? lines[0][label.Length..] : lines[0];
        if (password.Length == 0)
            throw new InvalidDataException("El archivo de contraseña carece de valor.");
        return CreateCredential(rfc, Convert.ToBase64String(File.ReadAllBytes(cerPath)), Convert.ToBase64String(File.ReadAllBytes(keyPath)), password);
    }

    private static Credential CreateCredential(string rfc, string certBase64, string keyBase64, string password)
    {
        var certificate = new Certificate(certBase64);
        if (!certificate.IsFiel() || !certificate.IsValid() || certificate.ValidFrom > DateTime.Now ||
            !string.Equals(certificate.Rfc, rfc, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Se requiere la e.firma vigente del RFC configurado.");
        var credential = new Credential(certificate, new PrivateKey(keyBase64, password));
        using var cert = X509CertificateLoader.LoadCertificate(certificate.RawDataBytes);
        using var publicKey = cert.GetRSAPublicKey();
        if (publicKey == null || !publicKey.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(credential.PrivateKey.RsaPrivateKey.ExportSubjectPublicKeyInfo()))
        {
            credential.Dispose();
            throw new InvalidDataException("La llave no corresponde al certificado.");
        }
        credential.ConfigureAlgorithmForXmlDownloader();
        return credential;
    }

    internal async Task Authenticate(CancellationToken ct) => _ = await GetToken(ct);

    private async Task<Token> GetToken(CancellationToken ct)
    {
        if (token?.IsValid == true && token.ValidTo?.ToUniversalTime() > DateTime.UtcNow.AddSeconds(30))
            return token;
        var response = await auth.AuthenticateAsync(credential, Endpoints, NullLogger.Instance, ct);
        if (!response.Succeeded)
            throw new IOException($"Autenticación SAT fallida ({response.SatStatusCode}).");
        token = response.Token;
        if (token?.IsValid != true)
            throw new IOException("El SAT no devolvió un token de autenticación vigente.");
        return token;
    }

    public async Task<Submission> Submit(BatchPlan plan, CancellationToken ct)
    {
        var access = await GetToken(ct);
        var operation = Operation(plan);
        using var cert = X509CertificateLoader.LoadCertificate(credential.Certificate.RawDataBytes);
        var xml = SignedQuery(plan, cert, credential.PrivateKey.RsaPrivateKey);
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoints.QueryUrl);
        request.Content = new StringContent(xml, Encoding.UTF8, "text/xml");
        request.Headers.Add("SOAPAction", plan.Role == InvoiceRole.Issued ? ServiceEndpoints.RequestIssuedAction : ServiceEndpoints.RequestReceivedAction);
        request.Headers.Authorization = new AuthenticationHeaderValue("WRAP", $"access_token=\"{access.Value}\"");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 1024 * 1024 });
        var body = XDocument.Load(reader).Root?.Element(Soap + "Body");
        XNamespace ns = Contract;
        var result = body?.Element(ns + (operation + "Response"))?.Element(ns + (operation + "Result"));
        var code = (string?)result?.Attribute("CodEstatus") ?? throw new InvalidDataException("El SAT no confirmó la solicitud.");
        return new(code, Guid.TryParse((string?)result?.Attribute("IdSolicitud"), out var id) ? id : null);
    }

    private static string Operation(BatchPlan p) => p.Role == InvoiceRole.Issued ? "SolicitaDescargaEmitidos" : "SolicitaDescargaRecibidos";

    internal static string SignedQuery(BatchPlan plan, X509Certificate2 cert, System.Security.Cryptography.RSA key)
    {
        // El contrato v1.5 firma la operación separada con el filtro explícito, antes de insertar Signature en solicitud.
        var document = new XmlDocument { XmlResolver = null };
        var operation = document.CreateElement("des", Operation(plan), Contract);
        document.AppendChild(operation);
        var query = document.CreateElement("des", "solicitud", Contract);
        operation.AppendChild(query);
        query.SetAttribute("EstadoComprobante", plan.RequestedState);
        query.SetAttribute("FechaInicial", FormattableString.Invariant($"{plan.Start:yyyy-MM-dd}T00:00:00"));
        query.SetAttribute("FechaFinal", FormattableString.Invariant($"{plan.End:yyyy-MM-dd}T23:59:59"));
        query.SetAttribute(plan.Role == InvoiceRole.Issued ? "RfcEmisor" : "RfcReceptor", plan.Rfc);
        query.SetAttribute("RfcSolicitante", plan.Rfc);
        query.SetAttribute("TipoComprobante", plan.Effect);
        query.SetAttribute("TipoSolicitud", plan.Kind == PackageKind.Metadata ? "Metadata" : "CFDI");
        var signed = new SignedXml(document) { SigningKey = key };
        signed.SignedInfo!.CanonicalizationMethod = SignedXml.XmlDsigExcC14NTransformUrl;
        signed.SignedInfo.SignatureMethod = SignedXml.XmlDsigRSASHA1Url;
        var reference = new Reference("") { DigestMethod = SignedXml.XmlDsigSHA1Url };
        reference.AddTransform(new XmlDsigEnvelopedSignatureTransform());
        reference.AddTransform(new XmlDsigExcC14NTransform());
        signed.AddReference(reference);
        var data = new KeyInfoX509Data(cert);
        data.AddIssuerSerial(cert.Issuer, cert.SerialNumber);
        signed.KeyInfo.AddClause(data);
        signed.ComputeSignature();
        query.AppendChild(document.ImportNode(signed.GetXml(), true));
        return new XElement(Soap + "Envelope", new XAttribute(XNamespace.Xmlns + "s", Soap),
            new XElement(Soap + "Header"), new XElement(Soap + "Body", XElement.Parse(operation.OuterXml))).ToString(SaveOptions.DisableFormatting);
    }

    public async Task<Verification> Verify(string requestId, CancellationToken ct)
    {
        var result = await verify.VerifyAsync(credential, await GetToken(ct), requestId, Endpoints, NullLogger.Instance, ct);
        if (!result.Succeeded) throw new IOException("No se pudo verificar el folio en el SAT.");
        // El SDK normaliza códigos no conocidos y sustituye conteos ausentes por cero.
        // Leer los atributos originales permite conservar el código y exigir cobertura explícita al cerrar.
        using var text = new StringReader(result.RawResponse ?? "");
        using var reader = XmlReader.Create(text, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 4 * 1024 * 1024 });
        XNamespace ns = Contract;
        var verified = XDocument.Load(reader).Root?.Element(Soap + "Body")?.Element(ns + "VerificaSolicitudDescargaResponse")?
            .Element(ns + "VerificaSolicitudDescargaResult") ?? throw new InvalidDataException("Respuesta de verificación incompleta.");
        var code = (string?)verified.Attribute("CodEstatus") ?? throw new InvalidDataException("Verificación sin código SAT.");
        var validState = int.TryParse((string?)verified.Attribute("EstadoSolicitud"), out var state) && state is >= 1 and <= 6;
        if (code == "5000" && !validState)
            throw new InvalidDataException("La respuesta de verificación carece de un estado de solicitud válido.");
        var hasCount = int.TryParse((string?)verified.Attribute("NumeroCFDIs"), out var count);
        if (code == "5000" && state == 3 && (!hasCount || count < 0))
            throw new InvalidDataException("La solicitud terminó sin conteo válido.");
        return new(code, (string?)verified.Attribute("CodigoEstadoSolicitud"), state, count,
            verified.Elements(ns + "IdsPaquetes").Select(p => p.Value.Trim()).ToArray());
    }

    public async Task<byte[]> Download(string packageId, CancellationToken ct)
    {
        var result = await download.DownloadAsync(credential, await GetToken(ct), packageId, Endpoints, NullLogger.Instance, ct);
        if (!result.Succeeded || result.SatStatusCode != "5000" || result.PackageSize == 0)
            throw new IOException($"Descarga de paquete sin confirmar ({result.SatStatusCode}).");
        return result.PackageBytes;
    }
}
