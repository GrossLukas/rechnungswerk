using System.Globalization;
using RechnungsWerk.Core.Formatting;

namespace RechnungsWerk.Core.Archive;

/// <summary>
/// CSV, wie es Excel und LibreOffice in Deutschland ohne Nachfragen öffnen: Semikolon als Trenner, Komma als
/// Dezimalzeichen, Datum als TT.MM.JJJJ. Die Datei selbst wird als UTF-8 mit BOM geschrieben.
/// </summary>
public static class Csv
{
    public const char Separator = ';';

    public static string Line(params string?[] fields) => string.Join(Separator, fields.Select(Quote));

    /// <summary>
    /// Freitext aus fremden Dateien. Tabellenprogramme führen Zellen, die mit =, +, - oder @ beginnen, als Formel aus;
    /// ein Hochkomma davor macht daraus Text.
    /// </summary>
    public static string Text(string? value)
    {
        var text = (value ?? "").Replace("\r\n", " ", StringComparison.Ordinal).Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ');
        return text.TrimStart() is ['=' or '+' or '-' or '@', ..] ? "'" + text : text;
    }

    public static string Number(decimal? value) => value?.ToString("0.00", GermanFormat.Culture) ?? "";

    public static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    public static string Date(DateOnly? value) => value is { } date ? GermanFormat.Date(date) : "";

    public static string Timestamp(DateTime? utc) =>
        utc is { } time ? DateTime.SpecifyKind(time, DateTimeKind.Utc).ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture) : "";

    private static string Quote(string? field)
    {
        var value = field ?? "";
        return value.AsSpan().IndexOfAny([Separator, '"', '\r', '\n']) >= 0 || value.StartsWith(' ') || value.EndsWith(' ')
            ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : value;
    }
}
