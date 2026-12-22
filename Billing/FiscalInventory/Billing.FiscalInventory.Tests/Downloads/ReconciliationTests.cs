using Billing.FiscalInventory.Application.Downloads;
using Billing.FiscalInventory.Domain.InventoryBatches;
using Billing.FiscalInventory.Host;
using Billing.FiscalInventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Billing.FiscalInventory.Tests.Downloads;

public sealed class ReconciliationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly Guid IssuedI = Guid.Parse("aaaaaaaa-1000-4000-8000-000000000001");
    private static readonly Guid IssuedE = Guid.Parse("aaaaaaaa-2000-4000-8000-000000000002");
    private static readonly Guid ReceivedI = Guid.Parse("aaaaaaaa-3000-4000-8000-000000000003");
    private static readonly Guid ReceivedE = Guid.Parse("aaaaaaaa-4000-4000-8000-000000000004");
    private static readonly Guid LocalOnly = Guid.Parse("aaaaaaaa-5000-4000-8000-000000000005");

    // Incluye un egreso recibido cancelado, cuyo XML no se entrega, y un egreso emitido cancelado con XML.
    private sealed class MonthlySat : ISatGateway
    {
        private readonly Dictionary<string, BatchPlan> requests = [];
        public Task<Submission> Submit(BatchPlan plan, CancellationToken ct)
        {
            var id = Guid.NewGuid();
            requests[id.ToString("D")] = plan;
            return Task.FromResult(new Submission("5000", id));
        }

        public Task<Verification> Verify(string id, CancellationToken ct)
        {
            var p = requests[id];
            var empty = p is { Role: InvoiceRole.Received, Effect: "E", Kind: PackageKind.Xml };
            return Task.FromResult(new Verification("5000", "5000", 3, empty ? 0 : 1, empty ? [] : [id]));
        }

        public Task<byte[]> Download(string id, CancellationToken ct)
        {
            var p = requests[id];
            var uuid = (p.Role, p.Effect) switch
            {
                (InvoiceRole.Issued, "I") => IssuedI,
                (InvoiceRole.Issued, "E") => IssuedE,
                (InvoiceRole.Received, "I") => ReceivedI,
                _ => ReceivedE
            };
            return Task.FromResult(p.Kind == PackageKind.Xml ? Samples.Zip("cfdi.xml", Samples.Xml(p, uuid)) :
                Samples.Zip("metadata.txt", Samples.Metadata(p, uuid, p.Effect == "I" ? 1 : 0)));
        }
    }

    [Fact]
    public async Task Archives_and_reconciles_all_four_combinations_on_postgres()
    {
        var setting = Environment.GetEnvironmentVariable("INVENTORY_TEST_CONNECTION");
        Assert.SkipWhen(string.IsNullOrEmpty(setting), "Activar con INVENTORY_TEST_CONNECTION en PostgreSQL de prueba.");
        var cs = new NpgsqlConnectionStringBuilder(setting);
        Assert.True(cs.Host is "localhost" or "127.0.0.1" || cs.Host!.StartsWith('/'));
        Assert.EndsWith("_test", cs.Database);
        var schema = "inventory_" + Guid.NewGuid().ToString("N");
        await using var admin = new NpgsqlConnection(cs.ConnectionString);
        await admin.OpenAsync(Ct);
        await using (var create = new NpgsqlCommand($"CREATE SCHEMA {schema}", admin)) await create.ExecuteNonQueryAsync(Ct);
        cs.SearchPath = schema;
        var dir = Directory.CreateTempSubdirectory("idone-inventory-tests-");
        var path = Path.Combine(dir.FullName, "report.csv");
        try
        {
            await using var host = Program.Build(cs.ConnectionString, Samples.Owner);
            await using var scope = host.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<FiscalInventoryDbContext>();
            await db.Database.MigrateAsync(Ct);
            await using var local = new NpgsqlConnection(cs.ConnectionString);
            await local.OpenAsync(Ct);
            await using var seed = new NpgsqlCommand($"""
                CREATE TABLE fiscal_taxpayers(id bigint, fiscalable_type text, fiscalable_id bigint, rfc text);
                CREATE TABLE sales_invoices(id bigint, company_id bigint, folio int, sales_serie_id bigint, exchange_rate_id bigint, created_at timestamp, total numeric, status int);
                CREATE TABLE finance_accounts(id bigint, accountable_type text, accountable_id bigint);
                CREATE TABLE finance_movements(id bigint, finance_account_id bigint, amount numeric, movement_type int, folio int, sales_serie_id bigint, exchange_rate_id bigint, created_at timestamp, total numeric);
                CREATE TABLE sales_series(id bigint, title text);
                CREATE TABLE currencies(id bigint, iso_title text);
                CREATE TABLE exchange_rates(id bigint, currency_id bigint);
                CREATE TABLE fiscal_cfdis(id bigint, company_id bigint, stampable_type text, stampable_id bigint, uuid text, re text, rr text, total text, status int, created_at timestamp);
                CREATE TABLE fiscal_vouchers(id bigint, fiscal_attachable_type text, fiscal_attachable_id bigint, uuid text, tipo_comprobante text, serie text, folio text, issuer_taxpayer_id bigint, receptor_taxpayer_id bigint, exchange_rate_id bigint, total numeric, created_at timestamp);
                INSERT INTO fiscal_taxpayers VALUES (1,'Company',7,'{Samples.Owner}'),(2,'Partner',9,'{Samples.Partner}'),(3,'Company',99,'CCC010101CCC');
                INSERT INTO finance_accounts VALUES (1,'Company',7),(2,'Company',99);
                INSERT INTO sales_series VALUES(1,'A');
                INSERT INTO currencies VALUES (1,'USD');
                INSERT INTO exchange_rates VALUES(1,1);
                INSERT INTO sales_invoices VALUES
                    (1,7,25,1,1,'2025-12-31',33.50),(2,7,26,1,1,'2026-01-05',33.50),
                    (3,7,27,1,1,'2026-01-01 06:00',29),(4,7,28,1,1,'2026-01-01 05:59',29),
                    (5,7,29,1,1,'2026-02-01 06:00',29),(6,99,30,1,1,'2026-01-20',30);
                UPDATE sales_invoices SET status=1 WHERE id=1;
                INSERT INTO finance_movements VALUES
                    (1,1,33.50,10,25,1,1,'2026-01-20',33.50),(2,1,33.50,7,26,1,1,'2026-01-03',33.50),
                    (3,1,17.25,10,27,1,1,'2026-02-01 05:59',NULL),(4,2,28,6,26,1,1,'2026-01-20',28);
                INSERT INTO fiscal_cfdis VALUES
                    (1,7,'Sales::Invoice',1,'{IssuedI.ToString().ToUpperInvariant()}','{Samples.Owner}','{Samples.Partner}','32.50',0,'2026-01-10'),
                    (2,7,'Finance::Movement',1,'{IssuedE}','{Samples.Owner}','{Samples.Partner}','33.50',3,'2026-01-20'),
                    (3,7,'Sales::Invoice',2,'{LocalOnly}','{Samples.Owner}','{Samples.Partner}','33.50',2,'2026-01-05'),
                    (4,7,'Finance::Movement',2,'{LocalOnly}','{Samples.Owner}','{Samples.Partner}','33.50',2,'2026-01-05');
                INSERT INTO fiscal_vouchers VALUES
                    (1,'Purchase::Order',8,'{ReceivedE}','E','A','25',2,1,1,33.50,'2026-01-02'),
                    (2,'Accounting::BudgetApplication',32,'{ReceivedE}','E','A','25B',2,1,1,31.50,'2026-01-03'),
                    (3,'Purchase::Order',10,'invalid','I','','',2,1,1,5,'2026-01-03'),
                    (4,'Purchase::Order',11,'{IssuedI}','I','','',2,1,1,33.50,'2025-12-31'),
                    (5,'Purchase::Order',12,'{ReceivedI}','I','','',2,3,1,33.50,'2026-01-20');
                """, local);
            await seed.ExecuteNonQueryAsync(Ct);
            var plans = BatchPlan.For2026(Samples.Owner, new(2026, 1, 31)).ToArray();
            var runner = new BatchRunner(db, new MonthlySat());
            foreach (var p in plans) Assert.Equal("Pending", await runner.Advance(p, Ct));
            await File.WriteAllTextAsync(path, "previous report", Ct);
            await Assert.ThrowsAsync<InvalidOperationException>(() => InventoryReport.Create(db, cs.ConnectionString, plans, path, Ct));
            Assert.Equal("previous report", await File.ReadAllTextAsync(path, Ct));
            var metadataPlans = plans.Where(p => p.Kind == PackageKind.Metadata).ToArray();
            foreach (var p in metadataPlans[..^1]) Assert.Equal("Complete", await runner.Advance(p, Ct));
            var metadataPath = Path.Combine(dir.FullName, "metadata.csv");
            await File.WriteAllTextAsync(metadataPath, "previous metadata", Ct);
            await Assert.ThrowsAsync<InvalidOperationException>(() => InventoryReport.Create(db, cs.ConnectionString, plans, metadataPath, Ct, metadataOnly: true));
            Assert.Equal("previous metadata", await File.ReadAllTextAsync(metadataPath, Ct));
            Assert.Equal("Complete", await runner.Advance(metadataPlans[^1], Ct));
            await Assert.ThrowsAsync<InvalidOperationException>(() => InventoryReport.Create(db, cs.ConnectionString, plans, path, Ct));

            await using (var settled = new NpgsqlCommand("UPDATE fiscal_cfdis SET status=CASE id WHEN 2 THEN 0 ELSE 3 END WHERE id IN (1,2)", local))
                await settled.ExecuteNonQueryAsync(Ct);
            var metrics = await InventoryReport.Create(db, cs.ConnectionString, plans, metadataPath, Ct, metadataOnly: true);
            Assert.Equal(new ReportMetrics(4, 4, 1, 1, 3, 1, 9, 8), metrics);
            var metadataRows = (await File.ReadAllLinesAsync(metadataPath, Ct)).Skip(1).ToArray();
            Assert.Equal(2, metadataRows.Count(row => row.Contains("SAT sólo entrega metadata")));
            Assert.Equal(7, metadataRows.Count(row => row.Contains("Sin evaluar en este corte de metadatos")));
            Assert.Contains(metadataRows, row => row.Contains(IssuedE.ToString()) && row.Contains("Coincide en los campos de metadatos comparados"));
            Assert.DoesNotContain(metadataRows, row => row.Contains("XML esperado ausente") || row.Contains("Moneda diferente") || row.Contains("Folio diferente"));
            Assert.All(metadataRows, row =>
            {
                var cells = row[1..^1].Split("\",\"");
                Assert.Empty(cells[8]);   // Moneda XML
                Assert.Empty(cells[12]);  // Folio XML
            });
            const string canceledSale = "Venta cancelada en IDOne y CFDI vigente en SAT";
            var canceledRow = Assert.Single(metadataRows, row => row.Contains(IssuedI.ToString()));
            Assert.Contains(canceledSale, canceledRow);
            Assert.Contains("Cancelación en seguimiento", canceledRow);
            Assert.EndsWith("\"Cancelada\"", canceledRow);
            await using (var paid = new NpgsqlCommand("UPDATE sales_invoices SET status=2 WHERE id=1", local))
                await paid.ExecuteNonQueryAsync(Ct);
            var paidPath = Path.Combine(dir.FullName, "paid.csv");
            await InventoryReport.Create(db, cs.ConnectionString, plans, paidPath, Ct, metadataOnly: true);
            var paidRow = Assert.Single(await File.ReadAllLinesAsync(paidPath, Ct), row => row.Contains(IssuedI.ToString()));
            Assert.DoesNotContain(canceledSale, paidRow);
            Assert.Contains("Cancelación en seguimiento", paidRow);
            Assert.EndsWith("\"Pagada\"", paidRow);
            await using (var pending = new NpgsqlCommand("UPDATE fiscal_cfdis SET status=CASE id WHEN 2 THEN 3 ELSE 0 END WHERE id IN (1,2); UPDATE sales_invoices SET status=1 WHERE id=1", local))
                await pending.ExecuteNonQueryAsync(Ct);
            foreach (var p in plans.Where(p => p.Kind == PackageKind.Xml)) Assert.Equal("Complete", await runner.Advance(p, Ct));
            Assert.Equal(7, await db.InventoryPackages.CountAsync(Ct));
            await Assert.ThrowsAsync<InvalidOperationException>(() => InventoryReport.Create(db, cs.ConnectionString, plans[..^1], path, Ct));
            Assert.Equal("previous report", await File.ReadAllTextAsync(path, Ct));
            await InventoryReport.Create(db, cs.ConnectionString, plans, path, Ct);
            var rows = await File.ReadAllLinesAsync(path, Ct);
            Assert.Equal(10, rows.Length);
            Assert.EndsWith("Nombre receptor SAT,Estado comercial de la venta IDOne", rows[0]);
            Assert.Contains(rows, row => row.Contains(IssuedI.ToString()) && row.Contains(canceledSale));
            Assert.DoesNotContain(rows, row => row.Contains(ReceivedE.ToString()) && row.Contains(canceledSale));
            Assert.Contains(rows, x => x.Contains("Sales::Invoice/3") && x.Contains("Documento local sin registro CFDI"));
            Assert.Contains(rows, x => x.Contains("Finance::Movement/3") && x.Contains("Aplicación de anticipo sin registro CFDI") && x.Contains("17.25"));
            Assert.Contains(rows, x => x.Contains(IssuedI.ToString()) && x.Contains("Total del timbre IDOne diferente") && x.Contains("2025-12-31"));
            Assert.Contains(rows, x => x.Contains("Purchase::Order/8") && x.Contains(ReceivedE.ToString()));
            Assert.DoesNotContain(rows, x => x.Contains("Sales::Invoice/4") || x.Contains("Sales::Invoice/5") || x.Contains("Sales::Invoice/6") ||
                x.Contains("Finance::Movement/4") || x.Contains("Purchase::Order/11") || x.Contains("Purchase::Order/12"));
            Assert.Contains(rows, x => x.Contains(IssuedI.ToString()) && x.Contains("Estado de cancelación diferente"));
            Assert.Contains(rows, x => x.Contains(IssuedE.ToString()) && x.Contains("Cancelación confirmada") && x.Contains("Archivado"));
            Assert.Contains(rows, x => x.Contains(ReceivedI.ToString()) && x.Contains("Sólo SAT"));
            Assert.Equal(2, rows.Count(x => x.Contains(ReceivedE.ToString()) && x.Contains("duplicado") && x.Contains("sólo entrega metadata")));
            Assert.Contains(rows, x => x.Contains("Total diferente"));
            Assert.Contains(rows, x => x.Contains(LocalOnly.ToString()) && x.Contains("Sólo IDOne"));
            Assert.Contains(rows, x => x.Contains("UUID local ausente o inválido"));
        }
        finally
        {
            dir.Delete(recursive: true);
            await using var drop = new NpgsqlCommand($"DROP SCHEMA {schema} CASCADE", admin);
            await drop.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }
}
