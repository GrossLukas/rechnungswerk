using System.Globalization;
using System.Text.RegularExpressions;

namespace RechnungsWerk.Core.Formatting;

/// <summary>Einheitliche deutsche Schreibweise für Beträge, Mengen und Datumsangaben.</summary>
public static partial class GermanFormat
{
    public static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("de-DE");

    /// <summary>Geschütztes Leerzeichen: Zahl und Einheit bleiben in einer Zeile.</summary>
    private const string Gap = "\u00A0";

    public static string Money(decimal amount, string? currency = "EUR") => amount.ToString("#,##0.00", Culture) + Gap + Symbol(currency);

    public static string Money(decimal? amount, string? currency = "EUR") =>
        amount is null ? "" : Money(amount.Value, currency);

    /// <summary>Menge ohne überflüssige Nachkommastellen: 2 statt 2,0000, aber 1,5.</summary>
    public static string Quantity(decimal quantity) => quantity.ToString("#,##0.##########", Culture);

    /// <summary>
    /// Preis mit mindestens zwei Nachkommastellen, sonst wie angegeben. Empfangene Rechnungen nennen etwa Strompreise mit
    /// sechs Stellen – gerundet ginge Menge mal Preis nicht mehr auf.
    /// </summary>
    public static string UnitPrice(decimal price, string? currency = "EUR") =>
        price.ToString("#,##0.00########", Culture) + Gap + Symbol(currency);

    public static string Percent(decimal rate) => rate.ToString("0.##", Culture) + Gap + "%";

    public static string Date(DateOnly date) => date.ToString("dd.MM.yyyy", Culture);

    public static string Date(DateOnly? date) => date is null ? "" : Date(date.Value);

    /// <summary>Zeitraum; fehlt eine Grenze, sagt der Text das, statt vor oder hinter dem Strich eine Lücke zu lassen.</summary>
    public static string Period(DateOnly? start, DateOnly? end) => (start, end) switch
    {
        ({ } from, { } to) => from == to ? Date(from) : $"{Date(from)} – {Date(to)}",
        ({ } from, null) => $"ab {Date(from)}",
        (null, { } to) => $"bis {Date(to)}",
        _ => "",
    };

    private static string Symbol(string? currency) => currency is null or "" or "EUR" ? "€" : currency;

    /// <summary>
    /// Liest eine Zahl in deutscher Schreibweise: Komma als Dezimaltrenner, Punkte nur als Tausendertrenner in
    /// Dreiergruppen. „1.500“ ist 1500; „1.5“ ist nicht eindeutig und wird abgelehnt.
    /// </summary>
    public static bool TryParseDecimal(string? text, out decimal value)
    {
        value = 0m;
        var trimmed = text?.Trim();
        return !string.IsNullOrEmpty(trimmed) && GermanNumber().IsMatch(trimmed)
               && decimal.TryParse(trimmed, NumberStyles.AllowLeadingSign | NumberStyles.AllowThousands | NumberStyles.AllowDecimalPoint,
                   Culture, out value);
    }

    [GeneratedRegex(@"^-?(\d{1,3}(\.\d{3})+|\d*)(,\d+)?$")]
    private static partial Regex GermanNumber();

    /// <summary>IBAN in Vierergruppen, wie sie auf Papier gut lesbar ist.</summary>
    public static string Iban(string? iban)
    {
        if (string.IsNullOrWhiteSpace(iban))
        {
            return "";
        }

        var compact = iban.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();
        return string.Join(' ', compact.Chunk(4).Select(c => new string(c)));
    }
}
