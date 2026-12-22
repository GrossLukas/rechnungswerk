using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Web.Data;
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

        var (preview, problem) = host.Import.Scan(folder, ArchiveTestHost.Admin);

        Assert.Null(problem);
        Assert.Equal(4, preview!.Files);
        Assert.Equal(1, preview.OtherFormat);
        Assert.Equal(1, preview.Empty);
        Assert.Equal(0, preview.TooLarge);
        await using (var before = host.CreateDb())
        {
            // Zählen ändert nichts.
            Assert.Equal(0, await before.ArchiveDocuments.CountAsync(Ct));
        }

        var started = await host.Import.StartAsync(folder, ArchiveTestHost.Password, ArchiveTestHost.Admin, Ct);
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

        // Im Protokoll: je Beleg ein Eintrag, am Ende einer für den Lauf.
        var journal = await db.ArchiveJournal.AsNoTracking().OrderBy(e => e.Sequence).ToListAsync(Ct);
        Assert.Equal(5, journal.Count(e => e.Action == ArchiveAction.DocumentArchived));
        var summary = journal.Single(e => e.Action == ArchiveAction.ImportFinished);
        Assert.Equal(ArchiveAction.ImportFinished, summary.Action);
        Assert.Contains("4 archiviert", JournalText.Details(summary));
        Assert.True(JournalText.IsAdministrative(summary.Action));
        Assert.True((await host.Integrity.CheckAsync(ArchiveTestHost.Admin, Ct))!.Ok);
    }

    [Fact]
    public async Task Running_it_again_adds_only_what_is_new()
    {
        using var host = new ArchiveTestHost();
        var folder = CreateStock(host);
        Assert.True((await host.Import.StartAsync(folder, ArchiveTestHost.Password, ArchiveTestHost.Admin, Ct)).Succeeded);
        await host.Import.Completion.WaitAsync(Ct);
        host.Import.Dismiss(ArchiveTestHost.Admin);
        await File.WriteAllBytesAsync(Path.Combine(folder, "2025", "neu.pdf"), ArchiveSamples.PlainPdf("RE-NEU-1"), Ct);

        Assert.True((await host.Import.StartAsync(folder, ArchiveTestHost.Password, ArchiveTestHost.Admin, Ct)).Succeeded);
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

        Assert.True((await host.Import.StartAsync(folder, ArchiveTestHost.Password, ArchiveTestHost.Admin, Ct)).Succeeded);
        await host.Import.Completion.WaitAsync(Ct);

        var progress = host.Import.Progress;
        Assert.Equal(ImportState.Finished, progress.State);
        Assert.Equal((5, 4, 1), (progress.Done, progress.Archived, progress.Rejected));
        var rejection = Assert.Single(progress.Rejections);
        Assert.Equal(Path.Combine("2025", "kein-pdf.pdf"), rejection.File);
        Assert.Equal("Der Inhalt passt nicht zur Endung .pdf. Die Datei ist vermutlich beschädigt.", rejection.Reason);
    }

    [Fact]
    public async Task Only_an_administrator_with_the_right_password_can_start_it()
    {
        using var host = new ArchiveTestHost();
        var folder = CreateStock(host);

        Assert.NotNull(host.Import.Scan(folder, ArchiveTestHost.Accountant).Problem);
        var asAccountant = await host.Import.StartAsync(folder, ArchiveTestHost.Password, ArchiveTestHost.Accountant, Ct);
        var withoutPassword = await host.Import.StartAsync(folder, null, ArchiveTestHost.Admin, Ct);
        var wrongPassword = await host.Import.StartAsync(folder, "falsch", ArchiveTestHost.Admin, Ct);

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

        Assert.NotNull(host.Import.Scan("rechnungen", ArchiveTestHost.Admin).Problem);
        Assert.NotNull(host.Import.Scan(Path.Combine(host.Folder, "gibt-es-nicht"), ArchiveTestHost.Admin).Problem);
        Assert.Contains("Laufwerk", host.Import.Scan(root, ArchiveTestHost.Admin).Problem);
        Assert.Contains("Datenordner", host.Import.Scan(host.Paths.Root, ArchiveTestHost.Admin).Problem);
        Assert.Contains("Datenordner", host.Import.Scan(host.Folder, ArchiveTestHost.Admin).Problem);

        // Ein leerer Ordner lässt sich zählen, aber nicht übernehmen.
        Assert.Equal(0, host.Import.Scan(empty, ArchiveTestHost.Admin).Preview!.Files);
        Assert.Equal(ArchiveImportService.NothingToDo, (await host.Import.StartAsync(empty, ArchiveTestHost.Password, ArchiveTestHost.Admin, Ct)).ErrorFor("folder"));
    }

    [Fact]
    public async Task A_backup_of_the_archive_inside_the_folder_is_left_out()
    {
        using var host = new ArchiveTestHost();
        var folder = CreateStock(host);
        var backup = Directory.CreateDirectory(Path.Combine(folder, "sicherung")).FullName;
        await File.WriteAllTextAsync(Path.Combine(backup, BackupLayout.MarkerFile), "{}", Ct);
        await File.WriteAllBytesAsync(Path.Combine(backup, "kopie.pdf"), ArchiveSamples.PlainPdf("RE-SICHERUNG"), Ct);

        Assert.Equal(4, host.Import.Scan(folder, ArchiveTestHost.Admin).Preview!.Files);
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

        Assert.True((await host.Import.StartAsync(folder, ArchiveTestHost.Password, ArchiveTestHost.Admin, Ct)).Succeeded);
        // Ein zweiter Lauf daneben wird abgelehnt.
        var second = await host.Import.StartAsync(folder, ArchiveTestHost.Password, ArchiveTestHost.Admin, Ct);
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
        Assert.True((await host.Import.StartAsync(folder, ArchiveTestHost.Password, ArchiveTestHost.Admin, Ct)).Succeeded);
        await host.Import.Completion.WaitAsync(Ct);

        Assert.Equal(ImportState.Finished, host.Import.Progress.State);
        await using var after = host.CreateDb();
        Assert.Equal(40, await after.ArchiveDocuments.CountAsync(Ct));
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
