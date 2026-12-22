using System.Net;
using System.Xml.Linq;
using Npgsql;
using Xunit;

namespace Billing.SatReconciliation.Tests;

public class ReconciliationTests
{
    private class Provider : HttpMessageHandler
    {
        internal int Calls;
        internal bool Failed;
        internal bool RejectSecond = true;
        internal Func<Task>? During;
        internal string Code = "S - Comprobante obtenido satisfactoriamente.";
        internal string State = "Cancelado";
        internal string Request = "Cancelado con aceptación";
        internal string Cancelability = "Cancelable con aceptación";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal("consultaqr.facturaelectronica.sat.gob.mx", request.RequestUri!.Host);
            Assert.Equal("\"http://tempuri.org/IConsultaCFDIService/Consulta\"", request.Headers.GetValues("SOAPAction").Single());
            var body = XDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.Equal("Consulta", body.Descendants().Single(x => x.Name.LocalName == "Body").Elements().Single().Name.LocalName);
            var query = WebUtility.UrlDecode(body.Descendants().Single(x => x.Name.LocalName == "expresionImpresa").Value);
            Assert.Contains("&re=AAA010101AAA&rr=BBB010101BBB&tt=25.0", query);
            Calls++;
            if (During != null) await During();
            if (Failed) throw new HttpRequestException();
            bool rejected = RejectSecond && query.Contains("000000000002");
            var xml = $"""
                <Envelope xmlns="http://schemas.xmlsoap.org/soap/envelope/"><Body>
                <ConsultaResponse xmlns="http://tempuri.org/"><ConsultaResult xmlns:a="http://schemas.datacontract.org/2004/07/Sat.Cfdi.Negocio.ConsultaCfdi.Servicio">
                  <a:CodigoEstatus>{Code}</a:CodigoEstatus><a:Estado>{(rejected ? "Vigente" : State)}</a:Estado>
                  <a:EstatusCancelacion>{(rejected ? "Solicitud rechazada" : Request)}</a:EstatusCancelacion>
                  <a:EsCancelable>{Cancelability}</a:EsCancelable>
                </ConsultaResult></ConsultaResponse></Body></Envelope>
                """;
            return new(HttpStatusCode.OK) { Content = new StringContent(xml) };
        }
    }

    [Theory]
    [InlineData("Vigente", "En proceso", "Cancelable con aceptación")]
    [InlineData("Vigente", "", "No cancelable")]
    [InlineData("Cancelado", "Cancelado plazo vencido", "No cancelable")]
    [InlineData("Cancelado", "Cancelado sin aceptación", "No cancelable")]
    [InlineData("Cancelado", "Cancelado con aceptación", "No cancelable")]
    public async Task PreservesVerifiedFields(string state, string request, string cancelability)
    {
        var provider = new Provider { State = state, Request = request, Cancelability = cancelability };
        var client = new SatLookup(new HttpClient(provider));
        var stamp = new Stamp("10000000-0000-0000-0000-000000000001", "AAA010101AAA", "BBB010101BBB", "25", "");
        var result = await client.Consult(stamp, DateTimeOffset.UtcNow, default);
        Assert.Equal((state, request, cancelability), (result.Verified!.State, result.Verified.RequestStatus, result.Verified.Cancelability));
        provider.Code = "N - 602: Comprobante no encontrado.";
        Assert.Null((await client.Consult(stamp, DateTimeOffset.UtcNow, default)).Verified);
        Assert.Null((await client.Consult(stamp with { Uuid = "" }, DateTimeOffset.UtcNow, default)).Verified);
        Assert.Equal(2, provider.Calls);
    }

    private static NpgsqlConnection TestDatabase()
    {
        var connection = Environment.GetEnvironmentVariable("SAT_TEST_CONNECTION") ??
            throw new InvalidOperationException("Configure SAT_TEST_CONNECTION hacia una base local migrada con sufijo _test.");
        var settings = new NpgsqlConnectionStringBuilder(connection);
        Assert.Contains(settings.Host, new[] { "localhost", "127.0.0.1" });
        Assert.EndsWith("_test", settings.Database);
        return new NpgsqlConnection(connection);
    }

    private static async Task Sql(NpgsqlConnection db, string sql)
    {
        using var cmd = new NpgsqlCommand(sql, db);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<T> Value<T>(NpgsqlConnection db, string sql)
    {
        using var cmd = new NpgsqlCommand(sql, db);
        return (T)(await cmd.ExecuteScalarAsync())!;
    }

    private static async Task Prepare(NpgsqlConnection db)
    {
        await db.OpenAsync();
        foreach (string table in new[] { "companies","sales_invoices","fiscal_cfdis","portfolio_clients","fiscal_taxpayers","exchange_rates",
            "currencies","sales_series","audits","sat_reconciliation_items","sat_reconciliation_reports","delayed_jobs" })
            await Sql(db, $"create temporary table {table} (like public.{table} including all)");
    }

    [Fact]
    public async Task ReportsFiscalNameAndKeepsLostStampsButSkipsCanceledDrafts()
    {
        using var db = TestDatabase();
        await Prepare(db);
        await Sql(db, """
            insert into portfolio_clients(id,title,created_at,updated_at) values (1,'Comercial',now(),now()),(2,'Alterno',now(),now());
            insert into fiscal_taxpayers(fiscalable_type,fiscalable_id,name,created_at,updated_at)
            values ('Portfolio::Client',1,'Fiscal',now(),now()),('Portfolio::Client',2,' ',now(),now());
            insert into sales_invoices(id,company_id,portfolio_client_id,folio,status,total,created_at,updated_at,exchange_rate_id,portfolio_price_list_id)
            select n,1,case when n=2 then 2 else 1 end,n,1,25,timestamp '2026-01-02',now(),1,1 from generate_series(1,5) n;
            insert into fiscal_cfdis(id,company_id,stampable_type,stampable_id,uuid,status,created_at,updated_at)
            values (1,1,'Sales::Invoice',1,'invalid',2,now(),now()),(2,1,'Sales::Invoice',2,'invalid',2,now(),now()),
                   (3,1,'Sales::Invoice',3,' ',1,now(),now());
            insert into audits(auditable_type,auditable_id,action,created_at,audited_changes)
            values ('Fiscal::Cfdi',99,'destroy',timestamp '2026-01-05','{"company_id":1,"stampable_type":"Sales::Invoice","stampable_id":5,"uuid":"10000000-0000-0000-0000-000000000005"}');
            """);
        await new Reconciliation(db, new SatLookup(new HttpClient(new Provider()))).Run(new DateOnly(2026,12,31),default);
        Assert.Equal("Fiscal", await Value<string>(db, "select details->>'customer' from sat_reconciliation_items where invoice_id=1"));
        Assert.Equal("Alterno", await Value<string>(db, "select details->>'customer' from sat_reconciliation_items where invoice_id=2"));
        Assert.Equal("1,2,5", await Value<string>(db, "select string_agg(invoice_id::text,',' order by invoice_id) from sat_reconciliation_items"));
    }

    [Fact]
    public async Task ReconcilesOnlyMatchingPendingStampAndResumesDaily()
    {
        using var db = TestDatabase();
        await Prepare(db);
        await Sql(db, """
            insert into sales_invoices(id,company_id,folio,status,total,created_at,updated_at,exchange_rate_id,portfolio_price_list_id)
            select n,1,n,case when n=2 then 0 else 1 end,25,
              timestamp '2026-01-01 06:00' - case when n=5 then interval '1 microsecond' else interval '0' end,now(),1,1
            from generate_series(1,5) n;
            insert into fiscal_cfdis(id,company_id,stampable_type,stampable_id,uuid,re,rr,total,status,cancelation_url,created_at,updated_at)
            select n,1,'Sales::Invoice',n,case when n<>3 then '10000000-0000-0000-0000-'||lpad(n::text,12,'0') end,
            'AAA010101AAA','BBB010101BBB','25',3,'acuse conservado',now(),now() from generate_series(1,3) n;
            """);
        var provider = new Provider();
        var job = new Reconciliation(db, new SatLookup(new HttpClient(provider)));
        var day = new DateOnly(2026,12,31);
        using var competing = TestDatabase();
        await competing.OpenAsync();
        provider.During = async () => {
            await Assert.ThrowsAsync<InvalidOperationException>(() => new Reconciliation(competing, new SatLookup(new HttpClient(provider))).Run(day, default));
        };
        await job.Run(day, default);
        await job.Run(day, default);
        Assert.Equal(2, provider.Calls);
        Assert.Equal(3L, await Value<long>(db, "select count(*) from sat_reconciliation_items"));
        Assert.Equal(0, await Value<int>(db, "select status from fiscal_cfdis where id=1"));
        Assert.Equal(4, await Value<int>(db, "select status from fiscal_cfdis where id=2"));
        Assert.Equal("acuse conservado", await Value<string>(db, "select cancelation_url from fiscal_cfdis where id=1"));
        Assert.Equal(2L, await Value<long>(db, "select count(*) from audits"));
        Assert.Equal(1L, await Value<long>(db, "select count(*) from delayed_jobs"));
        Assert.Equal("10000000-0000-0000-0000-000000000002", await Value<string>(db, "select sat_last_attempt_uuid from fiscal_cfdis where id=2"));
        Assert.Equal("Solicitud rechazada", await Value<string>(db, "select sat_observation->>'request_status' from fiscal_cfdis where id=2"));
        Assert.Equal("Falta el UUID.", await Value<string>(db, "select sat_last_error from fiscal_cfdis where id=3"));
        Assert.Equal(0L, await Value<long>(db, "select count(*) from sat_reconciliation_items where invoice_id=4"));
        var observation = await Value<string>(db, "select sat_observation::text from fiscal_cfdis where id=2");
        provider.Failed = true;
        await job.Run(day.AddDays(2), default);
        Assert.Equal(4, provider.Calls);
        Assert.Equal(observation, await Value<string>(db, "select sat_observation::text from fiscal_cfdis where id=2"));
        Assert.Contains("fallida", await Value<string>(db, "select sat_last_error from fiscal_cfdis where id=2"));
        Assert.Equal(3L, await Value<long>(db, "select count(*) from delayed_jobs"));
        provider.Failed = false;
        provider.Code = "N - 602: Comprobante no encontrado.";
        await job.Run(day.AddDays(3), default);
        Assert.Equal(observation, await Value<string>(db, "select sat_observation::text from fiscal_cfdis where id=2"));
        Assert.Contains("602", await Value<string>(db, "select sat_last_error from fiscal_cfdis where id=2"));
        provider.Code = "S - Comprobante obtenido satisfactoriamente.";
        provider.RejectSecond = false;
        provider.State = "Vigente";
        provider.Request = "En proceso";
        await job.Run(day.AddDays(4), default);
        Assert.Equal("En proceso", await Value<string>(db, "select sat_observation->>'request_status' from fiscal_cfdis where id=2"));
        Assert.True(await Value<bool>(db, "select sat_last_error is null from fiscal_cfdis where id=2"));
        observation = await Value<string>(db, "select sat_observation::text from fiscal_cfdis where id=2");

        provider.During = () => Sql(db, """
            update fiscal_cfdis set uuid='20000000-0000-0000-0000-000000000002',
              sat_last_attempt_at=clock_timestamp() at time zone 'UTC' + interval '1 day' where id=2
            """);
        provider.State = "Cancelado";
        provider.Request = "Cancelado sin aceptación";
        await job.Run(day.AddDays(5), default);
        Assert.Equal(observation, await Value<string>(db, "select sat_observation::text from fiscal_cfdis where id=2"));
        Assert.Equal(4, await Value<int>(db, "select status from fiscal_cfdis where id=2"));
        Assert.Contains("cambió", await Value<string>(db, "select details->>'error' from sat_reconciliation_items where cfdi_key=2 order by report_id desc limit 1"));

        provider.During = null;
        await job.Run(day.AddDays(6), default);
        Assert.Equal("20000000-0000-0000-0000-000000000002", await Value<string>(db, "select sat_observation->>'uuid' from fiscal_cfdis where id=2"));
        Assert.Equal("20000000-0000-0000-0000-000000000002", await Value<string>(db, "select sat_last_attempt_uuid from fiscal_cfdis where id=2"));
        Assert.Equal(0, await Value<int>(db, "select status from fiscal_cfdis where id=2"));
        Assert.Equal(4L, await Value<long>(db, "select count(*) from audits"));
        await Sql(db, "delete from sales_invoices");
        await job.Run(day.AddDays(7), default);
        Assert.Equal(0L, await Value<long>(db, "select count(*) from sat_reconciliation_items where report_id=(select max(id) from sat_reconciliation_reports)"));
        Assert.Equal(8L, await Value<long>(db, "select count(*) from delayed_jobs"));
    }

    [Fact]
    public async Task AppliesVerifiedOutcomesToCommercialStatusAndPreservesPendingInvoices()
    {
        using var db = TestDatabase();
        await Prepare(db);
        await Sql(db, """
            insert into sales_invoices(id,company_id,folio,status,total,created_at,updated_at,exchange_rate_id,portfolio_price_list_id)
            select n,1,n,case n when 1 then 2 when 2 then 1 else 3 end,25,timestamp '2026-01-02',now(),1,1
            from generate_series(1,3) n;
            insert into fiscal_cfdis(id,company_id,stampable_type,stampable_id,uuid,re,rr,total,status,created_at,updated_at)
            select n,1,'Sales::Invoice',n,'10000000-0000-0000-0000-'||lpad(n::text,12,'0'),
              'AAA010101AAA','BBB010101BBB','25',3,now(),now() from generate_series(1,3) n;
            """);
        var provider = new Provider { State = "Vigente", Request = "En proceso" };
        var job = new Reconciliation(db, new SatLookup(new HttpClient(provider)));
        var day = new DateOnly(2026, 12, 1);
        await job.Run(day, default);
        Assert.Equal(0, await Value<int>(db, "select status from sales_invoices where id=2"));
        Assert.Equal(4, await Value<int>(db, "select status from fiscal_cfdis where id=2"));
        Assert.Equal(2, await Value<int>(db, "select status from sales_invoices where id=1"));
        Assert.Equal(3, await Value<int>(db, "select status from sales_invoices where id=3"));
        provider.State = "Cancelado";
        provider.RejectSecond = false;
        await job.Run(day.AddDays(1), default);
        Assert.Equal(3L, await Value<long>(db, "select count(*) from sales_invoices where status=1"));
        Assert.Equal(3L, await Value<long>(db, "select count(*) from fiscal_cfdis where status=0"));
        await job.Run(day.AddDays(2), default);
        Assert.Equal(4L, await Value<long>(db, "select count(*) from audits where auditable_type='Sales::Invoice'"));
    }

    [Theory]
    [InlineData("paid", 2)]
    [InlineData("3", 3)]
    public async Task RestoresRecordedCommercialStateAndClosesOnlyAfterEveryStampIsCanceled(string prior, int expected)
    {
        using var db = TestDatabase();
        await Prepare(db);
        await Sql(db, """
            insert into sales_invoices(id,company_id,folio,status,total,created_at,updated_at,exchange_rate_id,portfolio_price_list_id)
            values(1,1,1,1,25,timestamp '2026-01-02',now(),1,1);
            insert into fiscal_cfdis(id,company_id,stampable_type,stampable_id,uuid,re,rr,total,status,created_at,updated_at)
            select n,1,'Sales::Invoice',1,'10000000-0000-0000-0000-'||lpad(n::text,12,'0'),
              'AAA010101AAA','BBB010101BBB','25',3,now(),now() from generate_series(1,2) n;
            """);
        using var audit = new NpgsqlCommand("""
            insert into audits(auditable_type,auditable_id,version,audited_changes)
            values('Sales::Invoice',1,1,jsonb_build_object('status',jsonb_build_array(@prior::text,'canceled')))
            """, db);
        audit.Parameters.AddWithValue("prior", prior);
        await audit.ExecuteNonQueryAsync();
        var provider = new Provider();
        var job = new Reconciliation(db, new SatLookup(new HttpClient(provider)));
        var day = new DateOnly(2026, 12, 1);
        await job.Run(day, default);
        Assert.Equal(expected, await Value<int>(db, "select status from sales_invoices where id=1"));
        provider.RejectSecond = false;
        await job.Run(day.AddDays(1), default);
        Assert.Equal(1, await Value<int>(db, "select status from sales_invoices where id=1"));
        Assert.Equal(2L, await Value<long>(db, "select count(*) from fiscal_cfdis where status=0"));
        Assert.Equal(3L, await Value<long>(db, "select count(*) from audits where auditable_type='Sales::Invoice'"));
    }

    [Fact]
    public async Task KeepsEachEligibleStampAndDiscardsOlderResponses()
    {
        using var db = TestDatabase();
        await Prepare(db);
        await Sql(db, """
            insert into sales_invoices(id,company_id,folio,status,total,created_at,updated_at,exchange_rate_id,portfolio_price_list_id)
            select n,1,n,0,25,timestamp '2026-01-01 06:00',now(),1,1 from generate_series(1,3) n;
            insert into fiscal_cfdis(id,company_id,stampable_type,stampable_id,uuid,re,rr,total,status,created_at,updated_at)
            values
              (1,1,'Sales::Invoice',1,'10000000-0000-0000-0000-000000000001','AAA010101AAA','BBB010101BBB','25',2,now(),now()),
              (2,1,'Sales::Invoice',1,'10000000-0000-0000-0000-000000000002','AAA010101AAA','BBB010101BBB','25',4,now(),now()),
              (3,2,'Sales::Invoice',1,'10000000-0000-0000-0000-000000000003','AAA010101AAA','BBB010101BBB','25',3,now(),now()),
              (4,1,'Sales::Invoice',2,'10000000-0000-0000-0000-000000000004','AAA010101AAA','BBB010101BBB','25',2,now(),now()),
              (5,1,'Finance::Movement',3,'10000000-0000-0000-0000-000000000005','AAA010101AAA','BBB010101BBB','25',3,now(),now());
            insert into audits(auditable_type,auditable_id,audited_changes) values ('Fiscal::Cfdi',1,'{"status":[3,"cancellation_denied"]}');
            update fiscal_cfdis set sat_observation=jsonb_build_object('uuid',uuid,'state','Cancelado',
              'observed_at',clock_timestamp(),'code','N - 602: Comprobante no encontrado.') where id=1;
            """);
        var provider = new Provider();
        var job = new Reconciliation(db, new SatLookup(new HttpClient(provider)));
        var day = new DateOnly(2026, 1, 1);
        await job.Run(day, default);
        Assert.Equal(2, provider.Calls);
        Assert.Equal(1L, await Value<long>(db, "select count(distinct invoice_id) from sat_reconciliation_items"));
        Assert.Equal(2L, await Value<long>(db, "select count(*) from sat_reconciliation_items"));
        Assert.Equal(0, await Value<int>(db, "select status from fiscal_cfdis where id=1"));
        Assert.Equal(0, await Value<int>(db, "select status from sales_invoices where id=1"));
        Assert.Equal("Cancelado", await Value<string>(db, "select sat_observation->>'state' from fiscal_cfdis where id=1"));
        Assert.Equal("Solicitud rechazada", await Value<string>(db, "select sat_observation->>'request_status' from fiscal_cfdis where id=2"));
        Assert.True(await Value<bool>(db, "select (sat_observation->>'observed_at')::timestamptz > date '2026-01-02' from fiscal_cfdis where id=1"));
        Assert.True(await Value<bool>(db, """
            select (sat_observation->>'observed_at')::timestamptz >= sat_last_attempt_at at time zone 'UTC'
            from fiscal_cfdis where id=1
            """));

        provider.During = () => Sql(db, """
            update fiscal_cfdis set sat_observation = sat_observation ||
              jsonb_build_object('state','Cancelado','observed_at',clock_timestamp(), 'request_status','Cancelado plazo vencido'),
              sat_last_attempt_at=clock_timestamp() at time zone 'UTC'
            where id=2
            """);
        await job.Run(day.AddDays(1), default);
        Assert.Equal(4, provider.Calls);
        Assert.Equal("Cancelado", await Value<string>(db, "select sat_observation->>'state' from fiscal_cfdis where id=2"));
        Assert.Equal("Cancelado", await Value<string>(db, "select details#>>'{observation,state}' from sat_reconciliation_items where cfdi_key=2 order by report_id desc limit 1"));
        Assert.Contains("anterior", await Value<string>(db, "select details->>'error' from sat_reconciliation_items where cfdi_key=2 order by report_id desc limit 1"));
        Assert.True(await Value<bool>(db, "select sat_last_error is null from fiscal_cfdis where id=2"));
        Assert.Equal(2L, await Value<long>(db, "select count(*) from audits"));
    }
}
