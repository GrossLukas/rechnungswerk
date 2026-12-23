using System.Globalization;
using RechnungsWerk.Web.Services;

namespace RechnungsWerk.Web.Components.Pages.Archive;

public static class ArchiveFilterExtensions
{
    public static string Label(this ArchiveFilter filter) => filter switch
    {
        ArchiveFilter.All => "Alle",
        ArchiveFilter.LacksDetails => "Angaben fehlen",
        ArchiveFilter.Open => "Nicht gebucht",
        ArchiveFilter.Booked => "Gebucht",
        ArchiveFilter.Voided => "Irrtümlich",
        ArchiveFilter.Expired => "Frist abgelaufen",
        _ => throw new ArgumentOutOfRangeException(nameof(filter)),
    };
}

/// <summary>
/// Suche und Auswahl der Belegliste, wie sie in der Adresse stehen (<c>/archiv?status=offen&amp;q=telekom&amp;jahr=2026</c>).
/// Die Belegseite reicht sie weiter: „Zurück“ führt in dieselbe Auswahl, „Nächster“ zum nächsten Beleg daraus.
/// </summary>
public sealed record ArchiveListState(string Search, ArchiveFilter Filter, int? Year)
{
    public static readonly ArchiveListState Empty = new("", ArchiveFilter.All, null);

    public static ArchiveListState Parse(string? q, string? status, int? jahr) => new(
        (q ?? "").Trim() is { Length: <= 200 } search ? search : "",
        status?.ToLowerInvariant() switch
        {
            "angaben" => ArchiveFilter.LacksDetails,
            "offen" => ArchiveFilter.Open,
            "gebucht" => ArchiveFilter.Booked,
            "irrtuemlich" => ArchiveFilter.Voided,
            "abgelaufen" => ArchiveFilter.Expired,
            _ => ArchiveFilter.All,
        },
        jahr is >= 1900 and <= 2200 ? jahr : null);

    public bool IsEmpty => Search.Length == 0 && Filter == ArchiveFilter.All && Year is null;

    public ArchiveQuery ToQuery(int take = ArchiveService.PageSize) => new(Search, Filter, Year, take);

    /// <summary>
    /// Überschrift auf Papier: Dort fehlen Seitentitel, Suche und Auswahl – und das „Mehr anzeigen“: Ein Ausschnitt muss
    /// deshalb als solcher zu erkennen sein.
    /// </summary>
    public string PrintTitle(int shown, int total, DateOnly today) => string.Join(" · ", new[]
    {
        "Archiv",
        shown < total ? $"die neuesten {shown} von {total} Belegen" : ArchiveDisplay.Count(total, "Beleg", "Belege"),
        Filter == ArchiveFilter.All ? null : Filter.Label(),
        Year?.ToString(CultureInfo.InvariantCulture),
        Search.Length > 0 ? $"Suche „{Search}“" : null,
        $"Stand {Core.Formatting.GermanFormat.Date(today)}",
    }.OfType<string>());

    /// <summary>Anhang für Adressen: leer oder „?status=…&amp;q=…&amp;jahr=…“.</summary>
    public string ToQueryString()
    {
        var parts = new List<string>();
        if (Filter != ArchiveFilter.All)
        {
            parts.Add("status=" + Filter switch
            {
                ArchiveFilter.LacksDetails => "angaben",
                ArchiveFilter.Open => "offen",
                ArchiveFilter.Booked => "gebucht",
                ArchiveFilter.Voided => "irrtuemlich",
                _ => "abgelaufen",
            });
        }

        if (Search.Length > 0)
        {
            parts.Add("q=" + Uri.EscapeDataString(Search));
        }

        if (Year is { } year)
        {
            parts.Add("jahr=" + year.ToString(CultureInfo.InvariantCulture));
        }

        return parts.Count == 0 ? "" : "?" + string.Join('&', parts);
    }
}

/// <summary>Kleine Anzeigehelfer der Archivseiten.</summary>
public static class ArchiveDisplay
{
    public static string FileSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} Byte",
        < 1024 * 1024 => $"{(bytes / 1024d).ToString("0.#", Core.Formatting.GermanFormat.Culture)} KB",
        _ => $"{(bytes / 1024d / 1024d).ToString("0.#", Core.Formatting.GermanFormat.Culture)} MB",
    };

    public static string Count(int count, string one, string many) => count == 1 ? $"1 {one}" : $"{count} {many}";
}
