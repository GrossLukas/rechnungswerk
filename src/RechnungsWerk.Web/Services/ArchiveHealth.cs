using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.Formatting;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;

namespace RechnungsWerk.Web.Services;

/// <summary>Etwas am Archiv braucht Aufmerksamkeit. Erscheint nur dann – und sagt, wohin es geht.</summary>
/// <param name="Text">Was los ist.</param>
/// <param name="Href">Wo es sich ansehen oder beheben lässt.</param>
/// <param name="IsHint">Kein Fehler, sondern etwas, das noch einzurichten ist – erscheint zurückhaltend.</param>
public sealed record ArchiveNotice(string Text, string? Href = null, bool IsHint = false);

/// <summary>
/// Sammelt, was im Hintergrund schiefgegangen ist: Kontrolle, Sicherung, Eingangsordner, Siegel. Sonst bemerkte es niemand,
/// bis der Beleg gebraucht wird.
/// </summary>
public sealed class ArchiveHealth(
    ArchiveSettingsService settings,
    ArchiveLedger ledger,
    WatchFolderStatus watchFolder,
    MaintenanceStatus maintenance,
    IDbContextFactory<AppDbContext> dbFactory,
    TimeProvider time)
{
    internal const string NoBackup = "Für das Archiv ist keine Sicherung eingerichtet.";
    internal const string NeverBackedUp = "Das Archiv wurde noch nie gesichert.";

    internal static readonly TimeSpan BackupOverdue = TimeSpan.FromDays(3);
    internal static readonly TimeSpan CheckOverdue = TimeSpan.FromDays(3);

    public async Task<IReadOnlyList<ArchiveNotice>> NoticesAsync(Actor actor, CancellationToken cancellationToken = default)
    {
        var state = await settings.GetAsync(cancellationToken);
        var notices = new List<ArchiveNotice>();
        if (state.LastIntegrityOk == false)
        {
            notices.Add(new ArchiveNotice("Die letzte Kontrolle des Archivs hat Auffälligkeiten gefunden.", "archiv/kontrolle"));
        }

        if (!actor.CanWrite)
        {
            return notices;
        }

        var now = time.GetUtcNow().UtcDateTime;
        if (await ledger.ClockProblemAsync(cancellationToken) is { } clock)
        {
            // Solange das gilt, nimmt das Archiv nichts an, und gesichert wird auch nicht.
            notices.Add(new ArchiveNotice(clock, "archiv/kontrolle"));
        }

        notices.AddRange(maintenance.Problems.Select(p => new ArchiveNotice(p, "archiv/kontrolle")));

        var hasDocuments = await HasDocumentsAsync(cancellationToken);
        if (hasDocuments && maintenance.LastRunAt is not null && state.LastIntegrityAt is { } lastCheck && now - lastCheck > CheckOverdue)
        {
            // Erst nachdem die Wartung einmal durch war: Nach zwei Wochen Urlaub holt sie die Kontrolle gerade nach.
            notices.Add(new ArchiveNotice($"Die letzte Kontrolle des Archivs ist vom {Day(lastCheck)}.", "archiv/kontrolle"));
        }

        var settingsPage = actor.IsAdmin ? "einstellungen/archiv" : null;
        if (!string.IsNullOrWhiteSpace(state.BackupFolder))
        {
            if (state.LastBackupOk == false)
            {
                var last = state.LastBackupSuccessAt is { } success ? $" Letzte vollständige Sicherung: {Day(success)}." : hasDocuments ? $" {NeverBackedUp}" : "";
                notices.Add(new ArchiveNotice($"Die letzte Sicherung ist fehlgeschlagen: {Sentence(state.LastBackupSummary)}{last}", settingsPage));
            }
            else if (state.LastBackupAt is { } last && now - last > BackupOverdue)
            {
                notices.Add(new ArchiveNotice($"Die letzte Sicherung ist vom {Day(last)}.", settingsPage));
            }
            else if (state.LastBackupAt is null && hasDocuments && maintenance.LastRunAt is not null)
            {
                notices.Add(new ArchiveNotice(NeverBackedUp, settingsPage));
            }
        }
        else if (actor.IsAdmin && hasDocuments)
        {
            // Nur wer es ändern kann, und erst wenn etwas zu verlieren ist.
            notices.Add(new ArchiveNotice(NoBackup, settingsPage, IsHint: true));
        }

        if (state.WatchFolderEnabled)
        {
            var (_, error, skipped) = watchFolder.Read();
            if (error is not null)
            {
                notices.Add(new ArchiveNotice($"Eingangsordner: {error}", settingsPage));
            }
            else if (skipped.Count > 0)
            {
                notices.Add(new ArchiveNotice(
                    skipped.Count == 1 ? "Eine Datei im Eingangsordner wurde nicht archiviert." : $"{skipped.Count} Dateien im Eingangsordner wurden nicht archiviert.",
                    "archiv/kontrolle"));
            }
        }

        if (actor.IsAdmin && state.LastSealError is not null && !string.IsNullOrWhiteSpace(state.SealRecipient))
        {
            notices.Add(new ArchiveNotice($"Das Siegel ließ sich nicht versenden: {state.LastSealError}", settingsPage));
        }

        return notices;
    }

    private static string Day(DateTime utc) => GermanFormat.Date(DateOnly.FromDateTime(Display.ToGermanTime(utc)));

    private static string Sentence(string? text) => string.IsNullOrWhiteSpace(text) || text[^1] is '.' or '!' or '?' or '…' ? text ?? "" : text + ".";

    private async Task<bool> HasDocumentsAsync(CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.ArchiveDocuments.AnyAsync(cancellationToken);
    }
}
