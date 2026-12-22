using System.Globalization;
using System.Text.RegularExpressions;

namespace Billing.FiscalInventory.Domain.InventoryBatches;

public enum InvoiceRole { Issued, Received }
public enum PackageKind { Metadata, Xml }

public sealed record BatchPlan(string Rfc, DateOnly Cutoff, DateOnly Start, DateOnly End,
    InvoiceRole Role, string Effect, PackageKind Kind)
{
    public string Key => FormattableString.Invariant($"{Rfc}/{Cutoff:yyyy-MM-dd}/{Start:yyyy-MM-dd}/{End:yyyy-MM-dd}/{Role}/{Effect}/{Kind}");
    public string RequestedState => Kind == PackageKind.Xml && Role == InvoiceRole.Received ? "Vigente" : "Todos";

    public static bool IsRfc(string value) => Regex.IsMatch(value, @"\A[A-ZÑ&]{3,4}[0-9]{6}[A-Z0-9]{3}\z");

    public static IEnumerable<BatchPlan> For2026(string rfc, DateOnly cutoff)
    {
        if (!IsRfc(rfc) || cutoff.Year != 2026)
            throw new ArgumentException("Se requiere un RFC válido y un corte de 2026.");
        for (var start = new DateOnly(2026, 1, 1); start <= cutoff; start = start.AddMonths(1))
        {
            var end = start.Month == cutoff.Month ? cutoff : start.AddMonths(1).AddDays(-1);
            foreach (var role in Enum.GetValues<InvoiceRole>())
            foreach (var effect in new[] { "I", "E" })
            foreach (var kind in Enum.GetValues<PackageKind>())
                yield return new(rfc, cutoff, start, end, role, effect, kind);
        }
    }

    public static bool IsKey(string? key)
    {
        if (key is null) return false;
        var parts = key.Split('/');
        if (parts.Length != 7 || !IsRfc(parts[0]) ||
            !DateOnly.TryParseExact(parts[1], "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var cutoff) || cutoff.Year != 2026) return false;
        return For2026(parts[0], cutoff).Any(batch => batch.Key == key);
    }
}
