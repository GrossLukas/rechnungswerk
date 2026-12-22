using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using RechnungsWerk.Core.Archive;

namespace RechnungsWerk.Web.Data;

/// <summary>
/// Sperren in der Datenbank selbst: Archivierte Belege und das Protokoll lassen sich nicht löschen und nur so ändern,
/// wie es hier steht – auch nicht durch einen Fehler in diesem Programm oder durch einen SQL-Befehl von Hand.
/// Wer die Datenbankdatei direkt bearbeiten kann, kann auch diese Sperren entfernen; das findet die Prüfung des Archivs.
/// Ändert eine neue Version hier einen Wortlaut, braucht sie eine Migration dazu, notfalls eine leere. Sonst hält der
/// nächste Start die alte Fassung für verändert und schreibt das ins Protokoll.
/// </summary>
public static class ArchiveGuards
{
    public sealed record Guard(string Name, string Sql);

    public static readonly IReadOnlyList<Guard> All =
    [
        new("ArchiveDocuments_NoDelete", """
            CREATE TRIGGER ArchiveDocuments_NoDelete BEFORE DELETE ON ArchiveDocuments
            BEGIN
                SELECT RAISE(ABORT, 'Archivierte Belege lassen sich nicht löschen.');
            END
            """),

        // Fest: Art, Größe, Prüfsumme, Ablageort, Zeitpunkt, Person, Quelle, Herkunft der Angaben, Format.
        // Die Frist darf nur wachsen, höchstens bis 41 Jahre nach dem Archivieren. Gelöschte Belege sind endgültig.
        // Aussondern geht erst nach dem letzten Tag der Frist, einmalig, und nur dabei dürfen Dateiname und
        // Herkunftsangabe geleert werden. Angaben aus der Datei (E-Rechnung) sind fest. Ob sie ein- oder ausging, steht
        // nicht darin: Das lässt sich berichtigen, und nur zusammen damit wechselt das Gegenüber.
        new("ArchiveDocuments_Immutable", """
            CREATE TRIGGER ArchiveDocuments_Immutable BEFORE UPDATE ON ArchiveDocuments
            WHEN NEW.Id IS NOT OLD.Id
              OR NEW.Kind IS NOT OLD.Kind
              OR NEW.Size IS NOT OLD.Size
              OR NEW.Sha256 IS NOT OLD.Sha256
              OR NEW.StoragePath IS NOT OLD.StoragePath
              OR NEW.ArchivedAt IS NOT OLD.ArchivedAt
              OR NEW.ArchivedBy IS NOT OLD.ArchivedBy
              OR NEW.Source IS NOT OLD.Source
              OR NEW.FactsFromFile IS NOT OLD.FactsFromFile
              OR NEW.FormatLabel IS NOT OLD.FormatLabel
              OR NEW.RetainUntil < OLD.RetainUntil
              OR NEW.RetainUntil > (CAST(substr(OLD.ArchivedAt, 1, 4) AS INTEGER) + 41) || '-12-31'
              OR OLD.DisposedAt IS NOT NULL
              OR (NEW.DisposedAt IS NOT NULL AND (OLD.RetainUntil >= date('now') OR NEW.DisposedBy IS NULL))
              OR (NEW.DisposedAt IS NULL AND (NEW.DisposedBy IS NOT NULL
                  OR NEW.OriginalFileName IS NOT OLD.OriginalFileName
                  OR NEW.SourceDetail IS NOT OLD.SourceDetail))
              OR (OLD.FactsFromFile = 1 AND NEW.DisposedAt IS NULL AND (
                     NEW.DocumentType IS NOT OLD.DocumentType
                  OR (NEW.Partner IS NOT OLD.Partner AND NEW.Direction IS OLD.Direction)
                  OR NEW.InvoiceNumber IS NOT OLD.InvoiceNumber
                  OR NEW.InvoiceDate IS NOT OLD.InvoiceDate
                  OR NEW.GrossAmount IS NOT OLD.GrossAmount
                  OR NEW.Currency IS NOT OLD.Currency))
            BEGIN
                SELECT RAISE(ABORT, 'Diese Angaben eines archivierten Belegs lassen sich nicht ändern.');
            END
            """),

        // INSERT OR REPLACE löscht die vorhandene Zeile, ohne dass die Löschsperre anspringt (außer mit rekursiven
        // Triggern). Deshalb lehnt schon das Einfügen ab, was eine vorhandene Nummer oder Prüfsumme träfe.
        new("ArchiveDocuments_NoReplace", """
            CREATE TRIGGER ArchiveDocuments_NoReplace BEFORE INSERT ON ArchiveDocuments
            WHEN EXISTS (SELECT 1 FROM ArchiveDocuments d WHERE d.Id = NEW.Id OR (d.Sha256 = NEW.Sha256 AND d.DisposedAt IS NULL))
            BEGIN
                SELECT RAISE(ABORT, 'Archivierte Belege lassen sich nicht ersetzen.');
            END
            """),

        // Ein neuer Beleg ist nie schon gelöscht, und seine Frist reicht mindestens acht Jahre über das Jahr des
        // Archivierens hinaus – auch wenn ein Programmteil sie zu setzen vergisst oder falsch rechnet.
        new("ArchiveDocuments_NewRetention", """
            CREATE TRIGGER ArchiveDocuments_NewRetention BEFORE INSERT ON ArchiveDocuments
            WHEN NEW.DisposedAt IS NOT NULL
              OR NEW.DisposedBy IS NOT NULL
              OR NEW.RetainUntil IS NULL
              OR NEW.RetainUntil < (CAST(substr(NEW.ArchivedAt, 1, 4) AS INTEGER) + 8) || '-12-31'
            BEGIN
                SELECT RAISE(ABORT, 'Die Aufbewahrungsfrist eines neuen Belegs ist zu kurz.');
            END
            """),

        new("ArchiveJournal_NoDelete", """
            CREATE TRIGGER ArchiveJournal_NoDelete BEFORE DELETE ON ArchiveJournal
            BEGIN
                SELECT RAISE(ABORT, 'Das Protokoll lässt sich nicht ändern.');
            END
            """),

        // Einzige erlaubte Änderung: die Einzelheiten eines Eintrags leeren, dessen Beleg nach Fristende gelöscht ist –
        // nur nicht die des Eintrags über das Löschen selbst. Die Kette bleibt prüfbar, weil sie über DataHash läuft und
        // nicht über die Einzelheiten.
        new("ArchiveJournal_NoUpdate", """
            CREATE TRIGGER ArchiveJournal_NoUpdate BEFORE UPDATE ON ArchiveJournal
            WHEN NOT (
                    NEW.DataJson IS NULL AND OLD.DataJson IS NOT NULL
                AND OLD.Action IS NOT 'Disposed'
                AND NEW.Sequence IS OLD.Sequence
                AND NEW.Version IS OLD.Version
                AND NEW.At IS OLD.At
                AND NEW.Actor IS OLD.Actor
                AND NEW.Action IS OLD.Action
                AND NEW.DocumentId IS OLD.DocumentId
                AND NEW.DataHash IS OLD.DataHash
                AND NEW.PreviousHash IS OLD.PreviousHash
                AND NEW.Hash IS OLD.Hash
                AND EXISTS (SELECT 1 FROM ArchiveDocuments d WHERE d.Id = OLD.DocumentId AND d.DisposedAt IS NOT NULL))
            BEGIN
                SELECT RAISE(ABORT, 'Das Protokoll lässt sich nicht ändern.');
            END
            """),

        // Lückenlos und angeschlossen – das schließt auch das Ersetzen eines vorhandenen Eintrags aus.
        new("ArchiveJournal_Chain", $"""
            CREATE TRIGGER ArchiveJournal_Chain BEFORE INSERT ON ArchiveJournal
            WHEN NEW.Sequence IS NOT (SELECT COALESCE(MAX(Sequence), 0) + 1 FROM ArchiveJournal)
              OR NEW.PreviousHash IS NOT COALESCE((SELECT Hash FROM ArchiveJournal ORDER BY Sequence DESC LIMIT 1), '{JournalChain.Genesis}')
            BEGIN
                SELECT RAISE(ABORT, 'Das Protokoll wird nur lückenlos fortgeschrieben.');
            END
            """),
    ];

    /// <summary>Namen der Sperren, die fehlen oder nicht mehr dem erwarteten Wortlaut entsprechen.</summary>
    public static async Task<IReadOnlyList<string>> FindBrokenAsync(DbContext db, CancellationToken cancellationToken = default)
    {
        var existing = await ReadAsync(db, cancellationToken);
        return All.Where(g => !existing.TryGetValue(g.Name, out var sql) || Normalize(sql) != Normalize(g.Sql)).Select(g => g.Name).ToList();
    }

    /// <summary>
    /// Legt fehlende Sperren an und ersetzt veränderte. Läuft bei jedem Start nach den Migrationen: SQLite verwirft
    /// Trigger, wenn eine spätere Migration die Tabelle neu aufbaut.
    /// </summary>
    /// <returns>Namen der Sperren, die fehlten oder verändert waren.</returns>
    public static async Task<IReadOnlyList<string>> EnsureAsync(DbContext db, CancellationToken cancellationToken = default)
    {
        var broken = await FindBrokenAsync(db, cancellationToken);
        foreach (var guard in All.Where(g => broken.Contains(g.Name)))
        {
            await ExecuteAsync(db, $"DROP TRIGGER IF EXISTS {guard.Name}", cancellationToken);
            await ExecuteAsync(db, guard.Sql, cancellationToken);
        }

        return broken;
    }

    /// <summary>
    /// Entfernt alle Sperren – nur unmittelbar vor ausstehenden Migrationen. Baut eine Migration eine der Tabellen neu
    /// auf, prüft SQLite beim Umbenennen jeden Trigger; einer, der auf die gerade fehlende Tabelle zeigt, ließe die
    /// Migration scheitern. Danach legt <see cref="EnsureAsync"/> alle wieder an.
    /// </summary>
    public static async Task DropAllAsync(DbContext db, CancellationToken cancellationToken = default)
    {
        foreach (var guard in All)
        {
            await ExecuteAsync(db, $"DROP TRIGGER IF EXISTS {guard.Name}", cancellationToken);
        }
    }

    private static async Task<Dictionary<string, string>> ReadAsync(DbContext db, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        await using var command = await CommandAsync(db, "SELECT name, sql FROM sqlite_master WHERE type = 'trigger' AND tbl_name IN ('ArchiveDocuments', 'ArchiveJournal')",
            cancellationToken);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result[reader.GetString(0)] = reader.IsDBNull(1) ? "" : reader.GetString(1);
        }

        return result;
    }

    private static async Task ExecuteAsync(DbContext db, string sql, CancellationToken cancellationToken)
    {
        await using var command = await CommandAsync(db, sql, cancellationToken);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    // Unmittelbar über die Verbindung statt über ExecuteSqlRaw: Der Trigger-Text enthält geschweifte Klammern nicht, aber
    // Prozentzeichen und Anführungszeichen sollen nie als Platzhalter missverstanden werden.
    private static async Task<DbCommand> CommandAsync(DbContext db, string sql, CancellationToken cancellationToken)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
        {
            await db.Database.OpenConnectionAsync(cancellationToken);
        }

        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
        return command;
    }

    private static string Normalize(string sql) =>
        string.Join(' ', sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).TrimEnd(';');
}
