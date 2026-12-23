using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Core.Mail;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;

namespace RechnungsWerk.Web.Services;

public sealed class ArchiveSettingsForm
{
    // Die gespeicherten Einstellungen, auf denen dieses Formular beruht.
    private (int Years, string? BackupFolder, bool Watching, string? WatchFolder, string? SealRecipient)? loaded;

    [Display(Name = "Aufbewahrung"), Range(RetentionRules.MinYears, RetentionRules.MaxYears, ErrorMessage = "Die Aufbewahrung muss zwischen {1} und {2} Jahren liegen.")]
    public int RetentionYears { get; set; } = RetentionRules.DefaultYears;

    [Display(Name = "Sicherungsordner"), StringLength(500, ErrorMessage = FormRules.TooLong)]
    public string? BackupFolder { get; set; }

    public bool WatchFolderEnabled { get; set; }

    [Display(Name = "Eingangsordner"), StringLength(500, ErrorMessage = FormRules.TooLong)]
    public string? WatchFolder { get; set; }

    [Display(Name = "Siegel an"), MailAddress, StringLength(254, ErrorMessage = FormRules.TooLong)]
    public string? SealRecipient { get; set => field = EmailAddresses.Readable(value); }

    /// <summary>
    /// Nur nötig, wenn sich Sicherungs- oder Eingangsordner ändern: Mit einer gekaperten Sitzung allein soll niemand die
    /// Sicherung an einen fremden Ort lenken oder einen fremden Ordner ins Archiv ziehen können.
    /// </summary>
    [Display(Name = "Dein Passwort"), StringLength(200, ErrorMessage = FormRules.TooLong)]
    public string? CurrentPassword { get; set; }

    /// <summary>
    /// Ausdrückliche Antwort auf „Der Sicherungsordner trägt nicht die Kennung dieses Archivs“: Es ist ein neuer
    /// Datenträger, hierhin soll gesichert werden. Nie aus einem anderen Grund gesetzt – der Ordner könnte auch der leere
    /// Einhängepunkt einer fehlenden Platte sein.
    /// </summary>
    public bool ConfirmNewMedium { get; set; }

    /// <summary>Hat jemand die Einstellungen geändert, seit dieses Formular geladen wurde?</summary>
    public bool IsOutdated(ArchiveSettings settings) => loaded is { } before && before != StateOf(settings);

    public static ArchiveSettingsForm From(ArchiveSettings settings) => new()
    {
        loaded = StateOf(settings),
        RetentionYears = settings.RetentionYears,
        BackupFolder = settings.BackupFolder,
        WatchFolderEnabled = settings.WatchFolderEnabled,
        WatchFolder = settings.WatchFolder,
        SealRecipient = settings.SealRecipient,
    };

    private static (int Years, string? BackupFolder, bool Watching, string? WatchFolder, string? SealRecipient) StateOf(ArchiveSettings settings) =>
        (settings.RetentionYears, settings.BackupFolder, settings.WatchFolderEnabled, settings.WatchFolder, settings.SealRecipient);
}

/// <summary>Einstellungen des Archivs. Jede Änderung steht im Protokoll.</summary>
public sealed class ArchiveSettingsService(IDbContextFactory<AppDbContext> dbFactory, ArchiveLedger ledger, PasswordConfirmation confirmation, DataPaths paths)
{
    internal const string PasswordNeeded = "Zum Ändern der Ordner gib dein Passwort ein.";
    internal const string ChangedMeanwhile = "Die Einstellungen wurden inzwischen geändert. Lade die Seite neu und trage deine Änderung noch einmal ein.";

    internal static async Task<ArchiveSettings> LoadAsync(AppDbContext db, CancellationToken cancellationToken) =>
        await db.ArchiveSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == ArchiveSettings.SingletonId, cancellationToken) ?? new ArchiveSettings();

    public async Task<ArchiveSettings> GetAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await LoadAsync(db, cancellationToken);
    }

    public string DataFolder => paths.Root;

    /// <summary>
    /// Liegt der Ordner auf derselben Festplatte wie die Daten? Eine Sicherung dort übersteht deren Defekt nicht. Unter
    /// Linux lässt sich das am Pfad nicht erkennen – dann gibt es keine Antwort.
    /// </summary>
    public bool? SharesDiskWithData(string? folder)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(folder) || !TryFullPath(folder, out var full))
        {
            return null;
        }

        return PhysicalDisk.IsShared(Path.GetPathRoot(full), Path.GetPathRoot(Path.GetFullPath(paths.Root)));
    }

    public async Task<ServiceResult> SaveAsync(ArchiveSettingsForm form, Actor actor, CancellationToken cancellationToken = default)
    {
        if (!actor.IsAdmin)
        {
            return ServiceResult.Fail(ArchiveService.NotAllowed);
        }

        if (await ledger.ClockProblemAsync(cancellationToken) is { } clock)
        {
            return ServiceResult.Fail(clock);
        }

        var problems = ModelCheck.Validate(form);
        var current = await GetAsync(cancellationToken);
        if (form.IsOutdated(current))
        {
            return ServiceResult.Fail(ChangedMeanwhile);
        }

        var backupFolder = FormRules.CleanFolder(form.BackupFolder);
        var watchFolder = FormRules.CleanFolder(form.WatchFolder);
        var backupChanges = !SamePath(current.BackupFolder, backupFolder);

        // Derselbe Pfad, aber ein anderer Datenträger (Ersatzplatte, neu formatiert): Hat die letzte Sicherung genau das
        // gemeldet und bestätigt es jemand ausdrücklich, bekommt er mit dem Passwort seine Kennung.
        var renewMarker = form.ConfirmNewMedium && !backupChanges && backupFolder is not null
                          && current.LastBackupSummary == ArchiveBackupService.MarkerMissing;
        if (backupFolder is not null && backupChanges && CheckBackupFolder(backupFolder) is { } backupProblem)
        {
            problems.Add(new FieldError(nameof(ArchiveSettingsForm.BackupFolder), backupProblem));
        }

        // Wird der Eingangsordner eingeschaltet oder gewechselt, muss er leer sein: Sonst läge alles, was dort schon
        // liegt, eine halbe Minute später unlöschbar im Archiv.
        var watchPathChanges = !SamePath(current.WatchFolder, watchFolder);
        var watchStarts = form.WatchFolderEnabled && watchFolder is not null && (!current.WatchFolderEnabled || watchPathChanges);
        if (form.WatchFolderEnabled && watchFolder is null)
        {
            problems.Add(new FieldError(nameof(ArchiveSettingsForm.WatchFolder), "Bitte gib den Ordner an."));
        }
        else if (watchFolder is not null)
        {
            // Geprüft wird nur, was sich ändert: Ist der eingetragene Ordner gerade nicht erreichbar (NAS aus), soll
            // sich der Rest der Einstellungen trotzdem speichern und der Ordner ausschalten lassen. Dass Eingang und
            // Sicherung getrennt sind, gilt immer.
            var pathProblem = watchStarts || watchPathChanges
                ? CheckWatchPath(watchFolder, backupFolder)
                : Overlap(watchFolder, backupFolder) ? FoldersOverlap : null;
            if (pathProblem is not null)
            {
                problems.Add(new FieldError(nameof(ArchiveSettingsForm.WatchFolder), pathProblem));
            }
        }

        var foldersChange = backupChanges || watchPathChanges || current.WatchFolderEnabled != form.WatchFolderEnabled;
        if ((foldersChange || renewMarker) && problems.Count == 0
            && await confirmation.CheckAsync(actor, form.CurrentPassword, PasswordNeeded) is { } passwordProblem)
        {
            problems.Add(new FieldError(nameof(ArchiveSettingsForm.CurrentPassword), passwordProblem));
        }

        // Erst mit bestätigtem Passwort in den Ordner sehen: Vorher verrät die Seite nicht, was es auf dem Rechner gibt.
        if (problems.Count == 0 && watchFolder is not null && (watchStarts || watchPathChanges)
            && CheckWatchAccess(watchFolder, mustBeEmpty: watchStarts) is { } accessProblem)
        {
            problems.Add(new FieldError(nameof(ArchiveSettingsForm.WatchFolder), accessProblem));
        }

        if (problems.Count > 0)
        {
            return ServiceResult.Fail(problems);
        }

        // Kennung in den Sicherungsordner legen: Nur dorthin wird später gesichert. Der Ordner selbst entsteht allein
        // hier, auf ausdrückliche Anweisung – nie von selbst bei einem Lauf.
        string? marker = current.BackupMarker;
        if (backupChanges || renewMarker)
        {
            marker = backupFolder is null ? null : WriteMarker(backupFolder);
            if (backupFolder is not null && marker is null)
            {
                return ServiceResult.FailAt(nameof(ArchiveSettingsForm.BackupFolder), "In diesen Ordner lässt sich nicht schreiben.");
            }
        }

        // Eine andere Kennung unter demselben Pfad heißt: ein anderer Datenträger. Das steht dann auch im Protokoll.
        var targetReplaced = renewMarker && marker != current.BackupMarker;

        return await ledger.RunAsync(async (db, journal) =>
        {
            if (!await ArchiveService.IsStillAdminAsync(db, actor, cancellationToken))
            {
                return ServiceResult.Fail(ArchiveService.NotAllowed);
            }

            var settings = await TrackedAsync(db, cancellationToken);
            var changes = new Dictionary<string, object?[]>();
            void Change<T>(string field, T before, T after, Action apply)
            {
                if (!EqualityComparer<T>.Default.Equals(before, after))
                {
                    changes[field] = [before, after];
                    apply();
                }
            }

            var sealRecipient = FormRules.Clean(form.SealRecipient);
            Change("retentionYears", settings.RetentionYears, form.RetentionYears, () => settings.RetentionYears = form.RetentionYears);
            Change("backupFolder", settings.BackupFolder, backupFolder, () => settings.BackupFolder = backupFolder);
            Change("watchFolderEnabled", settings.WatchFolderEnabled, form.WatchFolderEnabled, () => settings.WatchFolderEnabled = form.WatchFolderEnabled);
            Change("watchFolder", settings.WatchFolder, watchFolder, () => settings.WatchFolder = watchFolder);
            Change("sealRecipient", settings.SealRecipient, sealRecipient, () =>
            {
                settings.SealRecipient = sealRecipient;
                // Neue Adresse: Sie bekommt das Siegel bald – so zeigt sich auch gleich, ob sie stimmt.
                settings.LastSealAt = null;
                settings.LastSealError = null;
            });
            if (backupChanges || targetReplaced)
            {
                settings.BackupMarker = marker;
                // Neues Ziel: Die Angaben zur letzten Sicherung gehören zum alten.
                settings.LastBackupAt = null;
                settings.LastBackupSuccessAt = null;
                settings.LastBackupSequence = null;
                settings.LastBackupAttemptSequence = null;
                settings.LastBackupOk = null;
                settings.LastBackupSummary = null;
            }

            if (targetReplaced)
            {
                changes["backupTarget"] = ["anderer Datenträger", backupFolder];
            }

            if (changes.Count > 0)
            {
                await db.SaveChangesAsync(cancellationToken);
                await journal.AppendAsync(actor, ArchiveAction.SettingsChanged, new { changes }, cancellationToken);
            }

            return ServiceResult.Ok();
        }, cancellationToken);
    }

    /// <summary>Zustand der Wartung festhalten (letzte Kontrolle, letzte Sicherung) – ohne Protokolleintrag.</summary>
    internal async Task UpdateStateAsync(Action<ArchiveSettings> update, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var settings = await TrackedAsync(db, cancellationToken);
        update(settings);
        await db.SaveChangesAsync(cancellationToken);
    }

    private static async Task<ArchiveSettings> TrackedAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        var settings = await db.ArchiveSettings.FirstOrDefaultAsync(s => s.Id == ArchiveSettings.SingletonId, cancellationToken);
        if (settings is null)
        {
            settings = new ArchiveSettings();
            db.ArchiveSettings.Add(settings);
        }

        return settings;
    }

    /// <summary>Die Sicherung gehört auf einen anderen Datenträger – im Datenordner selbst wäre sie keine.</summary>
    internal string? CheckBackupFolder(string folder)
    {
        if (!TryFullPath(folder, out var full))
        {
            return "Bitte gib den vollständigen Pfad an, z. B. D:\\Sicherung oder /sicherung.";
        }

        if (IsSameOrInside(full, paths.Root) || IsSameOrInside(paths.Root, full))
        {
            return "Der Sicherungsordner darf nicht im Datenordner liegen und ihn nicht enthalten.";
        }

        // Im Container ist /tmp Arbeitsspeicher; auch sonst überlebt dort nichts.
        if (IsSameOrInside(full, Path.GetTempPath()) || IsSameOrInside(full, "/tmp"))
        {
            return "Ein Ordner für Zwischendateien ist kein Platz für eine Sicherung.";
        }

        return null;
    }

    /// <summary>Legt den Sicherungsordner an und schreibt die Kennung hinein, an der er später wiedererkannt wird.</summary>
    private static string? WriteMarker(string folder)
    {
        try
        {
            var full = Path.GetFullPath(folder);
            Directory.CreateDirectory(full);
            var file = Path.Combine(full, BackupLayout.MarkerFile);

            // Eine vorhandene Kennung bleibt: Derselbe Ordner soll nach einer Neuinstallation wieder passen.
            if (File.Exists(file) && ReadMarker(file) is { Id.Length: > 0 } existing)
            {
                return existing.Id;
            }

            var id = Guid.NewGuid().ToString("N");
            File.WriteAllText(file, JsonSerializer.Serialize(new BackupMarker(id), JournalWriter.Json));
            return id;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Kennung aus der Datei – oder keine, wenn sie leer oder beschädigt ist (Stick zu früh abgezogen).</summary>
    private static BackupMarker? ReadMarker(string file)
    {
        try
        {
            return JsonSerializer.Deserialize<BackupMarker>(File.ReadAllText(file), JournalWriter.Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Was sich am Pfad allein ablesen lässt – ohne den Ordner anzufassen.</summary>
    internal string? CheckWatchPath(string folder, string? backupFolder)
    {
        if (!TryFullPath(folder, out var full))
        {
            return "Bitte gib den vollständigen Pfad an, z. B. C:\\Scans oder /eingang.";
        }

        if (string.Equals(Path.GetPathRoot(full), full, PathComparison))
        {
            return "Ein ganzes Laufwerk kann nicht der Eingangsordner sein.";
        }

        if (IsSameOrInside(paths.Root, full) || IsSameOrInside(full, paths.Archive) || IsSameOrInside(full, paths.Keys) || IsSameOrInside(full, paths.Temp))
        {
            return "Der Eingangsordner darf nicht der Datenordner oder das Archiv selbst sein.";
        }

        return Overlap(full, backupFolder) ? FoldersOverlap : null;
    }

    /// <summary>Ist der Ordner da, beschreibbar und – wenn er jetzt eingeschaltet wird – leer?</summary>
    internal static string? CheckWatchAccess(string folder, bool mustBeEmpty)
    {
        var full = Path.GetFullPath(folder);

        // Nicht anlegen: Ein Tippfehler im Pfad ergäbe sonst einen neuen, leeren Ordner – und der Scanner schriebe weiter woandershin.
        if (!Directory.Exists(full))
        {
            return "Diesen Ordner gibt es nicht.";
        }

        if (!CanWrite(full))
        {
            return "In diesen Ordner lässt sich nicht schreiben.";
        }

        if (WatchFolderService.LinkedSubfolder(full) is { } linked)
        {
            return WatchFolderService.LinkProblem(linked);
        }

        if (mustBeEmpty)
        {
            int files;
            try
            {
                // Was der Eingangsordner später ohnehin übergeht (desktop.ini, Thumbs.db, versteckte Dateien), zählt nicht.
                files = new DirectoryInfo(full).EnumerateFiles("*", SearchOption.TopDirectoryOnly).Where(f => !WatchFolderService.IsHelperFile(f)).Take(1000).Count();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return "Dieser Ordner lässt sich nicht lesen.";
            }

            if (files > 0)
            {
                var count = files >= 1000 ? "mehr als 1000 Dateien" : files == 1 ? "schon eine Datei" : $"schon {files} Dateien";
                return $"Im Ordner liegen {count}. Wähle einen leeren Ordner und lege danach hinein, was archiviert werden soll.";
            }
        }

        return null;
    }

    internal const string FoldersOverlap = "Eingangsordner und Sicherungsordner müssen getrennt sein.";

    /// <summary>Liegt einer der beiden Ordner im anderen? Dann sicherte sich das Archiv in seinen eigenen Eingang.</summary>
    private static bool Overlap(string watchFolder, string? backupFolder) =>
        backupFolder is not null && TryFullPath(watchFolder, out var watch) && TryFullPath(backupFolder, out var backup)
        && (IsSameOrInside(watch, backup) || IsSameOrInside(backup, watch));

    private static bool SamePath(string? first, string? second)
    {
        if (string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(second))
        {
            return string.IsNullOrWhiteSpace(first) && string.IsNullOrWhiteSpace(second);
        }

        return TryFullPath(first, out var a) && TryFullPath(second, out var b) && string.Equals(Trim(a), Trim(b), PathComparison);
    }

    private static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    internal static bool TryFullPath(string folder, out string full)
    {
        full = "";
        try
        {
            if (!Path.IsPathFullyQualified(folder))
            {
                return false;
            }

            full = Path.GetFullPath(folder);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>Liegt <paramref name="path"/> in <paramref name="parent"/> oder ist derselbe Ordner?</summary>
    internal static bool IsSameOrInside(string path, string parent) => WithSeparator(path).StartsWith(WithSeparator(parent), PathComparison);

    /// <summary>Mit genau einem Trenner am Ende – auch beim Stamm eines Laufwerks, der seinen schon trägt.</summary>
    private static string WithSeparator(string path)
    {
        var trimmed = Trim(path);
        return Path.EndsInDirectorySeparator(trimmed) ? trimmed : trimmed + Path.DirectorySeparatorChar;
    }

    private static string Trim(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static bool CanWrite(string folder)
    {
        try
        {
            var probe = Path.Combine(folder, ".rechnungswerk-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }
}
