using System.Globalization;
using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Web.Data;

namespace RechnungsWerk.Web.Services;

/// <summary>Warum die nächste Rechnungsnummer erst geprüft werden sollte.</summary>
/// <param name="Next">Die Nummer, die als Nächstes vergeben würde.</param>
/// <param name="Highest">Bis hierhin gibt es schon eigene Rechnungen. Ohne Angabe geht es um eine eingespielte Sicherung.</param>
public sealed record NumberCheck(string Next, string? Highest);

/// <summary>
/// Der Nummernkreis aus Vorsatz und Zähler. Jede Nummer gibt es nur einmal (§ 14 Abs. 4 Nr. 4 UStG) – auch nicht ein zweites
/// Mal neben einer eigenen Rechnung aus einem früheren Programm, die im Archiv liegt.
/// </summary>
internal static class InvoiceNumbers
{
    /// <param name="ArchivedAt">Bei Rechnungen aus einem anderen Programm: seit wann sie im Archiv liegen.</param>
    /// <param name="IsCertain">Die Nummer steht in der Rechnung oder ist eingetragen; sonst nur im Dateinamen.</param>
    private sealed record Used(string Number, int Counter, DateTime? ArchivedAt, bool IsCertain);

    /// <summary>Gibt es die nächste Nummer schon? Dann kommt zurück, ab welchem Zähler wieder alle frei sind.</summary>
    public static async Task<int?> FreeInsteadAsync(AppDbContext db, CompanyProfile profile, int year, CancellationToken cancellationToken)
    {
        var next = Next(profile, year);
        var used = await UsedAsync(db, profile.InvoiceNumberPrefix, year, cancellationToken);
        return used.Any(u => u.IsCertain && u.Number == next) ? used.Max(u => u.Counter) + 1 : null;
    }

    /// <summary>Warum sich gerade keine neue Rechnung anlegen lässt, oder <c>null</c>.</summary>
    public static async Task<string?> ProblemAsync(AppDbContext db, CompanyProfile profile, int year, CancellationToken cancellationToken) =>
        await FreeInsteadAsync(db, profile, year, cancellationToken) is { } free
            ? $"Die Rechnungsnummer {Next(profile, year)} gibt es schon. Stell unter Einstellungen → Firma die nächste Nummer auf {free}."
            : null;

    /// <summary>
    /// Könnte die nächste Nummer ein zweites Mal vergeben werden? Das droht, wenn im Archiv eigene Rechnungen aus einem anderen
    /// Programm liegen, und nach dem Einspielen einer Sicherung, in der spätere Rechnungen fehlen. Der Hinweis ist erledigt,
    /// sobald seitdem jemand eine Rechnung geschrieben oder das Firmenprofil gespeichert hat – außer es gibt die Nummer
    /// wirklich schon: Dann ließe sich die Rechnung nicht speichern, und das soll niemand erst nach dem Ausfüllen erfahren.
    /// </summary>
    public static async Task<NumberCheck?> CheckAsync(AppDbContext db, CompanyProfile profile, int year, CancellationToken cancellationToken)
    {
        var next = Next(profile, year);
        var used = await UsedAsync(db, profile.InvoiceNumberPrefix, year, cancellationToken);
        var laterSince = used.Where(u => u.Counter >= profile.NextInvoiceNumber).Max(u => u.ArchivedAt);
        if (used.Any(u => u.IsCertain && u.Number == next)
            || (laterSince is { } since && !await IsSettledAsync(db, profile, since, cancellationToken)))
        {
            return new NumberCheck(next, used.MaxBy(u => u.Counter)!.Number);
        }

        var restoredAt = await db.ArchiveJournal.AsNoTracking().Where(e => e.Action == ArchiveAction.DataRestored)
            .OrderByDescending(e => e.Sequence).Select(e => (DateTime?)e.At).FirstOrDefaultAsync(cancellationToken);
        return restoredAt is { } at && !await IsSettledAsync(db, profile, at, cancellationToken) ? new NumberCheck(next, Highest: null) : null;
    }

    private static string Next(CompanyProfile profile, int year) =>
        InvoiceService.FormatNumber(profile.InvoiceNumberPrefix, profile.NextInvoiceNumber, year);

    private static async Task<bool> IsSettledAsync(AppDbContext db, CompanyProfile profile, DateTime since, CancellationToken cancellationToken) =>
        profile.UpdatedAt > since || await db.Invoices.AsNoTracking().AnyAsync(i => i.CreatedAt > since, cancellationToken);

    /// <summary>Alle Nummern mit diesem Vorsatz, auf die nur noch Ziffern folgen; andere kann der Zähler nie treffen.</summary>
    private static async Task<List<Used>> UsedAsync(AppDbContext db, string? prefix, int year, CancellationToken cancellationToken)
    {
        var start = InvoiceService.FormatPrefix(prefix, year);
        var used = new List<Used>();
        void Add(string number, DateTime? archivedAt, bool isCertain)
        {
            if (number.StartsWith(start, StringComparison.Ordinal)
                && int.TryParse(number.AsSpan(start.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var counter)
                && counter <= CompanyForm.MaxInvoiceNumber)
            {
                used.Add(new Used(number, counter, archivedAt, isCertain));
            }
        }

        foreach (var number in await db.Invoices.AsNoTracking().Where(i => i.Number.StartsWith(start)).Select(i => i.Number).ToListAsync(cancellationToken))
        {
            Add(number, archivedAt: null, isCertain: true);
        }

        var archived = await db.ArchiveDocuments.AsNoTracking()
            .Where(d => d.Direction == ArchiveDirection.Outgoing && d.Source != ArchiveSource.Dispatch && d.VoidedAt == null
                && (d.InvoiceNumber == null ? d.OriginalFileName.Contains(start) : d.InvoiceNumber.StartsWith(start)))
            .Select(d => new { d.InvoiceNumber, d.OriginalFileName, d.ArchivedAt }).ToListAsync(cancellationToken);
        foreach (var document in archived)
        {
            if ((document.InvoiceNumber ?? InFileName(document.OriginalFileName, start)) is { } number)
            {
                Add(number, document.ArchivedAt, isCertain: document.InvoiceNumber is not null);
            }
        }

        return used;
    }

    /// <summary>
    /// Bei einem einfachen PDF steht die Nummer oft nur im Dateinamen. Unter drei Ziffern wäre es eher der Monat eines Datums, und
    /// ohne Vorsatz passte jede Zahl.
    /// </summary>
    private static string? InFileName(string fileName, string start)
    {
        var at = start.All(char.IsAsciiDigit) ? -1 : fileName.IndexOf(start, StringComparison.Ordinal);
        if (at < 0)
        {
            return null;
        }

        var digits = fileName.Skip(at + start.Length).TakeWhile(char.IsAsciiDigit).Count();
        return digits >= 3 ? fileName.Substring(at, start.Length + digits) : null;
    }
}
