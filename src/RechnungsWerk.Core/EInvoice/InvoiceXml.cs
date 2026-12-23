using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace RechnungsWerk.Core.EInvoice;

/// <summary>
/// Bausteine für Rechnungs-XML. Was leer ist, ergibt kein Element: Leere Elemente verbietet die XRechnung
/// (PEPPOL-EN16931-R008), und in der Liste der Pflichtangaben würden sie als vorhanden durchgehen.
/// </summary>
internal static class InvoiceXml
{
    /// <summary>Ein Element mit Unterelementen oder <c>null</c>, wenn keines davon einen Inhalt hat.</summary>
    public static XElement? Group(XName name, params object?[] content)
    {
        var element = new XElement(name, content);
        return element.HasElements ? element : null;
    }

    /// <summary>Einzeilige Angabe wie Name, Nummer oder Ort; Umbrüche werden zu Leerzeichen.</summary>
    public static XElement? Line(XName name, string? value, params XAttribute[] attributes) => Element(name, SingleLine(value), attributes);

    /// <summary>Mehrzeiliger Text wie ein Hinweis.</summary>
    public static XElement? Block(XName name, string? value) => Element(name, Clean(value));

    /// <summary>Betrag mit genau zwei Nachkommastellen.</summary>
    public static string Amount(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>Preis oder Menge mit allen Stellen, die angegeben sind.</summary>
    public static string Number(decimal value) => value.ToString("0.00##########", CultureInfo.InvariantCulture);

    /// <summary>
    /// Text, wie er in XML 1.0 stehen darf: ohne Steuerzeichen und halbe Ersatzzeichenpaare – kopierte Texte enthalten
    /// beides, und das Schreiben bräche sonst ab. Umbrüche sind einheitlich „\n“.
    /// </summary>
    public static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var builder = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                builder.Append(c).Append(value[++i]);
            }
            else if (c == '\r')
            {
                // Aus „\r\n“ wird ein Umbruch, aus einem einzelnen „\r“ (alte Macs) ebenso.
                if (i + 1 >= value.Length || value[i + 1] != '\n')
                {
                    builder.Append('\n');
                }
            }
            else if (XmlConvert.IsXmlChar(c))
            {
                builder.Append(c);
            }
        }

        var text = builder.ToString().Trim();
        return text.Length == 0 ? null : text;
    }

    public static string? SingleLine(string? value) =>
        Clean(value) is { } text ? string.Join(' ', text.Split(['\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) : null;

    /// <summary>Kennungen wie USt-IdNr., IBAN und BIC ohne Leerzeichen und in Großbuchstaben.</summary>
    public static string? Compact(string? value) => SingleLine(value)?.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();

    public static byte[] Save(XElement root)
    {
        // Umbrüche im Text bleiben „\n“. Der Vorgabewert machte daraus unter Windows „\r\n“ – dann sähe dieselbe Rechnung je
        // nach Rechner anders aus.
        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            Indent = true,
            NewLineChars = "\n",
            NewLineHandling = NewLineHandling.None,
        };
        using var output = new MemoryStream();
        using (var writer = XmlWriter.Create(output, settings))
        {
            new XDocument(root).Save(writer);
        }

        return output.ToArray();
    }

    private static XElement? Element(XName name, string? value, params XAttribute[] attributes) =>
        value is null ? null : new XElement(name, attributes, value);
}
