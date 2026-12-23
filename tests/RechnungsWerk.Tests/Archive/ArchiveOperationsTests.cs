using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Core.Mail;
using RechnungsWerk.Tests.Web;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;
using RechnungsWerk.Web.Services;

namespace RechnungsWerk.Tests.Archive;

public sealed class WatchFolderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string> EnableAsync(ArchiveTestHost host)
    {
        var folder = Directory.CreateDirectory(Path.Combine(host.Folder, "eingang")).FullName;
        var result = await host.Settings.SaveAsync(
            new ArchiveSettingsForm { WatchFolderEnabled = true, WatchFolder = folder, CurrentPassword = ArchiveTestHost.Password }, ArchiveTestHost.Admin, Ct);
        Assert.True(result.Succeeded, string.Join(", ", result.Errors));
        return folder;
    }

    /// <summary>So viele Durchgänge, wie eine Datei unverändert liegen muss – in keinem davon wird etwas archiviert.</summary>
    private static async Task RestAsync(ArchiveTestHost host)
    {
        for (var scan = 0; scan < WatchFolderService.QuietScans; scan++)
        {
            Assert.Equal(0, await host.WatchFolder.ScanAsync(Ct));
        }
    }

    [Fact]
    public async Task Files_dropped_into_the_folder_are_archived_once_they_have_rested_and_then_moved_aside()
    {
        using var host = new ArchiveTestHost();
        var folder = await EnableAsync(host);
        var pdf = ArchiveSamples.PlainPdf();
        await File.WriteAllBytesAsync(Path.Combine(folder, "Scan 0001.pdf"), pdf, Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "notiz.docx"), "kein Beleg", Ct);

        // Gesehen und danach mehrere Durchgänge unverändert: Erst dann gilt die Datei als fertig geschrieben.
        await RestAsync(host);
        Assert.Equal(1, await host.WatchFolder.ScanAsync(Ct));

        await using var db = host.CreateDb();
        var document = await db.ArchiveDocuments.SingleAsync(Ct);
        Assert.Equal(ArchiveSource.Folder, document.Source);
        Assert.Equal("Scan 0001.pdf", document.OriginalFileName);
        Assert.Equal(Actor.WatchFolder.Name, document.ArchivedBy);
        Assert.Equal(ArchiveHash.Sha256Hex(pdf), document.Sha256);
        Assert.False(File.Exists(Path.Combine(folder, "Scan 0001.pdf")));
        Assert.True(File.Exists(Path.Combine(folder, WatchFolderService.DoneFolder, "Scan 0001.pdf")));
        // Nichts bleibt als „in Arbeit“ vermerkt, und außer „archiviert“ entsteht im Ordner nichts.
        Assert.False(File.Exists(host.WatchFolder.InWorkFile));
        Assert.Equal([WatchFolderService.DoneFolder], Directory.EnumerateDirectories(folder).Select(Path.GetFileName));

        // Was kein Beleg sein kann, bleibt an seinem Platz liegen und wird gemeldet – nicht jede halbe Minute neu versucht.
        Assert.True(File.Exists(Path.Combine(folder, "notiz.docx")));
        Assert.Equal(0, await host.WatchFolder.ScanAsync(Ct));
        var (_, error, skipped) = host.Get<WatchFolderStatus>().Read();
        Assert.Null(error);
        Assert.Contains("notiz.docx", Assert.Single(skipped));
        var notices = await host.Get<ArchiveHealth>().NoticesAsync(ArchiveTestHost.Accountant, Ct);
        Assert.Contains(notices, n => n.Text == "Eine Datei im Eingangsordner wurde nicht archiviert.");
        Assert.Empty(await host.Get<ArchiveHealth>().NoticesAsync(ArchiveTestHost.Reader, Ct));
    }

    [Fact]
    public async Task A_file_that_is_still_changing_waits_until_it_has_rested()
    {
        using var host = new ArchiveTestHost();
        var folder = await EnableAsync(host);
        var path = Path.Combine(folder, "scan.pdf");
        var pdf = ArchiveSamples.PlainPdf();
        await File.WriteAllBytesAsync(path, pdf.AsMemory(0, pdf.Length / 2), Ct);

        // Kurz vor dem Ende der Ruhezeit kommt der Rest: Die Wartezeit beginnt von vorn.
        for (var scan = 0; scan < WatchFolderService.QuietScans; scan++)
        {
            Assert.Equal(0, await host.WatchFolder.ScanAsync(Ct));
        }

        await File.WriteAllBytesAsync(path, pdf, Ct);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        await RestAsync(host);
        Assert.Equal(1, await host.WatchFolder.ScanAsync(Ct));

        await using var db = host.CreateDb();
        Assert.Equal(ArchiveHash.Sha256Hex(pdf), (await db.ArchiveDocuments.SingleAsync(Ct)).Sha256);
    }

    [Fact]
    public async Task A_file_cut_off_at_the_end_stays_in_the_folder_and_is_archived_once_it_is_whole()
    {
        using var host = new ArchiveTestHost();
        var folder = await EnableAsync(host);
        var path = Path.Combine(folder, "abgebrochen.pdf");
        var pdf = ArchiveSamples.PlainPdf();
        // So sieht eine abgebrochene Übertragung aus: Die Datei ändert sich nicht mehr, aber ihr Ende fehlt.
        await File.WriteAllBytesAsync(path, pdf.AsMemory(0, pdf.Length - 300), Ct);

        await RestAsync(host);
        Assert.Equal(0, await host.WatchFolder.ScanAsync(Ct));

        await using (var db = host.CreateDb())
        {
            Assert.Equal(0, await db.ArchiveDocuments.CountAsync(Ct));
        }

        Assert.True(File.Exists(path));
        Assert.Contains(WatchFolderService.Incomplete, Assert.Single(host.Get<WatchFolderStatus>().Read().Skipped));

        await File.WriteAllBytesAsync(path, pdf, Ct);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        await RestAsync(host);
        Assert.Equal(1, await host.WatchFolder.ScanAsync(Ct));
        Assert.Empty(host.Get<WatchFolderStatus>().Read().Skipped);
    }

    [Fact]
    public async Task A_file_already_in_the_archive_is_moved_aside_without_a_second_document()
    {
        using var host = new ArchiveTestHost();
        await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        var folder = await EnableAsync(host);
        await File.WriteAllBytesAsync(Path.Combine(folder, "nochmal.pdf"), ArchiveSamples.PlainPdf(), Ct);

        await RestAsync(host);
        Assert.Equal(0, await host.WatchFolder.ScanAsync(Ct));

        await using var db = host.CreateDb();
        Assert.Equal(1, await db.ArchiveDocuments.CountAsync(Ct));
        Assert.True(File.Exists(Path.Combine(folder, WatchFolderService.DoneFolder, "nochmal.pdf")));
    }

    [Fact]
    public async Task A_file_whose_document_is_voided_stays_until_the_document_counts_again()
    {
        using var host = new ArchiveTestHost();
        var id = await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        Assert.True((await host.Archive.SetVoidedAsync(id, true, "Versehen", ArchiveTestHost.Accountant, Ct)).Succeeded);
        var folder = await EnableAsync(host);
        var path = Path.Combine(folder, "doch-wichtig.pdf");
        await File.WriteAllBytesAsync(path, ArchiveSamples.PlainPdf(), Ct);

        await RestAsync(host);
        Assert.Equal(0, await host.WatchFolder.ScanAsync(Ct));
        Assert.Equal(0, await host.WatchFolder.ScanAsync(Ct));

        // Still weggeräumt hielte man sie für archiviert – im Archiv gilt der Beleg aber gerade nicht.
        Assert.True(File.Exists(path));
        Assert.Contains($"Beleg {id}", Assert.Single(host.Get<WatchFolderStatus>().Read().Skipped));

        Assert.True((await host.Archive.SetVoidedAsync(id, false, null, ArchiveTestHost.Accountant, Ct)).Succeeded);
        await RestAsync(host);
        await host.WatchFolder.ScanAsync(Ct);
        Assert.False(File.Exists(path));
        Assert.Empty(host.Get<WatchFolderStatus>().Read().Skipped);
    }

    [Fact]
    public async Task A_file_whose_reading_ended_twice_in_a_crash_is_set_aside_and_never_read_again()
    {
        using var host = new ArchiveTestHost();
        var folder = await EnableAsync(host);
        var path = Path.Combine(folder, "gift.pdf");
        await File.WriteAllBytesAsync(path, ArchiveSamples.PlainPdf(), Ct);
        // So liegt der Vermerk da, wenn das Programm schon zweimal beim Lesen dieser Datei abgestürzt ist.
        var info = new FileInfo(path);
        await File.WriteAllTextAsync(host.WatchFolder.InWorkFile,
            System.Text.Json.JsonSerializer.Serialize(new ReadingInWork(path, info.Length, info.LastWriteTimeUtc, 2), JournalWriter.Json), Ct);

        await RestAsync(host);
        Assert.Equal(0, await host.WatchFolder.ScanAsync(Ct));

        Assert.False(File.Exists(path));
        Assert.True(File.Exists(Path.Combine(folder, WatchFolderService.FailedFolder, "gift.pdf")));
        Assert.False(File.Exists(host.WatchFolder.InWorkFile));
        await using var db = host.CreateDb();
        Assert.Equal(0, await db.ArchiveDocuments.CountAsync(Ct));
        Assert.Contains("fehler/gift.pdf", Assert.Single(host.Get<WatchFolderStatus>().Read().Skipped));
    }

    [Fact]
    public async Task A_file_that_was_being_read_when_the_program_was_killed_gets_a_second_chance()
    {
        using var host = new ArchiveTestHost();
        var folder = await EnableAsync(host);
        var path = Path.Combine(folder, "unschuldig.pdf");
        await File.WriteAllBytesAsync(path, ArchiveSamples.PlainPdf(), Ct);
        // Einmal ist keinmal: Hartes Beenden trifft auch einwandfreie Dateien.
        var info = new FileInfo(path);
        await File.WriteAllTextAsync(host.WatchFolder.InWorkFile,
            System.Text.Json.JsonSerializer.Serialize(new ReadingInWork(path, info.Length, info.LastWriteTimeUtc, 1), JournalWriter.Json), Ct);

        await RestAsync(host);
        Assert.Equal(1, await host.WatchFolder.ScanAsync(Ct));

        Assert.True(File.Exists(Path.Combine(folder, WatchFolderService.DoneFolder, "unschuldig.pdf")));
        Assert.False(Directory.Exists(Path.Combine(folder, WatchFolderService.FailedFolder)));
    }

    [Theory]
    [InlineData(WatchFolderService.DoneFolder)]
    [InlineData(WatchFolderService.FailedFolder)]
    public async Task A_subfolder_that_points_somewhere_else_stops_the_intake(string name)
    {
        using var host = new ArchiveTestHost();
        var folder = await EnableAsync(host);
        var elsewhere = Directory.CreateDirectory(Path.Combine(host.Folder, "woanders")).FullName;
        await File.WriteAllTextAsync(Path.Combine(elsewhere, "fremd.txt"), "gehört nicht dazu", Ct);
        // Wer in den Eingangsordner schreiben darf, legt dort eine Verknüpfung an – auf das Archiv oder einen Autostart-Ordner.
        Link(Path.Combine(folder, name), elsewhere);
        var path = Path.Combine(folder, "Rechnung.pdf");
        await File.WriteAllBytesAsync(path, ArchiveSamples.PlainPdf(), Ct);

        await RestAsync(host);
        Assert.Equal(0, await host.WatchFolder.ScanAsync(Ct));

        Assert.True(File.Exists(path));
        Assert.Equal(["fremd.txt"], Directory.EnumerateFiles(elsewhere).Select(Path.GetFileName));
        var (_, error, skipped) = host.Get<WatchFolderStatus>().Read();
        Assert.Contains($"„{name}“ kein gewöhnlicher Ordner", error);
        // Auch die Liste nennt nichts aus dem fremden Ordner.
        Assert.Empty(skipped);
        await using var db = host.CreateDb();
        Assert.Equal(0, await db.ArchiveDocuments.CountAsync(Ct));

        // Einschalten lässt sich so ein Ordner gar nicht erst.
        Assert.True((await host.Settings.SaveAsync(new ArchiveSettingsForm { CurrentPassword = ArchiveTestHost.Password }, ArchiveTestHost.Admin, Ct)).Succeeded);
        File.Delete(path);
        var again = await host.Settings.SaveAsync(
            new ArchiveSettingsForm { WatchFolderEnabled = true, WatchFolder = folder, CurrentPassword = ArchiveTestHost.Password }, ArchiveTestHost.Admin, Ct);
        Assert.Contains("kein gewöhnlicher Ordner", again.ErrorFor(nameof(ArchiveSettingsForm.WatchFolder)));
    }

    [Fact]
    public async Task While_the_clock_is_wrong_nothing_is_touched_and_afterwards_everything_is_archived()
    {
        using var host = new ArchiveTestHost();
        var folder = await EnableAsync(host);
        var path = Path.Combine(folder, "Rechnung.pdf");
        await File.WriteAllBytesAsync(path, ArchiveSamples.PlainPdf(), Ct);
        await RestAsync(host);
        // Leere Batterie: Die Uhr steht nach dem Hochfahren Tage vor dem letzten Protokolleintrag.
        var right = host.Clock.Now;
        host.Clock.Now = right.AddDays(-30);

        Assert.Equal(0, await host.WatchFolder.ScanAsync(Ct));

        var (_, error, _) = host.Get<WatchFolderStatus>().Read();
        Assert.Contains("Uhr", error);
        Assert.True(File.Exists(path));

        // Uhr gestellt: Die Datei kommt sofort dran – sie musste nicht erst wieder ruhen und gilt nicht als abgelehnt.
        host.Clock.Now = right.AddMinutes(5);
        Assert.Equal(1, await host.WatchFolder.ScanAsync(Ct));
        Assert.Null(host.Get<WatchFolderStatus>().Read().Error);
    }

    [Fact]
    public async Task A_file_that_cannot_be_opened_shows_up_and_is_archived_as_soon_as_it_can()
    {
        using var host = new ArchiveTestHost();
        var folder = await EnableAsync(host);
        var path = Path.Combine(folder, "gesperrt.pdf");
        await File.WriteAllBytesAsync(path, ArchiveSamples.PlainPdf(), Ct);
        // Fehlende Rechte oder ein Programm, das die Datei festhält: Einmal ist normal, danach soll man es sehen.
        await using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await RestAsync(host);
            Assert.Equal(0, await host.WatchFolder.ScanAsync(Ct));
            Assert.Empty(host.Get<WatchFolderStatus>().Read().Skipped);
            await RestAsync(host);
            Assert.Equal(0, await host.WatchFolder.ScanAsync(Ct));
            Assert.Equal($"gesperrt.pdf – {WatchFolderService.CannotOpen}", Assert.Single(host.Get<WatchFolderStatus>().Read().Skipped));
            // Auch zwischen den Versuchen bleibt sie in der Liste.
            Assert.Equal(0, await host.WatchFolder.ScanAsync(Ct));
            Assert.Single(host.Get<WatchFolderStatus>().Read().Skipped);
        }

        for (var scan = 0; scan < WatchFolderService.QuietScans; scan++)
        {
            await host.WatchFolder.ScanAsync(Ct);
        }

        await using var db = host.CreateDb();
        Assert.Equal(1, await db.ArchiveDocuments.CountAsync(Ct));
        Assert.Empty(host.Get<WatchFolderStatus>().Read().Skipped);
    }

    [Fact]
    public async Task While_the_archive_takes_nothing_the_files_stay_and_are_never_called_broken()
    {
        using var host = new ArchiveTestHost();
        var folder = await EnableAsync(host);
        for (var i = 1; i <= 5; i++)
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, $"scan-{i}.pdf"), ArchiveSamples.PlainPdf($"RE-{i}"), Ct);
        }

        // Statt des Archivordners liegt dort eine Datei – so scheitert jedes Ablegen, egal welche Rechnung es ist.
        await File.WriteAllTextAsync(host.Paths.Archive, "kein Ordner", Ct);
        await RestAsync(host);
        for (var scan = 0; scan < 6; scan++)
        {
            Assert.Equal(0, await host.WatchFolder.ScanAsync(Ct));
        }

        Assert.Equal(5, Directory.EnumerateFiles(folder).Count());
        Assert.False(Directory.Exists(Path.Combine(folder, WatchFolderService.FailedFolder)));
        Assert.Equal(WatchFolderService.ArchiveBlocked, host.Get<WatchFolderStatus>().Read().Error);

        // Ursache behoben: Alles kommt von selbst nach.
        File.Delete(host.Paths.Archive);
        Assert.Equal(5, await host.WatchFolder.ScanAsync(Ct));
        Assert.Null(host.Get<WatchFolderStatus>().Read().Error);
    }

    [Fact]
    public async Task An_archived_file_that_is_still_open_elsewhere_is_moved_later_and_not_called_missing()
    {
        if (!OperatingSystem.IsWindows())
        {
            // Nur Windows hält eine offene Datei an ihrem Platz fest.
            return;
        }

        using var host = new ArchiveTestHost();
        var folder = await EnableAsync(host);
        var path = Path.Combine(folder, "offen.pdf");
        await File.WriteAllBytesAsync(path, ArchiveSamples.PlainPdf(), Ct);
        // Ein Anzeigeprogramm hat die Datei offen: Lesen geht, Verschieben nicht.
        await using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await RestAsync(host);
            Assert.Equal(1, await host.WatchFolder.ScanAsync(Ct));
            Assert.Equal(0, await host.WatchFolder.ScanAsync(Ct));
            Assert.True(File.Exists(path));
            Assert.Empty(host.Get<WatchFolderStatus>().Read().Skipped);
            Assert.Equal(["offen.pdf"], host.Get<WatchFolderStatus>().NotMoved);
            Assert.DoesNotContain(await host.Get<ArchiveHealth>().NoticesAsync(ArchiveTestHost.Accountant, Ct), n => n.Text.Contains("Eingangsordner"));
        }

        Assert.Equal(0, await host.WatchFolder.ScanAsync(Ct));
        Assert.True(File.Exists(Path.Combine(folder, WatchFolderService.DoneFolder, "offen.pdf")));
        Assert.Empty(host.Get<WatchFolderStatus>().NotMoved);
        await using var db = host.CreateDb();
        Assert.Equal(1, await db.ArchiveDocuments.CountAsync(Ct));
    }

    [Fact]
    public async Task A_name_that_could_be_run_never_reaches_a_subfolder_unchanged()
    {
        using var host = new ArchiveTestHost();
        var folder = await EnableAsync(host);
        // Der Inhalt ist ein PDF, der Name verspricht ein Programm.
        await File.WriteAllBytesAsync(Path.Combine(folder, "start.bat"), ArchiveSamples.PlainPdf(), Ct);

        await RestAsync(host);
        Assert.Equal(1, await host.WatchFolder.ScanAsync(Ct));

        Assert.Equal(["start.bat.pdf"], Directory.EnumerateFiles(Path.Combine(folder, WatchFolderService.DoneFolder)).Select(Path.GetFileName));
        Assert.Equal("gift.exe.datei", WatchFolderService.SafeName("gift.exe"));
        Assert.Equal("Scan 7.PDF", WatchFolderService.SafeName("Scan 7.PDF"));
    }

    [Fact]
    public async Task The_folder_must_exist_be_empty_and_be_none_of_the_programs_own()
    {
        using var host = new ArchiveTestHost();
        var full = Directory.CreateDirectory(Path.Combine(host.Folder, "dokumente")).FullName;
        await File.WriteAllTextAsync(Path.Combine(full, "bewerbung.pdf"), "privat", Ct);
        await File.WriteAllTextAsync(Path.Combine(full, "ausweis.jpg"), "privat", Ct);
        // Was Windows von selbst in Ordner legt, zählt nicht als Inhalt.
        await File.WriteAllTextAsync(Path.Combine(full, "desktop.ini"), "[.ShellClassInfo]", Ct);

        async Task<string?> Try(string folder) =>
            (await host.Settings.SaveAsync(new ArchiveSettingsForm { WatchFolderEnabled = true, WatchFolder = folder, CurrentPassword = ArchiveTestHost.Password },
                ArchiveTestHost.Admin, Ct)).ErrorFor(nameof(ArchiveSettingsForm.WatchFolder));

        // Ein Ordner mit Inhalt würde beim Einschalten komplett und unlöschbar ins Archiv wandern.
        Assert.Contains("schon 2 Dateien", await Try(full));
        // Ein Tippfehler im Pfad legt keinen neuen Ordner an.
        var typo = Path.Combine(host.Folder, "eingnag");
        Assert.Equal("Diesen Ordner gibt es nicht.", await Try(typo));
        Assert.False(Directory.Exists(typo));
        Assert.Contains("Datenordner oder das Archiv", await Try(Directory.CreateDirectory(host.Paths.Archive).FullName));
        Assert.Contains("Datenordner oder das Archiv", await Try(host.Folder));
        Assert.Contains("ganzes Laufwerk", await Try(Path.GetPathRoot(host.Folder)!));
        Assert.Equal("Bitte gib den Ordner an.", await Try(""));
        Assert.False((await host.Settings.GetAsync(Ct)).WatchFolderEnabled);
        Assert.Equal(3, Directory.EnumerateFiles(full).Count());

        // Nur mit den Hilfsdateien gilt der Ordner als leer.
        File.Delete(Path.Combine(full, "bewerbung.pdf"));
        File.Delete(Path.Combine(full, "ausweis.jpg"));
        Assert.Null(await Try(full));
    }

    [Fact]
    public async Task Without_the_password_the_page_does_not_reveal_what_is_on_the_disk()
    {
        using var host = new ArchiveTestHost();
        var missing = Path.Combine(host.Folder, "gibt-es-nicht");

        var result = await host.Settings.SaveAsync(new ArchiveSettingsForm { WatchFolderEnabled = true, WatchFolder = missing }, ArchiveTestHost.Admin, Ct);

        // Ob es den Ordner gibt und was darin liegt, erfährt nur, wer sein Passwort eingegeben hat.
        Assert.Equal(ArchiveSettingsService.PasswordNeeded, result.ErrorFor(nameof(ArchiveSettingsForm.CurrentPassword)));
        Assert.Null(result.ErrorFor(nameof(ArchiveSettingsForm.WatchFolder)));
    }

    /// <summary>Legt eine Verknüpfung auf einen Ordner an: unter Windows ohne Sonderrechte als Junction, sonst als symbolischen Link.</summary>
    private static void Link(string path, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(path, target);
            return;
        }

        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{path}\" \"{target}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        process.WaitForExit();
        Assert.True(process.ExitCode == 0 && Directory.Exists(path), "Die Verknüpfung für den Test ließ sich nicht anlegen.");
    }
}

public sealed class MaintenanceScheduleTests
{
    private static readonly DateTime Now = new(2026, 12, 22, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void The_daily_check_runs_once_a_day_after_two_in_the_morning_or_when_it_was_missed()
    {
        Assert.True(ArchiveMaintenanceService.IsDue(null, Now));
        // Heute früh um drei gelaufen (deutsche Zeit): erst morgen wieder.
        Assert.False(ArchiveMaintenanceService.IsDue(new DateTime(2026, 12, 22, 2, 0, 0, DateTimeKind.Utc), Now));
        // Gestern Abend gelaufen: heute ab zwei Uhr wieder fällig, kurz nach Mitternacht noch nicht.
        var lastNight = new DateTime(2026, 12, 21, 20, 0, 0, DateTimeKind.Utc);
        Assert.True(ArchiveMaintenanceService.IsDue(lastNight, Now));
        Assert.False(ArchiveMaintenanceService.IsDue(lastNight, new DateTime(2026, 12, 21, 23, 30, 0, DateTimeKind.Utc)));
        // Der Rechner war zwei Tage aus.
        Assert.True(ArchiveMaintenanceService.IsDue(Now.AddHours(-50), Now));
    }

    [Fact]
    public void A_backup_follows_every_change_and_a_failed_one_is_retried_soon_but_not_at_once()
    {
        var none = new ArchiveSettings();
        var never = new ArchiveSettings { BackupFolder = "D:\\Sicherung" };
        var fresh = new ArchiveSettings
        {
            BackupFolder = "D:\\Sicherung",
            LastBackupAt = Now.AddHours(-1),
            LastBackupSuccessAt = Now.AddHours(-1),
            LastBackupSequence = 20,
            LastBackupAttemptSequence = 20,
            LastBackupOk = true,
        };
        var failed = new ArchiveSettings
        {
            BackupFolder = "D:\\Sicherung",
            LastBackupAt = Now.AddMinutes(-5),
            LastBackupSuccessAt = Now.AddHours(-3),
            LastBackupSequence = 10,
            LastBackupAttemptSequence = 10,
            LastBackupOk = false,
            LastBackupSummary = ArchiveBackupService.TargetMissing,
        };
        var refused = new ArchiveSettings
        {
            BackupFolder = "D:\\Sicherung",
            LastBackupAt = Now.AddMinutes(-5),
            LastBackupSuccessAt = Now.AddHours(-3),
            LastBackupSequence = 10,
            LastBackupAttemptSequence = 20,
            LastBackupOk = false,
            LastBackupSummary = "1 Auffälligkeiten, zuerst: Beleg 17: Die Datei fehlt im Archiv.",
        };

        Assert.False(ArchiveMaintenanceService.IsBackupDue(none, 20, Now));
        Assert.True(ArchiveMaintenanceService.IsBackupDue(never, null, Now));
        Assert.False(ArchiveMaintenanceService.IsBackupDue(fresh, 20, Now));
        // Seit der letzten Sicherung kam ein Beleg dazu.
        Assert.True(ArchiveMaintenanceService.IsBackupDue(fresh, 21, Now));
        // Nichts Neues, aber ein Tag vergangen.
        Assert.True(ArchiveMaintenanceService.IsBackupDue(fresh, null, Now.AddHours(24)));
        // Gerade gescheitert (Platte noch nicht angeschlossen): in einer Viertelstunde wieder.
        Assert.False(ArchiveMaintenanceService.IsBackupDue(failed, 20, Now));
        Assert.True(ArchiveMaintenanceService.IsBackupDue(failed, 20, Now.AddMinutes(11)));
        // Genauso, wenn der Ordner da ist, aber die Kennung fehlt – das Laufwerk kann gleich eingehängt werden.
        failed.LastBackupSummary = ArchiveBackupService.MarkerMissing;
        Assert.True(ArchiveMaintenanceService.IsBackupDue(failed, 20, Now.AddMinutes(11)));

        // Am Ziel angekommen und etwas auszusetzen: Dasselbe alle paar Minuten neu zu kopieren hilft nicht. Erst wieder,
        // wenn im Archiv etwas geschehen oder ein Tag vergangen ist.
        Assert.False(ArchiveMaintenanceService.IsBackupDue(refused, 20, Now.AddMinutes(11)));
        Assert.False(ArchiveMaintenanceService.IsBackupDue(refused, 20, Now.AddHours(5)));
        Assert.True(ArchiveMaintenanceService.IsBackupDue(refused, 21, Now.AddHours(2)));
        Assert.True(ArchiveMaintenanceService.IsBackupDue(refused, 20, Now.AddHours(25)));
    }

    [Fact]
    public async Task What_is_due_runs_backup_first_then_the_check()
    {
        using var host = new ArchiveTestHost();
        var ct = TestContext.Current.CancellationToken;

        // Ohne Belege und ohne Sicherungsordner geschieht nichts – auch kein Eintrag im Protokoll.
        Assert.Equal((false, false), await host.Maintenance.RunDueAsync(ct));

        await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        var target = Path.Combine(host.Folder, "sicherung");
        Assert.True((await host.Settings.SaveAsync(new ArchiveSettingsForm { BackupFolder = target, CurrentPassword = ArchiveTestHost.Password }, ArchiveTestHost.Admin, ct)).Succeeded);

        Assert.Equal((true, true), await host.Maintenance.RunDueAsync(ct));
        host.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal((false, false), await host.Maintenance.RunDueAsync(ct));

        // Ein neuer Beleg wird beim nächsten Durchgang gesichert, nicht erst am nächsten Tag.
        await host.ArchiveAsync(ArchiveSamples.Png());
        host.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal((true, false), await host.Maintenance.RunDueAsync(ct));
        Assert.Equal(2, BackupLayout.ReadStamp(BackupLayout.Snapshots(target)[0])!.Documents);
    }

    [Fact]
    public async Task An_archive_without_a_backup_reminds_the_administrator_once_there_is_something_to_lose()
    {
        using var host = new ArchiveTestHost();
        var ct = TestContext.Current.CancellationToken;
        var health = host.Get<ArchiveHealth>();

        // Leeres Archiv: nichts zu verlieren, also kein Hinweis.
        Assert.Empty(await health.NoticesAsync(ArchiveTestHost.Admin, ct));

        await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        var notice = Assert.Single(await health.NoticesAsync(ArchiveTestHost.Admin, ct));
        Assert.Equal(ArchiveHealth.NoBackup, notice.Text);
        Assert.True(notice.IsHint);
        Assert.Equal("einstellungen/archiv", notice.Href);
        // Wer es nicht ändern kann, wird damit nicht behelligt.
        Assert.Empty(await health.NoticesAsync(ArchiveTestHost.Accountant, ct));

        var target = Path.Combine(host.Folder, "sicherung");
        var saved = await host.Settings.SaveAsync(new ArchiveSettingsForm { BackupFolder = target, CurrentPassword = ArchiveTestHost.Password }, ArchiveTestHost.Admin, ct);
        Assert.True(saved.Succeeded, string.Join(" ", saved.Errors));
        Assert.Empty(await health.NoticesAsync(ArchiveTestHost.Admin, ct));
        if (OperatingSystem.IsWindows())
        {
            // Der Testordner liegt neben den Daten – also auf derselben Festplatte. Ein Netzlaufwerk nicht.
            Assert.True(host.Settings.SharesDiskWithData(target));
            Assert.False(host.Settings.SharesDiskWithData(@"\\nas\sicherung"));
            Assert.NotNull(PhysicalDisk.NumberOf(Path.GetPathRoot(Path.GetFullPath(target))!));
            Assert.Null(PhysicalDisk.NumberOf(@"\\nas\sicherung"));
        }

        Assert.Null(host.Settings.SharesDiskWithData(null));
    }
}

/// <summary>Was im Hintergrund schiefgeht, kommt dort an, wo es jemand sieht – und wird nachgeholt.</summary>
public sealed class ArchiveMaintenanceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task ConfigureSealAsync(ArchiveTestHost host, int port, string recipient = "siegel@example.org")
    {
        Assert.True((await host.Get<SmtpSettingsService>().SaveAsync(new SmtpForm
        {
            Host = "127.0.0.1",
            Port = port,
            Security = SmtpSecurity.None,
            SenderName = "Muster Software GmbH",
            SenderEmail = "rechnung@muster.example",
        }, ArchiveTestHost.Admin, Ct)).Succeeded);
        var saved = await host.Settings.SaveAsync(new ArchiveSettingsForm { SealRecipient = recipient }, ArchiveTestHost.Admin, Ct);
        Assert.True(saved.Succeeded, string.Join(" ", saved.Errors));
    }

    [Fact]
    public async Task A_seal_that_could_not_be_sent_goes_out_the_same_day()
    {
        using var host = new ArchiveTestHost();
        await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        // Der Mailserver ist gerade nicht zu erreichen.
        var port = FakeSmtpServer.FreePort();
        await ConfigureSealAsync(host, port);
        Assert.True((await host.Maintenance.RunDueAsync(Ct)).Check);
        Assert.NotNull((await host.Settings.GetAsync(Ct)).LastSealError);

        // Nicht alle fünf Minuten, aber auch nicht erst morgen.
        await using var smtp = new FakeSmtpServer(port);
        host.Clock.Advance(TimeSpan.FromMinutes(5));
        await host.Maintenance.RunDueAsync(Ct);
        Assert.Empty(smtp.Messages);
        host.Clock.Advance(ArchiveMaintenanceService.SealRetry);
        await host.Maintenance.RunDueAsync(Ct);

        Assert.Single(smtp.Messages);
        var state = await host.Settings.GetAsync(Ct);
        Assert.Null(state.LastSealError);
        Assert.NotNull(state.LastSealAt);

        // Eine neue Adresse bekommt es gleich – sonst bliebe ein Tippfehler bis zum nächsten Tag unbemerkt.
        host.Clock.Advance(TimeSpan.FromMinutes(5));
        await host.Maintenance.RunDueAsync(Ct);
        Assert.Single(smtp.Messages);
        Assert.True((await host.Settings.SaveAsync(new ArchiveSettingsForm { SealRecipient = "steuerbuero@example.org" }, ArchiveTestHost.Admin, Ct)).Succeeded);
        host.Clock.Advance(TimeSpan.FromMinutes(5));
        await host.Maintenance.RunDueAsync(Ct);
        Assert.Equal(2, smtp.Messages.Count);
        Assert.Contains("RCPT TO:<steuerbuero@example.org>", smtp.Messages[1].Envelope);
    }

    [Fact]
    public async Task A_seal_goes_out_even_if_somebody_checked_the_archive_by_hand_that_day()
    {
        using var host = new ArchiveTestHost();
        await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        await using var smtp = new FakeSmtpServer();
        await ConfigureSealAsync(host, smtp.Port);
        Assert.NotNull(await host.Integrity.CheckAsync(ArchiveTestHost.Accountant, Ct));

        host.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.False((await host.Maintenance.RunDueAsync(Ct)).Check);

        Assert.Single(smtp.Messages);
    }

    [Fact]
    public async Task A_step_that_breaks_off_is_reported_and_does_not_stop_the_others()
    {
        using var host = new ArchiveTestHost();
        await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        // Es gibt etwas nachzutragen, aber ein anderes Programm hält die Datei fest.
        host.Ledger.Defer(ArchiveTestHost.Admin, ArchiveAction.PasswordReset, new { email = ArchiveTestHost.Admin.Name });
        await using (new FileStream(Path.Combine(host.Paths.Root, PendingEntries.FileName), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.True((await host.Maintenance.RunDueAsync(Ct)).Check);
        }

        var notice = Assert.Single(await host.Get<ArchiveHealth>().NoticesAsync(ArchiveTestHost.Accountant, Ct));
        Assert.StartsWith("Aufgehobene Einträge ließen sich nicht ins Protokoll schreiben", notice.Text);

        // Sobald der Schritt wieder durchläuft, ist die Meldung weg.
        host.Clock.Advance(TimeSpan.FromMinutes(5));
        await host.Maintenance.RunDueAsync(Ct);
        Assert.Empty(await host.Get<ArchiveHealth>().NoticesAsync(ArchiveTestHost.Accountant, Ct));
        await using var db = host.CreateDb();
        Assert.Single(await db.ArchiveJournal.Where(e => e.Action == ArchiveAction.PasswordReset).ToListAsync(Ct));
    }

    [Fact]
    public async Task Checks_and_backups_that_never_happen_are_noticed()
    {
        using var host = new ArchiveTestHost();
        await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        var health = host.Get<ArchiveHealth>();
        var target = Path.Combine(host.Folder, "sicherung");
        Assert.True((await host.Settings.SaveAsync(new ArchiveSettingsForm { BackupFolder = target, CurrentPassword = ArchiveTestHost.Password }, ArchiveTestHost.Admin, Ct)).Succeeded);

        // Vor dem ersten Durchgang der Wartung ist noch nichts versäumt.
        Assert.Empty(await health.NoticesAsync(ArchiveTestHost.Admin, Ct));
        host.Get<MaintenanceStatus>().Finished(host.Ledger.Now);
        Assert.Contains(await health.NoticesAsync(ArchiveTestHost.Admin, Ct), n => n.Text == ArchiveHealth.NeverBackedUp);

        // Einmal gesichert, dann scheitert es: Die Meldung nennt, von wann die letzte gute Sicherung ist.
        Assert.Equal((true, true), await host.Maintenance.RunDueAsync(Ct));
        host.Clock.Advance(TimeSpan.FromDays(4));
        // Das Laufwerk ist nicht angeschlossen.
        Directory.Move(target, target + "-weg");
        await host.Maintenance.RunDueAsync(Ct);
        await host.Settings.UpdateStateAsync(state => state.LastIntegrityAt = host.Ledger.Now.AddDays(-4), Ct);

        var texts = (await health.NoticesAsync(ArchiveTestHost.Admin, Ct)).Select(n => n.Text).ToList();
        Assert.Contains($"Die letzte Sicherung ist fehlgeschlagen: {ArchiveBackupService.TargetMissing} Letzte vollständige Sicherung: 22.12.2026.", texts);
        Assert.Contains("Die letzte Kontrolle des Archivs ist vom 22.12.2026.", texts);
    }
}

public sealed class UserServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static UserForm Form(string email, UserRole role = UserRole.Accountant, string? password = ArchiveTestHost.Password,
        string? own = ArchiveTestHost.Password) =>
        new() { DisplayName = "Erika Mustermann", Email = email, Role = role, NewPassword = password, CurrentPassword = own };

    [Fact]
    public async Task Whatever_gives_or_takes_access_needs_the_administrators_own_password()
    {
        using var host = new ArchiveTestHost();
        string id;
        await using (var db = host.CreateDb())
        {
            id = (await db.Users.SingleAsync(u => u.Email == ArchiveTestHost.Accountant.Name, Ct)).Id;
        }

        // Mit einer offenen Sitzung allein entsteht kein Konto – schon gar kein zweiter Administrator.
        var create = await host.Users.CreateAsync(Form("erika@example.org", UserRole.Admin, own: null), ArchiveTestHost.Admin, Ct);
        var wrong = await host.Users.CreateAsync(Form("erika@example.org", UserRole.Admin, own: "falsches-passwort-2026"), ArchiveTestHost.Admin, Ct);
        var promote = await host.Users.UpdateAsync(id, Form(ArchiveTestHost.Accountant.Name, UserRole.Admin, null, own: null), ArchiveTestHost.Admin, Ct);
        var newPassword = await host.Users.UpdateAsync(id, Form(ArchiveTestHost.Accountant.Name, own: null), ArchiveTestHost.Admin, Ct);
        var newAddress = await host.Users.UpdateAsync(id, Form("andere@example.org", password: null, own: null), ArchiveTestHost.Admin, Ct);

        Assert.Equal(UserService.PasswordNeeded, create.ErrorFor(nameof(UserForm.CurrentPassword)));
        Assert.Equal(PasswordConfirmation.Wrong, wrong.ErrorFor(nameof(UserForm.CurrentPassword)));
        Assert.Equal(UserService.PasswordNeeded, promote.ErrorFor(nameof(UserForm.CurrentPassword)));
        Assert.Equal(UserService.PasswordNeeded, newPassword.ErrorFor(nameof(UserForm.CurrentPassword)));
        Assert.Equal(UserService.PasswordNeeded, newAddress.ErrorFor(nameof(UserForm.CurrentPassword)));
        await using (var db = host.CreateDb())
        {
            Assert.Equal(3, await db.Users.CountAsync(Ct));
            Assert.Equal(0, await db.ArchiveJournal.CountAsync(Ct));
        }

        // Nur den Namen zu ändern gibt niemandem Zugang.
        var rename = Form(ArchiveTestHost.Accountant.Name, password: null, own: null);
        rename.DisplayName = "Erika Musterfrau";
        Assert.True((await host.Users.UpdateAsync(id, rename, ArchiveTestHost.Admin, Ct)).Succeeded);
    }

    [Fact]
    public async Task Wrong_passwords_are_counted_and_lock_the_account_like_at_sign_in()
    {
        using var host = new ArchiveTestHost();
        var confirmation = host.Get<PasswordConfirmation>();

        for (var attempt = 1; attempt < 5; attempt++)
        {
            Assert.Equal(PasswordConfirmation.Wrong, await confirmation.CheckAsync(ArchiveTestHost.Admin, $"geraten-{attempt}-2026", "fehlt"));
        }

        // Der fünfte Fehlversuch sperrt – danach hilft für eine Weile auch das richtige Passwort nicht.
        Assert.Equal(PasswordConfirmation.LockedOut, await confirmation.CheckAsync(ArchiveTestHost.Admin, "geraten-5-2026", "fehlt"));
        Assert.Equal(PasswordConfirmation.LockedOut, await confirmation.CheckAsync(ArchiveTestHost.Admin, ArchiveTestHost.Password, "fehlt"));
        Assert.Equal("fehlt", await confirmation.CheckAsync(ArchiveTestHost.Accountant, "", "fehlt"));
        Assert.Null(await confirmation.CheckAsync(ArchiveTestHost.Accountant, ArchiveTestHost.Password, "fehlt"));
        Assert.Equal(PasswordConfirmation.Wrong, await confirmation.CheckAsync(Actor.Nobody, ArchiveTestHost.Password, "fehlt"));
    }

    [Fact]
    public async Task A_new_account_gets_a_one_time_password_and_is_logged()
    {
        using var host = new ArchiveTestHost();

        var result = await host.Users.CreateAsync(Form("erika@example.org"), ArchiveTestHost.Admin, Ct);

        Assert.True(result.Succeeded, string.Join(", ", result.Errors));
        await using var db = host.CreateDb();
        var user = await db.Users.SingleAsync(u => u.Email == "erika@example.org", Ct);
        Assert.Equal(UserRole.Accountant, user.Role);
        Assert.True(user.IsActive);
        Assert.True(user.MustChangePassword);
        var entry = await db.ArchiveJournal.SingleAsync(Ct);
        Assert.Equal(ArchiveAction.UserCreated, entry.Action);
        Assert.Equal(ArchiveTestHost.Admin.Name, entry.Actor);
        Assert.Equal("erika@example.org · Buchhaltung", JournalText.Details(entry));
    }

    /// <summary>Je nach Browser kommt dieselbe Adresse als „müller“ oder als „xn--…“ an. Beides ist dasselbe Konto.</summary>
    [Fact]
    public async Task An_account_with_an_umlaut_domain_is_found_in_both_spellings()
    {
        using var host = new ArchiveTestHost();
        const string readable = "erika@müller-bau.example";
        const string ascii = "erika@xn--mller-bau-q9a.example";

        var created = await host.Users.CreateAsync(Form(readable, UserRole.Admin), ArchiveTestHost.Admin, Ct);
        Assert.True(created.Succeeded, string.Join(", ", created.Errors));
        Assert.NotNull((await host.Users.CreateAsync(Form(ascii), ArchiveTestHost.Admin, Ct)).ErrorFor(nameof(UserForm.Email)));

        var user = (await host.Users.ListAsync(Ct)).Single(u => u.DisplayName == "Erika Mustermann");
        Assert.Equal(readable, user.Email);
        var confirmation = host.Get<PasswordConfirmation>();
        Assert.Null(await confirmation.CheckAsync(new Actor(readable, UserRole.Admin), ArchiveTestHost.Password, "fehlt"));
        Assert.Null(await confirmation.CheckAsync(new Actor(ascii, UserRole.Admin), ArchiveTestHost.Password, "fehlt"));
        await using var db = host.CreateDb();
        Assert.True(await ArchiveService.IsStillAdminAsync(db, new Actor(readable, UserRole.Admin), Ct));
        Assert.True((await host.Users.ResetAdminAsync(ascii, Ct)).Ok);
    }

    /// <summary>Konten aus Version 1.1, die der Browser so angelegt hat: Den Namen zu ändern ist keine neue Adresse.</summary>
    [Fact]
    public async Task An_older_account_with_an_ascii_domain_keeps_working()
    {
        using var host = new ArchiveTestHost();
        var id = host.AddUser(new Actor("alt@xn--mller-bau-q9a.example", UserRole.Accountant)).Id;

        var form = UserForm.From((await host.Users.GetAsync(id, Ct))!);
        Assert.Equal("alt@müller-bau.example", form.Email);
        form.DisplayName = "Alte Hasen";
        var renamed = await host.Users.UpdateAsync(id, form, ArchiveTestHost.Admin, Ct);

        Assert.True(renamed.Succeeded, string.Join(", ", renamed.Errors));
        Assert.Null(await host.Get<PasswordConfirmation>().CheckAsync(new Actor("alt@müller-bau.example", UserRole.Accountant), ArchiveTestHost.Password, "fehlt"));
    }

    [Fact]
    public async Task Only_administrators_manage_accounts_and_bad_input_changes_nothing()
    {
        using var host = new ArchiveTestHost();

        var notAdmin = await host.Users.CreateAsync(Form("erika@example.org"), ArchiveTestHost.Accountant, Ct);
        var duplicate = await host.Users.CreateAsync(Form(ArchiveTestHost.Reader.Name), ArchiveTestHost.Admin, Ct);
        var weak = await host.Users.CreateAsync(Form("erika@example.org", password: "kurz"), ArchiveTestHost.Admin, Ct);
        var noPassword = await host.Users.CreateAsync(Form("erika@example.org", password: null), ArchiveTestHost.Admin, Ct);

        Assert.Equal(ArchiveService.NotAllowed, Assert.Single(notAdmin.Errors));
        Assert.NotNull(duplicate.ErrorFor(nameof(UserForm.Email)));
        Assert.NotNull(weak.ErrorFor(nameof(UserForm.NewPassword)));
        Assert.NotNull(noPassword.ErrorFor(nameof(UserForm.NewPassword)));
        await using var db = host.CreateDb();
        Assert.Equal(3, await db.Users.CountAsync(Ct));
        Assert.Equal(0, await db.ArchiveJournal.CountAsync(Ct));
    }

    [Fact]
    public async Task Changing_role_or_password_ends_running_sessions_and_is_logged()
    {
        using var host = new ArchiveTestHost();
        var announced = 0;
        host.Get<SignOutBroadcast>().SignedOut += () => announced++;
        string id;
        string stamp;
        await using (var db = host.CreateDb())
        {
            var user = await db.Users.SingleAsync(u => u.Email == ArchiveTestHost.Accountant.Name, Ct);
            (id, stamp) = (user.Id, user.SecurityStamp!);
        }

        var form = Form(ArchiveTestHost.Accountant.Name, UserRole.Reader, "ein-ganz-neues-passwort-9");
        var result = await host.Users.UpdateAsync(id, form, ArchiveTestHost.Admin, Ct);

        Assert.True(result.Succeeded, string.Join(", ", result.Errors));
        Assert.Equal(1, announced);
        await using var check = host.CreateDb();
        var changed = await check.Users.SingleAsync(u => u.Id == id, Ct);
        Assert.Equal(UserRole.Reader, changed.Role);
        Assert.True(changed.MustChangePassword);
        Assert.NotEqual(stamp, changed.SecurityStamp);
        Assert.Equal("Erika Mustermann", changed.DisplayName);
        using var scope = host.Services.CreateScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>().CheckPasswordAsync(changed, "ein-ganz-neues-passwort-9"));
        var actions = await check.ArchiveJournal.OrderBy(e => e.Sequence).Select(e => e.Action).ToListAsync(Ct);
        Assert.Equal([ArchiveAction.UserChanged, ArchiveAction.PasswordReset], actions);
        Assert.Contains("Rolle: Buchhaltung → Nur lesen", JournalText.Details(await check.ArchiveJournal.OrderBy(e => e.Sequence).FirstAsync(Ct)));
    }

    [Fact]
    public async Task The_last_administrator_cannot_be_demoted_or_deactivated()
    {
        using var host = new ArchiveTestHost();
        string id;
        await using (var db = host.CreateDb())
        {
            id = (await db.Users.SingleAsync(u => u.Email == ArchiveTestHost.Admin.Name, Ct)).Id;
        }

        var demote = await host.Users.UpdateAsync(id, Form(ArchiveTestHost.Admin.Name, UserRole.Accountant, null), ArchiveTestHost.Admin, Ct);
        var deactivate = Form(ArchiveTestHost.Admin.Name, UserRole.Admin, null);
        deactivate.IsActive = false;
        var deactivated = await host.Users.UpdateAsync(id, deactivate, ArchiveTestHost.Admin, Ct);

        Assert.Equal(UserService.LastAdmin, demote.ErrorFor(nameof(UserForm.Role)));
        Assert.Equal(UserService.LastAdmin, deactivated.ErrorFor(nameof(UserForm.Role)));

        // Mit einem zweiten Administrator geht es.
        Assert.True((await host.Users.CreateAsync(Form("zweite@example.org", UserRole.Admin), ArchiveTestHost.Admin, Ct)).Succeeded);
        Assert.True((await host.Users.UpdateAsync(id, Form(ArchiveTestHost.Admin.Name, UserRole.Accountant, null), ArchiveTestHost.Admin, Ct)).Succeeded);
    }

    [Fact]
    public async Task The_command_line_gives_a_locked_out_administrator_a_one_time_password()
    {
        using var host = new ArchiveTestHost();
        await using (var db = host.CreateDb())
        {
            var reader = await db.Users.SingleAsync(u => u.Email == ArchiveTestHost.Reader.Name, Ct);
            reader.IsActive = false;
            reader.LockoutEnd = DateTimeOffset.MaxValue;
            await db.SaveChangesAsync(Ct);
        }

        var (unknown, hint, none) = await host.Users.ResetAdminAsync("niemand@example.org", Ct);
        Assert.Null(none);
        var (ok, message, given) = await host.Users.ResetAdminAsync(ArchiveTestHost.Reader.Name, Ct);
        Assert.Contains($"Einmal-Passwort: {given}", message);

        Assert.False(unknown);
        Assert.Contains(ArchiveTestHost.Admin.Name, hint);
        Assert.True(ok, message);
        var password = message.Split("Einmal-Passwort: ")[1].Split(['\r', '\n'])[0];
        await using var check = host.CreateDb();
        var user = await check.Users.SingleAsync(u => u.Email == ArchiveTestHost.Reader.Name, Ct);
        Assert.Equal(UserRole.Admin, user.Role);
        Assert.True(user.IsActive);
        Assert.True(user.MustChangePassword);
        Assert.Null(user.LockoutEnd);
        using var scope = host.Services.CreateScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>().CheckPasswordAsync(user, password));
        Assert.Equal("Befehlszeile", (await check.ArchiveJournal.SingleAsync(Ct)).Actor);
    }

    [Fact]
    public async Task A_wrong_clock_does_not_lock_out_the_only_one_who_could_confirm_it()
    {
        using var host = new ArchiveTestHost();
        await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        host.Clock.Advance(TimeSpan.FromDays(-10));

        var (ok, message, password) = await host.Users.ResetAdminAsync(ArchiveTestHost.Admin.Name, Ct);

        Assert.True(ok, message);
        Assert.Contains("Die Uhr dieses Rechners", message);
        using (var scope = host.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            Assert.True(await users.CheckPasswordAsync((await users.FindByEmailAsync(ArchiveTestHost.Admin.Name))!, password!));
        }

        // Noch nicht im Protokoll, aber aufgehoben – und auch die Wartung trägt nichts nach, solange die Uhr fraglich ist.
        await host.Maintenance.RunDueAsync(Ct);
        await using (var db = host.CreateDb())
        {
            Assert.False(await db.ArchiveJournal.AnyAsync(e => e.Action == ArchiveAction.PasswordReset, Ct));
        }

        // Mit der Bestätigung des Datums steht er im Protokoll: wer, was und welche Uhrzeit damals angezeigt wurde.
        Assert.True((await host.Ledger.ConfirmClockAsync(ArchiveTestHost.Admin, Ct)).Succeeded);
        await using (var db = host.CreateDb())
        {
            var entries = await db.ArchiveJournal.OrderBy(e => e.Sequence).ToListAsync(Ct);
            Assert.Equal([ArchiveAction.DocumentArchived, ArchiveAction.ClockConfirmed, ArchiveAction.PasswordReset], entries.Select(e => e.Action));
            Assert.Equal("Befehlszeile", entries[^1].Actor);
            Assert.Equal($"{ArchiveTestHost.Admin.Name} · nachgetragen, die Uhr stand auf 12.12.2026, 10:00 Uhr", JournalText.Details(entries[^1]));
        }

        Assert.False(File.Exists(Path.Combine(host.Paths.Root, PendingEntries.FileName)));
        Assert.True((await host.Integrity.CheckAsync(Actor.System, Ct))!.Ok);
    }
}
