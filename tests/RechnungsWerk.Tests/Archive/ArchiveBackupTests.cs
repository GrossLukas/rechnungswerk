using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;
using RechnungsWerk.Web.Services;

namespace RechnungsWerk.Tests.Archive;

public sealed class ArchiveExportTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_export_holds_the_original_files_a_list_the_journal_and_verifiable_checksums()
    {
        using var host = new ArchiveTestHost();
        var pdf = ArchiveSamples.PlainPdf();
        var first = await host.ArchiveAsync(pdf, "Rechnung Müller.pdf");
        var second = await host.ArchiveAsync(ArchiveSamples.XRechnung(), "xrechnung.xml");
        var third = await host.ArchiveAsync(ArchiveSamples.Png(), "falsch.png");
        var form = ArchiveDetailsForm.From((await host.Archive.GetAsync(first, Ct))!);
        form.Partner = "=HYPERLINK(\"http://boese.example\")";
        form.InvoiceNumber = "RE;1";
        form.InvoiceDate = new DateOnly(2026, 12, 1);
        form.GrossAmount = 1234.5m;
        Assert.True((await host.Archive.UpdateDetailsAsync(first, form, null, ArchiveTestHost.Accountant, Ct)).Succeeded);
        Assert.True((await host.Archive.SetVoidedAsync(third, true, "kein Beleg", ArchiveTestHost.Accountant, Ct)).Succeeded);

        var export = await host.Export.CreateAsync(new ExportRequest(new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31)), ArchiveTestHost.Reader, Ct);

        Assert.Equal(3, export.Documents);
        Assert.Equal("RechnungsWerk-Belege-2026.zip", export.DownloadName);
        using var zip = ZipFile.OpenRead(export.Path);
        var names = zip.Entries.Select(e => e.FullName).ToList();
        var firstName = $"Belege/2026/{first:000000}_Rechnung Müller.pdf";
        Assert.Contains(firstName, names);
        Assert.Contains($"Belege/2026/{second:000000}_xrechnung.xml", names);
        // Als irrtümlich Markiertes liegt nicht zwischen den gültigen Belegen.
        Assert.Contains($"{ArchiveExportService.VoidedFolder}/2026/{third:000000}_falsch.png", names);
        Assert.Equal(pdf, Read(zip, firstName));

        // Jede Datei stimmt mit ihrer Zeile in SHA256SUMS überein – so prüft es auch „sha256sum -c“.
        var sums = Encoding.UTF8.GetString(Read(zip, "SHA256SUMS")).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, sums.Length);
        foreach (var line in sums)
        {
            var (sha256, name) = (line[..64], line[66..]);
            Assert.Equal(" *", line[64..66]);
            Assert.Equal(sha256, ArchiveHash.Sha256Hex(Read(zip, name)));
        }

        // Die Liste öffnet sich in Excel: BOM, Semikolon – und fremder Text wird nie zur Formel.
        var listBytes = Read(zip, "Belegliste.csv");
        Assert.Equal([0xEF, 0xBB, 0xBF], listBytes[..3]);
        var list = Encoding.UTF8.GetString(listBytes[3..]);
        Assert.Contains("\"'=HYPERLINK(\"\"http://boese.example\"\")\";\"RE;1\";01.12.2026;1234,50;EUR", list);
        Assert.Contains("kein Beleg", list);
        var journal = Encoding.UTF8.GetString(Read(zip, "Protokoll.csv"));
        Assert.Contains("Archiviert", journal);
        Assert.Contains("Als irrtümlich markiert", journal);
        Assert.Contains("sha256sum -c SHA256SUMS", Encoding.UTF8.GetString(Read(zip, "LIESMICH.txt")));

        await using var db = host.CreateDb();
        var entry = await db.ArchiveJournal.SingleAsync(e => e.Action == ArchiveAction.Exported, Ct);
        Assert.Equal(ArchiveTestHost.Reader.Name, entry.Actor);
        Assert.Equal("01.01.2026 – 31.12.2026 · 3 Belege", JournalText.Details(entry));
    }

    [Fact]
    public async Task The_period_and_direction_select_what_is_exported()
    {
        using var host = new ArchiveTestHost();
        await host.ArchiveAsync(ArchiveSamples.XRechnung("RE-1"), "nov.xml");
        var scan = await host.ArchiveAsync(ArchiveSamples.Png(), "scan.png");
        var form = ArchiveDetailsForm.From((await host.Archive.GetAsync(scan, Ct))!);
        form.Direction = ArchiveDirection.Outgoing;
        form.InvoiceDate = new DateOnly(2025, 6, 30);
        Assert.True((await host.Archive.UpdateDetailsAsync(scan, form, null, ArchiveTestHost.Accountant, Ct)).Succeeded);

        Assert.Equal(2, await host.Export.CountAsync(new ExportRequest(), Ct));
        Assert.Equal(1, await host.Export.CountAsync(new ExportRequest(new DateOnly(2026, 10, 1), new DateOnly(2026, 12, 31)), Ct));
        Assert.Equal(1, await host.Export.CountAsync(new ExportRequest(Direction: ArchiveDirection.Outgoing), Ct));
        Assert.Equal(0, await host.Export.CountAsync(new ExportRequest(new DateOnly(2027, 1, 1)), Ct));

        var created = new DateTime(2026, 12, 22, 9, 0, 0, DateTimeKind.Utc);
        Assert.Equal("RechnungsWerk-Belege-alle.zip", ArchiveExportService.DownloadName(new ExportRequest(), created));
        Assert.Equal("RechnungsWerk-Belege-2026-Q4.zip", ArchiveExportService.DownloadName(new ExportRequest(new DateOnly(2026, 10, 1), new DateOnly(2026, 12, 31)), created));
        Assert.Equal("RechnungsWerk-Belege-2026-02.zip", ArchiveExportService.DownloadName(new ExportRequest(new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 28)), created));
        Assert.Equal("RechnungsWerk-Belege-2026-01-15_2026-03-02-Eingang.zip",
            ArchiveExportService.DownloadName(new ExportRequest(new DateOnly(2026, 1, 15), new DateOnly(2026, 3, 2), ArchiveDirection.Incoming), created));
    }

    [Fact]
    public async Task A_changed_file_stops_the_export_and_leaves_nothing_behind()
    {
        using var host = new ArchiveTestHost();
        var id = await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        var file = host.Storage.FullPath((await host.Archive.GetAsync(id, Ct))!.StoragePath);
        File.SetAttributes(file, FileAttributes.Normal);
        await File.AppendAllTextAsync(file, "x", Ct);

        await Assert.ThrowsAsync<ArchiveIntegrityException>(() => host.Export.CreateAsync(new ExportRequest(), ArchiveTestHost.Reader, Ct));

        Assert.Empty(Directory.EnumerateFiles(host.Paths.Temp));
    }

    [Fact]
    public void A_finished_export_is_handed_out_once_and_only_to_the_account_that_made_it()
    {
        var tickets = new ExportTickets();
        var export = new ExportFile("x.zip", "RechnungsWerk-Belege-alle.zip", 1);
        var ticket = tickets.Add(export, "erika@example.org", DateTime.UtcNow);

        Assert.Null(tickets.Take(ticket, "max@example.org"));
        Assert.Null(tickets.Take(Guid.NewGuid(), "erika@example.org"));
        Assert.Same(export, tickets.Take(ticket, "erika@example.org"));
        Assert.Null(tickets.Take(ticket, "erika@example.org"));

        var forgotten = tickets.Add(export, "erika@example.org", DateTime.UtcNow.AddHours(-2));
        tickets.Forget(DateTime.UtcNow.AddHours(-1));
        Assert.Null(tickets.Take(forgotten, "erika@example.org"));
    }

    private static byte[] Read(ZipArchive zip, string name)
    {
        using var stream = zip.GetEntry(name)!.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}

public sealed class ArchiveBackupTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Stellt einen Sicherungsordner ein, wie es die Verwaltung auf der Seite täte.</summary>
    private static async Task<string> ConfigureAsync(ArchiveTestHost host)
    {
        var target = Path.Combine(host.Folder, "sicherung");
        var result = await host.Settings.SaveAsync(new ArchiveSettingsForm { BackupFolder = target, CurrentPassword = ArchiveTestHost.Password }, ArchiveTestHost.Admin, Ct);
        Assert.True(result.Succeeded, string.Join(", ", result.Errors));
        return target;
    }

    [Fact]
    public async Task A_backup_can_be_read_without_the_program_and_only_copies_what_is_new()
    {
        using var host = new ArchiveTestHost();
        var pdf = ArchiveSamples.PlainPdf();
        var id = await host.ArchiveAsync(pdf, "Rechnung.pdf");
        var target = await ConfigureAsync(host);

        var first = await host.Backup.RunAsync(Actor.System, Ct);

        Assert.True(first.Ok, first.Summary);
        Assert.Equal("1 Beleg gesichert, 1 neu", first.Summary);
        var document = (await host.Archive.GetAsync(id, Ct))!;
        var copy = Path.Combine(target, "archive", document.StoragePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.Equal(pdf, await File.ReadAllBytesAsync(copy, Ct));
        Assert.Contains($"archive/{document.StoragePath}", await File.ReadAllTextAsync(Path.Combine(target, BackupLayout.ListFile), Ct));
        Assert.Contains("--wiederherstellen", await File.ReadAllTextAsync(Path.Combine(target, BackupLayout.ReadMeFile), Ct));
        var snapshot = Assert.Single(BackupLayout.Snapshots(target));
        var stamp = BackupLayout.ReadStamp(snapshot)!;
        Assert.True(stamp.Complete);
        Assert.Equal(1, stamp.Documents);
        Assert.True(BackupLayout.IsUsable(snapshot));
        // Die Schlüssel für Anmeldungen und das SMTP-Passwort bleiben bewusst draußen.
        Assert.False(Directory.Exists(Path.Combine(target, "keys")));

        host.Clock.Advance(TimeSpan.FromMinutes(5));
        await host.ArchiveAsync(ArchiveSamples.Png(), "scan.png");
        var second = await host.Backup.RunAsync(Actor.System, Ct);

        Assert.True(second.Ok, second.Summary);
        Assert.Equal("2 Belege gesichert, 1 neu", second.Summary);
        var state = await host.Settings.GetAsync(Ct);
        Assert.True(state.LastBackupOk);
        Assert.NotNull(state.LastBackupSuccessAt);
        await using var db = host.CreateDb();
        Assert.Equal(2, await db.ArchiveJournal.CountAsync(e => e.Action == ArchiveAction.BackupCreated, Ct));
    }

    [Fact]
    public async Task Without_its_marker_the_target_is_not_trusted_and_never_created()
    {
        using var host = new ArchiveTestHost();
        await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        var target = await ConfigureAsync(host);
        // Die Platte ist nicht angeschlossen: An ihrer Stelle liegt ein leerer Ordner – oder gar keiner.
        File.Delete(Path.Combine(target, BackupLayout.MarkerFile));

        var missingMarker = await host.Backup.RunAsync(Actor.System, Ct);
        Directory.Delete(target, recursive: true);
        var missingFolder = await host.Backup.RunAsync(Actor.System, Ct);

        Assert.False(missingMarker.Ok);
        // Zwei verschiedene Lagen, zwei verschiedene Meldungen – in keiner entsteht etwas im Ziel.
        Assert.Equal(ArchiveBackupService.MarkerMissing, missingMarker.Summary);
        Assert.Equal(ArchiveBackupService.TargetMissing, missingFolder.Summary);
        Assert.False(Directory.Exists(target));
        Assert.False((await host.Settings.GetAsync(Ct)).LastBackupOk);
    }

    [Fact]
    public async Task A_new_disk_under_the_old_path_is_only_used_after_the_administrator_confirmed_it()
    {
        using var host = new ArchiveTestHost();
        await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        var target = await ConfigureAsync(host);
        Assert.True((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
        // Die Ersatzplatte: derselbe Pfad, derselbe Ordner – aber leer.
        foreach (var file in Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(target, recursive: true);
        Directory.CreateDirectory(target);
        host.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(ArchiveBackupService.MarkerMissing, (await host.Backup.RunAsync(Actor.System, Ct)).Summary);
        Assert.Empty(Directory.EnumerateFileSystemEntries(target));

        // Ein Passwort, das jemand aus einem anderen Grund eingibt, macht den leeren Ordner nicht zum Ziel: Es könnte auch der
        // Einhängepunkt einer Platte sein, die nur gerade fehlt.
        var form = ArchiveSettingsForm.From(await host.Settings.GetAsync(Ct));
        form.RetentionYears = 12;
        form.CurrentPassword = ArchiveTestHost.Password;
        Assert.True((await host.Settings.SaveAsync(form, ArchiveTestHost.Admin, Ct)).Succeeded);
        Assert.Empty(Directory.EnumerateFileSystemEntries(target));

        // Ausdrücklich bestätigt – aber nur mit dem richtigen Passwort – bekommt der Datenträger seine Kennung.
        form.ConfirmNewMedium = true;
        form.CurrentPassword = null;
        Assert.Equal(ArchiveSettingsService.PasswordNeeded, (await host.Settings.SaveAsync(form, ArchiveTestHost.Admin, Ct)).ErrorFor(nameof(ArchiveSettingsForm.CurrentPassword)));
        form.CurrentPassword = "falsches-passwort-2026";
        Assert.Equal(PasswordConfirmation.Wrong, (await host.Settings.SaveAsync(form, ArchiveTestHost.Admin, Ct)).ErrorFor(nameof(ArchiveSettingsForm.CurrentPassword)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(target));
        // Eine leere Kennungsdatei (Stick zu früh abgezogen) ist keine – sie wird neu geschrieben, statt den Weg zu versperren.
        await File.WriteAllTextAsync(Path.Combine(target, BackupLayout.MarkerFile), "", Ct);
        form.CurrentPassword = ArchiveTestHost.Password;
        Assert.True((await host.Settings.SaveAsync(form, ArchiveTestHost.Admin, Ct)).Succeeded);

        Assert.True(File.Exists(Path.Combine(target, BackupLayout.MarkerFile)));
        host.Clock.Advance(TimeSpan.FromMinutes(5));
        var again = await host.Backup.RunAsync(Actor.System, Ct);
        Assert.True(again.Ok, again.Summary);
        Assert.Equal("1 Beleg gesichert, 1 neu", again.Summary);
        await using var db = host.CreateDb();
        var changes = await db.ArchiveJournal.Where(e => e.Action == ArchiveAction.SettingsChanged).OrderBy(e => e.Sequence).ToListAsync(Ct);
        Assert.Contains("backupTarget", changes[^1].DataJson);
    }

    [Fact]
    public async Task A_database_older_than_the_last_backup_is_noticed_before_anything_is_overwritten()
    {
        using var host = new ArchiveTestHost();
        await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        var target = await ConfigureAsync(host);
        Assert.True((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
        // Die Sicherung kennt einen Protokollstand, den es in der Datenbank nicht (mehr) gibt.
        var snapshot = BackupLayout.Snapshots(target)[0];
        var stamp = BackupLayout.ReadStamp(snapshot)! with { Seal = $"99:{new string('a', 64)}" };
        await File.WriteAllTextAsync(BackupLayout.StampPath(snapshot), JsonSerializer.Serialize(stamp, new JsonSerializerOptions(JsonSerializerDefaults.Web)), Ct);
        host.Clock.Advance(TimeSpan.FromMinutes(5));

        var result = await host.Backup.RunAsync(Actor.System, Ct);

        Assert.False(result.Ok);
        Assert.Equal(ArchiveBackupService.JournalMismatch, result.Summary);
        Assert.Single(BackupLayout.Snapshots(target));

        // Bewusst neu beginnen: Die alten Stände bleiben liegen, danach läuft die Sicherung wieder.
        Assert.False((await host.Backup.RestartAsync(ArchiveTestHost.Accountant, Ct)).Succeeded);
        Assert.True((await host.Backup.RestartAsync(ArchiveTestHost.Admin, Ct)).Succeeded);
        Assert.True((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
        Assert.Single(Directory.EnumerateDirectories(target, "datenbank-bis-*"));
    }

    [Fact]
    public async Task A_damaged_copy_is_replaced_from_an_intact_source_and_a_damaged_source_is_never_copied()
    {
        using var host = new ArchiveTestHost();
        var pdf = ArchiveSamples.PlainPdf();
        var id = await host.ArchiveAsync(pdf);
        var target = await ConfigureAsync(host);
        Assert.True((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
        var document = (await host.Archive.GetAsync(id, Ct))!;
        var copy = Path.Combine(target, "archive", document.StoragePath.Replace('/', Path.DirectorySeparatorChar));
        File.SetAttributes(copy, FileAttributes.Normal);
        await File.WriteAllTextAsync(copy, "verdorben", Ct);

        host.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.True((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
        Assert.Equal(pdf, await File.ReadAllBytesAsync(copy, Ct));
        Assert.True(File.Exists(copy + ArchiveStorage.DamagedSuffix));

        // Jetzt ist die Quelle verändert und die Kopie fehlt: Dann wird nichts Falsches gesichert, und es fällt auf.
        File.SetAttributes(copy, FileAttributes.Normal);
        File.Delete(copy);
        var source = host.Storage.FullPath(document.StoragePath);
        File.SetAttributes(source, FileAttributes.Normal);
        await File.AppendAllTextAsync(source, "x", Ct);
        host.Clock.Advance(TimeSpan.FromMinutes(5));

        var result = await host.Backup.RunAsync(Actor.System, Ct);

        Assert.False(result.Ok);
        Assert.Contains($"Beleg {id}", result.Summary);
        Assert.False(File.Exists(copy));
        Assert.False(BackupLayout.ReadStamp(BackupLayout.Snapshots(target)[0])!.Complete);
    }

    [Fact]
    public async Task What_arrives_while_a_backup_runs_is_not_counted_as_backed_up()
    {
        using var host = new ArchiveTestHost();
        var first = await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        await ConfigureAsync(host);
        long covered;
        await using (var db = host.CreateDb())
        {
            covered = await db.ArchiveJournal.Where(e => e.DocumentId == first).MaxAsync(e => e.Sequence, Ct);
        }

        // Der Stand der Sicherung entsteht zu Beginn des Laufs. Was danach ins Archiv kommt, trägt eine spätere Zeit.
        var started = host.Ledger.Now;
        Assert.Equal(started, await host.Backup.CoveredUntilAsync(started, covered, Ct));

        // Ein Beleg, der im Stand fehlt, aber eine Zeit vor dem Beginn trägt (gerade festgeschrieben, als der Stand
        // entstand): Die Sicherung gilt dann nur bis kurz davor – sonst bliebe er bis zur nächsten Änderung ungesichert.
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        var second = await host.ArchiveAsync(ArchiveSamples.Jpeg(), "scan.jpg");
        DateTime archivedAt;
        await using (var db = host.CreateDb())
        {
            archivedAt = await db.ArchiveJournal.Where(e => e.DocumentId == second).Select(e => e.At).SingleAsync(Ct);
        }

        host.Clock.Advance(TimeSpan.FromMinutes(1));
        var coveredUntil = await host.Backup.CoveredUntilAsync(host.Ledger.Now, covered, Ct);

        Assert.True(coveredUntil < archivedAt);
        var settings = new ArchiveSettings { BackupFolder = "x", LastBackupOk = true, LastBackupAt = host.Ledger.Now, LastBackupSuccessAt = coveredUntil };
        Assert.True(ArchiveMaintenanceService.IsBackupDue(settings, archivedAt, host.Ledger.Now));

        // Ein wirklicher Lauf danach deckt alles ab – bis zu seinem Beginn, nicht bis zu seinem Ende.
        var before = host.Ledger.Now;
        Assert.True((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
        Assert.Equal(before, (await host.Settings.GetAsync(Ct)).LastBackupSuccessAt);
    }

    [Fact]
    public async Task One_file_that_cannot_be_read_does_not_keep_the_others_from_being_copied()
    {
        using var host = new ArchiveTestHost();
        var locked = await host.ArchiveAsync(ArchiveSamples.PlainPdf("RE-1"), "eins.pdf");
        var free = await host.ArchiveAsync(ArchiveSamples.PlainPdf("RE-2"), "zwei.pdf");
        var target = await ConfigureAsync(host);
        var lockedDocument = (await host.Archive.GetAsync(locked, Ct))!;
        var freeDocument = (await host.Archive.GetAsync(free, Ct))!;

        BackupResult result;
        // Defekter Sektor, vom Virenscanner gesperrt: Die erste Datei lässt sich gerade nicht lesen.
        await using (new FileStream(host.Storage.FullPath(lockedDocument.StoragePath), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            result = await host.Backup.RunAsync(Actor.System, Ct);
        }

        Assert.False(result.Ok);
        Assert.Contains($"Beleg {locked}: Die Datei ließ sich nicht kopieren", result.Summary);
        // Der Beleg dahinter hat seine Kopie trotzdem bekommen.
        Assert.True(File.Exists(ArchiveStorage.Combine(Path.Combine(target, BackupLayout.ArchiveFolder), freeDocument.StoragePath)));
        Assert.False(BackupLayout.ReadStamp(BackupLayout.Snapshots(target)[0])!.Complete);

        host.Clock.Advance(TimeSpan.FromMinutes(5));
        var again = await host.Backup.RunAsync(Actor.System, Ct);
        Assert.True(again.Ok, again.Summary);
        Assert.Equal("2 Belege gesichert, 1 neu", again.Summary);
    }

    [Fact]
    public async Task While_the_check_has_findings_no_day_is_thinned_out()
    {
        using var host = new ArchiveTestHost(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
        await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        var target = await ConfigureAsync(host);
        // Die Kontrolle hat etwas gefunden: Die Stände von davor sind dann womöglich die einzige saubere Grundlage.
        await host.Settings.UpdateStateAsync(state => state.LastIntegrityOk = false, Ct);
        var days = ArchiveBackupService.KeptDays + 3;
        for (var day = 0; day < days; day++)
        {
            Assert.True((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
            host.Clock.Advance(TimeSpan.FromHours(1));
            Assert.True((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
            host.Clock.Advance(TimeSpan.FromHours(23));
        }

        // Je Tag einer, aber deutlich mehr Tage als sonst – auch die ältesten sind noch da.
        Assert.Equal(days, BackupLayout.Snapshots(target).Count);

        // Ist die Kontrolle wieder in Ordnung, gilt die übliche Grenze.
        await host.Settings.UpdateStateAsync(state => state.LastIntegrityOk = true, Ct);
        Assert.True((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
        Assert.Equal(ArchiveBackupService.KeptDays, BackupLayout.Snapshots(target).Count);
    }

    [Fact]
    public async Task Findings_that_last_for_months_do_not_fill_the_disk()
    {
        using var host = new ArchiveTestHost();
        var target = Directory.CreateDirectory(Path.Combine(host.Folder, "ziel")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(target, BackupLayout.DatabaseFolder)).FullName;
        // Ein halbes Jahr lang ein Stand je Tag – die Kontrolle hat die ganze Zeit etwas auszusetzen.
        var first = new DateTime(2026, 6, 1, 18, 0, 0, DateTimeKind.Utc);
        for (var day = 0; day < 200; day++)
        {
            var at = first.AddDays(day);
            var snapshot = Path.Combine(folder, $"rechnungswerk-{at:yyyyMMdd-HHmmss}.db");
            await File.WriteAllTextAsync(snapshot, "Stand", Ct);
            await File.WriteAllTextAsync(BackupLayout.StampPath(snapshot),
                JsonSerializer.Serialize(new BackupStamp("1:a", 1, true, at, "1.1.0"), new JsonSerializerOptions(JsonSerializerDefaults.Web)), Ct);
        }

        // Einer davon stammt von einem abgebrochenen Lauf, bei einem ist die Begleitdatei nur halb geschrieben.
        var aborted = Path.Combine(folder, "rechnungswerk-20261230-180000.db");
        var torn = Path.Combine(folder, "rechnungswerk-20261231-180000.db");
        await File.WriteAllTextAsync(aborted, "Stand", Ct);
        await File.WriteAllTextAsync(torn, "Stand", Ct);
        await File.WriteAllTextAsync(BackupLayout.StampPath(torn), "{\"seal\":", Ct);
        Assert.True(BackupLayout.IsAborted(aborted));
        Assert.True(BackupLayout.IsAborted(torn));

        ArchiveBackupService.Rotate(target, withFindings: true);

        var kept = BackupLayout.Snapshots(target);
        // 90 Tage je einer, davor je Monat einer (Juni bis September).
        Assert.Equal(ArchiveBackupService.KeptDaysWithFindings + 4, kept.Count);
        Assert.DoesNotContain(aborted, kept);
        Assert.DoesNotContain(torn, kept);
        Assert.Contains(kept, s => Path.GetFileName(s).StartsWith("rechnungswerk-202606", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_target_that_disappears_during_the_run_counts_as_missing_and_is_tried_again_soon()
    {
        using var host = new ArchiveTestHost();
        await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        var target = await ConfigureAsync(host);
        // Der Ordner für die Stände ist durch eine Datei ersetzt, die Kennung fehlt: Der Lauf scheitert mittendrin, und
        // danach ist das Ziel nicht mehr als solches zu erkennen – wie bei einer abgezogenen Platte.
        await File.WriteAllTextAsync(Path.Combine(target, BackupLayout.DatabaseFolder), "", Ct);
        var midway = await host.Backup.RunAsync(Actor.System, Ct);
        Assert.False(midway.Ok);
        Assert.StartsWith("Die Sicherung ist fehlgeschlagen", midway.Summary);

        Directory.Delete(target, recursive: true);
        host.Clock.Advance(TimeSpan.FromMinutes(20));
        var gone = await host.Backup.RunAsync(Actor.System, Ct);

        Assert.Equal(ArchiveBackupService.TargetMissing, gone.Summary);
        var state = await host.Settings.GetAsync(Ct);
        Assert.True(ArchiveMaintenanceService.IsBackupDue(state, null, state.LastBackupAt!.Value.AddMinutes(16)));
    }

    [Fact]
    public async Task One_complete_state_per_day_is_kept_and_unfinished_ones_do_not_count()
    {
        using var host = new ArchiveTestHost(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
        await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        var target = await ConfigureAsync(host);
        for (var day = 0; day < ArchiveBackupService.KeptDays + 3; day++)
        {
            Assert.True((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
            host.Clock.Advance(TimeSpan.FromHours(1));
            Assert.True((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
            host.Clock.Advance(TimeSpan.FromHours(23));
        }

        var snapshots = BackupLayout.Snapshots(target);

        Assert.Equal(ArchiveBackupService.KeptDays, snapshots.Count);
        Assert.Equal(ArchiveBackupService.KeptDays, snapshots.Select(s => Path.GetFileName(s).Split('-')[1]).Distinct().Count());
        Assert.All(snapshots, s => Assert.True(BackupLayout.ReadStamp(s)!.Complete));
        // Je Tag der spätere der beiden Läufe.
        Assert.All(snapshots, s => Assert.EndsWith("-100000.db", s, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_backup_restores_into_an_empty_data_folder_and_checks_itself()
    {
        using var host = new ArchiveTestHost();
        var pdf = ArchiveSamples.PlainPdf();
        var id = await host.ArchiveAsync(pdf, "Rechnung.pdf");
        await host.ArchiveAsync(ArchiveSamples.XRechnung(), "x.xml");
        var target = await ConfigureAsync(host);
        Assert.True((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
        // Ein jüngerer, aber abgebrochener Stand darf nicht gewinnen.
        await File.WriteAllBytesAsync(Path.Combine(target, BackupLayout.DatabaseFolder, "rechnungswerk-20991231-000000.db"), [], Ct);
        var restored = new DataPaths(Path.Combine(host.Folder, "neu"));

        var (ok, message) = ArchiveRestore.Run(target, restored);

        Assert.True(ok, message);
        Assert.Contains("Nachgerechnet: 2 Belege, alle Dateien vorhanden und unverändert.", message);
        Assert.Contains($"Administratoren: {ArchiveTestHost.Admin.Name}", message);
        Assert.True(File.Exists(Path.Combine(restored.Root, ArchiveRestore.DoneFile)));
        Assert.False(File.Exists(Path.Combine(restored.Root, ArchiveRestore.RunningFile)));
        var document = (await host.Archive.GetAsync(id, Ct))!;
        Assert.Equal(pdf, await File.ReadAllBytesAsync(ArchiveStorage.Combine(restored.Archive, document.StoragePath), Ct));
        using (var connection = BackupLayout.Open(restored.Database, SqliteOpenMode.ReadOnly))
        {
            Assert.Equal("2", BackupLayout.Scalar(connection, "SELECT COUNT(*) FROM ArchiveDocuments"));
            // Ordner und Kennung der alten Installation gelten auf dem neuen Rechner nicht.
            Assert.Null(BackupLayout.Scalar(connection, "SELECT BackupFolder FROM ArchiveSettings"));
            Assert.Null(BackupLayout.Scalar(connection, "SELECT BackupMarker FROM ArchiveSettings"));
        }

        // Ein zweites Mal geht es nicht: Vorhandene Daten überschreibt der Befehl nie.
        var (again, refusal) = ArchiveRestore.Run(target, restored);
        Assert.False(again);
        Assert.Contains("enthält bereits Daten", refusal);
    }

    [Fact]
    public async Task Restore_takes_the_newest_state_even_if_its_run_had_a_finding_and_says_so()
    {
        using var host = new ArchiveTestHost();
        var first = await host.ArchiveAsync(ArchiveSamples.PlainPdf("RE-1"), "eins.pdf");
        var target = await ConfigureAsync(host);
        Assert.True((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
        var complete = Path.GetFileName(BackupLayout.Snapshots(target)[0]);

        // Später kommt ein Beleg dazu, dessen Datei vor der Sicherung verschwindet: Ab jetzt hat jeder Lauf einen Befund.
        host.Clock.Advance(TimeSpan.FromDays(1));
        var second = await host.ArchiveAsync(ArchiveSamples.PlainPdf("RE-2"), "zwei.pdf");
        var lost = host.Storage.FullPath((await host.Archive.GetAsync(second, Ct))!.StoragePath);
        File.SetAttributes(lost, FileAttributes.Normal);
        File.Delete(lost);
        Assert.False((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
        Assert.Equal(2, BackupLayout.Snapshots(target).Count);

        var (ok, message) = ArchiveRestore.Run(target, new DataPaths(Path.Combine(host.Folder, "neu")));

        // Der neueste Stand kennt beide Belege; dass eine Datei fehlt, steht in der Ausgabe – verschwiegen wird nichts.
        Assert.False(ok);
        Assert.Contains("Auffälligkeiten", message);
        Assert.Contains($"Beleg {second}: Die Datei fehlt in der Sicherung.", message);
        Assert.Contains($"Jüngster vollständig gesicherter Stand: {complete}", message);
        Assert.Contains("Rechnungsnummer", message);
        using (var connection = BackupLayout.Open(Path.Combine(host.Folder, "neu", "rechnungswerk.db"), SqliteOpenMode.ReadOnly))
        {
            Assert.Equal("2", BackupLayout.Scalar(connection, "SELECT COUNT(*) FROM ArchiveDocuments"));
        }

        // Wer den älteren, vollständigen Stand will, nennt ihn ausdrücklich.
        var (chosen, chosenMessage) = ArchiveRestore.Run(target, new DataPaths(Path.Combine(host.Folder, "alt")), complete);
        var (unknown, unknownMessage) = ArchiveRestore.Run(target, new DataPaths(Path.Combine(host.Folder, "nichts")), "rechnungswerk-19990101-000000.db");

        Assert.True(chosen, chosenMessage);
        Assert.Contains("vollständig gesichert", chosenMessage);
        // Zurück kommt nur, was dieser Stand kennt – sonst läge eine Datei ohne Beleg im Archiv.
        Assert.Single(Directory.EnumerateFiles(Path.Combine(host.Folder, "alt", "archive"), "*", SearchOption.AllDirectories));
        using (var connection = BackupLayout.Open(Path.Combine(host.Folder, "alt", "rechnungswerk.db"), SqliteOpenMode.ReadOnly))
        {
            Assert.Equal("1", BackupLayout.Scalar(connection, "SELECT COUNT(*) FROM ArchiveDocuments"));
        }

        Assert.False(unknown);
        Assert.Contains(complete, unknownMessage);
        Assert.NotEqual(0, first);
    }

    [Fact]
    public async Task An_interrupted_restore_can_be_repeated_but_never_over_data_someone_worked_with()
    {
        using var host = new ArchiveTestHost();
        await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        var target = await ConfigureAsync(host);
        Assert.True((await host.Backup.RunAsync(Actor.System, Ct)).Ok);

        // 1. Abgebrochen, bevor die Datenbank da war: Der Vermerk liegt, starten darf die Anwendung so nicht.
        var early = new DataPaths(Path.Combine(host.Folder, "frueh"));
        await File.WriteAllTextAsync(Path.Combine(early.Root, ArchiveRestore.RunningFile), "begonnen", Ct);
        Directory.CreateDirectory(Path.Combine(early.Archive, "2026"));
        await File.WriteAllTextAsync(Path.Combine(early.Archive, "2026", "halb.pdf"), "ein Teil der Belege", Ct);
        Assert.True(ArchiveRestore.IsUnfinished(early));
        var (repeated, repeatedMessage) = ArchiveRestore.Run(target, early);
        Assert.True(repeated, repeatedMessage);
        Assert.False(ArchiveRestore.IsUnfinished(early));

        // 2. Abgebrochen ganz am Ende: Datenbank eingesetzt, nur der Vermerk liegt noch. Das ist fertig – der Start
        //    räumt den Vermerk weg, statt für immer zu sperren.
        var late = new DataPaths(Path.Combine(host.Folder, "spaet"));
        Assert.True(ArchiveRestore.Run(target, late).Ok);
        await File.WriteAllTextAsync(Path.Combine(late.Root, ArchiveRestore.RunningFile), "begonnen", Ct);
        Assert.False(ArchiveRestore.IsUnfinished(late));
        Assert.False(File.Exists(Path.Combine(late.Root, ArchiveRestore.RunningFile)));
        Assert.True(File.Exists(Path.Combine(late.Root, ArchiveRestore.DoneFile)));

        // 3. Ein Vermerk neben einer Datenbank, mit der gearbeitet wurde (es fehlt der Vermerk „wiederhergestellt“):
        //    Der Befehl überschreibt sie nicht – der liegen gebliebene Vermerk ist kein Freibrief.
        var worked = new DataPaths(Path.Combine(host.Folder, "arbeit"));
        Assert.True(ArchiveRestore.Run(target, worked).Ok);
        File.Delete(Path.Combine(worked.Root, ArchiveRestore.DoneFile));
        await File.WriteAllTextAsync(Path.Combine(worked.Root, ArchiveRestore.RunningFile), "begonnen", Ct);
        var before = await File.ReadAllBytesAsync(worked.Database, Ct);
        var (overwritten, refusal) = ArchiveRestore.Run(target, worked);
        Assert.False(overwritten);
        Assert.Contains("enthält bereits Daten", refusal);
        Assert.Equal(before, await File.ReadAllBytesAsync(worked.Database, Ct));
        Assert.True(ArchiveRestore.IsUnfinished(worked));
    }

    [Fact]
    public async Task Restore_reports_missing_files_and_refuses_folders_without_a_usable_state()
    {
        using var host = new ArchiveTestHost();
        var id = await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        var target = await ConfigureAsync(host);
        Assert.True((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
        var document = (await host.Archive.GetAsync(id, Ct))!;
        var copy = ArchiveStorage.Combine(Path.Combine(target, "archive"), document.StoragePath);
        File.SetAttributes(copy, FileAttributes.Normal);
        File.Delete(copy);

        var (ok, message) = ArchiveRestore.Run(target, new DataPaths(Path.Combine(host.Folder, "neu")));
        var (empty, emptyMessage) = ArchiveRestore.Run(Directory.CreateDirectory(Path.Combine(host.Folder, "leer")).FullName, new DataPaths(Path.Combine(host.Folder, "neu2")));
        var (inside, insideMessage) = ArchiveRestore.Run(host.Paths.Archive, host.Paths);

        Assert.False(ok);
        Assert.Contains($"Beleg {id}: Die Datei fehlt in der Sicherung.", message);
        Assert.False(empty);
        Assert.Contains("kein lesbarer Stand", emptyMessage);
        Assert.False(inside);
        Assert.Contains("im Datenordner selbst", insideMessage);
    }

    [Fact]
    public async Task Backup_folders_inside_the_data_folder_or_for_temporary_files_are_refused()
    {
        using var host = new ArchiveTestHost();

        async Task<string?> Try(string folder) =>
            (await host.Settings.SaveAsync(new ArchiveSettingsForm { BackupFolder = folder, CurrentPassword = ArchiveTestHost.Password }, ArchiveTestHost.Admin, Ct))
            .ErrorFor(nameof(ArchiveSettingsForm.BackupFolder));

        Assert.Contains("nicht im Datenordner", await Try(Path.Combine(host.Paths.Root, "sicherung")));
        Assert.Contains("nicht im Datenordner", await Try(host.Folder));
        // Auch das ganze Laufwerk enthält den Datenordner.
        Assert.Contains("nicht im Datenordner", await Try(Path.GetPathRoot(host.Paths.Root)!));
        Assert.Contains("vollständigen Pfad", await Try("sicherung"));
        Assert.Contains("Zwischendateien", await Try(Path.Combine(Path.GetTempPath(), "rw-" + Guid.NewGuid().ToString("N"))));
        Assert.Null((await host.Settings.GetAsync(Ct)).BackupFolder);
    }

    [Fact]
    public async Task Changing_folders_needs_the_administrators_password_and_is_logged()
    {
        using var host = new ArchiveTestHost();
        var target = Path.Combine(host.Folder, "sicherung");

        var withoutPassword = await host.Settings.SaveAsync(new ArchiveSettingsForm { BackupFolder = target }, ArchiveTestHost.Admin, Ct);
        var wrongPassword = await host.Settings.SaveAsync(new ArchiveSettingsForm { BackupFolder = target, CurrentPassword = "falsch" }, ArchiveTestHost.Admin, Ct);
        var notAdmin = await host.Settings.SaveAsync(new ArchiveSettingsForm { RetentionYears = 12 }, ArchiveTestHost.Accountant, Ct);
        // Ohne Ordneränderung braucht es kein Passwort.
        var yearsOnly = await host.Settings.SaveAsync(new ArchiveSettingsForm { RetentionYears = 12, SealRecipient = "siegel@example.org" }, ArchiveTestHost.Admin, Ct);

        Assert.Equal(ArchiveSettingsService.PasswordNeeded, withoutPassword.ErrorFor(nameof(ArchiveSettingsForm.CurrentPassword)));
        Assert.Equal("Das Passwort stimmt nicht.", wrongPassword.ErrorFor(nameof(ArchiveSettingsForm.CurrentPassword)));
        Assert.False(notAdmin.Succeeded);
        Assert.True(yearsOnly.Succeeded, string.Join(", ", yearsOnly.Errors));
        Assert.False(Directory.Exists(target));
        var settings = await host.Settings.GetAsync(Ct);
        Assert.Equal(12, settings.RetentionYears);
        Assert.Null(settings.BackupFolder);
        await using var db = host.CreateDb();
        var entry = await db.ArchiveJournal.SingleAsync(e => e.Action == ArchiveAction.SettingsChanged, Ct);
        Assert.Contains("Aufbewahrung: 10 Jahre → 12 Jahre", JournalText.Details(entry));

        // Die neue Dauer gilt für neue Belege.
        var id = await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        Assert.Equal(new DateOnly(2038, 12, 31), (await host.Archive.GetAsync(id, Ct))!.RetainUntil);
    }
}
