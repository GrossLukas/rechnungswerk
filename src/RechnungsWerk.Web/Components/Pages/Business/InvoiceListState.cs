using RechnungsWerk.Core.Formatting;
using RechnungsWerk.Web.Services;

namespace RechnungsWerk.Web.Components.Pages.Business;

public enum InvoiceFilter
{
    All,
    Drafts,

    /// <summary>Noch nicht bezahlt, auch überfällige.</summary>
    Unpaid,

    Overdue,
    Paid,
    Cancelled,
}

public static class InvoiceFilterExtensions
{
    public static string Label(this InvoiceFilter filter) => filter switch
    {
        InvoiceFilter.All => "Alle",
        InvoiceFilter.Drafts => "Entwürfe",
        InvoiceFilter.Unpaid => "Offen",
        InvoiceFilter.Overdue => "Überfällig",
        InvoiceFilter.Paid => "Bezahlt",
        InvoiceFilter.Cancelled => "Storniert",
        _ => throw new ArgumentOutOfRangeException(nameof(filter)),
    };
}

/// <summary>
/// Suche und Auswahl der Rechnungsliste, wie sie in der Adresse stehen (<c>/rechnungen?status=offen&amp;q=huber</c>):
/// „Zurück“ von einer Rechnung führt wieder in dieselbe Auswahl.
/// </summary>
public sealed record InvoiceListState(string Search, InvoiceFilter Filter)
{
    private static readonly Dictionary<string, InvoiceFilter> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["entwurf"] = InvoiceFilter.Drafts,
        ["offen"] = InvoiceFilter.Unpaid,
        ["ueberfaellig"] = InvoiceFilter.Overdue,
        ["bezahlt"] = InvoiceFilter.Paid,
        ["storniert"] = InvoiceFilter.Cancelled,
    };

    public static InvoiceListState Parse(string? q, string? status) => new(
        (q ?? "").Trim() is { Length: <= 200 } search ? search : "",
        status is not null && Names.TryGetValue(status, out var filter) ? filter : InvoiceFilter.All);

    public IEnumerable<InvoiceRow> Apply(IEnumerable<InvoiceRow> rows)
    {
        var words = SearchWord.Split(Search);
        return rows.Where(row => Matches(row.State) && SearchWord.AllIn(words, row.Invoice.Number, row.Invoice.CustomerName));
    }

    /// <summary>Anhang für Adressen: leer oder „?status=…&amp;q=…“.</summary>
    public string ToQueryString()
    {
        var parts = new List<string>();
        if (Filter != InvoiceFilter.All)
        {
            parts.Add("status=" + Names.First(n => n.Value == Filter).Key);
        }

        if (Search.Trim().Length > 0)
        {
            parts.Add("q=" + Uri.EscapeDataString(Search.Trim()));
        }

        return parts.Count == 0 ? "" : "?" + string.Join('&', parts);
    }

    /// <summary>Überschrift auf Papier: Dort fehlen Seitentitel, Suche und Auswahl.</summary>
    public string PrintTitle(int count, DateOnly today) => string.Join(" · ", new[]
    {
        count == 1 ? "1 Rechnung" : $"{count} Rechnungen",
        Filter == InvoiceFilter.All ? null : Filter.Label(),
        Search.Trim() is { Length: > 0 } search ? $"Suche „{search}“" : null,
        $"Stand {GermanFormat.Date(today)}",
    }.OfType<string>());

    private bool Matches(InvoiceState state) => Filter switch
    {
        InvoiceFilter.Drafts => state == InvoiceState.Draft,
        InvoiceFilter.Unpaid => state is InvoiceState.Open or InvoiceState.Overdue,
        InvoiceFilter.Overdue => state == InvoiceState.Overdue,
        InvoiceFilter.Paid => state == InvoiceState.Paid,
        InvoiceFilter.Cancelled => state == InvoiceState.Cancelled,
        _ => true,
    };
}
