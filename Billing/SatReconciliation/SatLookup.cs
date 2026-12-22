using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Billing.SatReconciliation;

public record Stamp(string Uuid, string Issuer, string Receiver, string Total, string Seal);
public record Observation(string Uuid, string State, string RequestStatus, string Cancelability,
    string Code, DateTimeOffset ObservedAt, string Source = "SAT ConsultaCFDI")
{
    internal static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    internal static bool IsVerified(string? state, string? code) =>
        state is "Vigente" or "Cancelado" && code is not null && Regex.IsMatch(code, @"^S(?:\s*-|$)", RegexOptions.IgnoreCase);

    internal static Observation? FromStored(string json, string uuid)
    {
        if (!Guid.TryParseExact(uuid, "D", out _)) return null;
        try
        {
            var observation = JsonSerializer.Deserialize<Observation>(json, Json);
            return observation is not null && observation.ObservedAt != default && IsVerified(observation.State, observation.Code) &&
                string.Equals(observation.Uuid?.Trim(), uuid, StringComparison.OrdinalIgnoreCase) ? observation : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
public record Lookup(Observation? Verified, string? Error);

public sealed class SatLookup(HttpClient http)
{
    private const string Endpoint = "https://consultaqr.facturaelectronica.sat.gob.mx/ConsultaCFDIService.svc";
    private static readonly XNamespace Soap = "http://schemas.xmlsoap.org/soap/envelope/";
    private static readonly XNamespace Service = "http://tempuri.org/";
    private static readonly XNamespace Acuse = "http://schemas.datacontract.org/2004/07/Sat.Cfdi.Negocio.ConsultaCfdi.Servicio";
    private static readonly Regex Rfc = new(@"\A[A-ZÑ&]{3,4}[0-9]{6}[A-Z0-9]{3}\z");

    public async Task<Lookup> Consult(Stamp stamp, DateTimeOffset started, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(stamp.Uuid)) return new(null, "Falta el UUID.");
        if (!Guid.TryParseExact(stamp.Uuid, "D", out _) || !Rfc.IsMatch(stamp.Issuer) ||
            !Rfc.IsMatch(stamp.Receiver) || !Regex.IsMatch(stamp.Total, @"\A[0-9]{1,18}(\.[0-9]{1,6}0*)?\z") ||
            !decimal.TryParse(stamp.Total, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var total))
            return new(null, "Datos del timbre incompletos o inválidos.");

        var expression = $"?id={stamp.Uuid}&re={Uri.EscapeDataString(stamp.Issuer)}&rr={Uri.EscapeDataString(stamp.Receiver)}" +
            $"&tt={total.ToString("0.0#####", CultureInfo.InvariantCulture)}";
        if (stamp.Seal.Length > 0) expression += "&fe=" + Uri.EscapeDataString(stamp.Seal);
        var payload = new XElement(Soap + "Envelope", new XElement(Soap + "Body",
            new XElement(Service + "Consulta", new XElement(Service + "expresionImpresa", expression))));
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint);
        request.Headers.Add("SOAPAction", "\"http://tempuri.org/IConsultaCFDIService/Consulta\"");
        request.Content = new StringContent(payload.ToString(), Encoding.UTF8, "text/xml");
        try
        {
            using var response = await http.SendAsync(request, token);
            if (!response.IsSuccessStatusCode) return new(null, $"Consulta SAT HTTP {(int)response.StatusCode}.");
            using var stream = await response.Content.ReadAsStreamAsync(token);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 131072 });
            var result = XDocument.Load(reader).Element(Soap + "Envelope")?.Element(Soap + "Body")?
                .Element(Service + "ConsultaResponse")?.Element(Service + "ConsultaResult");
            string Field(string name) => result?.Element(Acuse + name)?.Value.Trim() ?? "";
            var state = Field("Estado");
            var code = Field("CodigoEstatus");
            if (!Observation.IsVerified(state, code))
                return new(null, $"Consulta sin verificar. {code} {state}".Trim());
            return new(new(stamp.Uuid, state, Field("EstatusCancelacion"), Field("EsCancelable"), code, started), null);
        }
        catch (Exception ex) when (ex is HttpRequestException or XmlException or IOException ||
                                    ex is OperationCanceledException && !token.IsCancellationRequested)
        {
            return new(null, "Consulta SAT fallida (" + ex.GetType().Name + ").");
        }
    }
}
