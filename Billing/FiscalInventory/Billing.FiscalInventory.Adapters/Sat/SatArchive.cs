using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Billing.FiscalInventory.Domain.InventoryBatches;

namespace Billing.FiscalInventory.Adapters.Sat;

internal sealed record SatInvoice(Guid Uuid, string Issuer, string Receiver, DateTime IssuedAt, string Effect,
    decimal Amount, string? State = null, DateTime? CancelledAt = null, string? Currency = null, string? Folio = null, string? IssuerName = null, string? ReceiverName = null);

internal static class SatArchive
{
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
    private static readonly XNamespace Stamp = "http://www.sat.gob.mx/TimbreFiscalDigital";

    internal static IEnumerable<SatInvoice> Read(byte[] bytes, BatchPlan plan)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes, writable: false));
        long expanded = 0;
        foreach (var entry in zip.Entries)
        {
            if (entry.Name.Length == 0) continue;
            if (entry.Length > 256L * 1024 * 1024 || (expanded += entry.Length) > 2L * 1024 * 1024 * 1024)
                throw new InvalidDataException("Paquete SAT excede el límite de lectura.");
            var metadata = plan.Kind == PackageKind.Metadata;
            if (!entry.Name.EndsWith(metadata ? ".txt" : ".xml", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Tipo de archivo inesperado en el paquete SAT.");
            using var stream = entry.Open();
            foreach (var invoice in metadata ? ReadMetadata(stream) : [ReadXml(stream)])
            {
                var owner = plan.Role == InvoiceRole.Issued ? invoice.Issuer : invoice.Receiver;
                var date = DateOnly.FromDateTime(invoice.IssuedAt);
                if (owner != plan.Rfc || invoice.Effect != plan.Effect || date < plan.Start || date > plan.End)
                    throw new InvalidDataException("CFDI fuera del RFC, rol, tipo o periodo solicitado.");
                yield return invoice;
            }
        }
    }

    private static IEnumerable<SatInvoice> ReadMetadata(Stream stream)
    {
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
        var header = reader.ReadLine() ?? throw new InvalidDataException("Metadatos sin encabezado.");
        var keys = header.Split('~').Select((v, i) => (v, i)).ToDictionary(x => x.v.Trim(), x => x.i, StringComparer.OrdinalIgnoreCase);
        // Algunos ZIP recibidos añaden un TXT de terceros por UUID. Sus filas complementan
        // a los metadatos principales y no son comprobantes adicionales para NumeroCFDIs.
        if (keys.Count == 3 && keys.ContainsKey("Uuid") && keys.ContainsKey("RfcACuentaTerceros") && keys.ContainsKey("NombreACuentaTerceros"))
        {
            while (reader.ReadLine() is { } related)
            {
                if (string.IsNullOrWhiteSpace(related)) continue;
                var columns = related.Split('~');
                if (columns.Length != keys.Count) throw new InvalidDataException("Fila de terceros incompleta.");
                _ = Uuid(columns[keys["Uuid"]]);
            }
            yield break;
        }
        string[] required = ["Uuid", "RfcEmisor", "RfcReceptor", "FechaEmision", "Monto", "EfectoComprobante", "Estatus", "FechaCancelacion"];
        if (required.Any(k => !keys.ContainsKey(k))) throw new InvalidDataException("Encabezado SAT desconocido.");
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var fields = line.Split('~');
            if (fields.Length != keys.Count) throw new InvalidDataException("Fila de metadata incompleta.");
            string Get(string key) => fields[keys[key]].Trim();
            var state = Get("Estatus") switch
            {
                "1" or "Vigente" => "Vigente",
                "0" or "Cancelado" => "Cancelado",
                _ => throw new InvalidDataException("Estatus SAT desconocido.")
            };
            var cancelled = Get("FechaCancelacion");
            yield return new(Uuid(Get("Uuid")), Get("RfcEmisor").ToUpperInvariant(), Get("RfcReceptor").ToUpperInvariant(),
                DateTime.Parse(Get("FechaEmision"), Culture), Get("EfectoComprobante").ToUpperInvariant(),
                Amount(Get("Monto")), state, string.IsNullOrEmpty(cancelled) ? null : DateTime.Parse(cancelled, Culture),
                IssuerName: keys.ContainsKey("NombreEmisor") ? Get("NombreEmisor") : null,
                ReceiverName: keys.ContainsKey("NombreReceptor") ? Get("NombreReceptor") : null);
        }
    }

    private static SatInvoice ReadXml(Stream input)
    {
        using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 64 * 1024 * 1024 });
        var document = XElement.Load(reader);
        var ns = document.Name.Namespace;
        if (document.Name.LocalName != "Comprobante" || ns.NamespaceName is not ("http://www.sat.gob.mx/cfd/4" or "http://www.sat.gob.mx/cfd/3"))
            throw new InvalidDataException("Se esperaba un CFDI.");
        string Attr(XElement? e, string key) => (string?)e?.Attribute(key) ?? throw new InvalidDataException("CFDI incompleto.");
        var timbre = document.Elements(ns + "Complemento").Elements(Stamp + "TimbreFiscalDigital").Single();
        return new(Uuid(Attr(timbre, "UUID")), Attr(document.Element(ns + "Emisor"), "Rfc").ToUpperInvariant(),
            Attr(document.Element(ns + "Receptor"), "Rfc").ToUpperInvariant(), DateTime.Parse(Attr(document, "Fecha"), Culture),
            Attr(document, "TipoDeComprobante"), Amount(Attr(document, "Total")), Currency: Attr(document, "Moneda"),
            Folio: (string?)document.Attribute("Serie") + (string?)document.Attribute("Folio"),
            IssuerName: (string?)document.Element(ns + "Emisor")?.Attribute("Nombre"),
            ReceiverName: (string?)document.Element(ns + "Receptor")?.Attribute("Nombre"));
    }

    private static Guid Uuid(string text) => Guid.TryParseExact(text.Trim(), "D", out var id) && id != Guid.Empty
        ? id : throw new InvalidDataException("UUID inválido.");
    private static decimal Amount(string value) => decimal.Parse(value, NumberStyles.AllowDecimalPoint, Culture);
}
