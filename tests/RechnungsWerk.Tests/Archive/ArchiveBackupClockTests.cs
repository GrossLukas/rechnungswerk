using System.Text.Json;
using Microsoft.Data.Sqlite;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;
using RechnungsWerk.Web.Services;

namespace RechnungsWerk.Tests.Archive;

/// <summary>
/// Welcher Stand der jüngste ist und was noch ungesichert ist, sagt das Protokoll – nicht die Uhr des Rechners. Sie kann
/// vorgegangen sein (leere Batterie, falsche Zeitzone, falsch gestellt) und wird dann zurückgestellt.
/// </summary>
public sealed class ArchiveBackupClockTests
{
    private static readonly DateTime Now = new(2026, 12, 22, 9, 0, 0, DateTimeKind.Utc);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string> ConfigureAsync(ArchiveTestHost host)
    {
        var target = Path.Combine(host.Folder, "sicherung");
        var result = await host.Settings.SaveAsync(new ArchiveSettingsForm { BackupFolder = target, CurrentPassword = ArchiveTestHost.Password }, ArchiveTestHost.Admin, Ct);
        Assert.True(result.Succeeded, string.Join(", ", result.Errors));
        return target;
    }

    /// <summary>Ein Stand aus der Zeit, als die Uhr zwei Monate vorging; danach steht sie wieder richtig.</summary>
    private static async Task<string> BackUpWithAClockRunningAheadAsync(ArchiveTestHost host, string target)
    {
        host.Clock.Now = new DateTimeOffset(Now, TimeSpan.Zero).AddDays(60);
        Assert.True((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
        var ahead = Assert.Single(BackupLayout.Snapshots(target));
        host.Clock.Now = new DateTimeOffset(Now, TimeSpan.Zero).AddHours(1);
        Assert.NotNull(await host.Ledger.ClockProblemAsync(Ct));
        Assert.True((await host.Ledger.ConfirmClockAsync(ArchiveTestHost.Admin, Ct)).Succeeded);
        return ahead;
    }

    [Fact]
    public async Task A_state_from_a_clock_that_ran_ahead_is_not_taken_for_the_newest()
    {
        using var host = new ArchiveTestHost();
        await host.ArchiveAsync(ArchiveSamples.PlainPdf("RE-1"), "eins.pdf");
        var target = await ConfigureAsync(host);
        var ahead = await BackUpWithAClockRunningAheadAsync(host, target);

        await host.ArchiveAsync(ArchiveSamples.PlainPdf("RE-2"), "zwei.pdf");
        Assert.True((await host.Backup.RunAsync(Actor.System, Ct)).Ok);

        // Der Name des alten Stands trägt das spätere Datum; weiter ist trotzdem der neue.
        var states = BackupLayout.Snapshots(target);
        Assert.Equal(2, states.Count);
        Assert.NotEqual(ahead, states[0]);
        Assert.True(string.CompareOrdinal(Path.GetFileName(ahead), Path.GetFileName(states[0])) > 0);

        // Zurück kommt der neue: mit beiden Belegen.
        var (ok, message) = ArchiveRestore.Run(target, new DataPaths(Path.Combine(host.Folder, "neu")));
        Assert.True(ok, message);
        Assert.Contains("Nachgerechnet: 2 Belege", message);
    }

    [Fact]
    public async Task Thinning_out_keeps_the_states_of_the_last_days_even_if_an_older_one_carries_a_later_date()
    {
        using var host = new ArchiveTestHost();
        await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        var target = await ConfigureAsync(host);
        var ahead = await BackUpWithAClockRunningAheadAsync(host, target);

        string? last = null;
        for (var day = 0; day < ArchiveBackupService.KeptDays + 2; day++)
        {
            Assert.True((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
            last = BackupLayout.Snapshots(target)[0];
            // Stets steht der gerade gesicherte vorn – sonst löschte das Ausdünnen ihn eines Tages zuerst.
            Assert.EndsWith($"{host.Clock.Now:yyyyMMdd-HHmmss}.db", last, StringComparison.Ordinal);
            host.Clock.Advance(TimeSpan.FromDays(1));
        }

        var kept = BackupLayout.Snapshots(target);
        Assert.Equal(ArchiveBackupService.KeptDays, kept.Count);
        Assert.Equal(last, kept[0]);
        Assert.DoesNotContain(ahead, kept);
    }

    [Fact]
    public async Task While_the_clock_is_in_doubt_nothing_is_backed_up_and_nothing_recorded()
    {
        using var host = new ArchiveTestHost();
        await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        var target = await ConfigureAsync(host);
        Assert.True((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
        var before = await host.Settings.GetAsync(Ct);
        host.Clock.Advance(TimeSpan.FromDays(-3));

        var result = await host.Backup.RunAsync(ArchiveTestHost.Admin, Ct);

        Assert.False(result.Ok);
        Assert.Contains("Die Uhr dieses Rechners", result.Summary);
        Assert.Single(BackupLayout.Snapshots(target));
        var after = await host.Settings.GetAsync(Ct);
        Assert.Equal((before.LastBackupAt, before.LastBackupOk, before.LastBackupSummary), (after.LastBackupAt, after.LastBackupOk, after.LastBackupSummary));
        // Dass die Uhr nicht stimmt, steht dafür im Archiv oben – auch für die Buchhaltung.
        Assert.Contains(await host.Get<ArchiveHealth>().NoticesAsync(ArchiveTestHost.Accountant, Ct), n => n.Text.Contains("Die Uhr dieses Rechners", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_corrected_clock_does_not_make_the_backup_run_all_the_time()
    {
        using var host = new ArchiveTestHost();
        await ConfigureAsync(host);
        // Zwanzig Stunden voraus: noch innerhalb dessen, was das Protokoll hinnimmt.
        host.Clock.Now = new DateTimeOffset(Now, TimeSpan.Zero).AddHours(20);
        await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        host.Clock.Now = new DateTimeOffset(Now, TimeSpan.Zero);

        var runs = 0;
        for (var i = 0; i < 6; i++)
        {
            host.Clock.Advance(ArchiveMaintenanceService.Interval);
            runs += (await host.Maintenance.RunDueAsync(Ct)).Backup ? 1 : 0;
        }

        // Der Beleg trägt eine Zeit, die erst noch kommt – gesichert ist er trotzdem.
        Assert.Equal(1, runs);
    }

    [Fact]
    public async Task What_arrives_during_a_run_makes_the_next_one_due_whether_it_succeeded_or_not()
    {
        using var host = new ArchiveTestHost();
        var first = await host.ArchiveAsync(ArchiveSamples.PlainPdf("RE-1"), "eins.pdf");
        await ConfigureAsync(host);
        Assert.True((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
        var ok = await host.Settings.GetAsync(Ct);
        long covered;
        await using (var db = host.CreateDb())
        {
            covered = db.ArchiveJournal.Where(e => e.DocumentId == first).Max(e => e.Sequence);
        }

        Assert.True(ok.LastBackupSequence >= covered);
        Assert.False(ArchiveMaintenanceService.IsBackupDue(ok, covered, ok.LastBackupAt!.Value.AddMinutes(5)));
        // Ein Eintrag hinter dem gesicherten Stand – gleich, welche Zeit er trägt.
        Assert.True(ArchiveMaintenanceService.IsBackupDue(ok, ok.LastBackupSequence + 1, ok.LastBackupAt!.Value.AddMinutes(5)));

        // Dasselbe nach einem Lauf, der am Ziel etwas auszusetzen hatte: Eine Datei fehlt, ein Beleg kam währenddessen dazu.
        host.Clock.Advance(TimeSpan.FromHours(1));
        var lost = host.Storage.FullPath((await host.Archive.GetAsync(await host.ArchiveAsync(ArchiveSamples.PlainPdf("RE-2"), "zwei.pdf"), Ct))!.StoragePath);
        File.SetAttributes(lost, FileAttributes.Normal);
        File.Delete(lost);
        Assert.False((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
        var failed = await host.Settings.GetAsync(Ct);
        var later = failed.LastBackupAt!.Value + ArchiveMaintenanceService.BackupRetry + TimeSpan.FromMinutes(1);
        Assert.False(ArchiveMaintenanceService.IsBackupDue(failed, failed.LastBackupAttemptSequence, later));
        Assert.True(ArchiveMaintenanceService.IsBackupDue(failed, failed.LastBackupAttemptSequence + 1, later));
        // Als gesichert gilt weiterhin nur, was die letzte gelungene Sicherung kannte.
        Assert.Equal(ok.LastBackupSequence, failed.LastBackupSequence);
    }

    [Fact]
    public async Task Existing_copies_are_checked_once_a_day_and_each_of_them_within_one_cycle()
    {
        using var host = new ArchiveTestHost();
        var pdf = ArchiveSamples.PlainPdf();
        var id = await host.ArchiveAsync(pdf);
        var target = await ConfigureAsync(host);
        Assert.True((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
        var copy = ArchiveStorage.Combine(Path.Combine(target, BackupLayout.ArchiveFolder), (await host.Archive.GetAsync(id, Ct))!.StoragePath);
        // Verdorben, aber gleich lang: Das zeigt nur das Nachrechnen.
        File.SetAttributes(copy, FileAttributes.Normal);
        var broken = (byte[])pdf.Clone();
        broken[pdf.Length / 2] ^= 0xFF;
        await File.WriteAllBytesAsync(copy, broken, Ct);

        var days = 0;
        while (days <= ArchiveBackupService.VerifyCycle && !(await File.ReadAllBytesAsync(copy, Ct)).AsSpan().SequenceEqual(pdf))
        {
            days++;
            host.Clock.Advance(TimeSpan.FromDays(1));
            Assert.True((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
            // Ein zweiter Lauf am selben Tag rechnet nicht weiter – sonst läse er bei jeder neuen Rechnung ein Dreißigstel des Archivs.
            var stamp = BackupLayout.ReadStamp(BackupLayout.Snapshots(target)[0])!;
            host.Clock.Advance(TimeSpan.FromMinutes(5));
            Assert.True((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
            var again = BackupLayout.ReadStamp(BackupLayout.Snapshots(target)[0])!;
            Assert.Equal((stamp.VerifiedOn, stamp.VerifiedPart), (again.VerifiedOn, again.VerifiedPart));
        }

        Assert.InRange(days, 1, ArchiveBackupService.VerifyCycle);
        Assert.Equal(pdf, await File.ReadAllBytesAsync(copy, Ct));
    }

    [Fact]
    public async Task Old_states_make_room_before_the_space_on_the_target_is_measured()
    {
        using var host = new ArchiveTestHost();
        await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        var target = await ConfigureAsync(host);
        Assert.True((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
        // Ein abgebrochener Lauf hat einen Stand ohne Begleitdatei hinterlassen; mit ihm ist das Laufwerk voll.
        var aborted = Path.Combine(target, BackupLayout.DatabaseFolder, "rechnungswerk-20261222-091500.db");
        await File.WriteAllBytesAsync(aborted, new byte[1024], Ct);
        host.Backup.FreeSpace = _ => File.Exists(aborted) ? 0 : long.MaxValue;
        host.Clock.Advance(TimeSpan.FromMinutes(30));

        var result = await host.Backup.RunAsync(Actor.System, Ct);

        Assert.True(result.Ok, result.Summary);
        Assert.False(File.Exists(aborted));
    }

    [Fact]
    public async Task Starting_anew_waits_for_a_backup_that_is_still_running()
    {
        using var host = new ArchiveTestHost();
        for (var i = 0; i < 30; i++)
        {
            await host.ArchiveAsync(ArchiveSamples.Png((byte)i), $"scan-{i}.png");
        }

        var target = await ConfigureAsync(host);
        var started = new TaskCompletionSource();
        // Der Lauf ist nachweislich unterwegs, wenn er den freien Platz misst.
        host.Backup.FreeSpace = _ =>
        {
            started.TrySetResult();
            Thread.Sleep(200);
            return long.MaxValue;
        };

        var run = Task.Run(() => host.Backup.RunAsync(Actor.System, Ct), Ct);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var restarted = await host.Backup.RestartAsync(ArchiveTestHost.Admin, Ct);

        Assert.True((await run).Ok, (await run).Summary);
        Assert.True(restarted.Succeeded, string.Join(" ", restarted.Errors));
        // Der Stand des Laufs liegt vollständig beiseite, nicht halb hier und halb dort.
        Assert.Empty(BackupLayout.Snapshots(target));
        var aside = Assert.Single(Directory.EnumerateDirectories(target, "datenbank-bis-*"));
        Assert.Equal([".db", ".json"], Directory.EnumerateFiles(aside).Select(Path.GetExtension).Order());
    }

    [Fact]
    public async Task A_state_without_its_companion_file_is_ranked_by_the_journal_inside()
    {
        using var host = new ArchiveTestHost();
        await host.ArchiveAsync(ArchiveSamples.PlainPdf("RE-1"), "eins.pdf");
        var target = await ConfigureAsync(host);
        Assert.True((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
        host.Clock.Advance(TimeSpan.FromMinutes(5));
        await host.ArchiveAsync(ArchiveSamples.PlainPdf("RE-2"), "zwei.pdf");
        Assert.True((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
        // Das Laufwerk wurde abgezogen, bevor die Begleitdatei des letzten Stands geschrieben war.
        var last = BackupLayout.Snapshots(target)[0];
        File.Delete(BackupLayout.StampPath(last));

        Assert.Equal(last, BackupLayout.Snapshots(target)[0]);
        var (ok, message) = ArchiveRestore.Run(target, new DataPaths(Path.Combine(host.Folder, "neu")));
        Assert.True(ok, message);
        Assert.Contains("Nachgerechnet: 2 Belege", message);
    }
}

/// <summary>Zurückspielen: wiederholbar, solange niemand damit gearbeitet hat – und nachvollziehbar im Protokoll.</summary>
public sealed class ArchiveRestoreTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(string Target, string StoragePath)> BackUpAsync(ArchiveTestHost host, byte[] content)
    {
        var id = await host.ArchiveAsync(content);
        var target = Path.Combine(host.Folder, "sicherung");
        var saved = await host.Settings.SaveAsync(new ArchiveSettingsForm { BackupFolder = target, CurrentPassword = ArchiveTestHost.Password }, ArchiveTestHost.Admin, Ct);
        Assert.True(saved.Succeeded, string.Join(", ", saved.Errors));
        Assert.True((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
        return (target, (await host.Archive.GetAsync(id, Ct))!.StoragePath);
    }

    [Fact]
    public async Task Files_that_could_not_be_read_are_fetched_by_giving_the_command_again()
    {
        using var host = new ArchiveTestHost();
        var pdf = ArchiveSamples.PlainPdf();
        var (target, path) = await BackUpAsync(host, pdf);
        var copy = ArchiveStorage.Combine(Path.Combine(target, BackupLayout.ArchiveFolder), path);
        var restored = new DataPaths(Path.Combine(host.Folder, "neu"));

        string message;
        // Wackelkontakt: Beim ersten Versuch lässt sich die Datei nicht lesen.
        await using (new FileStream(copy, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            bool ok;
            (ok, message) = ArchiveRestore.Run(target, restored);
            Assert.False(ok);
        }

        Assert.Contains("Nicht lesbar", message);
        Assert.Contains("denselben Befehl noch einmal", message);
        var (again, repeated) = ArchiveRestore.Run(target, restored);
        Assert.True(again, repeated);
        Assert.Equal(pdf, await File.ReadAllBytesAsync(ArchiveStorage.Combine(restored.Archive, path), Ct));

        // Jetzt ist alles da: Ein drittes Mal überschreibt der Befehl nichts mehr.
        Assert.Contains("enthält bereits Daten", ArchiveRestore.Run(target, restored).Message);
    }

    [Fact]
    public async Task A_repeated_run_replaces_a_file_that_only_has_the_right_size()
    {
        using var host = new ArchiveTestHost();
        var pdf = ArchiveSamples.PlainPdf();
        var (target, path) = await BackUpAsync(host, pdf);
        var restored = new DataPaths(Path.Combine(host.Folder, "neu"));
        // Der erste Lauf brach ab (Strom weg): Der Vermerk liegt, und die Datei hat ihre Länge, aber nicht ihren Inhalt.
        await File.WriteAllTextAsync(Path.Combine(restored.Root, ArchiveRestore.RunningFile), "begonnen", Ct);
        var file = ArchiveStorage.Combine(restored.Archive, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllBytesAsync(file, new byte[pdf.Length], Ct);

        var (ok, message) = ArchiveRestore.Run(target, restored);

        Assert.True(ok, message);
        Assert.Equal(pdf, await File.ReadAllBytesAsync(file, Ct));
    }

    [Theory]
    [InlineData("E:\"", "E:\\")]
    [InlineData("E:", "E:\\")]
    [InlineData("  D:\\Sicherung\"  ", "D:\\Sicherung")]
    [InlineData("\"D:\\Sicherung\"", "D:\\Sicherung")]
    [InlineData("/sicherung", "/sicherung")]
    public void A_folder_typed_with_quotes_and_trailing_backslash_is_understood(string typed, string expected)
    {
        // „E:\“ in Anführungszeichen kommt als E:" an, weil der Schrägstrich das Zeichen dahinter schützt.
        Assert.Equal(expected, FormRules.CleanFolder(typed));
    }

    [Fact]
    public async Task A_restore_is_written_to_the_journal_as_soon_as_the_clock_is_confirmed()
    {
        using var host = new ArchiveTestHost();
        var (target, _) = await BackUpAsync(host, ArchiveSamples.PlainPdf());
        var newRoot = Path.Combine(host.Folder, "neu");
        Assert.True(ArchiveRestore.Run(target, new DataPaths(newRoot)).Ok);
        SqliteConnection.ClearAllPools();

        // Zwei Jahre später zurückgespielt: Das Protokoll will das Datum erst bestätigt haben.
        using var later = ArchiveTestHost.Open(newRoot, new DateTimeOffset(2028, 12, 22, 9, 0, 0, TimeSpan.Zero));
        await DatabaseInitializer.InitializeAsync(later.Services, Ct);
        Assert.False(File.Exists(Path.Combine(newRoot, ArchiveRestore.DoneFile)));
        Assert.NotNull(await later.Ledger.ClockProblemAsync(Ct));
        await using (var db = later.CreateDb())
        {
            Assert.DoesNotContain(db.ArchiveJournal.ToList(), e => e.Action == ArchiveAction.DataRestored);
        }

        Assert.True((await later.Ledger.ConfirmClockAsync(ArchiveTestHost.Admin, Ct)).Succeeded);
        await later.Maintenance.RunDueAsync(Ct);

        await using (var db = later.CreateDb())
        {
            var entry = Assert.Single(db.ArchiveJournal.ToList(), e => e.Action == ArchiveAction.DataRestored);
            Assert.Contains("rechnungswerk-20261222", JournalText.Details(entry));
            Assert.Contains("nachgetragen", JournalText.Details(entry));
        }

        // Und nur einmal.
        await later.Maintenance.RunDueAsync(Ct);
        await using var after = later.CreateDb();
        Assert.Single(after.ArchiveJournal.ToList(), e => e.Action == ArchiveAction.DataRestored);
    }

    [Fact]
    public async Task An_update_that_was_cut_off_before_the_guards_came_back_is_not_reported_as_tampering()
    {
        using var host = new ArchiveTestHost();
        await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        // Strom weg nach der Migration, bevor die Sperren wieder standen.
        await using (var db = host.CreateDb())
        {
            await ArchiveGuards.DropAllAsync(db, Ct);
        }

        await File.WriteAllTextAsync(Path.Combine(host.Paths.Root, DatabaseInitializer.UpdateRunningFile), "begonnen", Ct);
        await DatabaseInitializer.InitializeAsync(host.Services, Ct);

        await using (var db = host.CreateDb())
        {
            Assert.Empty(await ArchiveGuards.FindBrokenAsync(db, Ct));
            var entry = Assert.Single(db.ArchiveJournal.ToList(), e => e.Action == ArchiveAction.GuardsRestored);
            Assert.Contains("unterbrochenen Update", JournalText.Details(entry));
        }

        Assert.False(File.Exists(Path.Combine(host.Paths.Root, DatabaseInitializer.UpdateRunningFile)));

        // Ohne diesen Vermerk bleibt es, was es ist: Jemand hat die Sperren entfernt.
        await using (var db = host.CreateDb())
        {
            await ArchiveGuards.DropAllAsync(db, Ct);
        }

        await DatabaseInitializer.InitializeAsync(host.Services, Ct);
        await using var after = host.CreateDb();
        var last = after.ArchiveJournal.Where(e => e.Action == ArchiveAction.GuardsRestored).OrderByDescending(e => e.Sequence).First();
        Assert.DoesNotContain("unterbrochenen Update", JournalText.Details(last));
    }

    [Fact]
    public async Task The_companion_file_of_an_older_version_is_still_understood()
    {
        using var host = new ArchiveTestHost();
        var (target, _) = await BackUpAsync(host, ArchiveSamples.PlainPdf());
        var snapshot = BackupLayout.Snapshots(target)[0];
        var stamp = BackupLayout.ReadStamp(snapshot)!;
        // So schrieb sie Version 1.1.1.
        await File.WriteAllTextAsync(BackupLayout.StampPath(snapshot),
            JsonSerializer.Serialize(new { seal = stamp.Seal, documents = 1, complete = true, createdAt = stamp.CreatedAt, version = "1.1.1" }), Ct);

        Assert.True(BackupLayout.ReadStamp(snapshot)!.Complete);
        host.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.True((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
        Assert.Single(BackupLayout.Snapshots(target));
    }
}
