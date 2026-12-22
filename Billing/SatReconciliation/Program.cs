using Billing.SatReconciliation;
using Npgsql;
using System.Globalization;
using System.Runtime.InteropServices;

try
{
    var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Mexico_City");
    var local = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone);
    var scheduledDay = DateOnly.FromDateTime(local.DateTime.AddHours(-3));
    var day = scheduledDay;
    if (args.Length != 0 && (args.Length != 2 || args[0] != "--date" ||
        !DateOnly.TryParseExact(args[1], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day) ||
        day > scheduledDay || day < new DateOnly(2026, 1, 1)))
    {
        Console.Error.WriteLine("Uso: run-sat-reconciliation [--date AAAA-MM-DD] (fecha programada ya transcurrida).");
        return 2;
    }
    var connection = Environment.GetEnvironmentVariable("ALUSA_CONNECTION_STRING");
    if (string.IsNullOrWhiteSpace(connection))
    {
        Console.Error.WriteLine("Falta ALUSA_CONNECTION_STRING.");
        return 2;
    }
    using var cancellation = new CancellationTokenSource();
    using var termination = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context => { context.Cancel = true; cancellation.Cancel(); });
    using var db = new NpgsqlConnection(connection);
    await db.OpenAsync(cancellation.Token);
    using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 131072 };
    await new Reconciliation(db, new SatLookup(http)).Run(day, cancellation.Token);
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Falló la conciliación SAT ({ex.GetType().Name}).");
    return 1;
}
