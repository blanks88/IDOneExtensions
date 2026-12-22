using Billing.FiscalInventory.Adapters.Sat;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Billing.FiscalInventory.Api;
using Billing.FiscalInventory.Domain.InventoryBatches;
using Billing.FiscalInventory.Infrastructure.Persistence;
using ItiaMX.Api;
using ItiaMX.Application;
using ItiaMX.Domain;
using ItiaMX.Persistence;
using ItiaMX.Persistence.PostgreSQL;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Npgsql;

namespace Billing.FiscalInventory.Host;

internal sealed class JobIdentity(string rfc) : ICurrentTenant, ICurrentUser
{
    // Mismo contribuyente en cada reanudación aunque el SAT renueve su certificado.
    public TenantId Id { get; } = TenantId.From(new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("IDOne/FiscalInventory/" + rfc)).AsSpan(0, 16)));
    public TenantId TopId => Id;
    public TenantLevel Level => TenantLevel.Tenant;
    public bool HasSession => true;
    public bool IsAuthenticated => true;
    public IReadOnlyCollection<AccessRole> Roles => [AccessRole.Operator];
    string ICurrentUser.Id => "sat-inventory-job";
}

internal static class Program
{
    private const string Usage = "fiscal-inventory check-credential | migrate | sync CORTE [CLAVE] | status CORTE | report CORTE archivo.csv | report-metadata CORTE archivo.csv | packages CORTE directorio | adopt CLAVE FOLIO-SAT | retry CLAVE";
    private static string Required(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
        ? value : throw new ArgumentException($"Falta {name}.");

    internal static WebApplication Build(string connection, string rfc)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.AddItiaMX(b => b.AddModule<FiscalInventoryModule>());
        builder.Services.AddItiaMXPersistence(p => p.UseItiaMXPostgreSql(_ => connection, typeof(Program).Assembly, maxRetryCount: 0));
        var identity = new JobIdentity(rfc);
        builder.Services.AddScoped<ICurrentUser>(_ => identity);
        builder.Services.AddScoped<ICurrentTenant>(_ => identity);
        return builder.Build();
    }

    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help") { Console.WriteLine(Usage); return args.Length == 0 ? 2 : 0; }
        using var shutdown = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; shutdown.Cancel(); };
        using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx => { ctx.Cancel = true; shutdown.Cancel(); });
        var ct = shutdown.Token;
        try
        {
            var expected = args[0] switch { "migrate" or "check-credential" => 1, "sync" or "status" or "retry" => 2, "adopt" or "report" or "report-metadata" or "packages" => 3, _ => -1 };
            if (args.Length != expected && !(args[0] == "sync" && args.Length == 3)) throw new ArgumentException(Usage);
            var rfc = Required("SAT_INVENTORY_RFC").Trim().ToUpperInvariant();
            if (!BatchPlan.IsRfc(rfc)) throw new ArgumentException("SAT_INVENTORY_RFC inválido.");
            if (args[0] == "check-credential")
            {
                using var configured = SatGateway.LoadConfiguredCredential(rfc, Environment.GetEnvironmentVariable);
                Console.WriteLine("e.firma validada.");
                return 0;
            }
            await using var app = Build(Required("SAT_INVENTORY_CONNECTION_STRING"), rfc);
            await using var scope = app.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<FiscalInventoryDbContext>();
            await db.Database.OpenConnectionAsync(ct);
            // Un solo escritor por RFC; al cerrar la sesión PostgreSQL libera el candado, incluso tras un reinicio.
            var session = (NpgsqlConnection)db.Database.GetDbConnection();
            await using var guard = new NpgsqlCommand("SELECT pg_try_advisory_lock(hashtextextended(@key,0))", session);
            guard.Parameters.AddWithValue("key", "FiscalInventory/" + rfc);
            if (args[0] is "sync" or "adopt" or "retry" or "migrate" && await guard.ExecuteScalarAsync(ct) is not true)
            {
                Console.WriteLine("Otra corrida está en curso.");
                return 3;
            }
            if (args[0] == "migrate") { await db.Database.MigrateAsync(ct); return 0; }
            if (args[0] is "adopt" or "retry")
            {
                if (!BatchPlan.IsKey(args[1]) || !args[1].StartsWith(rfc + "/", StringComparison.Ordinal)) throw new ArgumentException("Clave de lote inválida.");
                var batch = await db.InventoryBatches.SingleAsync(b => b.BatchKey == args[1], ct);
                if (args[0] == "adopt") batch.Acknowledge(Guid.Parse(args[2]));
                else batch.Retry();
                await db.SaveChangesAsync(ct);
                return 0;
            }
            var cutoff = DateOnly.ParseExact(args[1], "yyyy-MM-dd", CultureInfo.InvariantCulture);
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow, "America/Mexico_City"));
            if (cutoff >= today) throw new ArgumentException("El corte de emisión debe ser un día concluido en Ciudad de México.");
            var plans = BatchPlan.For2026(rfc, cutoff).ToArray();
            if (args[0] == "sync" && args.Length == 3)
            {
                plans = plans.Where(p => p.Key == args[2]).ToArray();
                if (plans.Length == 0) throw new ArgumentException("La clave no pertenece al RFC y corte indicados.");
            }
            if (args[0] is "report" or "report-metadata")
            {
                var metadataOnly = args[0] == "report-metadata";
                var counts = await InventoryReport.Create(db, Required("ALUSA_CONNECTION_STRING"), plans, args[2], ct, metadataOnly);
                Console.WriteLine($"Lotes completos: {counts.Batches}. UUID por rol: SAT {counts.SatKeys}, sólo SAT {counts.SatOnly}, sólo IDOne {counts.LocalOnly}, duplicados locales {counts.DuplicateLocalKeys}.");
                Console.WriteLine($"Registros locales sin UUID válido: {counts.InvalidLocal}. Filas del reporte: {counts.Rows}, con observaciones: {counts.ExceptionRows}.");
                return 0;
            }
            if (args[0] == "packages") { await ExportPackages(db, plans, args[2], ct); return 0; }
            if (args[0] == "status")
            {
                var rows = await db.InventoryBatches.AsNoTracking().Where(b => b.BatchKey.StartsWith(rfc + "/" + args[1] + "/"))
                    .Select(b => new { b.BatchKey, b.State, b.RequestId, b.ExpectedCount, b.Diagnostic }).ToDictionaryAsync(b => b.BatchKey, ct);
                foreach (var p in plans)
                {
                    rows.TryGetValue(p.Key, out var row);
                    Console.WriteLine($"{p.Key} {row?.State ?? "Planned"} {row?.RequestId} {row?.ExpectedCount} {row?.Diagnostic}");
                }
                return 0;
            }
            using var credential = SatGateway.LoadConfiguredCredential(rfc, Environment.GetEnvironmentVariable);
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(3) };
            var sat = new SatGateway(http, credential);
            await sat.Authenticate(ct);
            return await new BatchRunner(db, sat).Sync(plans, Console.Out, ct);
        }
        catch (OperationCanceledException) { return 130; }
        catch (Exception ex) { Console.Error.WriteLine(Diagnostic(ex)); return 1; }
    }

    // No registrar excepciones del proveedor: pueden incluir cuerpos SOAP o datos de conexión.
    private static string Diagnostic(Exception ex) => ex.GetType().Assembly == typeof(Program).Assembly ||
        ex is InvalidDataException or InvalidOperationException or ArgumentException && ex.TargetSite?.DeclaringType?.Assembly == typeof(Program).Assembly
            ? ex.Message : $"Falló la operación ({ex.GetType().Name}).";

    private static async Task ExportPackages(FiscalInventoryDbContext db, BatchPlan[] plans, string folder, CancellationToken ct)
    {
        foreach (var plan in plans)
        {
            var batch = await db.InventoryBatches.AsNoTracking().SingleOrDefaultAsync(b => b.BatchKey == plan.Key, ct);
            if (batch?.State != "Complete") throw new InvalidOperationException($"Lote incompleto: {plan.Key}.");
        }
        Directory.CreateDirectory(folder);
        foreach (var plan in plans)
        {
            var batch = await db.InventoryBatches.AsNoTracking().SingleAsync(b => b.BatchKey == plan.Key, ct);
            var n = 0;
            foreach (var id in batch.PackageList!.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var bytes = await db.InventoryPackages.AsNoTracking().Where(p => p.BatchId == batch.Id && p.PackageId == id).Select(p => EF.Property<byte[]>(p, "Zip")).SingleAsync(ct);
                var path = Path.Combine(folder, $"{plan.Rfc}-{plan.Cutoff:yyyyMMdd}-{plan.Start:yyyyMM}-{plan.Role}-{plan.Effect}-{plan.Kind}-{++n}.zip");
                var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    var opts = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
                    if (!OperatingSystem.IsWindows()) opts.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                    await using (var file = new FileStream(temp, opts)) await file.WriteAsync(bytes, ct);
                    File.Move(temp, path, overwrite: true);
                }
                finally { File.Delete(temp); }
            }
        }
    }
}

internal sealed class DesignFactory : IDesignTimeDbContextFactory<FiscalInventoryDbContext>
{
    public FiscalInventoryDbContext CreateDbContext(string[] args)
    {
        // Sólo construye el modelo para dotnet ef migrations add, sin conectar al SAT ni a IDOne.
        var host = Program.Build("Host=localhost;Database=fiscal_inventory_design", "AAA010101AAA");
        return host.Services.CreateScope().ServiceProvider.GetRequiredService<FiscalInventoryDbContext>();
    }
}
