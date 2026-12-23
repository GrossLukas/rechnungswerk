using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;
using RechnungsWerk.Web.Services;

namespace RechnungsWerk.Tests.Archive;

/// <summary>Vorhandene Rechnungen aus einem Ordner übernehmen – der Anfang für alle, die schon einen Bestand haben.</summary>
public sealed class ArchiveImportTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_folder_with_subfolders_is_counted_first_and_then_taken_over_without_touching_the_files()
    {
        using var host = new ArchiveTestHost();
        var folder = CreateStock(host);

        var (preview, problem) = await host.Import.ScanAsync(folder, ArchiveTestHost.Admin, Ct);

        Assert.Null(problem);
        Assert.Equal(4, preview!.Files);
        Assert.Equal(1, preview.Count(ImportSkipReason.OtherFormat));
        Assert.Equal(1, preview.Count(ImportSkipReason.Empty));
        Assert.Equal(0, preview.Count(ImportSkipReason.TooLarge));
        await using (var before = host.CreateDb())
        {
            // Zählen ändert nichts.
            Assert.Equal(0, await before.ArchiveDocuments.CountAsync(Ct));
        }

        var started = await host.Import.StartAsync(folder, ArchiveDirection.Incoming, ArchiveTestHost.Password, ArchiveTestHost.Admin, Ct);
        Assert.True(started.Succeeded, string.Join(" ", started.Errors));
        await host.Import.Completion.WaitAsync(Ct);

        var progress = host.Import.Progress;
        Assert.Equal(ImportState.Finished, progress.State);
        Assert.Equal((4, 4, 0, 0), (progress.Done, progress.Archived, progress.Duplicates, progress.Rejected));

        await using var db = host.CreateDb();
        var documents = await db.ArchiveDocuments.AsNoTracking().OrderBy(d => d.Id).ToListAsync(Ct);
        Assert.Equal(4, documents.Count);
        Assert.All(documents, d => Assert.Equal(ArchiveSource.Import, d.Source));
        Assert.All(documents, d => Assert.Equal(ArchiveTestHost.Admin.Name, d.ArchivedBy));

        // Der Unterordner bleibt als Herkunft erhalten – dort steckt oft das Jahr oder der Lieferant – und ist durchsuchbar.
        var scan = documents.Single(d => d.Kind == ArchiveFileKind.Png);
        Assert.Equal(Path.Combine("2024", "Müller GmbH", "scan.png"), scan.SourceDetail);
        Assert.Equal("scan.png", scan.OriginalFileName);
        Assert.Equal(1, (await host.Archive.ListAsync(new ArchiveQuery("Müller"), Ct)).Total);

        // E-Rechnungen bringen ihre Angaben mit.
        var invoice = documents.Single(d => d.Kind == ArchiveFileKind.EInvoiceXml);
        Assert.True(invoice.FactsFromFile);
        Assert.Equal("RE-2025-0007", invoice.InvoiceNumber);

        // Der Bestand ist längst erledigt: Er füllt weder „Angaben fehlen“ noch „Nicht gebucht“, steht aber unter „Alle“.
        Assert.All(documents, d => Assert.True(d.IsStock));
        Assert.DoesNotContain(documents, d => d.LacksDetails);
        var counts = await host.Archive.CountAsync(Ct);
        Assert.Equal((4, 0, 0), (counts.Total, counts.LacksDetails, counts.Open));
        // Ein neuer Beleg von heute zählt daneben ganz normal.
        await host.ArchiveAsync(ArchiveSamples.PlainPdf("RE-HEUTE"));
        counts = await host.Archive.CountAsync(Ct);
        Assert.Equal((5, 1, 1), (counts.Total, counts.LacksDetails, counts.Open));

        // Die Dateien liegen unverändert an ihrem Ort.
        Assert.True(File.Exists(Path.Combine(folder, "2024", "Müller GmbH", "scan.png")));
        Assert.True(File.Exists(Path.Combine(folder, "notiz.docx")));

        // Im Protokoll: einer für den Beginn, je Beleg ein Eintrag, am Ende einer für den Lauf.
        var journal = await db.ArchiveJournal.AsNoTracking().OrderBy(e => e.Sequence).ToListAsync(Ct);
        Assert.Equal(ArchiveAction.ImportStarted, journal[0].Action);
        Assert.Contains("4 Dateien", JournalText.Details(journal[0]));
        Assert.Equal(5, journal.Count(e => e.Action == ArchiveAction.DocumentArchived));
        var summary = journal.Single(e => e.Action == ArchiveAction.ImportFinished);
        Assert.Equal(ArchiveAction.ImportFinished, summary.Action);
        Assert.Contains("4 archiviert", JournalText.Details(summary));
        Assert.Contains("2 übergangen", JournalText.Details(summary));
        Assert.Null(await host.Import.LastUnfinishedAsync(Ct));
        Assert.True(JournalText.IsAdministrative(summary.Action));
        Assert.True((await host.Integrity.CheckAsync(ArchiveTestHost.Admin, Ct))!.Ok);
    }

    /// <summary>Wer schon lange Rechnungen schreibt, hat sie als einfaches PDF; ihre Richtung steht nirgends. E-Rechnungen sagen es selbst.</summary>
    [Fact]
    public async Task Plain_receipts_get_the_direction_the_administrator_chose()
    {
        using var host = new ArchiveTestHost();
        var folder = CreateStock(host);

        Assert.True((await host.Import.StartAsync(folder, ArchiveDirection.Outgoing, ArchiveTestHost.Password, ArchiveTestHost.Admin, Ct)).Succeeded);
        await host.Import.Completion.WaitAsync(Ct);

        await using var db = host.CreateDb();
        var documents = await db.ArchiveDocuments.AsNoTracking().ToListAsync(Ct);
        Assert.Equal((3, 1), (documents.Count(d => d.Direction == ArchiveDirection.Outgoing), documents.Count(d => d.Direction == ArchiveDirection.Incoming)));
        Assert.True(documents.Single(d => d.Direction == ArchiveDirection.Incoming).FactsFromFile);
        Assert.Contains("Ausgang", JournalText.Details(await db.ArchiveJournal.AsNoTracking().SingleAsync(e => e.Action == ArchiveAction.ImportStarted, Ct)));
    }

    /// <summary>Was übernommen ist, bleibt. Eine falsch gewählte Richtung muss sich trotzdem berichtigen lassen, ohne Tausende Belege einzeln zu öffnen.</summary>
    [Fact]
    public async Task Running_it_again_with_the_other_direction_corrects_the_first_run()
    {
        using var host = new ArchiveTestHost();
        var folder = CreateStock(host);
        Assert.True((await host.Import.StartAsync(folder, ArchiveDirection.Incoming, ArchiveTestHost.Password, ArchiveTestHost.Admin, Ct)).Succeeded);
        await host.Import.Completion.WaitAsync(Ct);
        host.Import.Dismiss(ArchiveTestHost.Admin);
        // Einen Beleg hat schon jemand angesehen und zweimal umgestellt; einer war irrtümlich dabei.
        var (seen, voided) = (await IdAsync(host, ArchiveFileKind.Png), await IdAsync(host, ArchiveFileKind.Jpeg));
        await SetDirectionAsync(host, seen, ArchiveDirection.Outgoing);
        await SetDirectionAsync(host, seen, ArchiveDirection.Incoming);
        Assert.True((await host.Archive.SetVoidedAsync(voided, true, "Urlaubsfoto", ArchiveTestHost.Accountant, Ct)).Succeeded);

        Assert.True((await host.Import.StartAsync(folder, ArchiveDirection.Outgoing, ArchiveTestHost.Password, ArchiveTestHost.Admin, Ct)).Succeeded);
        await host.Import.Completion.WaitAsync(Ct);

        Assert.Equal((0, 4, 1), (host.Import.Progress.Archived, host.Import.Progress.Duplicates, host.Import.Progress.Redirected));
        await using var db = host.CreateDb();
        var changed = await db.ArchiveDocuments.AsNoTracking().SingleAsync(d => d.Direction == ArchiveDirection.Outgoing, Ct);
        Assert.Equal("alt.pdf", changed.OriginalFileName);
        var entry = await db.ArchiveJournal.AsNoTracking().SingleAsync(e => e.DocumentId == changed.Id && e.Action == ArchiveAction.DetailsChanged, Ct);
        Assert.Contains("Eingang → Ausgang", JournalText.Details(entry));
        Assert.Contains("1 umgestellt", JournalText.Details(await db.ArchiveJournal.AsNoTracking().OrderByDescending(e => e.Sequence).FirstAsync(Ct)));
        Assert.True((await host.Integrity.CheckAsync(ArchiveTestHost.Admin, Ct))!.Ok);
    }

    [Fact]
    public async Task Running_it_again_adds_only_what_is_new()
    {
        using var host = new ArchiveTestHost();
        var folder = CreateStock(host);
        Assert.True((await host.Import.StartAsync(folder, ArchiveDirection.Incoming, ArchiveTestHost.Password, ArchiveTestHost.Admin, Ct)).Succeeded);
        await host.Import.Completion.WaitAsync(Ct);
        host.Import.Dismiss(ArchiveTestHost.Admin);
        await File.WriteAllBytesAsync(Path.Combine(folder, "2025", "neu.pdf"), ArchiveSamples.PlainPdf("RE-NEU-1"), Ct);

        Assert.True((await host.Import.StartAsync(folder, ArchiveDirection.Incoming, ArchiveTestHost.Password, ArchiveTestHost.Admin, Ct)).Succeeded);
        await host.Import.Completion.WaitAsync(Ct);

        var progress = host.Import.Progress;
        Assert.Equal((5, 1, 4), (progress.Done, progress.Archived, progress.Duplicates));
        await using var db = host.CreateDb();
        Assert.Equal(5, await db.ArchiveDocuments.CountAsync(Ct));
    }

    [Fact]
    public async Task A_file_that_only_looks_like_a_receipt_is_listed_and_does_not_stop_the_rest()
    {
        using var host = new ArchiveTestHost();
        var folder = CreateStock(host);
        await File.WriteAllTextAsync(Path.Combine(folder, "2025", "kein-pdf.pdf"), "nur Text", Ct);

        Assert.True((await host.Import.StartAsync(folder, ArchiveDirection.Incoming, ArchiveTestHost.Password, ArchiveTestHost.Admin, Ct)).Succeeded);
        await host.Import.Completion.WaitAsync(Ct);

        var progress = host.Import.Progress;
        Assert.Equal(ImportState.Finished, progress.State);
        Assert.Equal((5, 4, 1), (progress.Done, progress.Archived, progress.Rejected));
        var rejection = Assert.Single(progress.Rejections);
        Assert.Equal(Path.Combine("2025", "kein-pdf.pdf"), rejection.File);
        Assert.Equal("Der Inhalt passt nicht zur Endung .pdf. Die Datei ist vermutlich beschädigt.", rejection.Text);
    }

    [Fact]
    public async Task Only_an_administrator_with_the_right_password_can_start_it()
    {
        using var host = new ArchiveTestHost();
        var folder = CreateStock(host);

        Assert.NotNull((await host.Import.ScanAsync(folder, ArchiveTestHost.Accountant, Ct)).Problem);
        var asAccountant = await host.Import.StartAsync(folder, ArchiveDirection.Incoming, ArchiveTestHost.Password, ArchiveTestHost.Accountant, Ct);
        var withoutPassword = await host.Import.StartAsync(folder, ArchiveDirection.Incoming, null, ArchiveTestHost.Admin, Ct);
        var wrongPassword = await host.Import.StartAsync(folder, ArchiveDirection.Incoming, "falsch", ArchiveTestHost.Admin, Ct);

        Assert.False(asAccountant.Succeeded);
        Assert.Equal(ArchiveImportService.PasswordNeeded, withoutPassword.ErrorFor("password"));
        Assert.Equal(ArchiveImportService.PasswordWrong, wrongPassword.ErrorFor("password"));
        Assert.Equal(ImportState.Idle, host.Import.Progress.State);
        await using var db = host.CreateDb();
        Assert.Equal(0, await db.ArchiveDocuments.CountAsync(Ct));
        Assert.Equal(0, await db.ArchiveJournal.CountAsync(Ct));
    }

    [Fact]
    public async Task Folders_that_cannot_be_a_stock_of_invoices_are_refused()
    {
        using var host = new ArchiveTestHost();
        var empty = Directory.CreateDirectory(Path.Combine(host.Folder, "leer")).FullName;
        var root = Path.GetPathRoot(host.Folder)!;

        async Task<string?> ProblemAsync(string folder) => (await host.Import.ScanAsync(folder, ArchiveTestHost.Admin, Ct)).Problem;
        Assert.NotNull(await ProblemAsync("rechnungen"));
        Assert.NotNull(await ProblemAsync(Path.Combine(host.Folder, "gibt-es-nicht")));
        Assert.Contains("Laufwerk", await ProblemAsync(root));
        Assert.Contains("Datenordner", await ProblemAsync(host.Paths.Root));
        Assert.Contains("Datenordner", await ProblemAsync(host.Folder));

        // „Als Pfad kopieren“ im Explorer liefert den Ordner in Anführungszeichen.
        // Ein leerer Ordner lässt sich zählen, aber nicht übernehmen.
        Assert.Equal(0, (await host.Import.ScanAsync($"\"{empty}\"", ArchiveTestHost.Admin, Ct)).Preview!.Files);
        Assert.Equal(ArchiveImportService.NothingToDo, (await host.Import.StartAsync(empty, ArchiveDirection.Incoming, ArchiveTestHost.Password, ArchiveTestHost.Admin, Ct)).ErrorFor("folder"));
    }

    [Fact]
    public async Task A_backup_of_the_archive_inside_the_folder_is_left_out()
    {
        using var host = new ArchiveTestHost();
        var folder = CreateStock(host);
        var backup = Directory.CreateDirectory(Path.Combine(folder, "sicherung")).FullName;
        await File.WriteAllTextAsync(Path.Combine(backup, BackupLayout.MarkerFile), "{}", Ct);
        await File.WriteAllBytesAsync(Path.Combine(backup, "kopie.pdf"), ArchiveSamples.PlainPdf("RE-SICHERUNG"), Ct);

        var preview = (await host.Import.ScanAsync(folder, ArchiveTestHost.Admin, Ct)).Preview!;
        Assert.Equal(4, preview.Files);
        Assert.Equal(new ImportSkip("sicherung", ImportSkipReason.Backup, IsFolder: true), Assert.Single(preview.Skipped, s => s.IsFolder));
    }

    [Fact]
    public async Task Everything_left_out_is_named_with_its_reason()
    {
        using var host = new ArchiveTestHost();
        var folder = CreateStock(host);
        var hidden = Directory.CreateDirectory(Path.Combine(folder, ".alt")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(hidden, "drin.pdf"), ArchiveSamples.PlainPdf("RE-VERSTECKT"), Ct);
        await File.WriteAllBytesAsync(Path.Combine(folder, ".entwurf.pdf"), ArchiveSamples.PlainPdf("RE-ENTWURF"), Ct);
        await File.WriteAllBytesAsync(Path.Combine(folder, "._foto.JPG"), [0x00, 0x05, 0x16, 0x07], Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "Thumbs.db"), "Windows", Ct);
        if (OperatingSystem.IsWindows())
        {
            // Unter Linux und macOS genügt der Punkt am Anfang.
            foreach (var path in new[] { hidden, Path.Combine(folder, ".entwurf.pdf"), Path.Combine(folder, "Thumbs.db") })
            {
                File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.Hidden);
            }
        }

        await using (var large = File.Create(Path.Combine(folder, "2025", "riesig.tif")))
        {
            large.SetLength(ArchiveFileInspector.MaxFileBytes + 1L);
        }

        Directory.CreateSymbolicLink(Path.Combine(folder, "im-kreis"), folder);

        var preview = (await host.Import.ScanAsync(folder, ArchiveTestHost.Admin, Ct)).Preview!;

        Assert.Equal(4, preview.Files);
        ImportSkip[] expected =
        [
            new(Path.Combine("2025", "riesig.tif"), ImportSkipReason.TooLarge),
            new("im-kreis", ImportSkipReason.Link, IsFolder: true),
            new(".alt", ImportSkipReason.Hidden, IsFolder: true),
            new(".entwurf.pdf", ImportSkipReason.Hidden),
            new(Path.Combine("2025", "leer.pdf"), ImportSkipReason.Empty),
            new("._foto.JPG", ImportSkipReason.MacHelper),
            new("notiz.docx", ImportSkipReason.OtherFormat),
        ];
        // „Thumbs.db“ ist unter Windows versteckt und zählt nicht; unter Linux ist es einfach ein anderes Format.
        Assert.Equal(expected, preview.Skipped.Where(s => s.Path != "Thumbs.db"));
        Assert.Equal(OperatingSystem.IsWindows() ? 7 : 8, preview.SkippedCount);

        // Dieselbe Liste als Tabelle zum Aufheben.
        var table = ArchiveImportService.SkippedCsv(preview);
        Assert.Contains("versteckter Ordner", table);
        Assert.Contains("notiz.docx;ausgelassen;anderes Format;", table);
    }

    [Fact]
    public async Task A_subfolder_that_cannot_be_read_is_named_and_the_chosen_folder_itself_is_refused()
    {
        using var host = new ArchiveTestHost();
        var folder = CreateStock(host);
        var normal = host.Import.ListFolder;
        host.Import.ListFolder = path => path.EndsWith("Müller GmbH", StringComparison.Ordinal) ? throw new UnauthorizedAccessException() : normal(path);

        var preview = (await host.Import.ScanAsync(folder, ArchiveTestHost.Admin, Ct)).Preview!;

        Assert.Equal(3, preview.Files);
        Assert.Equal(new ImportSkip(Path.Combine("2024", "Müller GmbH"), ImportSkipReason.Unreadable, IsFolder: true), preview.Skipped[0]);

        host.Import.ListFolder = _ => throw new UnauthorizedAccessException();
        Assert.Equal(ArchiveImportService.FolderUnreadable, (await host.Import.ScanAsync(folder, ArchiveTestHost.Admin, Ct)).Problem);
    }

    [Fact]
    public async Task A_single_file_that_fails_is_listed_and_the_rest_goes_on()
    {
        using var host = new ArchiveTestHost();
        var folder = CreateStock(host);
        var pdf = ArchiveSamples.PlainPdf("RE-2024-0001");
        // An der Stelle, an die genau diese Datei gehört, liegt ein Ordner: Ihr Ablegen scheitert, das der anderen nicht.
        Directory.CreateDirectory(host.Storage.FullPath(ArchiveStorage.RelativePath(2026, ArchiveHash.Sha256Hex(pdf), ArchiveFileKind.Pdf)));

        Assert.True((await host.Import.StartAsync(folder, ArchiveDirection.Incoming, ArchiveTestHost.Password, ArchiveTestHost.Admin, Ct)).Succeeded);
        await host.Import.Completion.WaitAsync(Ct);

        var progress = host.Import.Progress;
        Assert.Equal((ImportState.Finished, 4, 3, 1), (progress.State, progress.Done, progress.Archived, progress.Rejected));
        Assert.Equal(new ImportNote(Path.Combine("2024", "alt.pdf"), ArchiveImportService.NotArchived), Assert.Single(progress.Rejections));
    }

    [Fact]
    public async Task When_the_archive_takes_nothing_the_run_stops_instead_of_refusing_every_file()
    {
        using var host = new ArchiveTestHost();
        var folder = Directory.CreateDirectory(Path.Combine(host.Folder, "bestand")).FullName;
        for (var i = 0; i < 12; i++)
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, $"scan-{i:00}.png"), ArchiveSamples.Png((byte)i), Ct);
        }

        await File.WriteAllTextAsync(host.Paths.Archive, "kein Ordner", Ct);
        Assert.True((await host.Import.StartAsync(folder, ArchiveDirection.Outgoing, ArchiveTestHost.Password, ArchiveTestHost.Admin, Ct)).Succeeded);
        await host.Import.Completion.WaitAsync(Ct);

        var progress = host.Import.Progress;
        Assert.Equal((ImportState.Failed, ArchiveImportService.MaxFailuresInARow, 0), (progress.State, progress.Done, progress.Archived));
        Assert.Equal(ArchiveImportService.ArchiveBlocked, progress.Error);
        var unfinished = await host.Import.LastUnfinishedAsync(Ct);
        Assert.Equal((folder, ArchiveDirection.Outgoing), (unfinished!.Folder, unfinished.Direction));

        // Ursache behoben: Der nächste Lauf holt alles nach.
        File.Delete(host.Paths.Archive);
        Assert.True((await host.Import.StartAsync(folder, ArchiveDirection.Incoming, ArchiveTestHost.Password, ArchiveTestHost.Admin, Ct)).Succeeded);
        await host.Import.Completion.WaitAsync(Ct);
        Assert.Equal((ImportState.Finished, 12), (host.Import.Progress.State, host.Import.Progress.Archived));
        Assert.Null(await host.Import.LastUnfinishedAsync(Ct));
    }

    [Fact]
    public async Task Little_space_is_a_warning_first_and_stops_the_run_only_when_it_runs_out()
    {
        using var host = new ArchiveTestHost();
        var folder = CreateStock(host);
        // Reicht für die Reserve, aber nicht für alles, was im Ordner liegt.
        host.Paths.MeasuredFreeBytes = () => DataPaths.ReserveBytes + 100;

        var preview = (await host.Import.ScanAsync(folder, ArchiveTestHost.Admin, Ct)).Preview!;
        Assert.True(preview.MayNotFit);
        Assert.True((await host.Import.StartAsync(folder, ArchiveDirection.Incoming, ArchiveTestHost.Password, ArchiveTestHost.Admin, Ct)).Succeeded);
        await host.Import.Completion.WaitAsync(Ct);

        var stopped = host.Import.Progress;
        Assert.Equal((ImportState.Failed, ArchiveService.DiskFull, 0), (stopped.State, stopped.Error, stopped.Rejected));

        // Unter der Reserve beginnt gar nichts.
        host.Paths.MeasuredFreeBytes = () => DataPaths.ReserveBytes - 1;
        Assert.Contains(ArchiveService.DiskFull, (await host.Import.StartAsync(folder, ArchiveDirection.Incoming, ArchiveTestHost.Password, ArchiveTestHost.Admin, Ct)).GeneralErrors);

        host.Paths.MeasuredFreeBytes = null;
        Assert.True((await host.Import.StartAsync(folder, ArchiveDirection.Incoming, ArchiveTestHost.Password, ArchiveTestHost.Admin, Ct)).Succeeded);
        await host.Import.Completion.WaitAsync(Ct);
        await using var db = host.CreateDb();
        Assert.Equal(4, await db.ArchiveDocuments.CountAsync(Ct));
    }

    [Fact]
    public async Task What_needs_a_look_is_listed_with_its_document()
    {
        using var host = new ArchiveTestHost();
        var folder = Directory.CreateDirectory(Path.Combine(host.Folder, "bestand")).FullName;
        var known = ArchiveSamples.PlainPdf("RE-IRRTUM");
        var voided = await host.ArchiveAsync(known);
        Assert.True((await host.Archive.SetVoidedAsync(voided, true, "falscher Ordner", ArchiveTestHost.Accountant, Ct)).Succeeded);
        await File.WriteAllBytesAsync(Path.Combine(folder, "a-irrtum.pdf"), known, Ct);
        var whole = ArchiveSamples.PlainPdf("RE-TORSO");
        await File.WriteAllBytesAsync(Path.Combine(folder, "b-torso.pdf"), whole.AsMemory(0, whole.Length - 300), Ct);
        await File.WriteAllBytesAsync(Path.Combine(folder, "c-gut.pdf"), ArchiveSamples.PlainPdf("RE-GUT"), Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "d-bestellung.xml"), "<Bestellung><Nr>7</Nr></Bestellung>", Ct);

        Assert.True((await host.Import.StartAsync(folder, ArchiveDirection.Incoming, ArchiveTestHost.Password, ArchiveTestHost.Admin, Ct)).Succeeded);
        await host.Import.Completion.WaitAsync(Ct);

        var progress = host.Import.Progress;
        Assert.Equal((3, 1, 0), (progress.Archived, progress.Duplicates, progress.Rejected));
        Assert.Equal(["a-irrtum.pdf", "b-torso.pdf", "d-bestellung.xml"], progress.Remarks.Select(r => r.File));
        Assert.Equal(voided, progress.Remarks[0].DocumentId);
        Assert.Contains("irrtümlich", progress.Remarks[0].Text);
        Assert.Contains("unvollständig", progress.Remarks[1].Text);
        Assert.Contains($"a-irrtum.pdf;bitte ansehen;\"liegt schon im Archiv, dort als irrtümlich markiert\";{voided}".Replace("\"", "", StringComparison.Ordinal),
            host.Import.ReportCsv(ArchiveTestHost.Admin).Replace("\"", "", StringComparison.Ordinal));
        Assert.Empty(host.Import.ReportCsv(ArchiveTestHost.Accountant));

        // Auch das Protokoll sagt es – der Beleg lässt sich ja nicht mehr löschen.
        await using var db = host.CreateDb();
        var entry = await db.ArchiveJournal.AsNoTracking().SingleAsync(e => e.DocumentId == progress.Remarks[1].DocumentId, Ct);
        Assert.Contains("sah unvollständig aus", JournalText.Details(entry));
    }

    [Fact]
    public async Task A_run_cut_off_by_a_crash_gets_its_end_at_the_next_start()
    {
        using var host = new ArchiveTestHost();
        // So steht es im Protokoll, wenn das Programm mittendrin beendet wurde.
        await host.Ledger.AppendAsync(ArchiveTestHost.Admin, ArchiveAction.ImportStarted, new { folder = @"D:\Belege", files = 900, skipped = 0 }, Ct);
        await host.Archive.ArchiveAsync(new ArchiveUpload("alt.pdf", ArchiveSamples.PlainPdf("RE-1"), ArchiveSource.Import, "alt.pdf"), ArchiveTestHost.Admin, Ct);
        await host.ArchiveAsync(ArchiveSamples.PlainPdf("RE-HEUTE"));

        await host.Import.CloseInterruptedAsync(Ct);
        await host.Import.CloseInterruptedAsync(Ct);

        await using var db = host.CreateDb();
        var end = Assert.Single(await db.ArchiveJournal.AsNoTracking().Where(e => e.Action == ArchiveAction.ImportFinished).ToListAsync(Ct));
        Assert.Contains("1 archiviert", JournalText.Details(end));
        Assert.Contains("nicht zu Ende gelaufen", JournalText.Details(end));
        Assert.Equal(@"D:\Belege", (await host.Import.LastUnfinishedAsync(Ct))!.Folder);
    }

    [Fact]
    public async Task A_file_that_ended_the_program_twice_is_left_out_the_third_time()
    {
        using var host = new ArchiveTestHost();
        var folder = CreateStock(host);
        var info = new FileInfo(Path.Combine(folder, "2024", "alt.pdf"));
        await File.WriteAllTextAsync(host.Import.MarkerFile,
            System.Text.Json.JsonSerializer.Serialize(new ReadingInWork(info.FullName, info.Length, info.LastWriteTimeUtc, 2), JournalWriter.Json), Ct);

        Assert.True((await host.Import.StartAsync(folder, ArchiveDirection.Incoming, ArchiveTestHost.Password, ArchiveTestHost.Admin, Ct)).Succeeded);
        await host.Import.Completion.WaitAsync(Ct);

        var progress = host.Import.Progress;
        Assert.Equal((ImportState.Finished, 3), (progress.State, progress.Archived));
        Assert.Equal(ArchiveImportService.EndedTheProgram, Assert.Single(progress.Rejections).Text);
        Assert.False(File.Exists(host.Import.MarkerFile));
    }

    [Fact]
    public async Task Stopping_keeps_what_is_archived_and_the_next_run_continues()
    {
        using var host = new ArchiveTestHost();
        var folder = Directory.CreateDirectory(Path.Combine(host.Folder, "bestand")).FullName;
        for (var i = 0; i < 40; i++)
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, $"scan-{i:00}.png"), ArchiveSamples.Png((byte)i), Ct);
        }

        Assert.True((await host.Import.StartAsync(folder, ArchiveDirection.Incoming, ArchiveTestHost.Password, ArchiveTestHost.Admin, Ct)).Succeeded);
        // Ein zweiter Lauf daneben wird abgelehnt.
        var second = await host.Import.StartAsync(folder, ArchiveDirection.Incoming, ArchiveTestHost.Password, ArchiveTestHost.Admin, Ct);
        host.Import.Stop(ArchiveTestHost.Accountant);
        Assert.NotEqual(ImportState.Idle, host.Import.Progress.State);
        host.Import.Stop(ArchiveTestHost.Admin);
        await host.Import.Completion.WaitAsync(Ct);

        var stopped = host.Import.Progress;
        if (stopped.State == ImportState.Stopped)
        {
            // Auf einem schnellen Rechner kann der Lauf schon fertig sein, bevor „Anhalten“ ankommt – dann gilt nur der Rest.
            Assert.True(stopped.Done < 40);
            Assert.False(second.Succeeded);
            await using var db = host.CreateDb();
            Assert.Equal(stopped.Archived, await db.ArchiveDocuments.CountAsync(Ct));
        }

        host.Import.Dismiss(ArchiveTestHost.Admin);
        Assert.True((await host.Import.StartAsync(folder, ArchiveDirection.Incoming, ArchiveTestHost.Password, ArchiveTestHost.Admin, Ct)).Succeeded);
        await host.Import.Completion.WaitAsync(Ct);

        Assert.Equal(ImportState.Finished, host.Import.Progress.State);
        await using var after = host.CreateDb();
        Assert.Equal(40, await after.ArchiveDocuments.CountAsync(Ct));
    }

    private static async Task<int> IdAsync(ArchiveTestHost host, ArchiveFileKind kind)
    {
        await using var db = host.CreateDb();
        return await db.ArchiveDocuments.Where(d => d.Kind == kind).Select(d => d.Id).SingleAsync(Ct);
    }

    private static async Task SetDirectionAsync(ArchiveTestHost host, int id, ArchiveDirection direction)
    {
        var form = ArchiveDetailsForm.From((await host.Archive.GetAsync(id, Ct))!);
        form.Direction = direction;
        Assert.True((await host.Archive.UpdateDetailsAsync(id, form, loaded: null, ArchiveTestHost.Accountant, Ct)).Succeeded);
    }

    /// <summary>Ein Bestand, wie er in der Praxis aussieht: Unterordner nach Jahr und Lieferant, dazwischen anderes.</summary>
    private static string CreateStock(ArchiveTestHost host)
    {
        var folder = Directory.CreateDirectory(Path.Combine(host.Folder, "bestand")).FullName;
        Directory.CreateDirectory(Path.Combine(folder, "2024", "Müller GmbH"));
        Directory.CreateDirectory(Path.Combine(folder, "2025"));
        File.WriteAllBytes(Path.Combine(folder, "2024", "Müller GmbH", "scan.png"), ArchiveSamples.Png(0x44));
        File.WriteAllBytes(Path.Combine(folder, "2024", "alt.pdf"), ArchiveSamples.PlainPdf("RE-2024-0001"));
        File.WriteAllBytes(Path.Combine(folder, "2025", "rechnung.xml"), ArchiveSamples.XRechnung("RE-2025-0007", EInvoiceFormat.XRechnungUbl));
        File.WriteAllBytes(Path.Combine(folder, "foto.JPG"), ArchiveSamples.Jpeg(0x55));
        File.WriteAllText(Path.Combine(folder, "notiz.docx"), "kein Beleg");
        File.WriteAllBytes(Path.Combine(folder, "2025", "leer.pdf"), []);
        return folder;
    }
}
