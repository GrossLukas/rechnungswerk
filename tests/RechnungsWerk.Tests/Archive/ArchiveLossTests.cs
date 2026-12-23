using System.IO.Compression;
using System.Text;
using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;
using RechnungsWerk.Web.Services;

namespace RechnungsWerk.Tests.Archive;

/// <summary>
/// Eine Datei ist verloren – Platte defekt, von Hand gelöscht. Das darf weder verschwiegen werden noch alles andere
/// aufhalten: Export, Sicherung und Kontrolle nennen sie und machen weiter, sobald jemand das bewusst so entschieden hat.
/// </summary>
public sealed class ArchiveLossTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string> PathOfAsync(ArchiveTestHost host, int id) =>
        host.Storage.FullPath((await host.Archive.GetAsync(id, Ct))!.StoragePath);

    private static async Task LoseAsync(ArchiveTestHost host, int id)
    {
        var path = await PathOfAsync(host, id);
        File.SetAttributes(path, FileAttributes.Normal);
        File.Delete(path);
    }

    private static async Task DamageAsync(ArchiveTestHost host, int id)
    {
        var path = await PathOfAsync(host, id);
        File.SetAttributes(path, FileAttributes.Normal);
        await File.AppendAllTextAsync(path, "x", Ct);
    }

    private static async Task<string> ConfigureBackupAsync(ArchiveTestHost host)
    {
        var target = Path.Combine(host.Folder, "sicherung");
        var result = await host.Settings.SaveAsync(new ArchiveSettingsForm { BackupFolder = target, CurrentPassword = ArchiveTestHost.Password }, ArchiveTestHost.Admin, Ct);
        Assert.True(result.Succeeded, string.Join(", ", result.Errors));
        return target;
    }

    private static string Text(ZipArchive zip, string name)
    {
        using var reader = new StreamReader(zip.GetEntry(name)!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    // ------------------------------------------------------------------ Export

    [Fact]
    public async Task An_export_names_every_document_whose_file_is_gone_and_goes_on_without_them_when_told_to()
    {
        using var host = new ArchiveTestHost();
        var intact = await host.ArchiveAsync(ArchiveSamples.PlainPdf("RE-1"), "eins.pdf");
        var missing = await host.ArchiveAsync(ArchiveSamples.PlainPdf("RE-2"), "zwei.pdf");
        var last = await host.ArchiveAsync(ArchiveSamples.Png(), "drei.png");
        var changed = await host.ArchiveAsync(ArchiveSamples.PlainPdf("RE-4"), "vier.pdf");
        await LoseAsync(host, missing);
        await DamageAsync(host, changed);

        var refused = await Assert.ThrowsAsync<ExportIncompleteException>(() => host.Export.CreateAsync(new ExportRequest(), ArchiveTestHost.Reader, Ct));

        // Nicht nur der erste: Wer entscheiden soll, muss alle kennen.
        Assert.Equal([missing, changed], refused.Documents);
        Assert.Contains($"{missing}", refused.Message);
        Assert.Contains($"{changed}", refused.Message);
        Assert.Empty(Directory.EnumerateFiles(host.Paths.Temp));

        var export = await host.Export.CreateAsync(new ExportRequest(), ArchiveTestHost.Reader, Ct, withoutMissingFiles: true);

        Assert.Equal(4, export.Documents);
        Assert.Equal([missing, changed], export.Missing);
        using var zip = ZipFile.OpenRead(export.Path);
        var files = zip.Entries.Select(e => e.FullName).Where(n => n.StartsWith("Belege/", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, files.Count);
        Assert.Contains(files, f => f.Contains($"{intact:000000}_", StringComparison.Ordinal));
        Assert.Contains(files, f => f.Contains($"{last:000000}_", StringComparison.Ordinal));
        Assert.Equal(2, Text(zip, "SHA256SUMS").Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        // Der Beleg selbst steht weiter in der Liste – mit dem Vermerk, dass seine Datei fehlt.
        var rows = Text(zip, "Belegliste.csv").Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(5, rows.Length);
        Assert.Equal(2, rows.Count(r => r.Contains(";" + ArchiveCsv.FileMissing + ";", StringComparison.Ordinal)));
        var readMe = Text(zip, "LIESMICH.txt");
        Assert.Contains($"Beleg {missing}", readMe);
        Assert.Contains($"Beleg {changed}", readMe);

        await using var db = host.CreateDb();
        var entry = await db.ArchiveJournal.SingleAsync(e => e.Action == ArchiveAction.Exported, Ct);
        Assert.Equal("alle Belege · 4 Belege · 2 Dateien fehlten oder waren verändert", JournalText.Details(entry));
    }

    [Fact]
    public async Task A_confirmed_loss_no_longer_stops_an_export()
    {
        using var host = new ArchiveTestHost();
        await host.ArchiveAsync(ArchiveSamples.PlainPdf("RE-1"), "eins.pdf");
        var lost = await host.ArchiveAsync(ArchiveSamples.PlainPdf("RE-2"), "zwei.pdf");
        await DamageAsync(host, lost);
        Assert.True((await host.Archive.ConfirmLossAsync(lost, "Platte defekt, keine Kopie", ArchiveTestHost.Admin, Ct)).Succeeded);

        var export = await host.Export.CreateAsync(new ExportRequest(), ArchiveTestHost.Reader, Ct);

        Assert.Equal([lost], export.Missing);
        using var zip = ZipFile.OpenRead(export.Path);
        // Die beschädigte Fassung kommt nicht mit hinein, der Grund schon.
        Assert.DoesNotContain(zip.Entries, e => e.FullName.Contains($"{lost:000000}_", StringComparison.Ordinal));
        Assert.Contains("Platte defekt, keine Kopie", Text(zip, "LIESMICH.txt"));
    }

    // ------------------------------------------------------------------ Verlust bestätigen

    [Fact]
    public async Task A_loss_is_confirmed_by_an_administrator_with_a_reason_and_only_if_the_file_is_really_gone()
    {
        using var host = new ArchiveTestHost();
        var id = await host.ArchiveAsync(ArchiveSamples.PlainPdf(), "eins.pdf");

        var intact = await host.Archive.ConfirmLossAsync(id, "Versehen", ArchiveTestHost.Admin, Ct);
        await LoseAsync(host, id);
        var accountant = await host.Archive.ConfirmLossAsync(id, "weg", ArchiveTestHost.Accountant, Ct);
        var withoutReason = await host.Archive.ConfirmLossAsync(id, "  ", ArchiveTestHost.Admin, Ct);
        var unknown = await host.Archive.ConfirmLossAsync(999, "weg", ArchiveTestHost.Admin, Ct);
        Assert.Null(await host.Archive.LossAsync(id, Ct));
        var confirmed = await host.Archive.ConfirmLossAsync(id, "Platte defekt", ArchiveTestHost.Admin, Ct);

        Assert.False(intact.Succeeded);
        Assert.Equal(ArchiveService.NotAllowed, Assert.Single(accountant.Errors));
        Assert.Equal("Bitte gib einen Grund an.", Assert.Single(withoutReason.Errors));
        Assert.Equal(ArchiveService.Gone, Assert.Single(unknown.Errors));
        Assert.True(confirmed.Succeeded, string.Join(", ", confirmed.Errors));
        var loss = (await host.Archive.LossAsync(id, Ct))!;
        Assert.Equal("Platte defekt", loss.Reason);
        Assert.Equal(ArchiveTestHost.Admin.Name, loss.Actor);

        // Zweimal bestätigen bringt keinen zweiten Eintrag.
        Assert.True((await host.Archive.ConfirmLossAsync(id, "noch einmal", ArchiveTestHost.Admin, Ct)).Succeeded);
        await using var db = host.CreateDb();
        Assert.Equal(1, await db.ArchiveJournal.CountAsync(e => e.Action == ArchiveAction.LossConfirmed, Ct));
        // Der Beleg bleibt, wie er ist – samt Frist und Angaben.
        Assert.False((await host.Archive.GetAsync(id, Ct))!.IsDisposed);
    }

    [Fact]
    public async Task A_confirmed_loss_is_a_note_for_the_check_until_the_file_turns_up_again()
    {
        using var host = new ArchiveTestHost();
        var pdf = ArchiveSamples.PlainPdf();
        var id = await host.ArchiveAsync(pdf, "eins.pdf");
        await LoseAsync(host, id);
        Assert.False((await host.Integrity.CheckAsync(Actor.System, Ct))!.Ok);
        Assert.True((await host.Archive.ConfirmLossAsync(id, "Platte defekt", ArchiveTestHost.Admin, Ct)).Succeeded);

        var known = (await host.Integrity.CheckAsync(Actor.System, Ct))!;
        Assert.True(known.Ok, string.Join(" | ", known.Problems.Select(p => p.Text)));
        Assert.Contains(known.Notes, n => n.StartsWith($"Beleg {id}: Die Datei ist verloren", StringComparison.Ordinal));

        // Die Datei taucht wieder auf: Ab jetzt gilt sie wieder – und ginge sie noch einmal verloren, wäre das ein neuer Fund.
        Assert.Equal(ArchiveOutcome.Restored, (await host.Archive.ArchiveAsync(new ArchiveUpload("eins.pdf", pdf), ArchiveTestHost.Accountant, Ct)).Outcome);
        Assert.Null(await host.Archive.LossAsync(id, Ct));
        var healed = (await host.Integrity.CheckAsync(Actor.System, Ct))!;
        Assert.True(healed.Ok);
        Assert.Empty(healed.Notes);
        await LoseAsync(host, id);
        Assert.False((await host.Integrity.CheckAsync(Actor.System, Ct))!.Ok);
    }

    // ------------------------------------------------------------------ Sicherung

    [Fact]
    public async Task A_confirmed_loss_does_not_make_every_backup_fail_and_the_restore_names_it()
    {
        using var host = new ArchiveTestHost();
        var intact = await host.ArchiveAsync(ArchiveSamples.PlainPdf("RE-1"), "eins.pdf");
        var lost = await host.ArchiveAsync(ArchiveSamples.PlainPdf("RE-2"), "zwei.pdf");
        await LoseAsync(host, lost);
        var target = await ConfigureBackupAsync(host);
        Assert.False((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
        host.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.True((await host.Archive.ConfirmLossAsync(lost, "Platte defekt", ArchiveTestHost.Admin, Ct)).Succeeded);

        var backup = await host.Backup.RunAsync(Actor.System, Ct);

        Assert.True(backup.Ok, backup.Summary);
        Assert.Equal("1 Beleg gesichert, nichts Neues · 1 bekannt verloren", backup.Summary);
        Assert.True(BackupLayout.States(target)[0].Stamp!.Complete);
        var rows = (await File.ReadAllTextAsync(Path.Combine(target, BackupLayout.ListFile), Ct)).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains($"archive/{(await host.Archive.GetAsync(intact, Ct))!.StoragePath}", rows[1]);
        Assert.Contains(";" + ArchiveCsv.FileMissing + ";", rows[2]);

        var restored = new DataPaths(Path.Combine(host.Folder, "neu"));
        var (ok, message) = ArchiveRestore.Run(target, restored);

        Assert.True(ok, message);
        Assert.Contains($"Beleg {lost}: Die Datei war schon vor dieser Sicherung verloren (bestätigt).", message);
        using var second = ArchiveTestHost.Open(restored.Root, host.Clock.Now);
        await DatabaseInitializer.InitializeAsync(second.Services, Ct);
        Assert.True((await second.Integrity.CheckAsync(Actor.System, Ct))!.Ok);
    }

    [Fact]
    public async Task A_lost_file_is_put_back_from_the_backup_folder()
    {
        using var host = new ArchiveTestHost();
        var pdf = ArchiveSamples.PlainPdf();
        var id = await host.ArchiveAsync(pdf, "eins.pdf");
        Assert.False(await host.Backup.HasCopyAsync(id, Ct));
        var target = await ConfigureBackupAsync(host);
        Assert.True((await host.Backup.RunAsync(Actor.System, Ct)).Ok);
        await LoseAsync(host, id);

        Assert.True(await host.Backup.HasCopyAsync(id, Ct));
        Assert.Equal(ArchiveService.NotAllowed, Assert.Single((await host.Backup.ReinsertAsync(id, ArchiveTestHost.Reader, Ct)).Errors));
        var result = await host.Backup.ReinsertAsync(id, ArchiveTestHost.Accountant, Ct);

        Assert.True(result.Succeeded, string.Join(", ", result.Errors));
        Assert.Equal(pdf, (await host.Archive.ReadAsync(id, Ct))!.Bytes);
        var restored = Assert.Single(await host.Archive.HistoryAsync(id, Ct), e => e.Action == ArchiveAction.FileRestored);
        Assert.Equal("aus dem Sicherungsordner", JournalText.Details(restored));

        // Auch die Kopie ist verdorben, bei gleicher Länge: Dann wird nichts eingesetzt – und das steht da.
        await LoseAsync(host, id);
        var copy = ArchiveStorage.Combine(Path.Combine(target, BackupLayout.ArchiveFolder), (await host.Archive.GetAsync(id, Ct))!.StoragePath);
        File.SetAttributes(copy, FileAttributes.Normal);
        await File.WriteAllBytesAsync(copy, new byte[pdf.Length], Ct);
        var refused = await host.Backup.ReinsertAsync(id, ArchiveTestHost.Accountant, Ct);
        Assert.False(refused.Succeeded);
        Assert.Contains("stimmt nicht", Assert.Single(refused.Errors));
        Assert.NotNull(await host.Archive.FileProblemAsync(id, Ct));

        // Eine Kopie mit anderer Länge kann es nicht sein: Dann wird sie gar nicht erst angeboten.
        await File.WriteAllTextAsync(copy, "verdorben", Ct);
        Assert.False(await host.Backup.HasCopyAsync(id, Ct));
    }

    [Fact]
    public async Task A_known_file_heals_its_document_even_if_it_could_not_be_archived_anew()
    {
        using var host = new ArchiveTestHost();
        var pdf = ArchiveSamples.PlainPdf();
        var id = await host.ArchiveAsync(pdf, "eins.pdf");
        await LoseAsync(host, id);

        // Unter einem Namen, den der Eingang sonst ablehnt: Der Inhalt ist nachweislich der des Belegs – mehr braucht es nicht.
        var result = await host.Archive.ArchiveAsync(new ArchiveUpload("eins.exe", pdf), ArchiveTestHost.Accountant, Ct);

        Assert.Equal(ArchiveOutcome.Restored, result.Outcome);
        Assert.Equal(id, result.DocumentId);
        Assert.Null(await host.Archive.FileProblemAsync(id, Ct));
    }

    // ------------------------------------------------------------------ Kontrolle über einer kaputten Datenbank

    [Fact]
    public async Task A_database_that_cannot_be_read_ends_the_check_with_a_finding()
    {
        using var host = new ArchiveTestHost();
        await host.ArchiveAsync(ArchiveSamples.PlainPdf(), "eins.pdf");
        foreach (var guard in ArchiveGuards.All)
        {
            host.ExecuteRaw($"DROP TRIGGER {guard.Name}");
        }

        // Steht für jeden Lesefehler der Datenbank – etwa eine beschädigte Seite der Datei.
        host.ExecuteRaw("ALTER TABLE ArchiveDocuments RENAME COLUMN Note TO Notiz");
        var report = (await host.Integrity.CheckAsync(Actor.System, Ct))!;

        Assert.False(report.Ok);
        Assert.Contains(report.Problems, p => p.Text.StartsWith("Die Belege lassen sich", StringComparison.Ordinal));
        Assert.False((await host.Settings.GetAsync(Ct)).LastIntegrityOk);
    }

    [Fact]
    public async Task A_journal_that_cannot_be_read_is_shown_even_though_nothing_can_be_logged_any_more()
    {
        using var host = new ArchiveTestHost();
        await host.ArchiveAsync(ArchiveSamples.PlainPdf(), "eins.pdf");
        foreach (var guard in ArchiveGuards.All)
        {
            host.ExecuteRaw($"DROP TRIGGER {guard.Name}");
        }

        host.ExecuteRaw("ALTER TABLE ArchiveJournal RENAME COLUMN PreviousHash TO Vorgaenger");
        var report = (await host.Integrity.CheckAsync(ArchiveTestHost.Accountant, Ct))!;

        Assert.False(report.Ok);
        Assert.Contains(report.Problems, p => p.Text.StartsWith("Das Protokoll lässt sich", StringComparison.Ordinal));
        Assert.Contains(report.Problems, p => p.Text.Contains("nicht festhalten", StringComparison.Ordinal));
    }
}
