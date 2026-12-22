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
public sealed class ArchiveHealth(ArchiveSettingsService settings, WatchFolderStatus watchFolder, IDbContextFactory<AppDbContext> dbFactory, TimeProvider time)
{
    internal const string NoBackup = "Für das Archiv ist keine Sicherung eingerichtet.";

    internal static readonly TimeSpan BackupOverdue = TimeSpan.FromDays(3);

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

        var settingsPage = actor.IsAdmin ? "einstellungen/archiv" : null;
        if (!string.IsNullOrWhiteSpace(state.BackupFolder))
        {
            var now = time.GetUtcNow().UtcDateTime;
            if (state.LastBackupOk == false)
            {
                notices.Add(new ArchiveNotice($"Die letzte Sicherung ist fehlgeschlagen: {state.LastBackupSummary}", settingsPage));
            }
            else if (state.LastBackupAt is { } last && now - last > BackupOverdue)
            {
                notices.Add(new ArchiveNotice($"Die letzte Sicherung ist vom {GermanFormat.Date(DateOnly.FromDateTime(Display.ToGermanTime(last)))}.", settingsPage));
            }
        }
        else if (actor.IsAdmin && await HasDocumentsAsync(cancellationToken))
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

    private async Task<bool> HasDocumentsAsync(CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.ArchiveDocuments.AnyAsync(cancellationToken);
    }
}
