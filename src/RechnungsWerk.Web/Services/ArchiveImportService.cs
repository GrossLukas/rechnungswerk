using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;

namespace RechnungsWerk.Web.Services;

/// <summary>Warum die Übernahme eine Datei oder einen ganzen Ordner auslässt. Reihenfolge: Wichtiges zuerst.</summary>
public enum ImportSkipReason
{
    /// <summary>Kein Leserecht – was darin liegt, weiß niemand.</summary>
    Unreadable,
    TooLarge,

    /// <summary>Verweist an einen anderen Ort; verknüpfte Ordner könnten im Kreis führen.</summary>
    Link,
    Hidden,
    Empty,

    /// <summary>Eine Sicherung von RechnungsWerk – die übernimmt man nicht in sich hinein.</summary>
    Backup,

    /// <summary>„._Rechnung.pdf“: legt macOS auf fremden Laufwerken neben jede Datei.</summary>
    MacHelper,
    OtherFormat,
}

/// <param name="Path">Pfad unterhalb des gewählten Ordners.</param>
/// <param name="Reason">Der Grund.</param>
/// <param name="IsFolder">Ein Ordner mit allem, was darin liegt.</param>
public sealed record ImportSkip(string Path, ImportSkipReason Reason, bool IsFolder = false);

/// <summary>Was in einem Ordner liegt – gezählt, bevor etwas ins Archiv geht.</summary>
/// <param name="Folder">Der Ordner, vollständig ausgeschrieben.</param>
/// <param name="Files">Dateien, die übernommen würden.</param>
/// <param name="Bytes">Ihre Größe zusammen.</param>
/// <param name="SkipCounts">Wie viele Dateien und Ordner aus welchem Grund ausbleiben.</param>
/// <param name="Skipped">Dieselben mit Namen, Wichtiges zuerst; bei sehr vielen nur der Anfang (<see cref="ArchiveImportService.MaxNamedSkips"/>).</param>
/// <param name="FreeBytes">Freier Platz, soweit bekannt.</param>
public sealed record ImportPreview(string Folder, int Files, long Bytes, IReadOnlyDictionary<ImportSkipReason, int> SkipCounts, IReadOnlyList<ImportSkip> Skipped,
    long? FreeBytes)
{
    public int SkippedCount => SkipCounts.Values.Sum();

    public int Count(ImportSkipReason reason) => SkipCounts.GetValueOrDefault(reason);

    /// <summary>Liegt noch nichts davon im Archiv, reicht der Platz nicht. Bei einem zweiten Lauf liegt das meiste schon dort.</summary>
    public bool MayNotFit => FreeBytes is { } free && free < Bytes + DataPaths.ReserveBytes;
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

/// <param name="File">Pfad unterhalb des gewählten Ordners.</param>
/// <param name="Text">Was mit ihr ist.</param>
/// <param name="DocumentId">Der Beleg, um den es geht.</param>
public sealed record ImportNote(string File, string Text, int? DocumentId = null);

/// <summary>
/// Stand einer Übernahme. Bleibt nach dem Ende stehen, bis jemand ihn schließt oder eine neue beginnt. Die beiden Listen
/// zeigen nur den Anfang; vollständig stehen sie in <see cref="ArchiveImportService.ReportCsv"/>.
/// </summary>
public sealed record ImportProgress(ImportState State, string? Folder, int Total, int Done, int Archived, int Duplicates, int Restored, int Rejected,
    int Remarked, int Skipped, IReadOnlyList<ImportNote> Rejections, IReadOnlyList<ImportNote> Remarks, string? Error)
{
    public static readonly ImportProgress None = new(ImportState.Idle, null, 0, 0, 0, 0, 0, 0, 0, 0, [], [], null);

    public bool IsRunning => State == ImportState.Running;

    /// <summary>Wie viele der schon vorhandenen Belege in die andere Richtung umgestellt wurden.</summary>
    public int Redirected { get; init; }
}

/// <summary>Eine Übernahme, die nicht zu Ende gelaufen ist – angehalten, abgebrochen oder mit dem Programm beendet.</summary>
public sealed record UnfinishedImport(string Folder, DateTime At, ArchiveDirection? Direction);

/// <summary>
/// Übernimmt vorhandene Rechnungen aus einem Ordner samt Unterordnern ins Archiv – für den Anfang, wenn schon ein Bestand
/// da ist. Die Dateien bleiben an ihrem Ort; ins Archiv kommt eine Kopie. Der Lauf arbeitet im Hintergrund weiter, auch
/// wenn die Seite geschlossen wird, und lässt sich gefahrlos wiederholen: Was schon im Archiv liegt, erkennt es an der
/// Prüfsumme. Was nicht übernommen wird, steht mit Namen und Grund da – eine Rechnung, die unbemerkt fehlt, fällt sonst
/// erst auf, wenn der alte Ordner längst gelöscht ist.
/// </summary>
public sealed class ArchiveImportService(IServiceScopeFactory scopes, DataPaths paths, IHostApplicationLifetime lifetime, ILogger<ArchiveImportService> logger)
{
    /// <summary>Mehr nimmt ein Lauf nicht an – ein versehentlich gewähltes Laufwerk soll das Archiv nicht füllen.</summary>
    public const int MaxFiles = 50_000;

    /// <summary>So viele Zeilen zeigt die Seite je Liste; die vollständige Liste gibt es als Datei.</summary>
    public const int MaxListed = 200;

    /// <summary>So viele ausgelassene Dateien werden beim Namen genannt; gezählt werden alle.</summary>
    public const int MaxNamedSkips = 20_000;

    /// <summary>
    /// So viele Dateien hintereinander dürfen am Archiv selbst scheitern (Datenbank gesperrt, Ordner nicht beschreibbar).
    /// Danach endet der Lauf: Jede weitere scheiterte genauso.
    /// </summary>
    internal const int MaxFailuresInARow = 5;

    internal const string AlreadyRunning = "Es läuft schon eine Übernahme.";
    internal const string NothingToDo = "In diesem Ordner liegt nichts, was sich archivieren lässt.";
    internal const string TooMany = "In diesem Ordner liegen mehr als 50.000 Dateien. Übernimm die Unterordner einzeln.";
    internal const string FolderUnreadable = "Dieser Ordner lässt sich nicht lesen.";
    internal const string PasswordWrong = PasswordConfirmation.Wrong;
    internal const string PasswordNeeded = "Zum Übernehmen gib dein Passwort ein.";
    internal const string NotArchived = "Die Datei ließ sich nicht archivieren.";
    internal const string EndedTheProgram = "Beim Lesen dieser Datei ist RechnungsWerk zweimal abgebrochen. Sie wurde ausgelassen.";
    internal const string ArchiveBlocked =
        "Das Archiv nimmt gerade nichts an. Was schon archiviert ist, bleibt. Behebe die Ursache und starte die Übernahme noch einmal, dann macht sie weiter. "
        + "Einzelheiten stehen im Protokoll des Programms.";
    internal const string Aborted = "Die Übernahme ist abgebrochen. Was schon archiviert ist, bleibt; starte sie noch einmal, dann macht sie weiter.";

    private static readonly HashSet<string> Extensions =
        new(Enum.GetValues<ArchiveFileKind>().SelectMany(kind => kind.AcceptedExtensions()), StringComparer.OrdinalIgnoreCase);

    private readonly Lock gate = new();
    private readonly ReadingMarker marker = new(Path.Combine(paths.Root, "uebernahme-in-arbeit.json"), logger);
    private ImportProgress progress = ImportProgress.None;
    private RunLog log = new([]);
    private CancellationTokenSource? stop;
    private Task? job;

    /// <summary>Für die Tests: was in einem Ordner liegt.</summary>
    internal Func<string, FileSystemInfo[]> ListFolder { get; set; } = folder => new DirectoryInfo(folder).GetFileSystemInfos();

    internal string MarkerFile => marker.File;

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
    public async Task<(ImportPreview? Preview, string? Problem)> ScanAsync(string? folder, Actor actor, CancellationToken cancellationToken = default)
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
            // Ein Netzlaufwerk mit zehntausenden Dateien braucht Minuten – die Seite soll dabei bedienbar bleiben.
            var (files, preview) = await Task.Run(() => Collect(full, cancellationToken), cancellationToken);
            return files is null ? (null, TooMany) : (preview, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, FolderUnreadable);
        }
    }

    /// <summary>Beginnt die Übernahme im Hintergrund. Das Passwort bestätigt sie: Was im Archiv liegt, bleibt dort.</summary>
    /// <param name="direction">Gilt für alles, was selbst nichts darüber sagt. Eine E-Rechnung nennt ihren Rechnungssteller.</param>
    public async Task<ServiceResult> StartAsync(string? folder, ArchiveDirection direction, string? password, Actor actor,
        CancellationToken cancellationToken = default)
    {
        if (!actor.IsAdmin)
        {
            return ServiceResult.Fail(ArchiveService.NotAllowed);
        }

        if (CheckFolder(folder, out var full) is { } problem)
        {
            return ServiceResult.FailAt(nameof(folder), problem);
        }

        // Erst fragen, dann zählen: Ein falsches Passwort soll niemanden Minuten warten lassen.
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

        List<string>? files;
        ImportPreview preview;
        try
        {
            (files, preview) = await Task.Run(() => Collect(full, cancellationToken), cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ServiceResult.FailAt(nameof(folder), FolderUnreadable);
        }

        if (files is null)
        {
            return ServiceResult.FailAt(nameof(folder), TooMany);
        }

        if (files.Count == 0)
        {
            return ServiceResult.FailAt(nameof(folder), NothingToDo);
        }

        // Nur die Reserve ist Pflicht: Bei einem zweiten Lauf liegt das meiste schon im Archiv und braucht keinen Platz
        // mehr. Reicht er unterwegs doch nicht, hält der Lauf an und macht später weiter.
        if (paths.FreeBytes() is { } free && free < DataPaths.ReserveBytes)
        {
            return ServiceResult.Fail(ArchiveService.DiskFull);
        }

        lock (gate)
        {
            if (progress.IsRunning)
            {
                return ServiceResult.Fail(AlreadyRunning);
            }

            stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
            progress = ImportProgress.None with { State = ImportState.Running, Folder = full, Total = files.Count, Skipped = preview.SkippedCount };
            log = new RunLog(preview.Skipped);
            var (token, run) = (stop.Token, log);
            job = Task.Run(() => RunAsync(full, direction, files, preview.SkippedCount, run, actor, token), CancellationToken.None);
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
                (progress, log) = (ImportProgress.None, new RunLog([]));
            }
        }
    }

    /// <summary>
    /// Alles, was nicht oder nicht glatt ins Archiv kam, als Tabelle: ausgelassen, abgelehnt und archiviert mit Vorbehalt.
    /// </summary>
    public string ReportCsv(Actor actor)
    {
        if (!actor.IsAdmin)
        {
            return "";
        }

        lock (gate)
        {
            return Table(log.Rejections.Select(note => ("abgelehnt", note))
                .Concat(log.Remarks.Select(note => ("bitte ansehen", note)))
                .Concat(log.Skips.Select(skip => ("ausgelassen", AsNote(skip)))));
        }
    }

    /// <summary>Dieselbe Tabelle vor dem Start: was der Lauf auslassen würde.</summary>
    public static string SkippedCsv(ImportPreview preview) => Table(preview.Skipped.Select(skip => ("ausgelassen", AsNote(skip))));

    public static ImportNote AsNote(ImportSkip skip) => new(skip.IsFolder ? skip.Path + Path.DirectorySeparatorChar : skip.Path, SkipText(skip.Reason, skip.IsFolder));

    public static string SkipText(ImportSkipReason reason, bool isFolder) => (reason, isFolder) switch
    {
        (ImportSkipReason.Unreadable, true) => "Ordner nicht lesbar – was darin liegt, fehlt",
        (ImportSkipReason.Unreadable, false) => "nicht lesbar",
        (ImportSkipReason.TooLarge, _) => $"größer als {ArchiveFileInspector.MaxFileBytes / (1024 * 1024)} MB",
        (ImportSkipReason.Link, true) => "Verknüpfung auf einen anderen Ordner",
        (ImportSkipReason.Link, false) => "Verknüpfung auf eine andere Datei",
        (ImportSkipReason.Hidden, true) => "versteckter Ordner",
        (ImportSkipReason.Hidden, false) => "versteckte Datei",
        (ImportSkipReason.Empty, _) => "leer",
        (ImportSkipReason.Backup, _) => "Sicherung von RechnungsWerk",
        (ImportSkipReason.MacHelper, _) => "Hilfsdatei von macOS",
        _ => "anderes Format",
    };

    /// <summary>Die letzte Übernahme, falls sie nicht zu Ende gelaufen ist – die Seite bietet dann an weiterzumachen.</summary>
    public async Task<UnfinishedImport?> LastUnfinishedAsync(CancellationToken cancellationToken = default)
    {
        if (Progress.IsRunning)
        {
            return null;
        }

        await using var scope = scopes.CreateAsyncScope();
        await using var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(cancellationToken);
        var last = await LastRunAsync(db, cancellationToken);
        return last?.DataJson is { } data && ArchiveService.ReadText(data, "folder") is { } folder
                && (last.Action == ArchiveAction.ImportStarted || IsIncomplete(data))
            ? new UnfinishedImport(folder, last.At, Enum.TryParse<ArchiveDirection>(ArchiveService.ReadText(data, "direction"), out var direction) ? direction : null)
            : null;
    }

    /// <summary>
    /// Beim Programmstart: Steht im Protokoll der Beginn einer Übernahme ohne ihr Ende, wurde das Programm mittendrin
    /// beendet. Dann bekommt sie ihren Abschluss – sonst bliebe offen, ob alles angekommen ist.
    /// </summary>
    public async Task CloseInterruptedAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        await using var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(cancellationToken);
        if (await LastRunAsync(db, cancellationToken) is not { Action: ArchiveAction.ImportStarted, DataJson: { } data } started)
        {
            return;
        }

        var ledger = scope.ServiceProvider.GetRequiredService<ArchiveLedger>();
        if (await ledger.ClockProblemAsync(cancellationToken) is not null)
        {
            // Beim nächsten Start mit richtiger Uhr.
            return;
        }

        var archived = await db.ArchiveJournal.AsNoTracking().CountAsync(e => e.Sequence > started.Sequence && e.Action == ArchiveAction.DocumentArchived
            && db.ArchiveDocuments.Any(d => d.Id == e.DocumentId && d.Source == ArchiveSource.Import), cancellationToken);
        await ledger.AppendAsync(Actor.System, ArchiveAction.ImportFinished,
            new { folder = ArchiveService.ReadText(data, "folder"), direction = ArchiveService.ReadText(data, "direction"), archived, complete = false },
            cancellationToken);
        logger.LogWarning("Die letzte Übernahme eines Bestands ist nicht zu Ende gelaufen ({Archived} Belege archiviert)", archived);
    }

    private static Task<ArchiveJournalEntry?> LastRunAsync(AppDbContext db, CancellationToken cancellationToken) =>
        db.ArchiveJournal.AsNoTracking()
            .Where(e => e.Action == ArchiveAction.ImportStarted || e.Action == ArchiveAction.ImportFinished)
            .OrderByDescending(e => e.Sequence)
            .FirstOrDefaultAsync(cancellationToken);

    private static bool IsIncomplete(string dataJson)
    {
        try
        {
            using var document = JsonDocument.Parse(dataJson);
            return document.RootElement.TryGetProperty("complete", out var complete) && complete.ValueKind == JsonValueKind.False;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private async Task RunAsync(string folder, ArchiveDirection direction, List<string> files, int skipped, RunLog run, Actor actor,
        CancellationToken cancellationToken)
    {
        var (done, archived, duplicates, redirected, restored) = (0, 0, 0, 0, 0);
        var state = ImportState.Finished;
        string? error = null;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ArchiveLedger>().AppendAsync(actor, ArchiveAction.ImportStarted,
                new { folder, direction = direction.ToString(), files = files.Count, skipped }, CancellationToken.None);
            var archive = scope.ServiceProvider.GetRequiredService<ArchiveService>();
            var suspect = marker.Load();
            var failures = 0;
            foreach (var relative in files)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    state = ImportState.Stopped;
                    break;
                }

                try
                {
                    var info = new FileInfo(Path.Combine(folder, relative));
                    if (Unusable(info) is { } reason)
                    {
                        Reject(relative, reason);
                    }
                    else
                    {
                        var attempt = suspect?.IsSameFile(info) == true ? suspect.Attempt + 1 : 1;
                        if (attempt > 2)
                        {
                            Reject(relative, EndedTheProgram);
                        }
                        else
                        {
                            marker.Write(new ReadingInWork(info.FullName, info.Length, info.LastWriteTimeUtc, attempt));
                            var content = await ReadAsync(info, cancellationToken);
                            if (content is null)
                            {
                                // Gerade geöffnet, ohne Leserecht, Netzlaufwerk kurz weg: Diese eine Datei bleibt aus, der Rest läuft weiter.
                                Reject(relative, "Die Datei lässt sich nicht lesen.");
                            }
                            else
                            {
                                var upload = new ArchiveUpload(Path.GetFileName(relative), content, ArchiveSource.Import, relative) { PlainDirection = direction };
                                var result = await archive.ArchiveAsync(upload, actor, cancellationToken);
                                failures = 0;
                                if (result is { Outcome: ArchiveOutcome.Rejected, Temporary: true, DocumentId: null })
                                {
                                    // Datenträger voll, Uhr verstellt: Jede weitere Datei scheiterte genauso. Diese eine ist nicht
                                    // abgelehnt – der nächste Lauf nimmt sie.
                                    (state, error) = (ImportState.Failed, result.Message);
                                    break;
                                }

                                Take(relative, result);
                            }
                        }
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    state = ImportState.Stopped;
                    break;
                }
                catch (Exception ex)
                {
                    // Eine einzelne Datei darf den Lauf nicht beenden – zehntausend andere warten noch.
                    logger.LogError(ex, "Datei {File} ließ sich nicht übernehmen", relative);
                    Reject(relative, NotArchived);
                    if (++failures >= MaxFailuresInARow)
                    {
                        done++;
                        (state, error) = (ImportState.Failed, ArchiveBlocked);
                        break;
                    }
                }

                done++;
                Show(ImportState.Running, null);
            }
        }
        catch (Exception ex)
        {
            // Datenträger weg, Datenbank gesperrt: Der Lauf endet, das Erreichte bleibt.
            logger.LogError(ex, "Die Übernahme aus {Folder} ist abgebrochen", folder);
            (state, error) = (ImportState.Failed, Aborted);
        }

        marker.Clear();
        if (!lifetime.ApplicationStopping.IsCancellationRequested)
        {
            // Endet das Programm, schreibt der nächste Start den Abschluss (siehe CloseInterruptedAsync).
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<ArchiveLedger>().AppendAsync(actor, ArchiveAction.ImportFinished,
                    new
                    {
                        folder,
                        direction = direction.ToString(),
                        files = files.Count,
                        archived,
                        duplicates,
                        redirected,
                        restored,
                        rejected = run.Rejections.Count,
                        skipped,
                        complete = state == ImportState.Finished,
                    }, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Das Ende der Übernahme ließ sich nicht ins Protokoll schreiben");
            }
        }

        logger.LogInformation("Übernahme aus {Folder}: {Archived} archiviert, {Duplicates} schon vorhanden, {Rejected} abgelehnt ({State})",
            folder, archived, duplicates, run.Rejections.Count, state);
        Show(state, error);

        void Reject(string file, string reason)
        {
            lock (gate)
            {
                run.Rejections.Add(new ImportNote(file, reason));
            }
        }

        void Remark(string file, string text, int? documentId)
        {
            lock (gate)
            {
                run.Remarks.Add(new ImportNote(file, text, documentId));
            }
        }

        void Take(string file, ArchiveResult result)
        {
            redirected += result.Redirected ? 1 : 0;
            switch (result.Outcome)
            {
                case ArchiveOutcome.Archived:
                    archived++;
                    if (result.LooksIncomplete)
                    {
                        Remark(file, "archiviert, sieht aber unvollständig aus", result.DocumentId);
                    }
                    else if (!result.ReadAsInvoice)
                    {
                        Remark(file, "archiviert, aber nicht als E-Rechnung lesbar", result.DocumentId);
                    }

                    break;
                case ArchiveOutcome.Duplicate:
                    duplicates++;
                    if (result.IsVoided)
                    {
                        Remark(file, "liegt schon im Archiv, dort als irrtümlich markiert", result.DocumentId);
                    }

                    break;
                case ArchiveOutcome.Restored:
                    restored++;
                    break;
                default:
                    Reject(file, result.Message ?? NotArchived);
                    break;
            }
        }

        void Show(ImportState current, string? problem)
        {
            lock (gate)
            {
                progress = progress with
                {
                    State = current, Done = done, Archived = archived, Duplicates = duplicates, Redirected = redirected, Restored = restored, Error = problem,
                    Rejected = run.Rejections.Count, Rejections = First(run.Rejections, progress.Rejections),
                    Remarked = run.Remarks.Count, Remarks = First(run.Remarks, progress.Remarks),
                };
                if (current != ImportState.Running)
                {
                    stop?.Dispose();
                    stop = null;
                }
            }
        }

        // Der Anfang der Liste – neu abgeschrieben nur, solange er noch wächst.
        static IReadOnlyList<ImportNote> First(List<ImportNote> all, IReadOnlyList<ImportNote> shown) =>
            shown.Count == Math.Min(all.Count, MaxListed) ? shown : all.Take(MaxListed).ToList();
    }

    /// <summary>Seit dem Zählen kann sich eine Datei verändert haben – deshalb unmittelbar davor noch einmal nachsehen.</summary>
    private static string? Unusable(FileInfo info) => !info.Exists ? "Die Datei ist nicht mehr da."
        : info.Length == 0 ? SkipText(ImportSkipReason.Empty, isFolder: false)
        : info.Length > ArchiveFileInspector.MaxFileBytes ? SkipText(ImportSkipReason.TooLarge, isFolder: false)
        : null;

    private static async Task<byte[]?> ReadAsync(FileInfo info, CancellationToken cancellationToken)
    {
        try
        {
            return await File.ReadAllBytesAsync(info.FullName, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Der Ordner muss ausgeschrieben sein, vorhanden und weder ein ganzes Laufwerk noch der Datenordner selbst.</summary>
    internal string? CheckFolder(string? folder, out string full)
    {
        full = "";
        if (FormRules.CleanFolder(folder) is not { } cleaned || !ArchiveSettingsService.TryFullPath(cleaned, out full))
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
    /// <exception cref="IOException">wenn sich der gewählte Ordner selbst nicht lesen lässt.</exception>
    /// <exception cref="UnauthorizedAccessException">ebenso, wenn das Recht dafür fehlt.</exception>
    private (List<string>? Files, ImportPreview Preview) Collect(string folder, CancellationToken cancellationToken)
    {
        var files = new List<string>();
        var skips = new List<ImportSkip>();
        var counts = new Dictionary<ImportSkipReason, int>();
        long bytes = 0;
        var pending = new Stack<string>();
        pending.Push(folder);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = pending.Pop();
            FileSystemInfo[] entries;
            try
            {
                entries = ListFolder(current);
            }
            catch (Exception ex) when (current != folder && ex is IOException or UnauthorizedAccessException)
            {
                // Ein Unterordner ohne Leserecht hält den Rest nicht auf – aber er steht in der Liste.
                Skip(current, ImportSkipReason.Unreadable, isFolder: true);
                continue;
            }

            if (entries.Any(e => e.Name == BackupLayout.MarkerFile))
            {
                Skip(current, ImportSkipReason.Backup, isFolder: true);
                continue;
            }

            foreach (var entry in entries)
            {
                var isLink = (entry.Attributes & FileAttributes.ReparsePoint) != 0 && IsLink(entry);
                if (entry is DirectoryInfo directory)
                {
                    if (isLink)
                    {
                        Skip(directory.FullName, ImportSkipReason.Link, isFolder: true);
                    }
                    else if (IsHidden(directory))
                    {
                        Skip(directory.FullName, ImportSkipReason.Hidden, isFolder: true);
                    }
                    else
                    {
                        pending.Push(directory.FullName);
                    }

                    continue;
                }

                var file = (FileInfo)entry;
                if (!Extensions.Contains(file.Extension))
                {
                    // „Thumbs.db“ und „desktop.ini“ legt Windows selbst an; die sucht niemand.
                    if (!IsHidden(file))
                    {
                        Skip(file.FullName, ImportSkipReason.OtherFormat);
                    }
                }
                else if (file.Name.StartsWith("._", StringComparison.Ordinal))
                {
                    Skip(file.FullName, ImportSkipReason.MacHelper);
                }
                else if (isLink)
                {
                    Skip(file.FullName, ImportSkipReason.Link);
                }
                else if (IsHidden(file))
                {
                    Skip(file.FullName, ImportSkipReason.Hidden);
                }
                else if (file.Length == 0)
                {
                    Skip(file.FullName, ImportSkipReason.Empty);
                }
                else if (file.Length > ArchiveFileInspector.MaxFileBytes)
                {
                    Skip(file.FullName, ImportSkipReason.TooLarge);
                }
                else if (files.Count >= MaxFiles)
                {
                    return (null, Preview());
                }
                else
                {
                    files.Add(Path.GetRelativePath(folder, file.FullName));
                    bytes += file.Length;
                }
            }
        }

        files.Sort(StringComparer.OrdinalIgnoreCase);
        return (files, Preview());

        void Skip(string path, ImportSkipReason reason, bool isFolder = false)
        {
            counts[reason] = counts.GetValueOrDefault(reason) + 1;
            // Von „anderes Format“ kann es beliebig viele geben; für das Wichtige bleibt immer Platz.
            if (skips.Count < MaxNamedSkips || reason < ImportSkipReason.MacHelper)
            {
                skips.Add(new ImportSkip(Path.GetRelativePath(folder, path), reason, isFolder));
            }
        }

        ImportPreview Preview() => new(folder, files.Count, bytes, counts,
            skips.OrderBy(s => s.Reason).ThenBy(s => s.Path, StringComparer.OrdinalIgnoreCase).ToList(), paths.FreeBytes());
    }

    private static bool IsHidden(FileSystemInfo entry) => (entry.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;

    /// <summary>
    /// Verweist der Eintrag an einen anderen Ort? Das Merkmal „ReparsePoint“ allein sagt das nicht: Auch Dateien in
    /// OneDrive tragen es, und die gehören dazu.
    /// </summary>
    internal static bool IsLink(FileSystemInfo entry)
    {
        try
        {
            return entry.LinkTarget is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static string Table(IEnumerable<(string Result, ImportNote Note)> rows)
    {
        var text = new StringBuilder().Append(Csv.Line("Datei", "Ergebnis", "Grund", "Beleg")).Append("\r\n");
        foreach (var (result, note) in rows)
        {
            text.Append(Csv.Line(Csv.Text(note.File), result, Csv.Text(note.Text), note.DocumentId is { } id ? Csv.Number(id) : "")).Append("\r\n");
        }

        return text.ToString();
    }

    /// <summary>Vollständige Listen eines Laufs. Gelesen und geschrieben nur unter der Sperre.</summary>
    private sealed class RunLog(IReadOnlyList<ImportSkip> skips)
    {
        public IReadOnlyList<ImportSkip> Skips { get; } = skips;
        public List<ImportNote> Rejections { get; } = [];
        public List<ImportNote> Remarks { get; } = [];
    }
}
