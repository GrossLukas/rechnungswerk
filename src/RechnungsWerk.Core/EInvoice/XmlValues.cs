using System.Globalization;
using System.Xml.Linq;

namespace RechnungsWerk.Core.EInvoice;

/// <summary>Wege durch das Rechnungs-XML nach dem Namen der Elemente, ohne auf Namensräume angewiesen zu sein.</summary>
internal static class XmlNavigation
{
    /// <summary>Das erste Element am Ende dieses Weges; an jeder Gabelung zählt der erste Treffer, der weiterführt.</summary>
    public static XElement? At(this XElement? parent, params ReadOnlySpan<string> path)
    {
        if (parent is null || path.Length == 0)
        {
            return parent;
        }

        foreach (var child in parent.Elements())
        {
            if (child.Name.LocalName == path[0] && child.At(path[1..]) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    public static IEnumerable<XElement> All(this XElement? parent, string name) =>
        parent?.Elements().Where(e => e.Name.LocalName == name) ?? [];

    public static IEnumerable<XElement> All(this IEnumerable<XElement> parents, string name) => parents.SelectMany(p => p.All(name));
}

/// <summary>
/// Liest Werte und merkt sich, welche schon gelesen wurden. Was am Ende übrig ist, zeigt die Ansicht als „weitere
/// Angaben“ – so fällt nichts unter den Tisch, auch keine Erweiterung, die dieses Programm nicht kennt.
/// </summary>
internal sealed class XmlValues
{
    /// <summary>So viele weitere Angaben zeigt die Ansicht höchstens; eine Rechnung hat selten mehr als ein Dutzend.</summary>
    private const int MaxOtherValues = 500;

    private const int MaxValueLength = 1000;

    /// <summary>
    /// Reine Technik ohne Aussage für den Leser: Steuerart „VAT“, Vorzeichen eines Zu- oder Abschlags (steht als eigene
    /// Zeile da) und Kennungen der Formatversion.
    /// </summary>
    private static readonly HashSet<string> TechnicalElements = new(StringComparer.Ordinal)
    {
        "ChargeIndicator", "Indicator", "UBLVersionID", "ProfileID", "CustomizationID", "BusinessProcessSpecifiedDocumentContextParameter",
        "GuidelineSpecifiedDocumentContextParameter", "TaxScheme", "EmbeddedDocumentBinaryObject", "AttachmentBinaryObject",
    };

    private readonly HashSet<XElement> taken = [];
    private readonly List<ExtraValueView> unreadable = [];

    public IReadOnlyList<ExtraValueView> Unreadable => unreadable;

    public string? Text(XElement? element)
    {
        if (element is null)
        {
            return null;
        }

        taken.Add(element);
        return Clean(element.Value);
    }

    public string? Text(XElement? parent, params ReadOnlySpan<string> path) => Text(parent.At(path));

    /// <summary>Attribute zählen nicht zu den „weiteren Angaben“ – sie gehören immer zu einem Wert.</summary>
    public static string? Attribute(XElement? element, string name) => Clean(element?.Attribute(name)?.Value);

    public decimal? Number(XElement? element)
    {
        if (Text(element) is not { } text)
        {
            return null;
        }

        if (decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
        {
            return number;
        }

        unreadable.Add(new ExtraValueView(Label(element!), text));
        return null;
    }

    public decimal? Number(XElement? parent, params ReadOnlySpan<string> path) => Number(parent.At(path));

    /// <summary>Liest <c>2026-12-31</c> (UBL), <c>20261231</c> (CII) und Zeitpunkte wie <c>2026-12-31T00:00:00</c>.</summary>
    public DateOnly? Date(XElement? element)
    {
        // In CII steckt das Datum eine Ebene tiefer: IssueDateTime/DateTimeString oder TaxPointDate/DateString.
        var leaf = element is { HasElements: true } ? element.Elements().First() : element;
        if (Text(leaf) is not { } text)
        {
            return null;
        }

        var day = text.Length > 10 && text[4] == '-' ? text[..10] : text;
        if (DateOnly.TryParseExact(day, ["yyyy-MM-dd", "yyyyMMdd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return date;
        }

        unreadable.Add(new ExtraValueView(Label(leaf!), text));
        return null;
    }

    public DateOnly? Date(XElement? parent, params ReadOnlySpan<string> path) => Date(parent.At(path));

    /// <summary>Kennzeichnet einen Wert als berücksichtigt, ohne ihn zu zeigen – etwa einen Code, der die Bezeichnung bestimmt.</summary>
    public void Skip(XElement? element)
    {
        if (element is not null)
        {
            taken.Add(element);
        }
    }

    /// <summary>Alle Werte, die bisher niemand gelesen hat, mit dem Weg dorthin als Bezeichnung.</summary>
    public (IReadOnlyList<ExtraValueView> Values, int Omitted) Rest(XElement root)
    {
        var values = new List<ExtraValueView>();
        var omitted = 0;
        foreach (var element in root.Descendants())
        {
            if (element.HasElements || taken.Contains(element) || IsTechnical(element, root) || Clean(element.Value) is not { } text)
            {
                continue;
            }

            if (values.Count < MaxOtherValues)
            {
                values.Add(new ExtraValueView(Label(element), text.Length > MaxValueLength ? text[..MaxValueLength] + " …" : text));
            }
            else
            {
                omitted++;
            }
        }

        return (values, omitted);
    }

    /// <summary>Mehrzeilige Texte behalten ihre Zeilen, aber ohne Einrückung aus dem XML.</summary>
    public static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Contains('\n', StringComparison.Ordinal)
            ? string.Join('\n', value.Replace("\r", "", StringComparison.Ordinal).Split('\n').Select(line => line.Trim())).Trim()
            : value.Trim();
    }

    private static bool IsTechnical(XElement element, XElement root)
    {
        for (var current = element; current is not null && current != root; current = current.Parent)
        {
            if (TechnicalElements.Contains(current.Name.LocalName))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Zum Beispiel „ShipFromTradeParty › PostalTradeAddress › CityName“: die letzten drei Ebenen reichen zum Wiederfinden.</summary>
    private static string Label(XElement element) =>
        string.Join(" › ", element.AncestorsAndSelf().Take(3).Where(e => e.Parent is not null).Reverse().Select(e => e.Name.LocalName));
}
