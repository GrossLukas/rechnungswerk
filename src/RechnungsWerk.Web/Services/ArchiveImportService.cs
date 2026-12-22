using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;

namespace RechnungsWerk.Web.Services;

/// <summary>Was in einem Ordner liegt – gezählt, bevor etwas ins Archiv geht.</summary>
/// <param name="Folder">Der Ordner, vollständig ausgeschrieben.</param>
/// <param name="Files">Dateien, die übernommen würden.</param>
/// <param name="Bytes">Ihre Größe zusammen.</param>
/// <param name="OtherFormat">Dateien in einem Format, das das Archiv nicht annimmt.</param>
/// <param name="TooLarge">Dateien über der Größengrenze.</param>
/// <param name="Empty">Leere Dateien.</param>
public sealed record ImportPreview(string Folder, int Files, long Bytes, int OtherFormat, int TooLarge, int Empty)
{
    public int Skipped => OtherFormat + TooLarge + Empty;
}

public enum ImportState
{
    Idle,
    Running,
    Finished,

    /// <summary>Angehalten – von einer Person oder weil das Programm beendet wurde. Ein neuer Lauf macht dort weiter.</summary>
    Stopped,
    Failed,
}

public sealed record ImportRejection(string File, string Reason);

/// <summary>Stand einer Übernahme. Bleibt nach dem Ende stehen, bis jemand ihn schließt oder eine neue beginnt.</summary>
public sealed record ImportProgress(ImportState State, string? Folder, int Total, int Done, int Archived, int Duplicates, int Restored, int Rejected,
    IReadOnlyList<ImportRejection> Rejections, string? Error)
{
    public static readonly ImportProgress None = new(ImportState.Idle, null, 0, 0, 0, 0, 0, 0, [], null);

    public bool IsRunning => State == ImportState.Running;
}

/// <summary>
/// Übernimmt vorhandene Rechnungen aus einem Ordner samt Unterordnern ins Archiv – für den Anfang, wenn schon ein Bestand
/// da ist. Die Dateien bleiben an ihrem Ort; ins Archiv kommt eine Kopie. Der Lauf arbeitet im Hintergrund weiter, auch
/// wenn die Seite geschlossen wird, und lässt sich gefahrlos wiederholen: Was schon im Archiv liegt, erkennt es an der
/// Prüfsumme.
/// </summary>
public sealed class ArchiveImportService(IServiceScopeFactory scopes, DataPaths paths, IHostApplicationLifetime lifetime, ILogger<ArchiveImportService> logger)
{
    /// <summary>Mehr nimmt ein Lauf nicht an – ein versehentlich gewähltes Laufwerk soll das Archiv nicht füllen.</summary>
    public const int MaxFiles = 50_000;

    public const int MaxListedRejections = 200;

    internal const string AlreadyRunning = "Es läuft schon eine Übernahme.";
    internal const string NothingToDo = "In diesem Ordner liegt nichts, was sich archivieren lässt.";
    internal const string TooMany = "In diesem Ordner liegen mehr als 50.000 Dateien. Übernimm die Unterordner einzeln.";
    internal const string PasswordWrong = PasswordConfirmation.Wrong;
    internal const string PasswordNeeded = "Zum Übernehmen gib dein Passwort ein.";

    private static readonly HashSet<string> Extensions =
        new(Enum.GetValues<ArchiveFileKind>().SelectMany(kind => kind.AcceptedExtensions()), StringComparer.OrdinalIgnoreCase);

    private readonly Lock gate = new();
    private ImportProgress progress = ImportProgress.None;
    private CancellationTokenSource? stop;
    private Task? job;

    public ImportProgress Progress
    {
        get
        {
            lock (gate)
            {
                return progress;
            }
        }
    }

    /// <summary>Für die Tests: wartet, bis der laufende Lauf zu Ende ist.</summary>
    internal Task Completion
    {
        get
        {
            lock (gate)
            {
                return job ?? Task.CompletedTask;
            }
        }
    }

    /// <summary>Zählt, was in dem Ordner liegt. Liest keine Datei und ändert nichts.</summary>
    public (ImportPreview? Preview, string? Problem) Scan(string? folder, Actor actor)
    {
        if (!actor.IsAdmin)
        {
            return (null, ArchiveService.NotAllowed);
        }

        if (CheckFolder(folder, out var full) is { } problem)
        {
            return (null, problem);
        }

        try
        {
            var (files, preview) = Collect(full);
            return files is null ? (null, TooMany) : (preview, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, "Dieser Ordner lässt sich nicht lesen.");
        }
    }

    /// <summary>Beginnt die Übernahme im Hintergrund. Das Passwort bestätigt sie: Was im Archiv liegt, bleibt dort.</summary>
    public async Task<ServiceResult> StartAsync(string? folder, string? password, Actor actor, CancellationToken cancellationToken = default)
    {
        if (!actor.IsAdmin)
        {
            return ServiceResult.Fail(ArchiveService.NotAllowed);
        }

        if (CheckFolder(folder, out var full) is { } problem)
        {
            return ServiceResult.FailAt(nameof(folder), problem);
        }

        List<string>? files;
        ImportPreview preview;
        try
        {
            (files, preview) = Collect(full);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ServiceResult.FailAt(nameof(folder), "Dieser Ordner lässt sich nicht lesen.");
        }

        if (files is null)
        {
            return ServiceResult.FailAt(nameof(folder), TooMany);
        }

        if (files.Count == 0)
        {
            return ServiceResult.FailAt(nameof(folder), NothingToDo);
        }

        await using (var scope = scopes.CreateAsyncScope())
        {
            if (await scope.ServiceProvider.GetRequiredService<ArchiveLedger>().ClockProblemAsync(cancellationToken) is { } clock)
            {
                return ServiceResult.Fail(clock);
            }

            if (await scope.ServiceProvider.GetRequiredService<PasswordConfirmation>().CheckAsync(actor, password, PasswordNeeded) is { } refused)
            {
                return ServiceResult.FailAt(nameof(password), refused);
            }

            await using var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(cancellationToken);
            if (!await ArchiveService.IsStillAdminAsync(db, actor, cancellationToken))
            {
                return ServiceResult.Fail(ArchiveService.NotAllowed);
            }
        }

        if (paths.FreeBytes() is { } free && free < preview.Bytes + DataPaths.ReserveBytes)
        {
            return ServiceResult.Fail(
                $"Auf dem Datenträger ist zu wenig Platz: Die Dateien brauchen {Megabytes(preview.Bytes)} MB, frei sind {Megabytes(free)} MB.");
        }

        lock (gate)
        {
            if (progress.IsRunning)
            {
                return ServiceResult.Fail(AlreadyRunning);
            }

            stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
            progress = ImportProgress.None with { State = ImportState.Running, Folder = full, Total = files.Count };
            var token = stop.Token;
            job = Task.Run(() => RunAsync(full, files, actor, token), CancellationToken.None);
        }

        return ServiceResult.Ok();
    }

    /// <summary>Hält den laufenden Lauf an. Was schon archiviert ist, bleibt; ein neuer Lauf macht weiter.</summary>
    public void Stop(Actor actor)
    {
        if (!actor.IsAdmin)
        {
            return;
        }

        lock (gate)
        {
            stop?.Cancel();
        }
    }

    /// <summary>Räumt das Ergebnis des letzten Laufs weg.</summary>
    public void Dismiss(Actor actor)
    {
        if (!actor.IsAdmin)
        {
            return;
        }

        lock (gate)
        {
            if (!progress.IsRunning)
            {
                progress = ImportProgress.None;
            }
        }
    }

    private async Task RunAsync(string folder, List<string> files, Actor actor, CancellationToken cancellationToken)
    {
        var rejections = new List<ImportRejection>();
        var (done, archived, duplicates, restored, rejected) = (0, 0, 0, 0, 0);
        var state = ImportState.Finished;
        string? error = null;

        void Reject(string file, string reason)
        {
            rejected++;
            if (rejections.Count < MaxListedRejections)
            {
                rejections.Add(new ImportRejection(file, reason));
            }
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var archive = scope.ServiceProvider.GetRequiredService<ArchiveService>();
            foreach (var relative in files)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    state = ImportState.Stopped;
                    break;
                }

                byte[]? content = null;
                try
                {
                    // Seit dem Zählen kann sich die Datei verändert haben – deshalb hier noch einmal nachsehen.
                    var info = new FileInfo(Path.Combine(folder, relative));
                    if (!info.Exists)
                    {
                        Reject(relative, "Die Datei ist nicht mehr da.");
                    }
                    else if (info.Length is 0 or > ArchiveFileInspector.MaxFileBytes)
                    {
                        Reject(relative, info.Length == 0 ? "leer" : $"größer als {ArchiveFileInspector.MaxFileBytes / (1024 * 1024)} MB");
                    }
                    else
                    {
                        content = await File.ReadAllBytesAsync(info.FullName, cancellationToken);
                    }
                }
                catch (OperationCanceledException)
                {
                    state = ImportState.Stopped;
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Gerade geöffnet, ohne Leserecht, Netzlaufwerk kurz weg: Diese eine Datei bleibt aus, der Rest läuft weiter.
                    Reject(relative, "Die Datei lässt sich nicht lesen.");
                }

                if (content is not null)
                {
                    ArchiveResult result;
                    try
                    {
                        result = await archive.ArchiveAsync(new ArchiveUpload(Path.GetFileName(relative), content, ArchiveSource.Import, relative), actor, cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        state = ImportState.Stopped;
                        break;
                    }

                    switch (result.Outcome)
                    {
                        case ArchiveOutcome.Archived:
                            archived++;
                            break;
                        case ArchiveOutcome.Duplicate:
                            duplicates++;
                            break;
                        case ArchiveOutcome.Restored:
                            restored++;
                            break;
                        default:
                            Reject(relative, result.Message ?? "Diese Datei ließ sich nicht archivieren.");
                            break;
                    }

                    if (result.Outcome == ArchiveOutcome.Rejected && result.Message == ArchiveService.DiskFull)
                    {
                        // Jede weitere Datei scheiterte genauso.
                        done++;
                        state = ImportState.Failed;
                        error = ArchiveService.DiskFull;
                        break;
                    }
                }

                done++;
                lock (gate)
                {
                    progress = progress with { Done = done, Archived = archived, Duplicates = duplicates, Restored = restored, Rejected = rejected, Rejections = rejections.ToList() };
                }
            }
        }
        catch (Exception ex)
        {
            // Datenträger weg, Datenbank gesperrt: Der Lauf endet, das Erreichte bleibt.
            logger.LogError(ex, "Die Übernahme aus {Folder} ist abgebrochen", folder);
            state = ImportState.Failed;
            error = "Die Übernahme ist abgebrochen. Was schon archiviert ist, bleibt; starte sie noch einmal, dann macht sie weiter.";
        }

        if (!lifetime.ApplicationStopping.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<ArchiveLedger>().AppendAsync(actor, ArchiveAction.ImportFinished,
                    new { folder, files = files.Count, archived, duplicates, restored, rejected, complete = state == ImportState.Finished }, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Das Ende der Übernahme ließ sich nicht ins Protokoll schreiben");
            }
        }

        logger.LogInformation("Übernahme aus {Folder}: {Archived} archiviert, {Duplicates} schon vorhanden, {Rejected} abgelehnt ({State})",
            folder, archived, duplicates, rejected, state);
        lock (gate)
        {
            progress = progress with
            {
                State = state, Done = done, Archived = archived, Duplicates = duplicates, Restored = restored, Rejected = rejected,
                Rejections = rejections, Error = error,
            };
            stop?.Dispose();
            stop = null;
        }
    }

    /// <summary>Der Ordner muss ausgeschrieben sein, vorhanden und weder ein ganzes Laufwerk noch der Datenordner selbst.</summary>
    internal string? CheckFolder(string? folder, out string full)
    {
        full = "";
        if (string.IsNullOrWhiteSpace(folder) || !ArchiveSettingsService.TryFullPath(folder.Trim(), out full))
        {
            return "Bitte gib den vollständigen Pfad an, z. B. C:\\Buchhaltung\\Rechnungen oder /rechnungen.";
        }

        if (!Directory.Exists(full))
        {
            return "Diesen Ordner gibt es nicht.";
        }

        // „C:\“ oder „/“: Ein ganzes Laufwerk ist nie ein Rechnungsordner. Eine Netzwerkfreigabe (\\server\freigabe) schon.
        var root = Path.GetPathRoot(full) ?? "";
        var isRoot = string.Equals(Path.TrimEndingDirectorySeparator(full), Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase);
        if (isRoot && !root.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return "Ein ganzes Laufwerk lässt sich nicht übernehmen. Wähle den Ordner mit den Rechnungen.";
        }

        if (ArchiveSettingsService.IsSameOrInside(full, paths.Root) || ArchiveSettingsService.IsSameOrInside(paths.Root, full))
        {
            return "Der Ordner darf nicht der Datenordner von RechnungsWerk sein und ihn nicht enthalten.";
        }

        return null;
    }

    /// <summary>
    /// Sammelt, was übernommen würde, als Pfade unterhalb des Ordners – in fester Reihenfolge, damit ein wiederholter
    /// Lauf dieselbe Reihenfolge hat. Gibt statt der Liste <c>null</c> zurück, wenn es zu viele Dateien sind.
    /// </summary>
    private static (List<string>? Files, ImportPreview Preview) Collect(string folder)
    {
        var files = new List<string>();
        long bytes = 0;
        var (other, tooLarge, empty) = (0, 0, 0);
        var pending = new Stack<string>();
        pending.Push(folder);
        while (pending.Count > 0)
        {
            var current = pending.Pop();

            // Eine Sicherung von RechnungsWerk enthält das Archiv selbst – die übernimmt man nicht in sich hinein.
            if (File.Exists(Path.Combine(current, BackupLayout.MarkerFile)))
            {
                continue;
            }

            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(current).EnumerateFileSystemInfos();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or DirectoryNotFoundException)
            {
                // Ein Unterordner ohne Leserecht hält den Rest nicht auf.
                continue;
            }

            foreach (var entry in entries)
            {
                if ((entry.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                {
                    continue;
                }

                if (entry is DirectoryInfo directory)
                {
                    // Verknüpfte Ordner könnten im Kreis führen.
                    if ((directory.Attributes & FileAttributes.ReparsePoint) == 0)
                    {
                        pending.Push(directory.FullName);
                    }

                    continue;
                }

                var file = (FileInfo)entry;
                if (!Extensions.Contains(file.Extension))
                {
                    other++;
                }
                else if (file.Length == 0)
                {
                    empty++;
                }
                else if (file.Length > ArchiveFileInspector.MaxFileBytes)
                {
                    tooLarge++;
                }
                else
                {
                    if (files.Count >= MaxFiles)
                    {
                        return (null, new ImportPreview(folder, files.Count, bytes, other, tooLarge, empty));
                    }

                    files.Add(Path.GetRelativePath(folder, file.FullName));
                    bytes += file.Length;
                }
            }
        }

        files.Sort(StringComparer.OrdinalIgnoreCase);
        return (files, new ImportPreview(folder, files.Count, bytes, other, tooLarge, empty));
    }

    private static long Megabytes(long bytes) => (bytes + (1024 * 1024) - 1) / (1024 * 1024);
}
