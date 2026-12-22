using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;
using RechnungsWerk.Web.Services;

namespace RechnungsWerk.Tests.Archive;

public sealed class ArchiveServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_pdf_is_stored_unchanged_under_its_checksum_and_logged()
    {
        using var host = new ArchiveTestHost();
        var pdf = ArchiveSamples.PlainPdf();

        var result = await host.Archive.ArchiveAsync(new ArchiveUpload(@"C:\Scans\Rechnung Müller.PDF", pdf), ArchiveTestHost.Accountant, Ct);

        Assert.Equal(ArchiveOutcome.Archived, result.Outcome);
        Assert.True(result.LacksDetails);
        var document = (await host.Archive.GetAsync(result.DocumentId!.Value, Ct))!;
        var sha256 = ArchiveHash.Sha256Hex(pdf);
        Assert.Equal(ArchiveFileKind.Pdf, document.Kind);
        Assert.Equal("Rechnung Müller.pdf", document.OriginalFileName);
        Assert.Equal(sha256, document.Sha256);
        Assert.Equal($"2026/{sha256}.pdf", document.StoragePath);
        Assert.Equal(pdf.LongLength, document.Size);
        Assert.Equal(ArchiveTestHost.Accountant.Name, document.ArchivedBy);
        Assert.Equal(ArchiveDirection.Incoming, document.Direction);
        Assert.False(document.FactsFromFile);
        Assert.Equal(new DateOnly(2036, 12, 31), document.RetainUntil);

        var file = host.Storage.FullPath(document.StoragePath);
        Assert.Equal(pdf, await File.ReadAllBytesAsync(file, Ct));
        if (OperatingSystem.IsWindows())
        {
            Assert.True(File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly));
        }

        var entry = Assert.Single(await host.Archive.HistoryAsync(document.Id, Ct));
        Assert.Equal(ArchiveAction.DocumentArchived, entry.Action);
        Assert.Equal(ArchiveTestHost.Accountant.Name, entry.Actor);
        Assert.Contains(sha256, entry.DataJson);
        Assert.Equal(ArchiveDocumentState.Hash(document), ArchiveService.ReadState(entry.DataJson));
    }

    [Theory]
    [InlineData(EInvoiceFormat.XRechnungUbl, ArchiveFileKind.EInvoiceXml, "rechnung.xml")]
    [InlineData(EInvoiceFormat.XRechnungCii, ArchiveFileKind.EInvoiceXml, "rechnung.xml")]
    [InlineData(EInvoiceFormat.ZugferdPdf, ArchiveFileKind.EInvoicePdf, "rechnung.pdf")]
    public async Task An_e_invoice_brings_its_own_details(EInvoiceFormat format, ArchiveFileKind kind, string name)
    {
        using var host = new ArchiveTestHost();

        var id = await host.ArchiveAsync(ArchiveSamples.XRechnung(format: format), name);

        var document = (await host.Archive.GetAsync(id, Ct))!;
        Assert.Equal(kind, document.Kind);
        Assert.True(document.FactsFromFile);
        Assert.False(document.LacksDetails);
        Assert.Equal("Muster Software GmbH", document.Partner);
        Assert.Equal("RE-2026-0042", document.InvoiceNumber);
        Assert.Equal(new DateOnly(2026, 11, 3), document.InvoiceDate);
        Assert.Equal("EUR", document.Currency);
        Assert.NotNull(document.GrossAmount);
        Assert.NotNull(document.FormatLabel);
        Assert.NotNull(await host.Archive.ReadInvoiceAsync(id, Ct));
    }

    [Theory]
    [InlineData("Andere Firma GmbH", "DE 123 456 789", null, ArchiveDirection.Outgoing)]
    // Nur die Steuernummer eingetragen, in der Rechnung steht eine andere Schreibweise oder nur die USt-IdNr.: Der Name entscheidet.
    [InlineData("MUSTER Software-GmbH", null, "999/999/99999", ArchiveDirection.Outgoing)]
    // Derselbe Name, aber eine andere USt-IdNr.: ein anderes Unternehmen.
    [InlineData("Muster Software GmbH", "DE999999999", null, ArchiveDirection.Incoming)]
    [InlineData("Andere Firma GmbH", null, "999/999/99999", ArchiveDirection.Incoming)]
    public async Task An_invoice_issued_by_the_own_company_counts_as_outgoing(string name, string? vatId, string? taxNumber, ArchiveDirection expected)
    {
        using var host = new ArchiveTestHost();
        Assert.Equal(("Muster Software GmbH", "DE123456789"), (TestInvoices.Seller().Name, TestInvoices.Seller().VatId));
        await using (var db = host.CreateDb())
        {
            db.CompanyProfiles.Add(new CompanyProfile { Name = name, VatId = vatId, TaxNumber = taxNumber });
            await db.SaveChangesAsync(Ct);
        }

        var id = await host.ArchiveAsync(ArchiveSamples.XRechnung(), "rechnung.xml");

        var document = (await host.Archive.GetAsync(id, Ct))!;
        Assert.Equal(expected, document.Direction);
        Assert.Equal(expected == ArchiveDirection.Outgoing ? "Stadt Musterhausen" : "Muster Software GmbH", document.Partner);
    }

    [Fact]
    public async Task The_direction_of_an_e_invoice_can_be_corrected_and_the_other_party_follows_from_the_file()
    {
        // Nicht als eigene Rechnung erkannt: Sie liegt als Eingang im Archiv.
        using var host = new ArchiveTestHost();
        var id = await host.ArchiveAsync(ArchiveSamples.XRechnung(), "rechnung.xml");
        var loaded = ArchiveDetailsForm.From((await host.Archive.GetAsync(id, Ct))!);
        Assert.Equal((ArchiveDirection.Incoming, "Muster Software GmbH"), (loaded.Direction, loaded.Partner));
        var form = loaded.Copy();
        form.Direction = ArchiveDirection.Outgoing;
        // Was in der Rechnung steht, gilt weiter – auch wenn das Formular etwas anderes liefert.
        (form.Partner, form.InvoiceNumber, form.GrossAmount) = ("Jemand anderes", "X-1", 1m);

        var result = await host.Archive.UpdateDetailsAsync(id, form, loaded, ArchiveTestHost.Accountant, Ct);

        Assert.True(result.Succeeded, string.Join(", ", result.Errors));
        var document = (await host.Archive.GetAsync(id, Ct))!;
        Assert.Equal(ArchiveDirection.Outgoing, document.Direction);
        Assert.Equal("Stadt Musterhausen", document.Partner);
        Assert.Equal("RE-2026-0042", document.InvoiceNumber);
        Assert.Equal(loaded.GrossAmount, document.GrossAmount);
        var text = JournalText.Details((await host.Archive.HistoryAsync(id, Ct))[^1]);
        Assert.Contains("Eingang → Ausgang", text);
        Assert.Contains("„Muster Software GmbH“ → „Stadt Musterhausen“", text);
        Assert.True((await host.Integrity.CheckAsync(ArchiveTestHost.Admin, Ct))!.Ok);
    }

    [Fact]
    public async Task An_e_invoice_whose_file_is_missing_keeps_its_direction()
    {
        using var host = new ArchiveTestHost();
        var id = await host.ArchiveAsync(ArchiveSamples.XRechnung(), "rechnung.xml");
        var before = (await host.Archive.GetAsync(id, Ct))!;
        var file = host.Storage.FullPath(before.StoragePath);
        File.SetAttributes(file, FileAttributes.Normal);
        File.Delete(file);
        var loaded = ArchiveDetailsForm.From(before);
        var form = loaded.Copy();
        form.Direction = ArchiveDirection.Outgoing;

        var result = await host.Archive.UpdateDetailsAsync(id, form, loaded, ArchiveTestHost.Accountant, Ct);

        Assert.False(result.Succeeded);
        Assert.Contains("fehlt oder lässt sich nicht lesen", Assert.Single(result.Errors));
        Assert.Equal(before.Direction, (await host.Archive.GetAsync(id, Ct))!.Direction);
        Assert.Single(await host.Archive.HistoryAsync(id, Ct));
    }

    [Fact]
    public async Task A_note_can_be_added_even_if_the_form_would_reject_what_the_e_invoice_says()
    {
        // Das Datum steht so in der Rechnung und lässt sich nicht ändern. Eintragen dürfte man es von Hand nicht.
        using var host = new ArchiveTestHost();
        var xml = new EInvoiceWriter().Write(TestInvoices.Sample() with { IssueDate = new DateOnly(1985, 3, 1) }, EInvoiceFormat.XRechnungUbl);
        var id = await host.ArchiveAsync(xml, "alt.xml");
        var loaded = ArchiveDetailsForm.From((await host.Archive.GetAsync(id, Ct))!);
        Assert.Equal(1985, loaded.InvoiceDate!.Value.Year);
        var form = loaded.Copy();
        form.Note = "Datum falsch, Lieferant informiert";

        var result = await host.Archive.UpdateDetailsAsync(id, form, loaded, ArchiveTestHost.Accountant, Ct);

        Assert.True(result.Succeeded, string.Join(", ", result.Errors));
        Assert.Equal("Datum falsch, Lieferant informiert", (await host.Archive.GetAsync(id, Ct))!.Note);
    }

    [Fact]
    public async Task The_same_file_is_archived_only_once()
    {
        using var host = new ArchiveTestHost();
        var id = await host.ArchiveAsync(ArchiveSamples.PlainPdf(), "erste.pdf");

        var again = await host.Archive.ArchiveAsync(new ArchiveUpload("zweite.pdf", ArchiveSamples.PlainPdf()), ArchiveTestHost.Admin, Ct);

        Assert.Equal(ArchiveOutcome.Duplicate, again.Outcome);
        Assert.Equal(id, again.DocumentId);
        await using var db = host.CreateDb();
        Assert.Equal(1, await db.ArchiveDocuments.CountAsync(Ct));
        Assert.Equal(1, await db.ArchiveJournal.CountAsync(Ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Uploading_the_file_again_heals_a_missing_or_damaged_document(bool damaged)
    {
        using var host = new ArchiveTestHost();
        var pdf = ArchiveSamples.PlainPdf();
        var id = await host.ArchiveAsync(pdf);
        var document = (await host.Archive.GetAsync(id, Ct))!;
        var file = host.Storage.FullPath(document.StoragePath);
        File.SetAttributes(file, FileAttributes.Normal);
        if (damaged)
        {
            await File.WriteAllTextAsync(file, "überschrieben", Ct);
        }
        else
        {
            File.Delete(file);
        }

        await Assert.ThrowsAsync<ArchiveIntegrityException>(() => host.Archive.ReadAsync(id, Ct));
        var result = await host.Archive.ArchiveAsync(new ArchiveUpload("aus-der-sicherung.pdf", pdf), ArchiveTestHost.Accountant, Ct);

        Assert.Equal(ArchiveOutcome.Restored, result.Outcome);
        Assert.Equal(id, result.DocumentId);
        Assert.Equal(pdf, (await host.Archive.ReadAsync(id, Ct))!.Bytes);
        Assert.Equal(damaged, File.Exists(file + ArchiveStorage.DamagedSuffix));
        var history = await host.Archive.HistoryAsync(id, Ct);
        Assert.Equal([ArchiveAction.DocumentArchived, ArchiveAction.FileRestored], history.Select(e => e.Action));
    }

    [Fact]
    public async Task Files_that_cannot_be_invoices_and_accounts_without_the_right_are_turned_away()
    {
        using var host = new ArchiveTestHost();

        var program = await host.Archive.ArchiveAsync(new ArchiveUpload("rechnung.exe", "MZ\0\0irgendwas"u8.ToArray()), ArchiveTestHost.Accountant, Ct);
        var reader = await host.Archive.ArchiveAsync(new ArchiveUpload("rechnung.pdf", ArchiveSamples.PlainPdf()), ArchiveTestHost.Reader, Ct);

        Assert.Equal(ArchiveOutcome.Rejected, program.Outcome);
        Assert.Equal(ArchiveFileInspector.UnsupportedFormat, program.Message);
        Assert.Equal("rechnung.exe", program.FileName);
        Assert.Equal(ArchiveOutcome.Rejected, reader.Outcome);
        Assert.Equal(ArchiveService.NotAllowed, reader.Message);
        await using var db = host.CreateDb();
        Assert.Equal(0, await db.ArchiveDocuments.CountAsync(Ct));
        Assert.Empty(host.Storage.EnumerateFiles());
    }

    [Fact]
    public async Task Details_are_saved_with_a_journal_entry_that_names_every_change()
    {
        using var host = new ArchiveTestHost();
        var id = await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        var loaded = ArchiveDetailsForm.From((await host.Archive.GetAsync(id, Ct))!);
        var form = loaded.Copy();
        form.Partner = "  Müller & Söhne GmbH ";
        form.InvoiceNumber = "RE-4711";
        form.InvoiceDate = new DateOnly(2026, 12, 1);
        form.GrossAmount = 119.00m;
        form.Note = "per Mail";

        var result = await host.Archive.UpdateDetailsAsync(id, form, loaded, ArchiveTestHost.Accountant, Ct);

        Assert.True(result.Succeeded, string.Join(", ", result.Errors));
        var document = (await host.Archive.GetAsync(id, Ct))!;
        Assert.Equal("Müller & Söhne GmbH", document.Partner);
        Assert.Equal(119m, document.GrossAmount);
        Assert.False(document.LacksDetails);
        var entry = (await host.Archive.HistoryAsync(id, Ct))[^1];
        Assert.Equal(ArchiveAction.DetailsChanged, entry.Action);
        var text = JournalText.Details(entry);
        Assert.Contains("Lieferant/Kunde: – → „Müller & Söhne GmbH“", text);
        Assert.Contains("Rechnungsdatum: – → 01.12.2026", text);
        Assert.Contains("Betrag: – → 119,00", text);

        // Nichts geändert: kein weiterer Eintrag.
        var same = ArchiveDetailsForm.From(document);
        Assert.True((await host.Archive.UpdateDetailsAsync(id, same, same.Copy(), ArchiveTestHost.Accountant, Ct)).Succeeded);
        Assert.Equal(2, (await host.Archive.HistoryAsync(id, Ct)).Count);
    }

    [Fact]
    public async Task A_later_setting_never_reaches_documents_that_are_already_archived()
    {
        using var host = new ArchiveTestHost();
        var id = await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        Assert.Equal(new DateOnly(2036, 12, 31), (await host.Archive.GetAsync(id, Ct))!.RetainUntil);
        // Die Einstellung gilt für neue Belege: Dieser hier hat seine zehn Jahre beim Archivieren bekommen.
        Assert.True((await host.Settings.SaveAsync(new ArchiveSettingsForm { RetentionYears = 30 }, ArchiveTestHost.Admin, Ct)).Succeeded);

        var loaded = ArchiveDetailsForm.From((await host.Archive.GetAsync(id, Ct))!);
        var form = loaded.Copy();
        form.Partner = "Müller & Söhne GmbH";
        form.InvoiceDate = new DateOnly(2026, 12, 1);
        Assert.True((await host.Archive.UpdateDetailsAsync(id, form, loaded, ArchiveTestHost.Accountant, Ct)).Succeeded);

        Assert.Equal(new DateOnly(2036, 12, 31), (await host.Archive.GetAsync(id, Ct))!.RetainUntil);
        Assert.DoesNotContain("Aufbewahrung", JournalText.Details((await host.Archive.HistoryAsync(id, Ct))[^1]));
    }

    [Fact]
    public async Task An_invoice_dated_in_the_following_year_is_kept_one_year_longer_however_often_the_date_changes()
    {
        using var host = new ArchiveTestHost();
        var id = await host.ArchiveAsync(ArchiveSamples.PlainPdf());

        async Task<DateOnly> SetDateAsync(DateOnly date)
        {
            var loaded = ArchiveDetailsForm.From((await host.Archive.GetAsync(id, Ct))!);
            var form = loaded.Copy();
            form.InvoiceDate = date;
            var result = await host.Archive.UpdateDetailsAsync(id, form, loaded, ArchiveTestHost.Accountant, Ct);
            Assert.True(result.Succeeded, string.Join(", ", result.Errors));
            return (await host.Archive.GetAsync(id, Ct))!.RetainUntil;
        }

        // Archiviert im Dezember 2026, die Rechnung trägt den 5. Januar 2027: Die Frist zählt ab 2027.
        Assert.Equal(new DateOnly(2037, 12, 31), await SetDateAsync(new DateOnly(2027, 1, 5)));
        Assert.Contains("Aufbewahrung bis: 31.12.2036 → 31.12.2037", JournalText.Details((await host.Archive.HistoryAsync(id, Ct))[^1]));

        // Zurück und wieder vor: Kürzer wird die Frist nie – und länger auch nicht noch einmal.
        Assert.Equal(new DateOnly(2037, 12, 31), await SetDateAsync(new DateOnly(2026, 12, 20)));
        Assert.Equal(new DateOnly(2037, 12, 31), await SetDateAsync(new DateOnly(2027, 1, 5)));
        Assert.Equal(new DateOnly(2037, 12, 31), await SetDateAsync(new DateOnly(2026, 11, 30)));
        Assert.Equal(new DateOnly(2037, 12, 31), await SetDateAsync(new DateOnly(2027, 2, 1)));

        // Auch eine vom Administrator verlängerte Frist bekommt kein Jahr obendrauf.
        Assert.True((await host.Archive.ExtendRetentionAsync(id, new DateOnly(2040, 12, 31), "Betriebsprüfung", ArchiveTestHost.Admin, Ct)).Succeeded);
        Assert.Equal(new DateOnly(2040, 12, 31), await SetDateAsync(new DateOnly(2026, 12, 1)));
        Assert.Equal(new DateOnly(2040, 12, 31), await SetDateAsync(new DateOnly(2027, 1, 5)));
        Assert.True((await host.Integrity.CheckAsync(Actor.System, Ct))!.Ok);
    }

    [Fact]
    public async Task A_file_that_cannot_be_read_right_now_is_not_replaced_as_if_it_were_damaged()
    {
        using var host = new ArchiveTestHost();
        var pdf = ArchiveSamples.PlainPdf();
        var id = await host.ArchiveAsync(pdf);
        var file = host.Storage.FullPath((await host.Archive.GetAsync(id, Ct))!.StoragePath);

        ArchiveResult result;
        // So sieht es aus, wenn ein Virenscanner oder eine Sicherung die Datei gerade festhält.
        await using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            result = await host.Archive.ArchiveAsync(new ArchiveUpload("nochmal.pdf", pdf), ArchiveTestHost.Accountant, Ct);
        }

        Assert.Equal(ArchiveOutcome.Rejected, result.Outcome);
        Assert.True(result.Temporary);
        Assert.Contains("gerade nicht lesen", result.Message);
        Assert.False(File.Exists(file + ArchiveStorage.DamagedSuffix));
        Assert.Equal([ArchiveAction.DocumentArchived], (await host.Archive.HistoryAsync(id, Ct)).Select(e => e.Action));
        // Danach ist alles wie vorher: dieselbe Datei, als schon vorhanden erkannt.
        Assert.Equal(ArchiveOutcome.Duplicate, (await host.Archive.ArchiveAsync(new ArchiveUpload("nochmal.pdf", pdf), ArchiveTestHost.Accountant, Ct)).Outcome);
    }

    [Fact]
    public async Task Two_people_editing_the_same_document_do_not_overwrite_each_other()
    {
        using var host = new ArchiveTestHost();
        var id = await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        var loadedByA = ArchiveDetailsForm.From((await host.Archive.GetAsync(id, Ct))!);
        var loadedByB = loadedByA.Copy();

        var fromB = loadedByB.Copy();
        fromB.Partner = "Telekom";
        Assert.True((await host.Archive.UpdateDetailsAsync(id, fromB, loadedByB, ArchiveTestHost.Accountant, Ct)).Succeeded);

        var fromA = loadedByA.Copy();
        fromA.InvoiceNumber = "4711";
        var late = await host.Archive.UpdateDetailsAsync(id, fromA, loadedByA, ArchiveTestHost.Admin, Ct);

        Assert.False(late.Succeeded);
        Assert.Equal(ArchiveService.ChangedMeanwhile, Assert.Single(late.Errors));
        Assert.Equal("Telekom", (await host.Archive.GetAsync(id, Ct))!.Partner);
    }

    [Fact]
    public async Task Details_of_an_e_invoice_stay_as_they_are_in_the_file()
    {
        using var host = new ArchiveTestHost();
        var id = await host.ArchiveAsync(ArchiveSamples.XRechnung(), "rechnung.xml");
        var loaded = ArchiveDetailsForm.From((await host.Archive.GetAsync(id, Ct))!);
        var form = loaded.Copy();
        form.Partner = "Jemand anderes";
        form.GrossAmount = 1m;
        form.Note = "geprüft";

        Assert.True((await host.Archive.UpdateDetailsAsync(id, form, loaded, ArchiveTestHost.Accountant, Ct)).Succeeded);

        var document = (await host.Archive.GetAsync(id, Ct))!;
        Assert.Equal("Muster Software GmbH", document.Partner);
        Assert.Equal("geprüft", document.Note);
    }

    [Fact]
    public async Task Reading_accounts_cannot_change_anything()
    {
        using var host = new ArchiveTestHost();
        var id = await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        var form = ArchiveDetailsForm.From((await host.Archive.GetAsync(id, Ct))!);
        form.Partner = "X";

        Assert.False((await host.Archive.UpdateDetailsAsync(id, form, null, ArchiveTestHost.Reader, Ct)).Succeeded);
        Assert.False((await host.Archive.SetBookedAsync(id, true, ArchiveTestHost.Reader, Ct)).Succeeded);
        Assert.False((await host.Archive.SetVoidedAsync(id, true, "Grund", ArchiveTestHost.Reader, Ct)).Succeeded);
        Assert.False((await host.Archive.ExtendRetentionAsync(id, new DateOnly(2040, 12, 31), "Grund", ArchiveTestHost.Accountant, Ct)).Succeeded);
        Assert.False((await host.Archive.DisposeAsync(id, ArchiveTestHost.Accountant, Ct)).Succeeded);
        Assert.Single(await host.Archive.HistoryAsync(id, Ct));
    }

    [Fact]
    public async Task Booking_and_marking_as_filed_by_mistake_are_logged_and_reversible()
    {
        using var host = new ArchiveTestHost();
        var id = await host.ArchiveAsync(ArchiveSamples.PlainPdf());

        Assert.True((await host.Archive.SetBookedAsync(id, true, ArchiveTestHost.Accountant, Ct)).Succeeded);
        Assert.False((await host.Archive.SetVoidedAsync(id, true, "  ", ArchiveTestHost.Accountant, Ct)).Succeeded);
        Assert.True((await host.Archive.SetVoidedAsync(id, true, "falsche Datei", ArchiveTestHost.Accountant, Ct)).Succeeded);

        var document = (await host.Archive.GetAsync(id, Ct))!;
        Assert.True(document.IsBooked);
        Assert.Equal(ArchiveTestHost.Accountant.Name, document.BookedBy);
        Assert.True(document.IsVoided);
        Assert.Equal("falsche Datei", document.VoidReason);
        // Aus der Liste verschwunden, aber über die Auswahl und die Nummer weiter zu finden.
        Assert.Empty((await host.Archive.ListAsync(new ArchiveQuery(), Ct)).Items);
        Assert.Single((await host.Archive.ListAsync(new ArchiveQuery(Filter: ArchiveFilter.Voided), Ct)).Items);
        Assert.Single((await host.Archive.ListAsync(new ArchiveQuery(Search: $"#{id}"), Ct)).Items);

        Assert.True((await host.Archive.SetVoidedAsync(id, false, null, ArchiveTestHost.Accountant, Ct)).Succeeded);
        Assert.True((await host.Archive.SetBookedAsync(id, false, ArchiveTestHost.Accountant, Ct)).Succeeded);
        Assert.Equal(
            [ArchiveAction.DocumentArchived, ArchiveAction.Booked, ArchiveAction.Voided, ArchiveAction.VoidRevoked, ArchiveAction.BookingRevoked],
            (await host.Archive.HistoryAsync(id, Ct)).Select(e => e.Action));
    }

    [Fact]
    public async Task Retention_can_only_be_extended_by_an_administrator_within_limits_and_with_a_reason()
    {
        using var host = new ArchiveTestHost();
        var id = await host.ArchiveAsync(ArchiveSamples.PlainPdf());

        Assert.False((await host.Archive.ExtendRetentionAsync(id, new DateOnly(2036, 12, 31), "Prüfung", ArchiveTestHost.Admin, Ct)).Succeeded);
        Assert.False((await host.Archive.ExtendRetentionAsync(id, new DateOnly(2040, 12, 31), " ", ArchiveTestHost.Admin, Ct)).Succeeded);
        Assert.False((await host.Archive.ExtendRetentionAsync(id, new DateOnly(2083, 12, 31), "Tippfehler", ArchiveTestHost.Admin, Ct)).Succeeded);
        Assert.True((await host.Archive.ExtendRetentionAsync(id, new DateOnly(2040, 12, 31), "laufende Betriebsprüfung", ArchiveTestHost.Admin, Ct)).Succeeded);

        Assert.Equal(new DateOnly(2040, 12, 31), (await host.Archive.GetAsync(id, Ct))!.RetainUntil);
        Assert.Contains("31.12.2036 → 31.12.2040", JournalText.Details((await host.Archive.HistoryAsync(id, Ct))[^1]));
    }

    [Fact]
    public async Task An_administrator_who_lost_the_role_meanwhile_cannot_extend_or_delete()
    {
        using var host = new ArchiveTestHost();
        var id = await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        // Die Anmeldung sagt noch „Administrator“, das Konto ist es aber nicht mehr.
        var former = new Actor(ArchiveTestHost.Accountant.Name, UserRole.Admin);

        var result = await host.Archive.ExtendRetentionAsync(id, new DateOnly(2040, 12, 31), "Grund", former, Ct);

        Assert.False(result.Succeeded);
        Assert.Equal(ArchiveService.NotAllowed, Assert.Single(result.Errors));
    }

    [Fact]
    public async Task Nobody_can_delete_before_the_retention_period_ends()
    {
        using var host = new ArchiveTestHost();
        var id = await host.ArchiveAsync(ArchiveSamples.PlainPdf());

        var result = await host.Archive.DisposeAsync(id, ArchiveTestHost.Admin, Ct);

        Assert.False(result.Succeeded);
        Assert.Contains("31.12.2036", Assert.Single(result.Errors));
        Assert.NotNull(await host.Archive.ReadAsync(id, Ct));
    }

    [Fact]
    public async Task After_the_period_an_administrator_deletes_the_file_and_the_details_but_the_proof_remains()
    {
        // Vor Jahren archiviert, damit die Frist heute – nach der echten Uhr der Datenbank – wirklich abgelaufen ist.
        var options = new ArchiveOptions { NotBefore = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc), MaxGap = TimeSpan.FromDays(36500) };
        using var host = new ArchiveTestHost(new DateTimeOffset(2012, 3, 1, 9, 0, 0, TimeSpan.Zero), options);
        var pdf = ArchiveSamples.PlainPdf();
        var id = await host.ArchiveAsync(pdf);
        var form = ArchiveDetailsForm.From((await host.Archive.GetAsync(id, Ct))!);
        form.Partner = "Erika Mustermann";
        form.InvoiceNumber = "RE-1";
        Assert.True((await host.Archive.UpdateDetailsAsync(id, form, null, ArchiveTestHost.Accountant, Ct)).Succeeded);
        var before = (await host.Archive.GetAsync(id, Ct))!;
        Assert.Equal(new DateOnly(2022, 12, 31), before.RetainUntil);
        host.Clock.Now = DateTimeOffset.UtcNow;

        Assert.False((await host.Archive.DisposeAsync(id, ArchiveTestHost.Accountant, Ct)).Succeeded);
        var result = await host.Archive.DisposeAsync(id, ArchiveTestHost.Admin, Ct);

        Assert.True(result.Succeeded, string.Join(", ", result.Errors));
        var tombstone = (await host.Archive.GetAsync(id, Ct))!;
        Assert.True(tombstone.IsDisposed);
        Assert.Equal(ArchiveTestHost.Admin.Name, tombstone.DisposedBy);
        Assert.Equal(before.Sha256, tombstone.Sha256);
        Assert.Null(tombstone.Partner);
        Assert.Null(tombstone.InvoiceNumber);
        Assert.Equal("", tombstone.OriginalFileName);
        Assert.False(host.Storage.Exists(before.StoragePath));
        Assert.Null(await host.Archive.ReadAsync(id, Ct));

        // Namen sind auch aus dem Protokoll verschwunden; der Eintrag über das Löschen bleibt, und die Kette ist heil.
        var history = await host.Archive.HistoryAsync(id, Ct);
        Assert.All(history.Where(e => e.Action != ArchiveAction.Disposed), e => Assert.Null(e.DataJson));
        Assert.Contains("2022-12-31", history.Single(e => e.Action == ArchiveAction.Disposed).DataJson);
        await using (var db = host.CreateDb())
        {
            Assert.DoesNotContain(await db.ArchiveJournal.Select(e => e.DataJson).ToListAsync(Ct), json => json?.Contains("Mustermann", StringComparison.Ordinal) == true);
        }

        var report = (await host.Integrity.CheckAsync(Actor.System, Ct))!;
        Assert.True(report.Ok, string.Join(" | ", report.Problems.Select(p => p.Text)));

        // Dieselbe Datei lässt sich danach wieder archivieren – als neuer Beleg.
        var again = await host.Archive.ArchiveAsync(new ArchiveUpload("wieder.pdf", pdf), ArchiveTestHost.Accountant, Ct);
        Assert.Equal(ArchiveOutcome.Archived, again.Outcome);
        Assert.NotEqual(id, again.DocumentId);
    }

    [Fact]
    public async Task A_document_changed_behind_the_journal_is_not_deleted()
    {
        var options = new ArchiveOptions { NotBefore = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc), MaxGap = TimeSpan.FromDays(36500) };
        using var host = new ArchiveTestHost(new DateTimeOffset(2012, 3, 1, 9, 0, 0, TimeSpan.Zero), options);
        var id = await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        host.Clock.Now = DateTimeOffset.UtcNow;
        // An der Anwendung vorbei: Das lässt die Datenbank zu, im Protokoll steht davon nichts.
        host.ExecuteRaw($"UPDATE ArchiveDocuments SET Partner = 'heimlich' WHERE Id = {id}");

        var result = await host.Archive.DisposeAsync(id, ArchiveTestHost.Admin, Ct);

        Assert.False(result.Succeeded);
        Assert.Equal(ArchiveService.ChangedOutside, Assert.Single(result.Errors));
        Assert.False((await host.Archive.GetAsync(id, Ct))!.IsDisposed);
    }

    [Fact]
    public async Task A_wrong_clock_stops_the_archive_until_the_date_is_confirmed()
    {
        using var host = new ArchiveTestHost();
        var id = await host.ArchiveAsync(ArchiveSamples.PlainPdf());

        // Leere Batterie: Der Rechner glaubt, es sei 2016.
        host.Clock.Now = new DateTimeOffset(2016, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var tooEarly = await host.Archive.ArchiveAsync(new ArchiveUpload("a.png", ArchiveSamples.Png()), ArchiveTestHost.Accountant, Ct);
        Assert.Equal(ArchiveOutcome.Rejected, tooEarly.Outcome);
        Assert.Contains("Uhr", tooEarly.Message);
        Assert.False((await host.Ledger.ConfirmClockAsync(ArchiveTestHost.Admin, Ct)).Succeeded);

        // Um zwei Wochen zurückgestellt: erst bestätigen, dann geht es weiter.
        host.Clock.Now = new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.Zero);
        Assert.False((await host.Archive.SetBookedAsync(id, true, ArchiveTestHost.Accountant, Ct)).Succeeded);
        Assert.False((await host.Ledger.ConfirmClockAsync(ArchiveTestHost.Accountant, Ct)).Succeeded);
        Assert.True((await host.Ledger.ConfirmClockAsync(ArchiveTestHost.Admin, Ct)).Succeeded);
        Assert.True((await host.Archive.SetBookedAsync(id, true, ArchiveTestHost.Accountant, Ct)).Succeeded);

        // Weit vorgestellt: Alle Fristen sähen abgelaufen aus – auch dann erst bestätigen.
        host.Clock.Now = new DateTimeOffset(2040, 1, 1, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal(ArchiveOutcome.Rejected, (await host.Archive.ArchiveAsync(new ArchiveUpload("b.png", ArchiveSamples.Png(0x55)), ArchiveTestHost.Accountant, Ct)).Outcome);
        Assert.False((await host.Archive.DisposeAsync(id, ArchiveTestHost.Admin, Ct)).Succeeded);
    }

    [Fact]
    public async Task Documents_are_found_by_supplier_number_amount_and_document_number()
    {
        using var host = new ArchiveTestHost();
        var first = await host.ArchiveAsync(ArchiveSamples.Png(1), "scan1.png");
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        var second = await host.ArchiveAsync(ArchiveSamples.Png(2), "scan2.png");
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        var third = await host.ArchiveAsync(ArchiveSamples.XRechnung(), "rechnung.xml");
        await SetAsync(host, first, "Stadtwerke Musterhausen", "SW-2026-77", new DateOnly(2026, 11, 30), 1234.50m);
        await SetAsync(host, second, "Bäckerei 100%_Korn", "B-9", new DateOnly(2025, 3, 2), 19.99m);
        Assert.True((await host.Archive.SetBookedAsync(third, true, ArchiveTestHost.Accountant, Ct)).Succeeded);

        async Task<int[]> Find(ArchiveQuery query) => (await host.Archive.ListAsync(query, Ct)).Items.Select(d => d.Id).ToArray();

        Assert.Equal([third, second, first], await Find(new ArchiveQuery()));
        Assert.Equal([first], await Find(new ArchiveQuery("stadtwerke")));
        Assert.Equal([first], await Find(new ArchiveQuery("SW-2026")));
        Assert.Equal([first], await Find(new ArchiveQuery("1.234,50")));
        Assert.Equal([second], await Find(new ArchiveQuery("19,99")));
        Assert.Equal([second], await Find(new ArchiveQuery("100%_")));
        Assert.Equal([second], await Find(new ArchiveQuery("scan2")));
        Assert.Equal([second], await Find(new ArchiveQuery($"Nr. {second}")));
        Assert.Empty(await Find(new ArchiveQuery("stadtwerke bäckerei")));
        Assert.Equal([second], await Find(new ArchiveQuery(Year: 2025)));
        Assert.Equal([third, first], await Find(new ArchiveQuery(Year: 2026)));
        Assert.Equal([third], await Find(new ArchiveQuery(Filter: ArchiveFilter.Booked)));
        Assert.Equal([second, first], await Find(new ArchiveQuery(Filter: ArchiveFilter.Open)));
        Assert.Empty(await Find(new ArchiveQuery(Filter: ArchiveFilter.LacksDetails)));
        Assert.Equal([2025, 2026], (await host.Archive.YearsAsync(Ct)).Order());
        Assert.Equal(new ArchiveCounts(3, 0, 2, 0), await host.Archive.CountAsync(Ct));

        // Abarbeiten: vom jüngsten zum ältesten derselben Auswahl.
        Assert.Equal(first, await host.Archive.NextAsync(new ArchiveQuery(Filter: ArchiveFilter.Open), second, Ct));
        Assert.Null(await host.Archive.NextAsync(new ArchiveQuery(Filter: ArchiveFilter.Open), first, Ct));
    }

    [Fact]
    public async Task A_changed_file_is_never_handed_out()
    {
        using var host = new ArchiveTestHost();
        var id = await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        var file = host.Storage.FullPath((await host.Archive.GetAsync(id, Ct))!.StoragePath);
        File.SetAttributes(file, FileAttributes.Normal);
        await File.AppendAllTextAsync(file, "x", Ct);

        await Assert.ThrowsAsync<ArchiveIntegrityException>(() => host.Archive.ReadAsync(id, Ct));
        await Assert.ThrowsAsync<ArchiveIntegrityException>(() => host.Archive.OpenAsync(id, Ct));
    }

    private static async Task SetAsync(ArchiveTestHost host, int id, string partner, string number, DateOnly date, decimal amount)
    {
        var form = ArchiveDetailsForm.From((await host.Archive.GetAsync(id, Ct))!);
        form.Partner = partner;
        form.InvoiceNumber = number;
        form.InvoiceDate = date;
        form.GrossAmount = amount;
        var result = await host.Archive.UpdateDetailsAsync(id, form, null, ArchiveTestHost.Accountant, Ct);
        Assert.True(result.Succeeded, string.Join(", ", result.Errors));
    }
}
