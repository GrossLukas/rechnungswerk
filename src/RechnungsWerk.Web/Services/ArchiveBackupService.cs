using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;

namespace RechnungsWerk.Web.Services;

public sealed record BackupResult(bool Ok, string Summary);

/// <summary>Begleitdatei eines Datenbankstands in der Sicherung: Erst mit ihr gilt der Stand als vollständig.</summary>
/// <param name="Seal">Siegel des Protokolls in diesem Stand.</param>
/// <param name="Documents">Zahl der Belege in diesem Stand.</param>
/// <param name="Complete">Alle Belegdateien dieses Stands liegen geprüft in der Sicherung.</param>
/// <param name="CreatedAt">Zeitpunkt in UTC.</param>
/// <param name="Version">Programmversion, die gesichert hat.</param>
/// <param name="VerifiedOn">Tag, an dem zuletzt ein Teil der vorhandenen Kopien nachgerechnet wurde.</param>
/// <param name="VerifiedPart">Welcher Teil das war – der nächste Tag nimmt den nächsten.</param>
public sealed record BackupStamp(string? Seal, int Documents, bool Complete, DateTime CreatedAt, string Version, DateOnly? VerifiedOn = null,
    int? VerifiedPart = null);

/// <summary>Ein Datenbankstand in der Sicherung.</summary>
/// <param name="Path">Die Datei.</param>
/// <param name="Stamp">Seine Begleitdatei, wenn sie da und lesbar ist.</param>
/// <param name="Sequence">Letzter Protokolleintrag darin; -1, wenn sich das nicht feststellen lässt.</param>
public sealed record BackupState(string Path, BackupStamp? Stamp, long Sequence);

/// <summary>Kennung im Sicherungsordner: Daran erkennt RechnungsWerk sein Ziel wieder.</summary>
public sealed record BackupMarker(string Id);

/// <summary>Namen und Regeln des Sicherungsordners – für Sichern und Wiederherstellen dieselben.</summary>
public static class BackupLayout
{
    public const string MarkerFile = "rechnungswerk-sicherung.json";
    public const string DatabaseFolder = "datenbank";
    public const string ArchiveFolder = "archive";
    public const string ListFile = "Belegliste.csv";
    public const string ReadMeFile = "LIESMICH.txt";
    public const string SnapshotPattern = "rechnungswerk-*.db";

    public static string StampPath(string snapshot) => Path.ChangeExtension(snapshot, ".json");

    public static BackupStamp? ReadStamp(string snapshot)
    {
        try
        {
            return JsonSerializer.Deserialize<BackupStamp>(File.ReadAllText(StampPath(snapshot)), JournalWriter.Json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Stammt der Stand von einem abgebrochenen Lauf? Dann fehlt seine Begleitdatei oder sie ist nie fertig geworden. Eine,
    /// die sich nur gerade nicht lesen lässt, macht ihn nicht dazu.
    /// </summary>
    public static bool IsAborted(string snapshot)
    {
        try
        {
            return !File.Exists(StampPath(snapshot)) || JsonSerializer.Deserialize<BackupStamp>(File.ReadAllText(StampPath(snapshot)), JournalWriter.Json) is null;
        }
        catch (JsonException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Datenbankstände, der jüngste zuerst. Welcher das ist, sagt das Protokoll darin: Es wächst mit jeder Sicherung. Das
    /// Datum im Namen entscheidet nur bei Gleichstand – war die Uhr einmal vorgegangen, trüge sonst ein alter Stand für
    /// Monate den neuesten Namen, und zurückgespielt oder beim Ausdünnen behalten würde der falsche.
    /// </summary>
    public static List<BackupState> States(string target)
    {
        var folder = Path.Combine(target, DatabaseFolder);
        return Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, SnapshotPattern).Select(Describe)
                .OrderByDescending(s => s.Sequence).ThenByDescending(s => Path.GetFileName(s.Path), StringComparer.Ordinal).ToList()
            : [];
    }

    /// <summary>Dasselbe, nur die Dateien.</summary>
    public static List<string> Snapshots(string target) => States(target).Select(s => s.Path).ToList();

    private static BackupState Describe(string snapshot)
    {
        var stamp = ReadStamp(snapshot);
        return stamp switch
        {
            // Ohne Begleitdatei (abgebrochener Lauf) steht die Nummer immer noch im Stand selbst.
            null => new BackupState(snapshot, null, LastSequence(snapshot)),
            { Seal: null } => new BackupState(snapshot, stamp, 0),
            _ => new BackupState(snapshot, stamp, ArchiveSeal.TryParse(stamp.Seal, out var seal) ? seal.Sequence : LastSequence(snapshot)),
        };
    }

    private static long LastSequence(string snapshot)
    {
        try
        {
            using var connection = Open(snapshot, SqliteOpenMode.ReadOnly);
            return HasTable(connection, "ArchiveJournal") ? long.Parse(Scalar(connection, "SELECT COALESCE(MAX(Sequence), 0) FROM ArchiveJournal") ?? "0", CultureInfo.InvariantCulture) : 0;
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException or FormatException)
        {
            return -1;
        }
    }

    /// <summary>Lässt sich der Stand öffnen, ist er unbeschädigt und enthält er die Tabellen von RechnungsWerk?</summary>
    public static bool IsUsable(string snapshot)
    {
        try
        {
            using var connection = Open(snapshot, SqliteOpenMode.ReadOnly);
            if (!string.Equals(Scalar(connection, "PRAGMA quick_check"), "ok", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            // Eine leere Datei besteht die Prüfung oben – erst die Tabellen zeigen, dass es wirklich ein Stand ist.
            return Scalar(connection, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('AspNetUsers', 'Invoices', '__EFMigrationsHistory')") == "3";
        }
        catch (SqliteException)
        {
            return false;
        }
    }

    /// <summary>Ohne Pool: Sonst bliebe die Datei geöffnet, und ein USB-Laufwerk ließe sich nicht mehr auswerfen.</summary>
    public static SqliteConnection Open(string databaseFile, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databaseFile, Mode = mode, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    public static string? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar() is { } value and not DBNull ? Convert.ToString(value, CultureInfo.InvariantCulture) : null;
    }

    public static bool HasTable(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name";
        command.Parameters.AddWithValue("$name", table);
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
    }
}

/// <summary>
/// Sichert alles in einen Ordner außerhalb des Datenordners – eine zweite Platte, ein Netzlaufwerk, einen eingehängten
/// Ordner. Belegdateien sind unveränderlich, deshalb wird nur Neues kopiert; die Datenbank kommt als vollständiger
/// Stand dazu. Der Ordner ist ohne RechnungsWerk lesbar: Originaldateien, eine Belegliste und eine Anleitung.
/// </summary>
public sealed class ArchiveBackupService(
    IDbContextFactory<AppDbContext> dbFactory,
    ArchiveLedger ledger,
    ArchiveStorage storage,
    ArchiveSettingsService settings,
    ArchiveIntegrityService integrity,
    ArchiveService archive,
    ILogger<ArchiveBackupService> logger)
{
    /// <summary>So viele Tage zurück bleibt je Tag der jüngste vollständige Stand der Datenbank erhalten.</summary>
    public const int KeptDays = 14;

    /// <summary>
    /// Dasselbe, solange die Kontrolle des Archivs etwas auszusetzen hat; ältere Tage davor je Monat einer. Auch ein
    /// Befund, der sich nie beheben lässt, füllt das Laufwerk so nicht.
    /// </summary>
    public const int KeptDaysWithFindings = 90;

    /// <summary>
    /// Jede vorhandene Kopie wird innerhalb so vieler Tage, an denen gesichert wird, einmal nachgerechnet: jeden Tag ein
    /// Teil, beim ersten Lauf. Nicht bei jedem – gesichert wird nach jeder Änderung, und jedes Mal ein Dreißigstel des
    /// Archivs über das Netz zu lesen, bremste Rechner und Laufwerk.
    /// </summary>
    public const int VerifyCycle = 30;

    internal const string TargetMissing = "Das Sicherungsziel wurde nicht gefunden. Ist das Laufwerk angeschlossen?";
    internal const string MarkerMissing = "Der Sicherungsordner ist da, trägt aber nicht die Kennung dieses Archivs: Entweder ist das Laufwerk nicht "
                                          + "eingehängt, oder es ist ein anderer Datenträger. Es wurde nichts gesichert. Ist es ein neuer Datenträger, "
                                          + "bestätige das unter „Einstellungen → Archiv“.";
    internal const string JournalMismatch = "Das Protokoll passt nicht zur letzten Sicherung – der Datenbestand ist älter oder wurde verändert. "
                                            + "Es wurde nichts gesichert und nichts überschrieben. Kontrolliere das Archiv; soll die Sicherung trotzdem "
                                            + "weiterlaufen, beginne sie unter „Einstellungen → Archiv“ neu.";

    // Eine Sicherung zur Zeit: Zwei gleichzeitige würden sich beim Kopieren derselben Dateien in die Quere kommen.
    private static readonly SemaphoreSlim Running = new(1, 1);

    public async Task<BackupResult> RunAsync(Actor actor, CancellationToken cancellationToken = default)
    {
        if (!actor.IsAdmin)
        {
            return new BackupResult(false, ArchiveService.NotAllowed);
        }

        var current = await settings.GetAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(current.BackupFolder))
        {
            return new BackupResult(false, "Es ist kein Sicherungsordner eingestellt.");
        }

        await Running.WaitAsync(cancellationToken);
        BackupResult result;
        var started = ledger.Now;
        long seen = 0;
        long? covered = null;
        try
        {
            // Stimmt die Uhr nicht, bekäme der Stand einen falschen Namen, und das Ausdünnen verlöre den Überblick über die
            // Tage. Es ist auch kein Fehlschlag der Sicherung: Festgehalten wird nichts, die Meldung zur Uhr steht im Archiv oben.
            if (await ledger.ClockProblemAsync(cancellationToken) is { } clock)
            {
                return new BackupResult(false, clock);
            }

            started = ledger.Now;
            seen = await LastSequenceAsync(cancellationToken);
            (result, covered) = await CopyAsync(current, started, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException or NotSupportedException or InvalidOperationException
                                       or FormatException or InvalidCastException)
        {
            // Auch ein Wert, den dieses Programm nie geschrieben hat (ein Datum, das keines ist), beendet die Sicherung
            // mit einem festgehaltenen Fehlschlag – nicht mit einem Abbruch, den niemand sieht.
            logger.LogError(ex, "Sicherung nach {Folder} fehlgeschlagen", current.BackupFolder);
            result = new BackupResult(false, ex switch
            {
                SqliteException => "Die Datenbank ließ sich nicht sichern.",
                FormatException or InvalidCastException => "Die Belege der Datenbank lassen sich nicht vollständig lesen. Kontrolliere das Archiv (Archiv → Kontrolle).",
                _ => $"Die Sicherung ist fehlgeschlagen: {Shorten(ex.Message)}",
            });

            // Ist das Ziel mitten im Lauf verschwunden (Platte abgezogen, NAS neu gestartet), ist das die Auskunft – und
            // der nächste Versuch kommt in ein paar Minuten, nicht erst morgen.
            if (FindTarget(current, out var missing) is null)
            {
                result = new BackupResult(false, missing);
            }
        }
        finally
        {
            Running.Release();
        }

        // Ein Fehlschlag steht nur einmal im Protokoll, nicht bei jedem neuen Versuch: Ist die Platte tagelang nicht
        // angeschlossen, stünde dort sonst alle paar Minuten derselbe Eintrag.
        var sameFailureAgain = !result.Ok && current.LastBackupOk == false && current.LastBackupSummary == result.Summary;
        if (!sameFailureAgain && await ledger.ClockProblemAsync(cancellationToken) is null)
        {
            await ledger.AppendAsync(actor, result.Ok ? ArchiveAction.BackupCreated : ArchiveAction.BackupFailed,
                new { ok = result.Ok, target = current.BackupFolder, result = result.Summary }, cancellationToken);
        }

        // Gesichert ist, was der Stand enthält, nicht was es am Ende des Laufs gibt: Was währenddessen ins Archiv kam, fehlt
        // in dieser Sicherung und muss die nächste auslösen – auch wenn diese misslungen ist.
        var reachedTarget = result.Summary is not (TargetMissing or MarkerMissing);
        await settings.UpdateStateAsync(state =>
        {
            state.LastBackupAt = ledger.Now;
            state.LastBackupOk = result.Ok;
            state.LastBackupSummary = result.Summary;
            if (reachedTarget)
            {
                state.LastBackupAttemptSequence = covered ?? seen;
            }

            if (result.Ok)
            {
                state.LastBackupSuccessAt = started;
                state.LastBackupSequence = covered ?? seen;
            }
        }, cancellationToken);
        return result;
    }

    /// <summary>Liegt im Sicherungsordner eine Kopie der Datei dieses Belegs? Nur nachgesehen – ob sie stimmt, zeigt das Einsetzen.</summary>
    public async Task<bool> HasCopyAsync(int documentId, CancellationToken cancellationToken = default) =>
        await FindCopyAsync(documentId, cancellationToken) is not null;

    /// <summary>
    /// Setzt die fehlende oder beschädigte Datei eines Belegs aus dem Sicherungsordner wieder ein – ohne dass jemand sie
    /// dort unter ihrer Prüfsumme heraussuchen und von Hand hochladen muss.
    /// </summary>
    public async Task<ServiceResult> ReinsertAsync(int documentId, Actor actor, CancellationToken cancellationToken = default)
    {
        if (!actor.CanWrite)
        {
            return ServiceResult.Fail(ArchiveService.NotAllowed);
        }

        if (await FindCopyAsync(documentId, cancellationToken) is not var (document, copy))
        {
            return ServiceResult.Fail("Im Sicherungsordner liegt keine Kopie dieser Datei – oder er ist gerade nicht erreichbar.");
        }

        byte[] content;
        try
        {
            content = await File.ReadAllBytesAsync(copy, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Kopie von Beleg {DocumentId} in der Sicherung lässt sich nicht lesen", documentId);
            return ServiceResult.Fail("Die Kopie im Sicherungsordner lässt sich nicht lesen. Bitte versuche es noch einmal.");
        }

        if (ArchiveHash.Sha256Hex(content) != document.Sha256)
        {
            return ServiceResult.Fail("Auch die Kopie im Sicherungsordner stimmt nicht mehr mit der Prüfsumme des Belegs überein. Es wurde nichts eingesetzt.");
        }

        var upload = new ArchiveUpload(document.OriginalFileName, content, SourceDetail: "aus dem Sicherungsordner");
        var result = await archive.ArchiveAsync(upload, actor, cancellationToken);
        return result.Outcome == ArchiveOutcome.Rejected ? ServiceResult.Fail(result.Message ?? "Die Datei ließ sich nicht einsetzen.") : ServiceResult.Ok(documentId);
    }

    private async Task<(ArchiveDocument Document, string Copy)?> FindCopyAsync(int documentId, CancellationToken cancellationToken)
    {
        if (FindTarget(await settings.GetAsync(cancellationToken), out _) is not { } target
            || await archive.GetAsync(documentId, cancellationToken) is not { IsDisposed: false } document
            || !ArchiveStorage.IsValidPath(document.StoragePath))
        {
            return null;
        }

        var copy = new FileInfo(ArchiveStorage.Combine(Path.Combine(target, BackupLayout.ArchiveFolder), document.StoragePath));
        // Andere Länge heißt: sicher nicht mehr dieselbe Datei – dann hilft sie auch nicht.
        return copy.Exists && copy.Length == document.Size ? (document, copy.FullName) : null;
    }

    private async Task<long> LastSequenceAsync(CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.ArchiveJournal.AsNoTracking().MaxAsync(e => (long?)e.Sequence, cancellationToken) ?? 0;
    }

    /// <summary>
    /// Beginnt die Sicherung neu, nachdem das Protokoll nicht mehr zur letzten Sicherung gepasst hat: Die bisherigen
    /// Stände der Datenbank bleiben in einem eigenen Ordner liegen, die Belegkopien bleiben, wie sie sind.
    /// </summary>
    public async Task<ServiceResult> RestartAsync(Actor actor, CancellationToken cancellationToken = default)
    {
        if (!actor.IsAdmin)
        {
            return ServiceResult.Fail(ArchiveService.NotAllowed);
        }

        if (await ledger.ClockProblemAsync(cancellationToken) is { } clock)
        {
            return ServiceResult.Fail(clock);
        }

        // Nicht neben einem laufenden Lauf: Ihm würde der Ordner weggezogen, in den er gerade schreibt.
        await Running.WaitAsync(cancellationToken);
        try
        {
            var current = await settings.GetAsync(cancellationToken);
            if (FindTarget(current, out var missing) is not { } target)
            {
                return ServiceResult.Fail(missing);
            }

            var folder = Path.Combine(target, BackupLayout.DatabaseFolder);
            if (Directory.Exists(folder))
            {
                try
                {
                    Directory.Move(folder, Path.Combine(target, $"{BackupLayout.DatabaseFolder}-bis-{ledger.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}"));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return ServiceResult.Fail($"Die bisherigen Stände ließen sich nicht beiseitelegen: {Shorten(ex.Message)}");
                }
            }

            await ledger.AppendAsync(actor, ArchiveAction.BackupRestarted, new { target }, cancellationToken);
            return ServiceResult.Ok();
        }
        finally
        {
            Running.Release();
        }
    }

    /// <summary>
    /// Zielordner nur, wenn er da ist und die Kennung dieser Installation trägt. Sonst sagt <paramref name="problem"/>,
    /// was fehlt: der Ordner selbst (Laufwerk nicht angeschlossen) oder nur die Kennung darin (anderer Datenträger).
    /// </summary>
    private static string? FindTarget(ArchiveSettings current, out string problem)
    {
        problem = TargetMissing;
        if (string.IsNullOrWhiteSpace(current.BackupFolder) || string.IsNullOrWhiteSpace(current.BackupMarker)
            || !ArchiveSettingsService.TryFullPath(current.BackupFolder, out var target))
        {
            return null;
        }

        try
        {
            if (!Directory.Exists(target))
            {
                return null;
            }

            problem = MarkerMissing;
            var file = Path.Combine(target, BackupLayout.MarkerFile);
            var marker = File.Exists(file) ? JsonSerializer.Deserialize<BackupMarker>(File.ReadAllText(file), JournalWriter.Json) : null;
            return string.Equals(marker?.Id, current.BackupMarker, StringComparison.Ordinal) ? target : null;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Nicht lesbar heißt: gerade nicht erreichbar – kein Anlass, einen neuen Datenträger zu vermuten.
            problem = TargetMissing;
            return null;
        }
    }

    private async Task<(BackupResult Result, long? Sequence)> CopyAsync(ArchiveSettings current, DateTime now, CancellationToken cancellationToken)
    {
        // Der Ordner wird hier nie angelegt: Ist die Platte nicht angeschlossen oder nicht eingehängt, entstünde sonst
        // still eine „Sicherung“ auf demselben Datenträger wie die Daten.
        if (FindTarget(current, out var missing) is not { } target)
        {
            return (new BackupResult(false, missing), null);
        }

        var databaseFolder = Directory.CreateDirectory(Path.Combine(target, BackupLayout.DatabaseFolder)).FullName;
        foreach (var leftover in Directory.EnumerateFiles(databaseFolder, "*.tmp"))
        {
            DeleteQuietly(leftover);
        }

        // Der letzte Stand der Sicherung ist ein Zeuge außerhalb des Datenordners: Kennt das Protokoll sein Siegel
        // nicht mehr, wurde eine ältere Datenbank zurückgespielt oder das Protokoll verändert.
        var earlier = BackupLayout.States(target).Where(s => s.Stamp is not null).Select(s => s.Stamp!).ToList();
        var lastSeal = earlier.FirstOrDefault(s => s.Seal is not null)?.Seal;
        if (lastSeal is not null && (!ArchiveSeal.TryParse(lastSeal, out var known) || !await integrity.MatchesAsync(known, cancellationToken)))
        {
            return (new BackupResult(false, JournalMismatch), null);
        }

        // 1. Datenbank zuerst – unter vorläufigem Namen, damit ein abgebrochener Lauf nie wie ein fertiger Stand aussieht.
        var name = $"rechnungswerk-{now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}";
        var snapshot = Path.Combine(databaseFolder, name + ".db");
        for (var attempt = 2; File.Exists(snapshot); attempt++)
        {
            snapshot = Path.Combine(databaseFolder, $"{name}-{attempt}.db");
        }

        // Passt der Stand überhaupt noch auf das Ziel? Ein Datenträger, der beim Schreiben vollläuft, nähme auch den
        // nächsten Belegen ihre Kopie. Ist er nur mit alten und abgebrochenen Ständen voll, machen die zuerst Platz.
        if (!HasRoom(target, out _))
        {
            Rotate(target, withFindings: current.LastIntegrityOk == false);
            if (!HasRoom(target, out var free))
            {
                return (new BackupResult(false, $"Auf dem Sicherungsziel ist zu wenig Platz: frei sind {free / (1024 * 1024)} MB. Es wurde nichts gesichert."), null);
            }
        }

        var temp = snapshot + ".tmp";
        await using (var db = await dbFactory.CreateDbContextAsync(cancellationToken))
        {
            await db.Database.ExecuteSqlAsync($"VACUUM INTO {temp}", cancellationToken);
        }

        if (!BackupLayout.IsUsable(temp))
        {
            DeleteQuietly(temp);
            return (new BackupResult(false, "Der Stand der Datenbank ist fehlerhaft und wurde verworfen."), null);
        }

        // Siegel und Belege aus dem Stand selbst – nicht aus der laufenden Datenbank, die inzwischen weiter sein kann.
        string? seal;
        long sequence;
        List<ArchiveDocument> documents;
        IReadOnlyDictionary<int, ConfirmedLoss> losses;
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(new SqliteConnectionStringBuilder { DataSource = temp, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()).Options;
        await using (var copy = new AppDbContext(options))
        {
            documents = await copy.ArchiveDocuments.AsNoTracking().OrderBy(d => d.Id).ToListAsync(cancellationToken);
            losses = await ArchiveLosses.LoadAsync(copy, cancellationToken: cancellationToken);
            var last = await copy.ArchiveJournal.AsNoTracking().OrderByDescending(e => e.Sequence).Select(e => new { e.Sequence, e.Hash })
                .FirstOrDefaultAsync(cancellationToken);
            seal = last is null ? null : new ArchiveSeal(last.Sequence, last.Hash).ToString();
            sequence = last?.Sequence ?? 0;
        }

        // VACUUM INTO überlässt es dem Betriebssystem, wann die Bytes wirklich auf dem Laufwerk sind.
        FlushToDisk(temp);
        File.Move(temp, snapshot);

        // 2. Belege: nur was fehlt. Die Schlüssel aus „keys“ kommen bewusst nicht mit: Mit ihnen und der Datenbank ließe
        // sich aus einer gestohlenen Sicherung eine gültige Anmeldung fälschen und das Passwort für den Versand lesen.
        var mirror = Directory.CreateDirectory(Path.Combine(target, BackupLayout.ArchiveFolder)).FullName;
        var livePaths = documents.Where(d => !d.IsDisposed).Select(d => d.StoragePath).ToHashSet(StringComparer.Ordinal);
        var copied = 0;
        var lost = 0;
        var problems = new List<string>();
        var list = new StringBuilder().Append(ArchiveCsv.DocumentHeader).Append("\r\n");
        var today = DateOnly.FromDateTime(Display.ToGermanTime(now));
        var lastVerified = earlier.FirstOrDefault(s => s.VerifiedOn is not null);
        var part = ((lastVerified?.VerifiedPart ?? -1) + 1) % VerifyCycle;
        int? verify = lastVerified?.VerifiedOn == today ? null : part;
        foreach (var document in documents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!ArchiveStorage.IsValidPath(document.StoragePath))
            {
                // Ein verfälschter Ablageort darf nie aus dem Sicherungsordner hinausführen.
                problems.Add($"Beleg {document.Id}: Der Ablageort in der Datenbank ist ungültig.");
                continue;
            }

            var copyPath = ArchiveStorage.Combine(mirror, document.StoragePath);
            if (document.IsDisposed)
            {
                // Nach Fristende gelöscht: dann auch in der Sicherung – außer ein neuer Beleg nutzt dieselbe Datei.
                if (!livePaths.Contains(document.StoragePath))
                {
                    DeleteQuietly(copyPath);
                }

                continue;
            }

            string? problem;
            var isNew = false;
            try
            {
                (problem, isNew) = await CopyDocumentAsync(document, copyPath, verify: document.Id % VerifyCycle == verify, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && TargetIsThere(target))
            {
                // Eine einzelne unlesbare Datei hält die übrigen nicht auf – gerade bei einer Platte, die zu sterben
                // beginnt, sollen alle anderen Belege noch ihre Kopie bekommen. Ist dagegen das Ziel weg oder voll,
                // endet der Lauf: Derselbe Fehler bei jedem weiteren Beleg sagte nichts Neues.
                logger.LogError(ex, "Beleg {DocumentId} ließ sich nicht sichern", document.Id);
                problem = $"Die Datei ließ sich nicht kopieren ({Shorten(ex.Message)}).";
            }

            list.Append(ArchiveCsv.DocumentRow(document, problem is null ? $"{BackupLayout.ArchiveFolder}/{document.StoragePath}" : ArchiveCsv.FileMissing)).Append("\r\n");
            if (problem is null)
            {
                copied += isNew ? 1 : 0;
            }
            else if (losses.ContainsKey(document.Id))
            {
                // Bestätigt verloren: Mehr als alles andere zu sichern ist nicht möglich – der Stand gilt als vollständig.
                lost++;
            }
            else
            {
                problems.Add($"Beleg {document.Id}: {problem}");
            }
        }

        // 3. Erst jetzt gilt der Stand als vollständig: Seine Begleitdatei sagt, dass alle seine Belege daliegen.
        var live = documents.Count(d => !d.IsDisposed);
        var stamp = new BackupStamp(seal, live, problems.Count == 0, now, DesktopShell.Version, today, verify ?? lastVerified?.VerifiedPart);
        await File.WriteAllTextAsync(BackupLayout.StampPath(snapshot), JsonSerializer.Serialize(stamp, JournalWriter.Json), cancellationToken);

        // 4. Ohne RechnungsWerk lesbar: Liste aller Belege und eine Anleitung.
        await File.WriteAllTextAsync(Path.Combine(target, BackupLayout.ListFile), list.ToString(), ArchiveCsv.Encoding, cancellationToken);
        await File.WriteAllTextAsync(Path.Combine(target, BackupLayout.ReadMeFile), ReadMe(now, live, seal), ArchiveCsv.Encoding, cancellationToken);

        // 5. Ältere Stände ausdünnen – auch wenn dieser Lauf etwas auszusetzen hatte: Sonst bliebe bei einem dauerhaften
        //    Befund jeder Lauf als volle Datenbankkopie liegen, bis das Laufwerk voll ist. Der jüngste vollständige
        //    Stand bleibt dabei immer erhalten. Hat die Kontrolle des Archivs etwas auszusetzen, bleiben deutlich mehr:
        //    Die Stände von vor dem Befund sind dann womöglich die einzige saubere Grundlage.
        Rotate(target, withFindings: current.LastIntegrityOk == false);

        if (problems.Count > 0)
        {
            logger.LogError("Sicherung nach {Folder} mit {Count} Auffälligkeiten, zuerst: {First}", target, problems.Count, problems[0]);
            return (new BackupResult(false, Shorten($"{problems.Count} Auffälligkeiten, zuerst: {problems[0]}")), sequence);
        }

        var saved = live - lost;
        return (new BackupResult(true, $"{(saved == 1 ? "1 Beleg" : $"{saved} Belege")} gesichert, {(copied == 0 ? "nichts Neues" : $"{copied} neu")}"
                                       + (lost == 0 ? "" : $" · {lost} bekannt verloren")), sequence);
    }

    /// <summary>Sorgt dafür, dass die Kopie eines Belegs in der Sicherung liegt und stimmt.</summary>
    /// <returns>Was aufgefallen ist (sonst nichts) und ob die Kopie in diesem Lauf neu entstanden ist.</returns>
    private async Task<(string? Problem, bool IsNew)> CopyDocumentAsync(ArchiveDocument document, string copyPath, bool verify, CancellationToken cancellationToken)
    {
        if (File.Exists(copyPath))
        {
            // Reihum nachrechnen, damit auch eine alte Kopie nicht unbemerkt verdirbt.
            var intact = new FileInfo(copyPath).Length == document.Size
                         && (!verify || await HashAsync(copyPath, cancellationToken) == document.Sha256);
            if (intact)
            {
                return (null, false);
            }

            // Die Kopie stimmt nicht mehr. Ersetzt wird sie nur durch eine Quelle, die selbst nachweislich stimmt.
            if (!await SourceIsIntactAsync(document, cancellationToken))
            {
                return ("Kopie in der Sicherung und Datei im Archiv stimmen beide nicht mehr.", false);
            }

            SetAside(copyPath);
        }
        else if (!storage.Exists(document.StoragePath))
        {
            return ("Die Datei fehlt im Archiv.", false);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(copyPath)!);
        var partial = copyPath + ".tmp";
        DeleteQuietly(partial);
        File.Copy(storage.FullPath(document.StoragePath), partial);
        if (await HashAsync(partial, cancellationToken) != document.Sha256)
        {
            DeleteQuietly(partial);
            return ("Die Datei im Archiv wurde verändert und nicht gesichert.", false);
        }

        FlushToDisk(partial);
        MakeReadable(partial);
        File.Move(partial, copyPath);
        return (null, true);
    }

    /// <summary>
    /// Wartet, bis die Datei wirklich auf dem Laufwerk ist: Die Begleitdatei verspricht, dass alles daliegt – auch wenn
    /// gleich danach der Strom ausfällt oder jemand den Stick abzieht.
    /// </summary>
    private static void FlushToDisk(string path)
    {
        try
        {
            // Die Kopie erbt den Schreibschutz ihrer Quelle; ohne Schreibrecht lässt sich nichts hinausschreiben.
            ArchiveStorage.Unprotect(path);
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite);
            RandomAccess.FlushToDisk(handle);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Nicht jedes Netzlaufwerk kann das. Dann gilt, was das Betriebssystem ohnehin tut.
        }
    }

    /// <summary>
    /// Je Kalendertag bleibt der jüngste abgeschlossene Stand, für die letzten <see cref="KeptDays"/> Tage mit einem Stand –
    /// und dazu immer der jüngste vollständige, wie alt er auch ist. Stände ohne Begleitdatei stammen von abgebrochenen
    /// Läufen und gehen.
    /// </summary>
    /// <param name="target">Der Sicherungsordner.</param>
    /// <param name="withFindings">Die Kontrolle hat etwas gefunden: <see cref="KeptDaysWithFindings"/> Tage, davor je Monat ein Stand.</param>
    internal static void Rotate(string target, bool withFindings = false)
    {
        var keep = new HashSet<string>(StringComparer.Ordinal);
        var days = new HashSet<string>(StringComparer.Ordinal);
        var months = new HashSet<string>(StringComparer.Ordinal);
        var hasComplete = false;
        var states = BackupLayout.States(target);
        foreach (var (snapshot, stamp, _) in states)
        {
            if (stamp is null)
            {
                // Nur wer wirklich keine (ganze) Begleitdatei hat, stammt von einem abgebrochenen Lauf. Lässt sie sich bloß
                // gerade nicht lesen, bleibt der Stand.
                if (!BackupLayout.IsAborted(snapshot))
                {
                    keep.Add(snapshot);
                }

                continue;
            }

            if (stamp.Complete && !hasComplete)
            {
                hasComplete = true;
                keep.Add(snapshot);
            }

            // „rechnungswerk-20261222-180000.db“ → Tag „20261222“.
            var day = Path.GetFileName(snapshot).Split('-') is [_, var date, ..] ? date : "";
            if (days.Contains(day))
            {
                continue;
            }

            if (days.Count < (withFindings ? KeptDaysWithFindings : KeptDays) || (withFindings && day.Length >= 6 && months.Add(day[..6])))
            {
                days.Add(day);
                keep.Add(snapshot);
            }
        }

        if (keep.Count == 0)
        {
            return;
        }

        foreach (var snapshot in states.Select(s => s.Path).Where(s => !keep.Contains(s)))
        {
            DeleteQuietly(snapshot);
            DeleteQuietly(BackupLayout.StampPath(snapshot));
        }
    }

    /// <summary>Reserve auf dem Sicherungsziel über den Datenbankstand hinaus – für Begleitdatei, Liste und neue Belege.</summary>
    internal const long TargetReserveBytes = 64L * 1024 * 1024;

    /// <summary>Ist das Ziel noch da und nimmt es noch etwas an? Sonst liegt ein Fehler nicht an der einzelnen Datei.</summary>
    private static bool TargetIsThere(string target)
    {
        try
        {
            return File.Exists(Path.Combine(target, BackupLayout.MarkerFile)) && FreeBytes(target) is not < 1024 * 1024;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Wie viel Platz das Ziel noch hat – im Test von Hand zu setzen.</summary>
    internal Func<string, long?> FreeSpace { get; set; } = FreeBytes;

    /// <summary>Hat das Ziel Platz für einen weiteren Stand? Lässt es sich nicht ermitteln, zeigt es der Versuch.</summary>
    private bool HasRoom(string target, out long free)
    {
        free = FreeSpace(target) ?? long.MaxValue;
        return DatabaseBytes() is not { } needed || free >= needed + TargetReserveBytes;
    }

    /// <summary>Freier Platz am Ziel; <c>null</c>, wenn er sich nicht ermitteln lässt (etwa bei einer Netzwerkfreigabe).</summary>
    private static long? FreeBytes(string folder)
    {
        try
        {
            return new DriveInfo(folder).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private long? DatabaseBytes()
    {
        try
        {
            var database = new FileInfo(storage.DatabaseFile);
            return database.Exists ? database.Length : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private async Task<bool> SourceIsIntactAsync(ArchiveDocument document, CancellationToken cancellationToken)
    {
        try
        {
            return storage.Exists(document.StoragePath) && await storage.HashAsync(document.StoragePath, cancellationToken) == document.Sha256;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static async Task<string> HashAsync(string file, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return await ArchiveHash.Sha256HexAsync(stream, cancellationToken);
    }

    private static string ReadMe(DateTime now, int documents, string? seal)
    {
        var text = new StringBuilder();
        text.Append("Sicherung von RechnungsWerk\r\n");
        text.Append("===========================\r\n\r\n");
        text.Append($"Stand:   {Display.Timestamp(now)}\r\n");
        text.Append($"Belege:  {documents}\r\n");
        if (seal is not null)
        {
            text.Append($"Siegel:  {seal}\r\n");
        }

        text.Append("\r\nInhalt\r\n------\r\n");
        text.Append($"{BackupLayout.ArchiveFolder}/        alle Belege unverändert im Originalformat. Der Dateiname ist die\r\n");
        text.Append("                SHA-256-Prüfsumme des Inhalts; welche Datei zu welchem Beleg gehört,\r\n");
        text.Append($"                steht in der {BackupLayout.ListFile}.\r\n");
        text.Append($"{BackupLayout.ListFile}  alle Belege mit Lieferant, Nummer, Datum, Betrag und Datei\r\n");
        text.Append("                (öffnet sich in Excel und LibreOffice)\r\n");
        text.Append($"{BackupLayout.DatabaseFolder}/      Stände der Datenbank: je Tag der jüngste, {KeptDays} Tage zurück\r\n");
        text.Append("\r\nDie Sicherung ist nicht verschlüsselt. Bewahre sie so sicher auf wie die Rechnungen selbst.\r\n");
        text.Append("\r\nWiederherstellen\r\n----------------\r\n");
        text.Append("Auf einem Rechner mit frisch installiertem RechnungsWerk, bevor dort ein Konto angelegt ist.\r\n\r\n");
        text.Append("Windows-Programm: RechnungsWerk beenden, dann in der Eingabeaufforderung:\r\n");
        text.Append("    \"%LOCALAPPDATA%\\Programs\\RechnungsWerk\\RechnungsWerk.exe\" --wiederherstellen \"X:\\Pfad\\zu\\dieser\\Sicherung\"\r\n\r\n");
        text.Append("Docker, im RechnungsWerk-Ordner (den Pfad zu dieser Sicherung einsetzen):\r\n");
        text.Append("    docker compose stop web\r\n");
        text.Append("    docker compose run --rm -v \"/pfad/zu/dieser/sicherung:/sicherung:ro\" web --wiederherstellen /sicherung\r\n");
        text.Append("    docker compose start web\r\n\r\n");
        text.Append("Wiederhergestellt wird nur in einen leeren Datenordner – vorhandene Daten überschreibt der Befehl nie.\r\n");
        text.Append("Steht RechnungsWerk auf diesem Rechner schon mit Daten, benenne vorher seinen Datenordner um.\r\n");
        text.Append("Der Befehl nimmt den neuesten Stand, rechnet am Ende jede Datei nach und sagt, ob alles da ist. Einen älteren\r\n");
        text.Append($"Stand aus dem Ordner „{BackupLayout.DatabaseFolder}“ wählst du mit {StartCommandNames.Snapshot} <Dateiname> hinter dem Befehl.\r\n");
        text.Append("Danach: anmelden wie bisher und unter „Einstellungen“ das Passwort oder den geheimen Schlüssel für den\r\n");
        text.Append("Versand, den Sicherungsordner, den Eingangsordner und die Adresse für das Siegel neu eintragen – sie werden\r\n");
        text.Append("aus Sicherheitsgründen nicht mit wiederhergestellt. Vor der nächsten Rechnung die Rechnungsnummer unter\r\n");
        text.Append("„Einstellungen → Firma“ prüfen: Was nach dem Stand der Sicherung geschrieben wurde, fehlt, und keine Nummer\r\n");
        text.Append("darf doppelt vergeben werden.\r\n");
        return text.ToString();
    }

    /// <summary>Kopien in der Sicherung sind für alle lesbar und schreibgeschützt – sie gehören dem, dem die Platte gehört.</summary>
    private static void MakeReadable(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
            }
            else
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Manche Netzlaufwerke kennen keinen Schreibschutz – die Kopie ist trotzdem vollständig und geprüft.
        }
    }

    private static void SetAside(string path)
    {
        var aside = path + ArchiveStorage.DamagedSuffix;
        for (var counter = 2; File.Exists(aside); counter++)
        {
            aside = $"{path}.{counter}{ArchiveStorage.DamagedSuffix}";
        }

        File.SetAttributes(path, FileAttributes.Normal);
        File.Move(path, aside);
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Wird beim nächsten Lauf erneut versucht.
        }
    }

    private static string Shorten(string message)
    {
        var line = message.ReplaceLineEndings(" ").Trim();
        return line.Length <= 400 ? line : line[..400] + "…";
    }
}

/// <summary>Die Namen der Befehle – an einer Stelle, damit Meldungen und Befehlszeile dasselbe sagen.</summary>
public static class StartCommandNames
{
    public const string Stop = "--beenden";
    public const string Restore = "--wiederherstellen";
    public const string Snapshot = "--stand";
    public const string AdminPassword = "--admin-passwort";
}

/// <summary>Eine begonnene Wiederherstellung ist nicht zu Ende; <see cref="Exception.Message"/> darf angezeigt werden.</summary>
public sealed class RestoreUnfinishedException(string message) : Exception(message);

/// <summary>Spielt eine Sicherung in einen leeren Datenordner zurück (Befehlszeile <c>--wiederherstellen</c>).</summary>
public static class ArchiveRestore
{
    public const string RunningFile = "wiederherstellung-laeuft.txt";
    public const string DoneFile = "wiederhergestellt.json";

    /// <summary>So beginnt die Meldung, wenn der Stand eingesetzt wurde – auch wenn einzelne Dateien fehlen.</summary>
    public const string Applied = "Wiederhergestellt aus ";

    /// <summary>Vermerk für den nächsten Start: Der Datenbestand stammt aus einer Sicherung.</summary>
    /// <param name="Snapshot">Dateiname des Stands.</param>
    /// <param name="Seal">Siegel des Protokolls darin.</param>
    /// <param name="At">Zeitpunkt in UTC.</param>
    /// <param name="Problems">Wie viele Dateien fehlten oder sich nicht lesen ließen. Dann darf der Befehl noch einmal kommen.</param>
    public sealed record Restored(string Snapshot, string? Seal, DateTime At, int Problems = 0);

    /// <param name="source">Ordner der Sicherung.</param>
    /// <param name="paths">Der Datenordner, in den zurückgespielt wird.</param>
    /// <param name="snapshotName">Dateiname eines bestimmten Stands aus dem Ordner „datenbank“; sonst der jüngste lesbare.</param>
    public static (bool Ok, string Message) Run(string? source, DataPaths paths, string? snapshotName = null)
    {
        source = FormRules.CleanFolder(source);
        if (string.IsNullOrWhiteSpace(source) || !Directory.Exists(source))
        {
            return (false, $"Bitte gib den Ordner der Sicherung an: {StartCommandNames.Restore} <Ordner>");
        }

        source = Path.GetFullPath(source);
        if (ArchiveSettingsService.IsSameOrInside(source, paths.Root))
        {
            return (false, "Die Sicherung liegt im Datenordner selbst. Bitte zuerst an einen anderen Ort kopieren.");
        }

        // Der jüngste lesbare Stand – auch wenn bei seinem Lauf eine Datei fehlte oder der Lauf abbrach: Seine Datenbank
        // und sein Protokoll sind die neuesten, und was an Dateien fehlt, sagt das Nachrechnen am Ende. Ein älterer
        // „vollständiger“ Stand ließe still alles weg, was seither dazugekommen ist; wer ihn will, nennt ihn.
        // Geprüft wird nur, was gebraucht wird: Jeden Stand zu öffnen dauert bei einer großen Datenbank.
        var all = BackupLayout.Snapshots(source);
        string? snapshot;
        if (snapshotName is null)
        {
            snapshot = all.FirstOrDefault(BackupLayout.IsUsable);
            if (snapshot is null)
            {
                return (false, $"In {source} liegt kein lesbarer Stand von RechnungsWerk (Ordner „{BackupLayout.DatabaseFolder}“).");
            }
        }
        else
        {
            snapshot = all.FirstOrDefault(s => string.Equals(Path.GetFileName(s), snapshotName.Trim(), StringComparison.OrdinalIgnoreCase));
            if (snapshot is null || !BackupLayout.IsUsable(snapshot))
            {
                return (false, $"Den Stand „{snapshotName}“ gibt es in dieser Sicherung nicht, oder er lässt sich nicht lesen. Vorhanden: "
                               + (all.Count == 0 ? "keiner" : string.Join(", ", all.Select(Path.GetFileName))));
            }
        }

        // Ein abgebrochener Lauf darf fortgesetzt werden – der normale Start ist währenddessen gesperrt, gearbeitet hat
        // hier also niemand. Dann liegen schon Belegdateien da, und die Datenbank fehlt (sie kommt zuletzt) oder ist,
        // wenn der Vermerk „wiederhergestellt“ schon liegt, der unberührte Stand aus der Sicherung. Dasselbe gilt, wenn beim
        // letzten Mal Dateien fehlten: Der erste Start räumt diesen Vermerk weg – liegt er noch, hat hier niemand gearbeitet.
        // In jedem anderen Fall heißen Konten, Rechnungen oder Belege in der Datenbank: Hier wird gearbeitet.
        var running = Path.Combine(paths.Root, RunningFile);
        var done = Path.Combine(paths.Root, DoneFile);
        var resumed = File.Exists(running);
        if (!(File.Exists(done) && (resumed || ReadRestored(done) is { Problems: > 0 })) && !IsFresh(paths, allowArchiveFiles: resumed))
        {
            return (false, $"Der Datenordner {paths.Root} enthält bereits Daten. Wiederhergestellt wird nur in einen leeren Datenordner – so wird nie etwas überschrieben.");
        }

        var report = new StringBuilder();
        var failures = 0;
        try
        {
            // Der Vermerk erlaubt, einen abgebrochenen Lauf (Stick abgezogen, Platte voll) einfach zu wiederholen.
            File.WriteAllText(running, $"Wiederherstellung aus {source}, begonnen {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC");
            foreach (var leftover in new[] { paths.Database, paths.Database + "-wal", paths.Database + "-shm", paths.SetupCode, done })
            {
                File.Delete(leftover);
            }

            // Erst die Belege, die Datenbank zuletzt: Bricht der Lauf ab, sieht der Datenordner nie wie ein fertiger Stand aus.
            // Zurück kommt nur, was der gewählte Stand kennt: Belege, die erst danach archiviert wurden, lägen sonst als
            // Dateien ohne Beleg im Archiv.
            var mirror = Path.Combine(source, BackupLayout.ArchiveFolder);
            var known = KnownFiles(snapshot);
            var copied = 0;
            var later = 0;
            if (Directory.Exists(mirror))
            {
                foreach (var file in Directory.EnumerateFiles(mirror, "*", SearchOption.AllDirectories))
                {
                    var relative = Path.GetRelativePath(mirror, file).Replace('\\', '/');
                    if (!ArchiveStorage.IsValidPath(relative))
                    {
                        // Nur was wie ein Beleg abgelegt ist, kommt ins Archiv zurück.
                        continue;
                    }

                    if (!known.TryGetValue(relative, out var sha256))
                    {
                        later++;
                        continue;
                    }

                    var target = ArchiveStorage.Combine(paths.Archive, relative);
                    try
                    {
                        // Von einem früheren Versuch schon da? Die Länge allein sagt es nicht: Nach einem Stromausfall kann
                        // eine Datei so groß sein wie das Original und trotzdem leer.
                        if (File.Exists(target) && Sha256(target) == sha256)
                        {
                            continue;
                        }

                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        if (File.Exists(target))
                        {
                            ArchiveStorage.Unprotect(target);
                        }

                        File.Copy(file, target, overwrite: true);
                        ArchiveStorage.Protect(target);
                        copied++;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        failures++;
                        report.AppendLine(CultureInfo.InvariantCulture, $"Nicht lesbar: {relative} ({ex.Message})");
                    }
                }
            }

            var temp = paths.Database + ".wiederherstellung";
            File.Copy(snapshot, temp, overwrite: true);
            File.SetAttributes(temp, FileAttributes.Normal);
            var (description, seal, checkedFiles, broken, lost) = PrepareDatabase(temp, paths);
            failures += broken.Count;
            foreach (var line in broken.Take(20))
            {
                report.AppendLine(line);
            }

            // Erst der Vermerk „wiederhergestellt“, dann die Datenbank, zuletzt der Vermerk „läuft“ weg: Liegt eine
            // Datenbank neben beiden Vermerken, ist sie immer die aus der Sicherung – der Start räumt dann nur noch auf.
            File.WriteAllText(done, JsonSerializer.Serialize(new Restored(Path.GetFileName(snapshot), seal, DateTime.UtcNow, failures), JournalWriter.Json));
            File.Move(temp, paths.Database, overwrite: true);
            File.Delete(running);

            var stamp = BackupLayout.ReadStamp(snapshot);
            var summary = new StringBuilder();
            summary.AppendLine(CultureInfo.InvariantCulture, $"{Applied}{Path.GetFileName(snapshot)}: Datenbank und {copied} Belegdateien.");
            summary.AppendLine(stamp switch
            {
                null => "Dieser Stand stammt von einem Sicherungslauf, der nicht zu Ende ging – welche Dateien fehlen, steht unten.",
                { Complete: false } => $"Stand vom {Display.Timestamp(stamp.CreatedAt)}. Bei diesem Sicherungslauf gab es Auffälligkeiten – was fehlt, steht unten.",
                _ => $"Stand vom {Display.Timestamp(stamp.CreatedAt)}, vollständig gesichert.",
            });
            if (stamp is not { Complete: true }
                && all.FirstOrDefault(s => s != snapshot && BackupLayout.ReadStamp(s) is { Complete: true } && BackupLayout.IsUsable(s)) is { } complete)
            {
                summary.AppendLine(CultureInfo.InvariantCulture,
                    $"Jüngster vollständig gesicherter Stand: {Path.GetFileName(complete)} (zurückspielen mit {StartCommandNames.Snapshot} {Path.GetFileName(complete)} in einen leeren Datenordner).");
            }

            if (later > 0)
            {
                summary.AppendLine(CultureInfo.InvariantCulture,
                    $"{(later == 1 ? "Eine Belegdatei gehört" : $"{later} Belegdateien gehören")} zu Belegen, die dieser Stand nicht kennt. Sie bleiben in der Sicherung liegen.");
            }

            summary.AppendLine(description);
            summary.AppendLine((failures, lost.Count) switch
            {
                (0, 0) => $"Nachgerechnet: {checkedFiles} Belege, alle Dateien vorhanden und unverändert.",
                (0, _) => $"Nachgerechnet: {checkedFiles} Belege, alle übrigen Dateien vorhanden und unverändert.",
                _ => $"Nachgerechnet: {checkedFiles} Belege, {failures} Auffälligkeiten:",
            });
            summary.Append(report);
            foreach (var id in lost.Take(20))
            {
                summary.AppendLine(CultureInfo.InvariantCulture, $"Beleg {id}: Die Datei war schon vor dieser Sicherung verloren (bestätigt).");
            }

            if (lost.Count > 20)
            {
                summary.AppendLine(CultureInfo.InvariantCulture, $"… und {lost.Count - 20} weitere, deren Verlust bestätigt ist.");
            }

            if (failures > 0)
            {
                summary.AppendLine("Ließen sich Dateien nicht lesen (Kabel, Laufwerk, Netz), gib denselben Befehl noch einmal, bevor du RechnungsWerk "
                                   + "startest: Was schon da ist, bleibt, nur das Fehlende wird noch einmal geholt.");
            }

            summary.AppendLine("Starte RechnungsWerk und melde dich an wie bisher. Passwort oder geheimen Schlüssel für den Versand, Sicherungsordner, "
                               + "Eingangsordner und die Adresse für das Siegel trägst du unter „Einstellungen“ neu ein.");
            summary.AppendLine("Was nach diesem Stand geschah, fehlt. Hast du seither Rechnungen geschrieben, prüfe vor der nächsten die Nummer unter "
                               + "„Einstellungen → Firma“: Eine schon vergebene Rechnungsnummer darf nicht noch einmal vergeben werden.");
            return (failures == 0, summary.ToString().TrimEnd());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            return (false, $"Die Wiederherstellung ist abgebrochen: {ex.Message}{Environment.NewLine}"
                           + "Behebe die Ursache und gib denselben Befehl noch einmal – er setzt dort fort, wo er aufgehört hat.");
        }
    }

    internal static Restored? ReadRestored(string file)
    {
        try
        {
            return JsonSerializer.Deserialize<Restored>(File.ReadAllText(file), JournalWriter.Json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static string Sha256(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream));
    }

    /// <summary>Ablageorte aller Belege, die der Stand kennt und die noch nicht nach Fristende gelöscht sind, mit ihrer Prüfsumme.</summary>
    private static Dictionary<string, string> KnownFiles(string snapshot)
    {
        var known = new Dictionary<string, string>(StringComparer.Ordinal);
        using var connection = BackupLayout.Open(snapshot, SqliteOpenMode.ReadOnly);
        if (!BackupLayout.HasTable(connection, "ArchiveDocuments"))
        {
            return known;
        }

        using var command = connection.CreateCommand();
        command.CommandText = "SELECT StoragePath, Sha256 FROM ArchiveDocuments WHERE DisposedAt IS NULL";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            known[reader.GetString(0)] = reader.GetString(1);
        }

        return known;
    }

    /// <summary>
    /// Richtet den wiederhergestellten Stand für diesen Rechner her und rechnet seine Belegdateien nach. Ordner, Kennung
    /// und Siegel-Adresse aus der Sicherung gelten hier nicht mehr – und eine verfälschte Sicherung soll die nächste
    /// Tagessicherung nicht an einen fremden Ort lenken können.
    /// </summary>
    private static (string Description, string? Seal, int Checked, List<string> Broken, List<int> Lost) PrepareDatabase(string databaseFile, DataPaths paths)
    {
        using var connection = BackupLayout.Open(databaseFile, SqliteOpenMode.ReadWrite);
        var broken = new List<string>();
        var lost = new List<int>();
        if (!BackupLayout.HasTable(connection, "ArchiveDocuments"))
        {
            // Stand aus einer Version ohne Archiv: nichts herzurichten, nichts nachzurechnen.
            return ("Der Stand stammt aus einer Version ohne Archiv.", null, 0, broken, lost);
        }

        using (var reset = connection.CreateCommand())
        {
            reset.CommandText = "UPDATE ArchiveSettings SET BackupFolder = NULL, BackupMarker = NULL, WatchFolder = NULL, WatchFolderEnabled = 0, SealRecipient = NULL";
            reset.ExecuteNonQuery();
        }

        var admins = BackupLayout.Scalar(connection, "SELECT group_concat(Email, ', ') FROM AspNetUsers WHERE Role = 'Admin' AND IsActive = 1");
        var seal = BackupLayout.Scalar(connection, "SELECT Sequence || ':' || Hash FROM ArchiveJournal ORDER BY Sequence DESC LIMIT 1");
        var description = $"Administratoren: {admins ?? "keine"}" + (seal is null ? "" : $"{Environment.NewLine}Siegel des Stands: {seal}");

        var count = 0;
        var confirmed = ArchiveLosses.Load(connection);
        using var documents = connection.CreateCommand();
        documents.CommandText = "SELECT Id, StoragePath, Sha256 FROM ArchiveDocuments WHERE DisposedAt IS NULL ORDER BY Id";
        using var reader = documents.ExecuteReader();
        while (reader.Read())
        {
            count++;
            var id = reader.GetInt32(0);
            string? problem = null;
            try
            {
                var file = ArchiveStorage.Combine(paths.Archive, reader.GetString(1));
                if (!File.Exists(file))
                {
                    problem = "Die Datei fehlt in der Sicherung.";
                }
                else if (Sha256(file) != reader.GetString(2))
                {
                    problem = "Die Datei stimmt nicht mit ihrer Prüfsumme überein.";
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                problem = "Die Datei lässt sich nicht lesen.";
            }

            if (problem is not null && confirmed.Contains(id))
            {
                lost.Add(id);
            }
            else if (problem is not null)
            {
                broken.Add($"Beleg {id}: {problem}");
            }
        }

        return (description, seal, count, broken, lost);
    }

    /// <summary>
    /// Wurde in diesem Datenordner eine Wiederherstellung begonnen und nicht beendet? Dann fehlt die Datenbank noch oder
    /// es liegt nur ein Teil der Belege da – starten darf die Anwendung so nicht. Brach der Lauf erst ganz am Ende ab
    /// (Datenbank eingesetzt, nur der Vermerk liegt noch), ist er fertig: Der Vermerk geht, der Start läuft.
    /// </summary>
    public static bool IsUnfinished(DataPaths paths)
    {
        var running = Path.Combine(paths.Root, RunningFile);
        if (!File.Exists(running))
        {
            return false;
        }

        if (!File.Exists(Path.Combine(paths.Root, DoneFile)) || !File.Exists(paths.Database) || !BackupLayout.IsUsable(paths.Database))
        {
            return true;
        }

        try
        {
            File.Delete(running);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    internal static string UnfinishedMessage(DataPaths paths) =>
        $"In {paths.Root} wurde eine Wiederherstellung begonnen und nicht beendet. Gib den Befehl noch einmal: "
        + $"{StartCommandNames.Restore} <Ordner der Sicherung>";

    /// <summary>Leer oder nur frisch gestartet: keine Konten, keine Rechnungen, keine Belege.</summary>
    private static bool IsFresh(DataPaths paths, bool allowArchiveFiles = false)
    {
        if (!allowArchiveFiles && Directory.Exists(paths.Archive) && Directory.EnumerateFiles(paths.Archive, "*", SearchOption.AllDirectories).Any())
        {
            return false;
        }

        if (!File.Exists(paths.Database))
        {
            return true;
        }

        try
        {
            using var connection = BackupLayout.Open(paths.Database, SqliteOpenMode.ReadOnly);
            foreach (var table in new[] { "AspNetUsers", "Invoices", "Customers", "ArchiveDocuments" })
            {
                if (BackupLayout.HasTable(connection, table) && BackupLayout.Scalar(connection, $"SELECT COUNT(*) FROM \"{table}\"") != "0")
                {
                    return false;
                }
            }

            return true;
        }
        catch (SqliteException)
        {
            // Eine Datei, die sich nicht lesen lässt, wird nicht überschrieben.
            return false;
        }
    }
}
