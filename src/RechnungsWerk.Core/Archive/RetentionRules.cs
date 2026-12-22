namespace RechnungsWerk.Core.Archive;

/// <summary>
/// Aufbewahrungsfrist eines Belegs. Rechnungen sind acht Jahre ab dem Ende des Jahres aufzubewahren, in dem sie
/// ausgestellt wurden (§ 14b UStG); voreingestellt sind zehn Jahre.
/// </summary>
public static class RetentionRules
{
    public const int MinYears = 8;
    public const int MaxYears = 30;
    public const int DefaultYears = 10;

    /// <summary>
    /// Ende der Frist: der 31.12. des Basisjahres plus Aufbewahrungsjahre. Das Basisjahr ist das spätere aus dem Jahr des
    /// Archivierens und dem Rechnungsjahr – die Frist kann damit zu lang sein (eine alte Rechnung, erst heute abgelegt),
    /// aber nie zu kurz: Weder ein Tippfehler im Datum einer Lieferantendatei noch ein von Hand eingetragenes altes Datum
    /// macht einen Beleg vorzeitig löschbar. Ein Rechnungsdatum, das mehr als ein Jahr in der Zukunft liegt, zählt nicht –
    /// eine Datei mit dem Jahr 9000 bliebe sonst für immer unlöschbar.
    /// </summary>
    public static DateOnly RetainUntil(DateOnly archivedOn, DateOnly? invoiceDate, int years)
    {
        years = Math.Clamp(years, MinYears, MaxYears);
        return new DateOnly(BaseYear(archivedOn, invoiceDate) + years, 12, 31);
    }

    /// <summary>
    /// Das Jahr, ab dem die Frist zählt: das Jahr des Archivierens – oder das Rechnungsjahr, wenn es das Folgejahr ist.
    /// Ein Rechnungsdatum weiter in der Zukunft zählt nicht (siehe <see cref="RetainUntil"/>).
    /// </summary>
    public static int BaseYear(DateOnly archivedOn, DateOnly? invoiceDate)
    {
        var invoiceYear = invoiceDate is { } date && date.Year <= archivedOn.Year + 1 ? date.Year : 0;
        return Math.Max(archivedOn.Year, invoiceYear);
    }

    /// <summary>Abgelaufen ist die Frist erst am Tag nach ihrem letzten Tag.</summary>
    public static bool IsExpired(DateOnly retainUntil, DateOnly today) => today > retainUntil;
}
