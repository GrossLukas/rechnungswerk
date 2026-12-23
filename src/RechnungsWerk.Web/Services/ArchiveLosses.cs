using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Web.Data;

namespace RechnungsWerk.Web.Services;

/// <summary>Ein Administrator hat bestätigt, dass die Datei eines Belegs verloren ist.</summary>
/// <param name="At">Zeitpunkt in UTC.</param>
/// <param name="Actor">Wer es bestätigt hat.</param>
/// <param name="Reason">Der angegebene Grund.</param>
public sealed record ConfirmedLoss(DateTime At, string Actor, string? Reason);

/// <summary>
/// Bestätigte Verluste, die noch gelten. Der Zustand steht nur im Protokoll – an ihm vorbei lässt er sich nicht setzen.
/// Wurde die Datei danach wieder eingesetzt, zählt die Bestätigung nicht mehr: Ginge sie noch einmal verloren, wäre das
/// ein neuer Fund.
/// </summary>
internal static class ArchiveLosses
{
    /// <param name="db">Die laufende Datenbank oder ein Stand aus der Sicherung.</param>
    /// <param name="documentId">Nur dieser Beleg; ohne Angabe alle.</param>
    /// <param name="cancellationToken">Bricht ab.</param>
    public static async Task<IReadOnlyDictionary<int, ConfirmedLoss>> LoadAsync(AppDbContext db, int? documentId = null, CancellationToken cancellationToken = default)
    {
        var entries = db.ArchiveJournal.AsNoTracking().Where(e => e.Action == ArchiveAction.LossConfirmed || e.Action == ArchiveAction.FileRestored);
        entries = documentId is { } only ? entries.Where(e => e.DocumentId == only) : entries.Where(e => e.DocumentId != null);
        var losses = new Dictionary<int, ConfirmedLoss>();
        foreach (var entry in await entries.OrderBy(e => e.Sequence).ToListAsync(cancellationToken))
        {
            if (entry.Action == ArchiveAction.LossConfirmed)
            {
                losses[entry.DocumentId!.Value] = new ConfirmedLoss(entry.At, entry.Actor, ArchiveService.ReadText(entry.DataJson, "reason"));
            }
            else
            {
                losses.Remove(entry.DocumentId!.Value);
            }
        }

        return losses;
    }

    /// <summary>Dasselbe für das Zurückspielen, wo es noch keine laufende Anwendung gibt: nur die Belegnummern.</summary>
    public static HashSet<int> Load(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT DISTINCT lost.DocumentId FROM ArchiveJournal lost
            WHERE lost.Action = 'LossConfirmed' AND lost.DocumentId IS NOT NULL
              AND NOT EXISTS (SELECT 1 FROM ArchiveJournal later
                              WHERE later.DocumentId = lost.DocumentId AND later.Action = 'FileRestored' AND later.Sequence > lost.Sequence)
            """;
        using var reader = command.ExecuteReader();
        var documents = new HashSet<int>();
        while (reader.Read())
        {
            documents.Add(reader.GetInt32(0));
        }

        return documents;
    }
}
