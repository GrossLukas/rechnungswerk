using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Web.Infrastructure;
using RechnungsWerk.Web.Services;

namespace RechnungsWerk.Web.Data;

/// <summary>Die Datenbank stammt aus einer neueren Programmversion; <see cref="Exception.Message"/> darf angezeigt werden.</summary>
public sealed class DatabaseTooNewException(string message) : Exception(message);

public static class DatabaseInitializer
{
    public const string PreUpdateFolder = "vor-update";

    /// <summary>
    /// Liegt im Datenordner, solange ein Update die Sperren des Archivs entfernt hat. Fällt der Strom aus, bevor sie wieder
    /// stehen, sagt der nächste Start daran, dass es das Update war – und nicht jemand, der sie entfernt hat.
    /// </summary>
    internal const string UpdateRunningFile = "update-laeuft.txt";

    /// <summary>Bringt die Datenbank auf den neuesten Stand und legt bei offener Ersteinrichtung den Einrichtungscode an.</summary>
    /// <exception cref="DatabaseTooNewException">wenn die Datenbank Stände enthält, die dieses Programm nicht kennt.</exception>
    public static async Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>();
        var paths = scope.ServiceProvider.GetRequiredService<DataPaths>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DatabaseInitializer).FullName!);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);

        var applied = (await db.Database.GetAppliedMigrationsAsync(cancellationToken)).ToList();
        var known = db.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);
        if (applied.FirstOrDefault(m => !known.Contains(m)) is { } unknown)
        {
            // Ein älteres Programm über neueren Daten würde Spalten und Sperren nicht kennen – lieber gar nicht starten.
            throw new DatabaseTooNewException(
                $"Die Daten in {paths.Root} stammen aus einer neueren Version von RechnungsWerk (Stand {unknown}). Bitte installiere die aktuelle Version.");
        }

        // Endet ein Start genau beim Migrieren (Fenster geschlossen, Strom weg), hinterlässt er eine Sperre, auf die jeder
        // weitere Start stumm und endlos warten würde. Je Datenordner läuft nur ein Prozess (siehe DataLock) – ein Rest
        // stammt also immer von einem abgebrochenen Lauf.
        await ClearStaleMigrationLockAsync(db, cancellationToken);

        var updateRunning = Path.Combine(paths.Root, UpdateRunningFile);
        var interruptedUpdate = File.Exists(updateRunning);
        var pending = known.Except(applied, StringComparer.Ordinal).Any();
        if (pending)
        {
            if (applied.Count > 0)
            {
                await CopyBeforeUpdateAsync(db, paths, applied[^1], logger, cancellationToken);

                // Die Sperren des Archivs vor der Migration entfernen: Baut sie eine Tabelle neu auf, scheitert SQLite
                // sonst an einem Trigger, der auf die gerade fehlende Tabelle zeigt.
                await File.WriteAllTextAsync(updateRunning, $"Update begonnen {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC", cancellationToken);
                await ArchiveGuards.DropAllAsync(db, cancellationToken);
            }
        }

        await db.Database.MigrateAsync(cancellationToken);

        // WAL erlaubt Lesen, während geschrieben wird – angenehmer bei mehreren offenen Tabs.
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", cancellationToken);

        // Sperren (wieder) anlegen. Fehlen sie ohne Migration, hat sie jemand entfernt – das kommt ins Protokoll.
        var restored = await ArchiveGuards.EnsureAsync(db, cancellationToken);
        var ledger = scope.ServiceProvider.GetRequiredService<ArchiveLedger>();
        if (restored.Count > 0 && !pending)
        {
            var guards = string.Join(", ", restored);
            logger.LogError("Sperren des Archivs fehlten oder waren verändert und wurden wiederhergestellt: {Guards}", guards);
            await ledger.AppendOrDeferAsync(Actor.System, ArchiveAction.GuardsRestored, new { guards, afterUpdate = interruptedUpdate ? true : (bool?)null },
                cancellationToken);
        }

        File.Delete(updateRunning);
        await NoteRestoreAsync(db, paths, ledger, logger, cancellationToken);
        await ledger.WritePendingAsync(cancellationToken);

        if (!await db.Users.AnyAsync(cancellationToken))
        {
            var setupCode = scope.ServiceProvider.GetRequiredService<SetupCodeStore>();
            setupCode.EnsureCreated();
            setupCode.AnnounceLocation();
        }
    }

    private static async Task ClearStaleMigrationLockAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        var exists = await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM sqlite_master WHERE type = 'table' AND name = '__EFMigrationsLock'")
            .SingleAsync(cancellationToken);
        if (exists > 0)
        {
            await db.Database.ExecuteSqlRawAsync("DELETE FROM \"__EFMigrationsLock\"", cancellationToken);
        }
    }

    /// <summary>
    /// Kopie der Datenbank vor einem Update, im Datenordner unter „vor-update“. Geht bei der Migration etwas schief,
    /// ist der Stand von davor noch da. Die letzten drei bleiben liegen.
    /// </summary>
    private static async Task CopyBeforeUpdateAsync(AppDbContext db, DataPaths paths, string lastMigration, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(paths.Root, PreUpdateFolder)).FullName;
            var copy = Path.Combine(folder, $"rechnungswerk-{DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}-{lastMigration}.db");
            await db.Database.ExecuteSqlAsync($"VACUUM INTO {copy}", cancellationToken);
            foreach (var old in Directory.EnumerateFiles(folder, "rechnungswerk-*.db").OrderByDescending(Path.GetFileName, StringComparer.Ordinal).Skip(3))
            {
                File.Delete(old);
            }

            logger.LogWarning("Vor dem Update wurde die Datenbank nach {Copy} kopiert", copy);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            // Ohne Platz für die Kopie lieber nicht migrieren: Dann bleibt alles, wie es war.
            throw new IOException($"Vor dem Update ließ sich keine Kopie der Datenbank anlegen ({ex.Message}). Es wurde nichts geändert.", ex);
        }
    }

    /// <summary>
    /// Nach <c>--wiederherstellen</c>: Im Protokoll festhalten, dass der Datenbestand aus einer Sicherung stammt, und die
    /// Belegnummern mit Abstand fortsetzen – Nummern, die nach dem gesicherten Stand schon vergeben waren, soll kein
    /// anderer Beleg bekommen.
    /// </summary>
    private static async Task NoteRestoreAsync(AppDbContext db, DataPaths paths, ArchiveLedger ledger, ILogger logger, CancellationToken cancellationToken)
    {
        var note = Path.Combine(paths.Root, ArchiveRestore.DoneFile);
        if (!File.Exists(note))
        {
            return;
        }

        ArchiveRestore.Restored? restored = null;
        try
        {
            restored = JsonSerializer.Deserialize<ArchiveRestore.Restored>(await File.ReadAllTextAsync(note, cancellationToken), JournalWriter.Json);
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            logger.LogWarning(ex, "Der Vermerk über die Wiederherstellung ließ sich nicht lesen");
        }

        await db.Database.ExecuteSqlRawAsync("UPDATE sqlite_sequence SET seq = seq + 1000 WHERE name = 'ArchiveDocuments'", cancellationToken);
        await ledger.AppendOrDeferAsync(Actor.System, ArchiveAction.DataRestored, new { snapshot = restored?.Snapshot, seal = restored?.Seal }, cancellationToken);
        File.Delete(note);
        logger.LogWarning("Der Datenbestand wurde aus der Sicherung {Snapshot} wiederhergestellt", restored?.Snapshot);
    }
}
