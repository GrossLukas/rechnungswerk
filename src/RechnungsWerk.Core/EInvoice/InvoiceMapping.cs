using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using RechnungsWerk.Core.Invoicing;

namespace RechnungsWerk.Core.EInvoice;

/// <summary>Was schon vor dem Lesen der Felder über die Datei bekannt ist.</summary>
internal sealed record InvoiceSource(
    string FormatLabel,
    string Syntax,
    string? SpecificationId,
    string? TypeCode,
    bool FromPdf,
    IReadOnlyList<AttachmentView> EmbeddedFiles);

/// <summary>Was UBL und CII beim Lesen gemeinsam haben.</summary>
internal static partial class InvoiceMapping
{
    /// <summary>Alle in der Rechnung eingebetteten Dateien in der Reihenfolge des Dokuments – ihre Stelle ist der Index des Anhangs.</summary>
    public static List<XElement> BinaryObjects(XElement root) =>
        root.Descendants().Where(e => e.Name.LocalName is "EmbeddedDocumentBinaryObject" or "AttachmentBinaryObject").ToList();

    /// <summary>Kennung des Dokuments, zu dem der Inhalt gehört – als Name, wenn die Rechnung keinen Dateinamen nennt.</summary>
    public static string? DocumentId(XElement binary) => XmlValues.Clean(
        binary.Ancestors().Take(2).SelectMany(e => e.Elements()).FirstOrDefault(e => e.Name.LocalName is "ID" or "IssuerAssignedID")?.Value);

    public static AttachmentView Attachment(XmlValues values, List<XElement> binaryObjects, XElement? binary, string? id, string? description,
        string? uri)
    {
        var name = XmlValues.Attribute(binary, "filename");
        var mimeType = XmlValues.Attribute(binary, "mimeCode");
        values.Skip(binary);
        return new AttachmentView(binary is null ? -1 : binaryObjects.IndexOf(binary), id, description, name, mimeType,
            binary is null ? null : DecodedSize(binary.Value), uri, EmbeddedInPdf: false);
    }

    /// <summary>
    /// Anhänge an ungewohnter Stelle, etwa an einer Position (Factur-X Extended): Auch sie sollen sich öffnen lassen.
    /// </summary>
    public static IReadOnlyList<AttachmentView> Complete(XmlValues values, List<XElement> binaryObjects, List<AttachmentView> found,
        InvoiceSource source)
    {
        var listed = found.Select(a => a.Index).ToHashSet();
        for (var i = 0; i < binaryObjects.Count; i++)
        {
            if (!listed.Contains(i))
            {
                found.Add(Attachment(values, binaryObjects, binaryObjects[i], DocumentId(binaryObjects[i]), null, null));
            }
        }

        // Dateien aus dem PDF stehen hinter denen aus dem XML – außer das XML verweist selbst auf sie: Dann ist beides ein Anhang.
        var embedded = source.EmbeddedFiles.Select(f => f with { Index = binaryObjects.Count + f.Index }).ToList();
        for (var i = 0; i < found.Count; i++)
        {
            if (EmbeddedFile(found[i].ExternalUri, embedded) is { } file)
            {
                embedded.Remove(file);
                found[i] = file with { Id = found[i].Id, Description = found[i].Description };
            }
        }

        found.AddRange(embedded);
        return found;
    }

    /// <summary>Die Datei im PDF, auf die ein Verweis wie „#ef=Aufmass.png“ zeigt; Sonderzeichen können darin verschlüsselt sein.</summary>
    private static AttachmentView? EmbeddedFile(string? uri, List<AttachmentView> embedded)
    {
        if (uri?.StartsWith(CiiInvoiceWriter.EmbeddedFilePrefix, StringComparison.OrdinalIgnoreCase) != true)
        {
            return null;
        }

        var name = uri[CiiInvoiceWriter.EmbeddedFilePrefix.Length..];
        return embedded.FirstOrDefault(f => string.Equals(f.FileName, name, StringComparison.OrdinalIgnoreCase))
               ?? embedded.FirstOrDefault(f => string.Equals(f.FileName, Uri.UnescapeDataString(name), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>In UBL steht das Thema eines Hinweises vorn im Text: <c>#AAC#Text</c>.</summary>
    public static string Note(string text, string? subjectCode)
    {
        if (subjectCode is null && NoteWithSubject().Match(text) is { Success: true } match)
        {
            (subjectCode, text) = (match.Groups[1].Value, match.Groups[2].Value.Trim());
        }

        return CodeLabels.NoteSubject(subjectCode) is { } subject ? $"{subject}: {text}" : text;
    }

    /// <summary>
    /// Skonto und Verzugszinsen stehen in der XRechnung als <c>#SKONTO#TAGE=14#PROZENT=2.00#</c> mitten im Freitext der
    /// Zahlungsbedingungen (BT-20). Sie werden herausgelöst, der übrige Text bleibt, wie er ist.
    /// </summary>
    public static (List<string> Texts, List<DiscountTermView> Discounts) PaymentTerms(IEnumerable<string> terms)
    {
        var texts = new List<string>();
        var discounts = new List<DiscountTermView>();
        foreach (var term in terms)
        {
            var rest = DiscountTerm().Replace(term, match =>
            {
                if (!int.TryParse(match.Groups["days"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var days)
                    || Parse(match.Groups["percent"].Value) is not { } percent)
                {
                    return match.Value;
                }

                discounts.Add(new DiscountTermView(days, percent, Parse(match.Groups["base"].Value), match.Groups["kind"].Value == "VERZUG"));
                return "";
            });
            if (XmlValues.Clean(rest) is { } text)
            {
                texts.Add(text);
            }
        }

        return (texts, discounts);

        static decimal? Parse(string text) =>
            decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
                ? value
                : null;
    }

    /// <summary>Was die Ansicht nicht unterbringt, kommt ans Ende – erst nachdem alle Felder gelesen sind.</summary>
    public static InvoiceView WithLeftovers(InvoiceView view, XmlValues values, XElement root)
    {
        if ((view.Number ?? view.Seller.Name) is null && view.IssueDate is null && view.Totals.DuePayable is null && view.Totals.GrandTotal is null)
        {
            throw new EInvoiceReadException("Die Datei enthält keine lesbare Rechnung: Nummer, Datum, Rechnungssteller und Beträge fehlen.");
        }

        var (others, omitted) = values.Rest(root);
        return view with { UnreadableValues = values.Unreadable, OtherValues = others, OmittedOtherValues = omitted };
    }

    public static IdentifierView? Identifier(XElement? element, XmlValues values) =>
        values.Text(element) is { } value ? new IdentifierView(value, CodeLabels.IdentifierScheme(XmlValues.Attribute(element, "schemeID"))) : null;

    /// <summary>Kennung mit ihrem Verzeichnis in Klammern, zum Beispiel „4012345001235 (GTIN)“.</summary>
    public static string? WithScheme(XElement? element, XmlValues values) =>
        Identifier(element, values) is { } identifier
            ? identifier.SchemeLabel is null ? identifier.Value : $"{identifier.Value} ({identifier.SchemeLabel})"
            : null;

    /// <summary>„Text (Kürzel)“ – oder nur das, was da ist.</summary>
    public static string? Join(string? text, string? code) =>
        text is null ? code : code is null || code == text ? text : $"{text} ({code})";

    public static bool IsLeitwegId(string? reference) => reference is not null && LeitwegId().IsMatch(reference);

    public static bool IsTrue(string? indicator) => indicator is "true" or "1";

    /// <summary>Fügt nur hinzu, was in der Rechnung steht.</summary>
    public static void Add(this List<(string Label, string Value)> details, string label, string? value)
    {
        if (value is not null)
        {
            details.Add((label, value));
        }
    }

    public static bool HasContent(PartyView party) =>
        (party.Name ?? party.TradingName ?? party.Street ?? party.PostalCode ?? party.City ?? party.Region ?? party.CountryCode
            ?? party.LegalRegistration?.Value ?? party.LegalInformation ?? party.ContactName ?? party.ContactPhone ?? party.ContactEmail
            ?? party.ElectronicAddress) is not null
        || party.AdditionalLines.Count + party.Identifiers.Count + party.VatIds.Count + party.TaxNumbers.Count > 0;

    private static long DecodedSize(string base64)
    {
        long characters = 0;
        var padding = 0;
        foreach (var character in base64)
        {
            if (character == '=')
            {
                padding++;
            }

            if (!char.IsWhiteSpace(character))
            {
                characters++;
            }
        }

        return Math.Max(0, characters / 4 * 3 - padding);
    }

    [GeneratedRegex(@"^#([A-Z]{3})#(.*)$", RegexOptions.Singleline)]
    private static partial Regex NoteWithSubject();

    [GeneratedRegex(@"#(?<kind>SKONTO|VERZUG)#TAGE=(?<days>\d{1,4})#PROZENT=(?<percent>\d{1,3}\.\d{2})#(?:BASISBETRAG=(?<base>-?\d{1,15}\.\d{2})#)?",
        RegexOptions.ExplicitCapture)]
    private static partial Regex DiscountTerm();

    // Leitweg-ID: Grobadressierung (2–12 Ziffern), optional Feinadressierung, zweistellige Prüfziffer.
    [GeneratedRegex(@"^\d{2,12}(-[A-Za-z0-9]{1,30})?-\d{2}$")]
    private static partial Regex LeitwegId();
}
