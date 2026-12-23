using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Core.Mail;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;

namespace RechnungsWerk.Web.Services;

/// <summary>
/// Was in der Wartung zuletzt unerwartet gescheitert ist. Ohne das stünde es nur im Protokoll des Programms – und dass
/// die tägliche Kontrolle seit Wochen abbricht, bemerkte niemand.
/// </summary>
public sealed class MaintenanceStatus
{
    private readonly Lock gate = new();
    private readonly SortedDictionary<string, string> problems = new(StringComparer.Ordinal);

    /// <summary>Wann die Wartung zuletzt durch war; vorher weiß niemand, was liegen geblieben ist.</summary>
    public DateTime? LastRunAt { get; private set; }

    public IReadOnlyList<string> Problems
    {
        get
        {
            lock (gate)
            {
                return problems.Values.ToList();
            }
        }
    }

    internal void Report(string step, string? problem)
    {
        lock (gate)
        {
            if (problem is null)
            {
                problems.Remove(step);
            }
            else
            {
                problems[step] = problem;
            }
        }
    }

    internal void Finished(DateTime at)
    {
        lock (gate)
        {
            LastRunAt = at;
        }
    }
}

/// <summary>
/// Wartung des Archivs im Hintergrund. Gesichert wird, sobald etwas Neues da ist – nicht erst in der Nacht: Das
/// Windows-Programm läuft oft nur, solange jemand daran arbeitet. Kontrolliert wird einmal am Tag, danach geht das Siegel
/// raus. Jeder Schritt steht für sich; scheitert die Sicherung, weil die Platte noch nicht angeschlossen ist, kommt der
/// nächste Versuch wenige Minuten später.
/// </summary>
public sealed class ArchiveMaintenanceService(IServiceScopeFactory scopes, MaintenanceStatus status, TimeProvider time, ILogger<ArchiveMaintenanceService> logger)
    : BackgroundService
{
    internal static readonly TimeSpan StartDelay = TimeSpan.FromMinutes(2);
    internal static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    /// <summary>Nach einer gescheiterten Sicherung frühestens so viel später der nächste Versuch.</summary>
    internal static readonly TimeSpan BackupRetry = TimeSpan.FromMinutes(15);

    /// <summary>Ließ sich das Siegel nicht versenden, kommt der nächste Versuch so viel später – nicht erst morgen.</summary>
    internal static readonly TimeSpan SealRetry = TimeSpan.FromHours(1);

    private DateTime? lastSealAttempt;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(StartDelay, time, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await RunDueAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Die Wartung des Archivs ist fehlgeschlagen");
                }

                await Task.Delay(Interval, time, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Die Anwendung wird beendet.
        }
    }

    /// <summary>Führt aus, was fällig ist: erst sichern, dann kontrollieren, dann das Siegel.</summary>
    /// <returns>Was gelaufen ist – für die Tests.</returns>
    internal async Task<(bool Backup, bool Check)> RunDueAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var settingsService = services.GetRequiredService<ArchiveSettingsService>();
        var integrity = services.GetRequiredService<ArchiveIntegrityService>();
        var now = time.GetUtcNow().UtcDateTime;

        await StepAsync("Protokoll", "Aufgehobene Einträge ließen sich nicht ins Protokoll schreiben", async () =>
            await services.GetRequiredService<ArchiveLedger>().WritePendingAsync(cancellationToken));

        await StepAsync("Aufräumen", "Zwischendateien des Archivs ließen sich nicht aufräumen", () =>
        {
            services.GetRequiredService<ArchiveStorage>().RemoveStaleTempFiles(now);
            services.GetRequiredService<ArchiveExportService>().RemoveStaleFiles();
            services.GetRequiredService<ExportTickets>().Forget(now - ArchiveExportService.StaleAfter);
            return Task.CompletedTask;
        });

        var settings = await settingsService.GetAsync(cancellationToken);
        bool hasDocuments;
        long? lastChange;
        var dbFactory = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using (var db = await dbFactory.CreateDbContextAsync(cancellationToken))
        {
            hasDocuments = await db.ArchiveDocuments.AnyAsync(cancellationToken);
            lastChange = await db.ArchiveJournal.AsNoTracking().Where(e => e.DocumentId != null).MaxAsync(e => (long?)e.Sequence, cancellationToken);
        }

        // Jeder Schritt steht für sich: Scheitert die Sicherung an etwas Unerwartetem, läuft die Kontrolle trotzdem –
        // sie ist es, die sagt, was mit dem Archiv nicht stimmt.
        var backedUp = IsBackupDue(settings, lastChange, now)
            && await StepAsync("Sicherung", "Die Sicherung des Archivs ist abgebrochen", async () =>
                await services.GetRequiredService<ArchiveBackupService>().RunAsync(Actor.System, cancellationToken));

        // Wer das Archiv nicht nutzt, bekommt auch keine täglichen Einträge ins Protokoll.
        var checkedNow = hasDocuments && IsDue(settings.LastIntegrityAt, now)
            && await StepAsync("Kontrolle", "Die tägliche Kontrolle des Archivs ist abgebrochen", async () =>
            {
                await services.GetRequiredService<ArchiveService>().RemoveDisposedFilesAsync(cancellationToken);
                await integrity.CheckAsync(Actor.System, cancellationToken);
            });

        // Eigener Termin statt „gleich nach der Kontrolle“: Lief sie heute schon von Hand, oder war der Mailserver gerade
        // nicht zu erreichen, geht das Siegel trotzdem noch raus.
        settings = await settingsService.GetAsync(cancellationToken);
        if (!string.IsNullOrWhiteSpace(settings.SealRecipient) && IsSealDue(settings, lastSealAttempt, now))
        {
            await StepAsync("Siegel", "Das Siegel ließ sich nicht versenden", async () =>
            {
                if (await integrity.LastAsync(cancellationToken) is { Seal: not null } report)
                {
                    lastSealAttempt = now;
                    await services.GetRequiredService<ArchiveSealMailer>().SendAsync(settings.SealRecipient, report, cancellationToken);
                }
            });
        }

        status.Finished(now);
        return (backedUp, checkedNow);
    }

    /// <summary>Führt einen Schritt aus und hält fest, wenn er unerwartet scheitert – die übrigen laufen trotzdem.</summary>
    /// <returns>Ob er durchgelaufen ist.</returns>
    private async Task<bool> StepAsync(string step, string failure, Func<Task> work)
    {
        try
        {
            await work();
            status.Report(step, null);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Wartung des Archivs, Schritt {Step}", step);
            status.Report(step, $"{failure}: {ex.Message.ReplaceLineEndings(" ").Trim()}");
            return false;
        }
    }

    /// <summary>
    /// Sicherung fällig, wenn ein Ordner eingestellt ist und seit der letzten gelungenen etwas am Archiv geschah oder ein
    /// Tag vergangen ist. Nach einem Fehlschlag wird nicht sofort, aber bald wieder versucht.
    /// </summary>
    /// <param name="settings">Stand der letzten Läufe.</param>
    /// <param name="lastChange">Nummer des letzten Protokolleintrags, der einen Beleg betrifft.</param>
    /// <param name="nowUtc">Jetzt.</param>
    internal static bool IsBackupDue(ArchiveSettings settings, long? lastChange, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(settings.BackupFolder))
        {
            return false;
        }

        if (settings.LastBackupOk == false && settings.LastBackupAt is { } failedAt && nowUtc >= failedAt)
        {
            if (nowUtc - failedAt < BackupRetry)
            {
                return false;
            }

            // Fehlte nur das Ziel (Platte nicht angeschlossen), kostet Nachsehen nichts – also bald wieder. Kam der Lauf
            // dagegen am Ziel an und hatte etwas auszusetzen, hilft es nicht, dasselbe alle paar Minuten neu zu
            // kopieren: erst wieder, wenn im Archiv etwas geschehen oder ein Tag vergangen ist.
            if (settings.LastBackupSummary is not (ArchiveBackupService.TargetMissing or ArchiveBackupService.MarkerMissing))
            {
                return lastChange > (settings.LastBackupAttemptSequence ?? 0) || nowUtc - failedAt > TimeSpan.FromHours(24);
            }
        }

        return settings.LastBackupSuccessAt is not { } success
               || lastChange > (settings.LastBackupSequence ?? 0)
               || nowUtc - success > TimeSpan.FromHours(24)
               || nowUtc < success;
    }

    /// <summary>Einmal am Tag wie die Kontrolle; nach einem Fehlschlag stündlich, bis es klappt.</summary>
    internal static bool IsSealDue(ArchiveSettings settings, DateTime? lastAttemptUtc, DateTime nowUtc) =>
        IsDue(settings.LastSealAt, nowUtc)
        && (settings.LastSealError is null || lastAttemptUtc is not { } attempt || nowUtc - attempt >= SealRetry || nowUtc < attempt);

    /// <summary>Fällig, wenn heute (deutsche Zeit) ab zwei Uhr noch nicht gelaufen – oder seit mehr als 26 Stunden nicht.</summary>
    internal static bool IsDue(DateTime? lastUtc, DateTime nowUtc)
    {
        if (lastUtc is not { } last)
        {
            return true;
        }

        if (nowUtc - last > TimeSpan.FromHours(26) || nowUtc < last)
        {
            return true;
        }

        var now = Display.ToGermanTime(nowUtc);
        return now.Hour >= 2 && Display.ToGermanTime(last).Date < now.Date;
    }
}

/// <summary>Schickt das Siegel an eine Adresse außerhalb des Servers – über den eingerichteten Versand.</summary>
public sealed class ArchiveSealMailer(
    IDbContextFactory<AppDbContext> dbFactory,
    ArchiveLedger ledger,
    SmtpSettingsService smtpSettings,
    ArchiveSettingsService settings,
    MailSender sender)
{
    public async Task<ServiceResult> SendAsync(string recipient, IntegrityReport report, CancellationToken cancellationToken = default)
    {
        var result = await TrySendAsync(recipient, report, cancellationToken);
        await settings.UpdateStateAsync(state =>
        {
            state.LastSealError = result.Succeeded ? null : result.Errors.FirstOrDefault();
            if (result.Succeeded)
            {
                state.LastSealAt = ledger.Now;
            }
        }, cancellationToken);
        return result;
    }

    private async Task<ServiceResult> TrySendAsync(string recipient, IntegrityReport report, CancellationToken cancellationToken)
    {
        if (report.Seal is null)
        {
            return ServiceResult.Fail("Das Protokoll ist noch leer.");
        }

        var smtp = await smtpSettings.LoadAsync(cancellationToken);
        if (smtp is null)
        {
            return ServiceResult.Fail("Der Versand ist nicht eingerichtet (Einstellungen → Versand).");
        }

        string company;
        await using (var db = await dbFactory.CreateDbContextAsync(cancellationToken))
        {
            company = await db.CompanyProfiles.AsNoTracking().Where(p => p.Id == CompanyProfile.SingletonId)
                .Select(p => p.Name).FirstOrDefaultAsync(cancellationToken) ?? "RechnungsWerk";
        }

        var day = Core.Formatting.GermanFormat.Date(DateOnly.FromDateTime(Display.ToGermanTime(report.CheckedAt)));
        var state = report.Ok
            ? $"Kontrolle am {Display.Timestamp(report.CheckedAt)}: in Ordnung ({report.Documents} Belege, {report.JournalEntries} Protokolleinträge)."
            : $"Kontrolle am {Display.Timestamp(report.CheckedAt)}: {report.ProblemCount} Auffälligkeiten. Bitte in RechnungsWerk unter „Archiv → Kontrolle“ nachsehen.\n\n"
              + string.Join("\n", report.Problems.Take(10).Select(p => "- " + p.Text));
        var body = $"""
            Siegel des Archivs von {company}

            {report.Seal}

            {state}

            Bewahre diese Nachricht auf. Das Siegel ist der Stand des Protokolls zu diesem Zeitpunkt. In RechnungsWerk
            lässt es sich unter „Archiv → Kontrolle“ gegen das Protokoll prüfen – so fällt auf, wenn später Einträge
            verändert oder entfernt wurden.
            """;
        try
        {
            var mail = new OutgoingMail(recipient.Trim(), null, $"Siegel RechnungsWerk {day}{(report.Ok ? "" : " – Auffälligkeiten")}", body, []);
            await sender.SendAsync(smtpSettings.ToConnection(smtp), mail, cancellationToken);
        }
        catch (MailSendException ex)
        {
            return ServiceResult.Fail(ex.Message);
        }

        await ledger.AppendOrDeferAsync(Actor.System, ArchiveAction.SealSent, new { recipient = recipient.Trim(), seal = report.Seal }, cancellationToken);
        return ServiceResult.Ok();
    }
}

/// <summary>Was der Eingangsordner zuletzt getan hat – für die Seite „Kontrolle“ und die Hinweise im Archiv.</summary>
public sealed class WatchFolderStatus
{
    private readonly Lock gate = new();
    private DateTime? lastRunAt;
    private string? error;
    private List<string> skipped = [];
    private List<string> notMoved = [];

    /// <summary>
    /// Dateien, die archiviert sind, aber noch im Ordner liegen, weil ein anderes Programm sie gerade festhält. Kein
    /// Versäumnis – deshalb getrennt von dem, was nicht archiviert wurde.
    /// </summary>
    public IReadOnlyList<string> NotMoved
    {
        get
        {
            lock (gate)
            {
                return notMoved.ToList();
            }
        }
    }

    public (DateTime? LastRunAt, string? Error, IReadOnlyList<string> Skipped) Read()
    {
        lock (gate)
        {
            return (lastRunAt, error, skipped.ToList());
        }
    }

    internal void Report(DateTime at, string? problem, IEnumerable<string> skippedFiles, IEnumerable<string>? archivedButLeft = null)
    {
        lock (gate)
        {
            lastRunAt = at;
            error = problem;
            skipped = skippedFiles.Take(50).ToList();
            notMoved = (archivedButLeft ?? []).Take(50).ToList();
        }
    }
}

/// <summary>
/// Übernimmt Dateien aus dem Eingangsordner ins Archiv – für Scanner und Mail-Regeln, die dort ablegen. Jede Datei wird
/// an ihrem Platz gelesen und danach nach „archiviert“ verschoben; gelöscht wird nichts, und was kein Beleg sein kann
/// oder unvollständig aussieht, bleibt liegen. Stürzt das Programm zweimal beim Lesen derselben Datei ab, kommt sie nach
/// „fehler“ und wird nie wieder von selbst gelesen: Eine einzelne kaputte Datei soll es nicht bei jedem Start wieder zu
/// Fall bringen.
/// <para>
/// In den Eingangsordner dürfen oft auch andere schreiben (Scanner, Freigabe). Deshalb ist dort kein Unterordner je
/// Quelle, nur Ziel – und auch das nur, solange er ein gewöhnlicher Ordner ist und keine Verknüpfung an einen anderen
/// Ort. Was der Dienst sich merken muss, liegt im Datenordner.
/// </para>
/// </summary>
public sealed class WatchFolderService(IServiceScopeFactory scopes, WatchFolderStatus status, DataPaths paths, TimeProvider time, ILogger<WatchFolderService> logger)
    : BackgroundService
{
    public const string DoneFolder = "archiviert";
    public const string FailedFolder = "fehler";

    /// <summary>Höchstens so viele Dateien je Durchgang – ein überlaufender Ordner soll das Archiv nicht in Minuten füllen.</summary>
    public const int MaxFilesPerScan = 200;

    /// <summary>
    /// So viele Durchgänge hintereinander muss eine Datei unverändert sein, bevor sie gelesen wird – zwei Minuten Ruhe.
    /// Eine Übertragung, die kurz stockt, sieht sonst fertig aus; und was einmal im Archiv liegt, bleibt dort.
    /// </summary>
    public const int QuietScans = 4;

    internal const string Incomplete = "sieht unvollständig aus; wird wieder geprüft, sobald sie sich ändert";
    internal const string Unreadable = "ließ sich nicht lesen";
    internal const string CannotOpen = "lässt sich nicht öffnen, wird weiter versucht";
    internal const string NotNow = "ließ sich gerade nicht archivieren, wird wieder versucht";
    internal const string ArchiveBlocked = "Das Archiv nimmt gerade nichts an. Einzelheiten stehen im Protokoll des Programms.";

    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    // Größe und Änderungszeit beim letzten Durchgang und wie oft sie seither gleich waren.
    private readonly Dictionary<string, (long Length, DateTime Written, int Quiet)> seen = new(StringComparer.Ordinal);

    // Dateien, die liegen bleiben – erst wieder ansehen, wenn sie sich ändern.
    private readonly Dictionary<string, (long Length, DateTime Written, string Reason)> rejected = new(StringComparer.Ordinal);

    // Wie oft das Archivieren einer Datei an ihr selbst gescheitert ist; nach dem dritten Mal kommt sie nach „fehler“.
    private readonly Dictionary<string, int> failures = new(StringComparer.Ordinal);

    // Wie oft sich eine Datei nicht öffnen ließ. Einmal ist normal (der Scanner schreibt noch), danach soll man es sehen.
    private readonly Dictionary<string, int> unopened = new(StringComparer.Ordinal);

    // Archiviert, aber noch nicht verschoben – etwa weil die Datei in einem Anzeigeprogramm offen ist. Es fehlt nur das.
    private readonly Dictionary<string, (long Length, DateTime Written, string Name)> toMove = new(StringComparer.Ordinal);

    // Als irrtümlich markierte Belege, deren Datei hier noch einmal liegt: Pfad → Belegnummer.
    private readonly Dictionary<string, int> voided = new(StringComparer.Ordinal);

    // Die Datei, bei deren Lesen das Programm zuletzt abgebrochen ist; beim zweiten Mal kommt sie nach „fehler“.
    private readonly ReadingMarker marker = new(Path.Combine(paths.Root, "eingang-in-arbeit.json"), logger);
    private ReadingInWork? suspect;
    private bool suspectLoaded;

    internal string InWorkFile => marker.File;

    internal static string AlreadyVoided(int documentId) => $"liegt schon als Beleg {documentId} im Archiv, dort als irrtümlich markiert";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(Interval, time, stoppingToken);
                try
                {
                    await ScanAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Der Eingangsordner konnte nicht gelesen werden");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Die Anwendung wird beendet.
        }
    }

    internal async Task<int> ScanAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var settings = await scope.ServiceProvider.GetRequiredService<ArchiveSettingsService>().GetAsync(cancellationToken);
        if (!settings.WatchFolderEnabled || string.IsNullOrWhiteSpace(settings.WatchFolder))
        {
            seen.Clear();
            rejected.Clear();
            failures.Clear();
            unopened.Clear();
            toMove.Clear();
            voided.Clear();
            return 0;
        }

        var folder = settings.WatchFolder;
        var now = time.GetUtcNow().UtcDateTime;
        if (!Directory.Exists(folder))
        {
            status.Report(now, "Der Ordner ist nicht erreichbar.", []);
            return 0;
        }

        if (LinkedSubfolder(folder) is { } linked)
        {
            logger.LogError("Im Eingangsordner ist „{Folder}“ kein gewöhnlicher Ordner – es wird nichts übernommen", linked);
            status.Report(now, LinkProblem(linked), []);
            return 0;
        }

        // Was vorübergeht, hält den ganzen Durchgang an, ohne eine Datei anzufassen: Sonst würde bei falscher Uhr oder
        // vollem Datenträger jede halbe Minute alles gelesen und wieder abgelehnt.
        var ledger = scope.ServiceProvider.GetRequiredService<ArchiveLedger>();
        if (await ledger.ClockProblemAsync(cancellationToken) is { } clock)
        {
            status.Report(now, clock, Skipped(folder, []));
            return 0;
        }

        if (paths.FreeBytes() is { } free && free < DataPaths.ReserveBytes)
        {
            status.Report(now, ArchiveService.DiskFull, Skipped(folder, []));
            return 0;
        }

        var archive = scope.ServiceProvider.GetRequiredService<ArchiveService>();
        var archived = 0;
        string? problem = null;
        var present = new HashSet<string>(StringComparer.Ordinal);
        var waiting = new List<string>();
        var sawAll = true;
        var blocked = 0;
        try
        {
            LoadSuspect(folder);
            var handled = 0;
            foreach (var path in Directory.EnumerateFiles(folder, "*", SearchOption.TopDirectoryOnly).Order(StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var info = new FileInfo(path);
                if (IsHelperFile(info))
                {
                    continue;
                }

                present.Add(path);
                var state = (info.Length, info.LastWriteTimeUtc);
                if (toMove.TryGetValue(path, out var done))
                {
                    if ((done.Length, done.Written) == state)
                    {
                        if (Move(path, folder, DoneFolder, done.Name))
                        {
                            toMove.Remove(path);
                        }

                        continue;
                    }

                    // Unter demselben Namen liegt inzwischen etwas Neues.
                    toMove.Remove(path);
                }

                if (rejected.TryGetValue(path, out var earlier))
                {
                    if ((earlier.Length, earlier.Written) == state && !await IsNoLongerVoidedAsync(archive, path, cancellationToken))
                    {
                        continue;
                    }

                    // Die Datei hat sich geändert, oder ihr Beleg gilt wieder: Die alte Ablehnung zählt nicht mehr.
                    rejected.Remove(path);
                    voided.Remove(path);
                }

                if (!seen.TryGetValue(path, out var before) || (before.Length, before.Written) != state)
                {
                    seen[path] = (info.Length, info.LastWriteTimeUtc, 1);
                    continue;
                }

                if (before.Quiet < QuietScans)
                {
                    seen[path] = before with { Quiet = before.Quiet + 1 };
                    continue;
                }

                if (info.Length > ArchiveFileInspector.MaxFileBytes)
                {
                    rejected[path] = (info.Length, info.LastWriteTimeUtc, $"größer als {ArchiveFileInspector.MaxFileBytes / (1024 * 1024)} MB");
                    continue;
                }

                if (++handled > MaxFilesPerScan)
                {
                    sawAll = false;
                    break;
                }

                var again = suspect?.IsSameFile(info) == true;
                marker.Write(new ReadingInWork(info.FullName, info.Length, info.LastWriteTimeUtc, again ? 2 : 1));
                ArchiveResult result;
                try
                {
                    byte[] content;
                    try
                    {
                        content = await ReadWholeAsync(info, cancellationToken);
                        unopened.Remove(path);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Noch in Benutzung: Der Scanner schreibt, oder ein Virenscanner sieht gerade hinein. Später wieder.
                        // Bleibt es dabei (fehlende Rechte), steht die Datei in der Liste – unbemerkt liegen bleibt keine.
                        logger.LogWarning(ex, "Datei {File} im Eingangsordner lässt sich nicht öffnen", info.Name);
                        seen.Remove(path);
                        unopened[path] = unopened.GetValueOrDefault(path) + 1;
                        continue;
                    }

                    // Eine abgebrochene Übertragung sieht fertig aus, und unter Linux lässt sich auch lesen, woran noch
                    // geschrieben wird: Was am Ende abgeschnitten ist, bleibt liegen.
                    result = FileCompleteness.LooksComplete(content)
                        ? await archive.ArchiveAsync(new ArchiveUpload(info.Name, content, ArchiveSource.Folder, info.Name), Actor.WatchFolder, cancellationToken)
                        : new ArchiveResult(ArchiveOutcome.Rejected, info.Name, Message: Incomplete);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Datei {File} aus dem Eingangsordner ließ sich nicht archivieren", info.Name);
                    if (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException or DbUpdateException or ArchiveClockException)
                    {
                        // Das liegt nicht an der Datei, sie ist längst gelesen: Archivordner oder Datenbank nehmen gerade
                        // nichts an. Sie bleibt liegen und kommt wieder dran, egal wie oft – nach „fehler“ gehört sie nicht.
                        waiting.Add($"{info.Name} – {NotNow}");
                        if (++blocked < 3)
                        {
                            continue;
                        }

                        problem = ArchiveBlocked;
                        sawAll = false;
                        break;
                    }

                    // Etwas an der Datei selbst (oder der Speicher reicht für sie nicht). Nach dem dritten Mal ist Schluss.
                    var count = failures.GetValueOrDefault(path) + 1;
                    if (count < 3)
                    {
                        failures[path] = count;
                        waiting.Add($"{info.Name} – {NotNow}");
                        continue;
                    }

                    failures.Remove(path);
                    seen.Remove(path);
                    if (!Move(path, folder, FailedFolder, SafeName(info.Name)))
                    {
                        rejected[path] = (info.Length, info.LastWriteTimeUtc, Unreadable);
                    }

                    continue;
                }
                finally
                {
                    // Auch beim Beenden des Programms: Die Datei liegt unberührt an ihrem Platz, verdächtig ist sie nicht.
                    marker.Clear();
                }

                failures.Remove(path);
                blocked = 0;
                if (again)
                {
                    suspect = null;
                }

                if (result.Outcome == ArchiveOutcome.Rejected)
                {
                    if (result.Temporary)
                    {
                        // Geht vorüber: gleich im nächsten Durchgang wieder, ohne neu abzuwarten.
                        waiting.Add($"{info.Name} – {result.Message}");
                        if (result.Message == ArchiveService.DiskFull)
                        {
                            problem = ArchiveService.DiskFull;
                            sawAll = false;
                            break;
                        }

                        continue;
                    }

                    seen.Remove(path);
                    rejected[path] = (info.Length, info.LastWriteTimeUtc, result.Message ?? "abgelehnt");
                    continue;
                }

                seen.Remove(path);
                if (result is { Outcome: ArchiveOutcome.Duplicate, IsVoided: true, DocumentId: { } voidedId })
                {
                    // Nicht wegräumen: Wer sie noch einmal ablegt, will sie im Archiv haben – dort gilt sie aber gerade nicht.
                    rejected[path] = (info.Length, info.LastWriteTimeUtc, AlreadyVoided(voidedId));
                    voided[path] = voidedId;
                    continue;
                }

                if (result.Outcome == ArchiveOutcome.Archived)
                {
                    archived++;
                }

                // Nur verschieben, was auch archiviert ist: Hat der Scanner die Datei inzwischen überschrieben, ist sie eine neue.
                var current = new FileInfo(path);
                if (!current.Exists || (current.Length, current.LastWriteTimeUtc) != state)
                {
                    continue;
                }

                // Unter dem bereinigten Namen mit der Endung, die zum Inhalt passt – nie unter einem, der sich ausführen ließe.
                if (!Move(path, folder, DoneFolder, result.FileName))
                {
                    toMove[path] = (info.Length, info.LastWriteTimeUtc, result.FileName);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Der Eingangsordner {Folder} ließ sich nicht vollständig lesen", folder);
            status.Report(now, "Der Ordner ließ sich nicht vollständig lesen.", Skipped(folder, waiting));
            return archived;
        }

        // Vergessen, was nicht mehr im Ordner liegt – aber nur nach einem ganzen Durchgang: Wer bei 200 Dateien aufhört,
        // hat die übrigen nicht gesehen, und sie sollen ihre Wartezeit nicht von vorn beginnen.
        if (sawAll)
        {
            foreach (var gone in seen.Keys.Where(p => !present.Contains(p)).ToList())
            {
                seen.Remove(gone);
            }

            foreach (var gone in rejected.Keys.Where(p => !present.Contains(p)).ToList())
            {
                rejected.Remove(gone);
                voided.Remove(gone);
            }

            foreach (var gone in failures.Keys.Where(p => !present.Contains(p)).ToList())
            {
                failures.Remove(gone);
            }

            foreach (var gone in unopened.Keys.Where(p => !present.Contains(p)).ToList())
            {
                unopened.Remove(gone);
            }

            foreach (var gone in toMove.Keys.Where(p => !present.Contains(p)).ToList())
            {
                toMove.Remove(gone);
            }
        }

        status.Report(now, problem, Skipped(folder, waiting), toMove.Keys.Order(StringComparer.Ordinal).Select(p => Path.GetFileName(p)));
        return archived;
    }

    /// <summary>Gilt der Beleg wieder, zu dem diese liegen gebliebene Datei gehört? Dann ist sie erledigt und wird weggeräumt.</summary>
    private async Task<bool> IsNoLongerVoidedAsync(ArchiveService archive, string path, CancellationToken cancellationToken) =>
        voided.TryGetValue(path, out var id) && await archive.GetAsync(id, cancellationToken) is not { IsVoided: true };

    /// <summary>Versteckte Dateien, Verknüpfungen und Zwischendateien, die Programme beim Schreiben anlegen.</summary>
    internal static bool IsHelperFile(FileInfo info) =>
        (info.Attributes.HasFlag(FileAttributes.ReparsePoint) && ArchiveImportService.IsLink(info))
        || info.Attributes.HasFlag(FileAttributes.Hidden) || info.Attributes.HasFlag(FileAttributes.System)
        || info.Name.StartsWith('.') || info.Name.StartsWith("~$", StringComparison.Ordinal)
        || info.Extension.ToLowerInvariant() is ".tmp" or ".part" or ".partial" or ".crdownload" or ".download" or ".lnk" or ".ini" or ".db";

    /// <summary>Der erste der beiden Unterordner, der kein gewöhnlicher Ordner ist, sondern an einen anderen Ort verweist.</summary>
    internal static string? LinkedSubfolder(string folder) =>
        new[] { DoneFolder, FailedFolder }.FirstOrDefault(name => IsLink(Path.Combine(folder, name)));

    internal static string LinkProblem(string name) =>
        $"Im Eingangsordner ist „{name}“ kein gewöhnlicher Ordner, sondern eine Verknüpfung oder Datei. Ersetze sie durch einen Ordner – bis dahin wird nichts übernommen.";

    private static bool IsLink(string path)
    {
        try
        {
            var info = new DirectoryInfo(path);
            if (!info.Exists)
            {
                // Eine Datei dieses Namens oder eine Verknüpfung ins Leere ist genauso wenig ein Ordner.
                return File.Exists(path) || new FileInfo(path).LinkTarget is not null;
            }

            // Nicht am Merkmal „ReparsePoint“ allein: Das trägt auch jeder Ordner in OneDrive.
            return info.LinkTarget is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>
    /// Liest die Datei ganz – und nur, wenn gerade niemand in sie schreibt und es noch die ist, die eben im Ordner lag. Wer
    /// dort schreiben darf, könnte sie sonst zwischen Nachsehen und Lesen gegen eine Verknüpfung tauschen: Gelesen und
    /// unlöschbar archiviert würde deren Ziel, mit den Rechten dieses Programms.
    /// </summary>
    private static async Task<byte[]> ReadWholeAsync(FileInfo expected, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(expected.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length != expected.Length || File.GetLastWriteTimeUtc(stream.SafeFileHandle) != expected.LastWriteTimeUtc
            || new FileInfo(expected.FullName).LinkTarget is not null)
        {
            throw new IOException("Die Datei hat sich seit dem Nachsehen geändert.");
        }

        var content = new byte[stream.Length];
        await stream.ReadExactlyAsync(content, cancellationToken);
        return content;
    }

    /// <summary>Was liegen geblieben ist: Abgelehntes und Wartendes im Ordner und alles unter „fehler“.</summary>
    private List<string> Skipped(string folder, IEnumerable<string> waiting)
    {
        var failed = Path.Combine(folder, FailedFolder);
        var broken = Directory.Exists(failed)
            ? Directory.EnumerateFiles(failed).Order(StringComparer.Ordinal).Select(f => $"{FailedFolder}/{Path.GetFileName(f)} – {Unreadable}")
            : [];
        return rejected.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => $"{Path.GetFileName(r.Key)} – {r.Value.Reason}")
            .Concat(unopened.Where(u => u.Value > 1).OrderBy(u => u.Key, StringComparer.Ordinal).Select(u => $"{Path.GetFileName(u.Key)} – {CannotOpen}"))
            .Concat(waiting).Concat(broken).ToList();
    }

    /// <summary>
    /// Einmal je Programmstart: Liegt noch der Vermerk über eine Datei in Arbeit, endete ihr Lesen nicht – das Programm
    /// ist abgestürzt oder wurde hart beendet. Beim ersten Mal bekommt die Datei eine zweite Gelegenheit (hartes Beenden
    /// trifft auch einwandfreie Dateien); beim zweiten Mal kommt sie nach „fehler“.
    /// </summary>
    private void LoadSuspect(string folder)
    {
        if (suspectLoaded)
        {
            return;
        }

        suspectLoaded = true;
        var left = marker.Load();
        marker.Clear();
        if (left is null || !string.Equals(Path.GetDirectoryName(left.Path), Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)), StringComparison.Ordinal)
            || !File.Exists(left.Path))
        {
            return;
        }

        var info = new FileInfo(left.Path);
        if (info.Length != left.Length || info.LastWriteTimeUtc != left.Written)
        {
            // Inzwischen eine andere Fassung: Sie hat nichts verbrochen.
            return;
        }

        if (left.Attempt < 2)
        {
            suspect = left;
            return;
        }

        logger.LogError("Das Lesen von {File} aus dem Eingangsordner ist zweimal nicht zu Ende gekommen – die Datei liegt jetzt in „{Failed}“", info.Name, FailedFolder);
        if (!Move(left.Path, folder, FailedFolder, SafeName(info.Name)))
        {
            rejected[left.Path] = (info.Length, info.LastWriteTimeUtc, Unreadable);
        }
    }

    /// <summary>
    /// Name für eine Datei, deren Inhalt niemand geprüft hat: Sie behält ihn nur mit einer Endung, unter der Belege
    /// üblich sind – alles andere bekommt eine angehängt, unter der sich nichts ausführen lässt.
    /// </summary>
    internal static string SafeName(string name) =>
        Path.GetExtension(name).ToLowerInvariant() is ".pdf" or ".xml" or ".jpg" or ".jpeg" or ".png" or ".tif" or ".tiff" ? name : name + ".datei";

    /// <summary>
    /// Verschiebt in einen der beiden Unterordner. Er wird angelegt, wenn er fehlt, und unmittelbar vor dem Verschieben
    /// noch einmal geprüft: Eine Verknüpfung nähme der Dienst nie als Ziel.
    /// </summary>
    private bool Move(string source, string folder, string subfolder, string name)
    {
        try
        {
            var targetFolder = Path.Combine(folder, subfolder);
            Directory.CreateDirectory(targetFolder);
            if (IsLink(targetFolder))
            {
                logger.LogError("„{Folder}“ im Eingangsordner ist kein gewöhnlicher Ordner – {File} bleibt liegen", subfolder, name);
                return false;
            }

            var stem = Path.GetFileNameWithoutExtension(name);
            var extension = Path.GetExtension(name);
            var target = Path.Combine(targetFolder, stem + extension);
            for (var counter = 2; File.Exists(target); counter++)
            {
                target = Path.Combine(targetFolder, $"{stem} ({counter}){extension}");
            }

            File.Move(source, target);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Datei {File} ließ sich nicht nach „{Folder}“ verschieben", name, subfolder);
            return false;
        }
    }
}
