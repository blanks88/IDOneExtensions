#:property PublishAot=false
#:project ../../SatReconciliation/SatReconciliation.csproj
using System.Net;
using System.Xml.Linq;
using Billing.SatReconciliation;
using Npgsql;

int day = int.Parse(args.Single());
string database = Environment.GetEnvironmentVariable("PGDATABASE") ?? "";
if (!System.Text.RegularExpressions.Regex.IsMatch(database, @"^idone_followup_\d+_test$") || day is < 1 or > 3)
    throw new InvalidOperationException("Expected a throwaway follow-up database and fixture day 1–3.");
var settings = new NpgsqlConnectionStringBuilder
{
    Host = "localhost", Port = int.Parse(Environment.GetEnvironmentVariable("PGPORT")!),
    Database = database, Username = Environment.GetEnvironmentVariable("PGUSER")
};
using var db = new NpgsqlConnection(settings.ConnectionString);
await db.OpenAsync();
using var http = new HttpClient(new SatResponses(day));
await new Reconciliation(db, new SatLookup(http)).Run(new DateOnly(2026, 1, day + 10), default);

sealed class SatResponses(int day) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var soap = XDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
        var query = soap.Descendants().Single(e => e.Name.LocalName == "expresionImpresa").Value;
        var uuid = System.Web.HttpUtility.ParseQueryString(query)["id"];
        var (state, status) = uuid switch
        {
            "10000000-0000-0000-0000-000000000001" when day == 1 => ("Vigente", "Solicitud rechazada"),
            "10000000-0000-0000-0000-000000000002" when day < 3 => ("Vigente", "En proceso"),
            "10000000-0000-0000-0000-000000000001" or
            "10000000-0000-0000-0000-000000000002" or
            "10000000-0000-0000-0000-000000000003" => ("Cancelado", "Cancelado con aceptación"),
            "10000000-0000-0000-0000-000000000004" or
            "10000000-0000-0000-0000-000000000005" => ("Vigente", "En proceso"),
            _ => throw new InvalidOperationException("Unexpected UUID in test database.")
        };
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"""
            <Envelope xmlns="http://schemas.xmlsoap.org/soap/envelope/"><Body>
            <ConsultaResponse xmlns="http://tempuri.org/"><ConsultaResult xmlns:a="http://schemas.datacontract.org/2004/07/Sat.Cfdi.Negocio.ConsultaCfdi.Servicio">
            <a:CodigoEstatus>S - Comprobante obtenido satisfactoriamente.</a:CodigoEstatus><a:Estado>{state}</a:Estado>
            <a:EstatusCancelacion>{status}</a:EstatusCancelacion></ConsultaResult></ConsultaResponse></Body></Envelope>
            """) };
    }
}
