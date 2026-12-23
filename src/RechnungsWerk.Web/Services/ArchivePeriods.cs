using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;

namespace RechnungsWerk.Web.Services;

/// <summary>
/// Belege nach dem Tag auswählen, unter dem sie einsortiert sind (<see cref="ArchiveDocument.FiledUnder"/>) – hier als
/// Abfrage, damit Liste, Export und die Auswahl der Jahre dasselbe meinen.
/// </summary>
internal static class ArchivePeriods
{
    /// <param name="documents">Die Belege.</param>
    /// <param name="from">Erster Tag; ohne Angabe ab Beginn.</param>
    /// <param name="to">Letzter Tag; ohne Angabe bis heute.</param>
    public static IQueryable<ArchiveDocument> Between(IQueryable<ArchiveDocument> documents, DateOnly? from, DateOnly? to)
    {
        if (from is { } first)
        {
            var start = Display.StartOfGermanDay(first);
            documents = documents.Where(d =>
                d.InvoiceDate != null && d.InvoiceDate.Value.Year >= ArchiveDocument.EarliestInvoiceYear && d.InvoiceDate.Value.Year <= d.ArchivedAt.Year + 1
                    ? d.InvoiceDate >= first
                    : d.ArchivedAt >= start);
        }

        if (to is { } last && last < DateOnly.MaxValue)
        {
            var end = Display.StartOfGermanDay(last.AddDays(1));
            documents = documents.Where(d =>
                d.InvoiceDate != null && d.InvoiceDate.Value.Year >= ArchiveDocument.EarliestInvoiceYear && d.InvoiceDate.Value.Year <= d.ArchivedAt.Year + 1
                    ? d.InvoiceDate <= last
                    : d.ArchivedAt < end);
        }

        return documents;
    }

    /// <summary>Jahre, unter denen wirklich Belege einsortiert sind – das jüngste zuerst.</summary>
    public static async Task<IReadOnlyList<int>> YearsAsync(IQueryable<ArchiveDocument> documents, CancellationToken cancellationToken)
    {
        var years = (await documents
            .Where(d => d.InvoiceDate != null && d.InvoiceDate.Value.Year >= ArchiveDocument.EarliestInvoiceYear && d.InvoiceDate.Value.Year <= d.ArchivedAt.Year + 1)
            .Select(d => d.InvoiceDate!.Value.Year).Distinct().ToListAsync(cancellationToken)).ToHashSet();

        // Gespeichert ist UTC: Die letzte Stunde eines Jahres gehört in Deutschland schon zum nächsten. Der erste und der
        // letzte Beleg jedes UTC-Jahres sagen, welche der beiden es gibt.
        var archived = await documents
            .Where(d => d.InvoiceDate == null || d.InvoiceDate.Value.Year < ArchiveDocument.EarliestInvoiceYear || d.InvoiceDate.Value.Year > d.ArchivedAt.Year + 1)
            .GroupBy(d => d.ArchivedAt.Year)
            .Select(year => new { First = year.Min(d => d.ArchivedAt), Last = year.Max(d => d.ArchivedAt) })
            .ToListAsync(cancellationToken);
        foreach (var year in archived)
        {
            years.Add(Display.ToGermanTime(year.First).Year);
            years.Add(Display.ToGermanTime(year.Last).Year);
        }

        return years.OrderDescending().ToList();
    }
}
