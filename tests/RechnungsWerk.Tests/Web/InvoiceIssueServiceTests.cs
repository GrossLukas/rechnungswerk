using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Core.Invoicing;
using RechnungsWerk.Tests.Archive;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;
using RechnungsWerk.Web.Services;
using static RechnungsWerk.Tests.Web.InvoiceScenario;

namespace RechnungsWerk.Tests.Web;

/// <summary>Rechnungen stellen: Danach gibt es genau eine Datei, sie liegt im Archiv, und die Rechnung ist fest.</summary>
public sealed class InvoiceIssueServiceTests
{
    private static readonly Actor Staff = ArchiveTestHost.Accountant;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(EInvoiceFormat.XRechnungUbl, "RE-2026-0001_xrechnung.xml", ArchiveFileKind.EInvoiceXml)]
    [InlineData(EInvoiceFormat.XRechnungCii, "RE-2026-0001_xrechnung-cii.xml", ArchiveFileKind.EInvoiceXml)]
    [InlineData(EInvoiceFormat.ZugferdPdf, "RE-2026-0001.pdf", ArchiveFileKind.EInvoicePdf)]
    public async Task Issuing_locks_the_invoice_and_files_exactly_what_the_customer_gets(EInvoiceFormat format, string fileName, ArchiveFileKind kind)
    {
        using var scenario = await CreateAsync();
        var id = await scenario.DraftAsync();

        var result = await scenario.Issuer.IssueAsync(id, format, Staff, Ct);

        Succeed(result);
        Assert.Null(result.Notice);
        var invoice = await scenario.GetAsync(id);
        Assert.True(invoice.IsLocked);
        Assert.Equal(scenario.Host.Clock.Now.UtcDateTime, invoice.IssuedAt);
        Assert.Equal(format, invoice.IssuedFormat);
        Assert.Null(invoice.SentAt);

        var file = await scenario.Issuer.FileAsync(id, Ct);
        Assert.Equal(fileName, file!.FileName);
        Assert.Equal((await scenario.Host.Archive.ReadAsync(invoice.ArchiveDocumentId!.Value, Ct))!.Bytes, file.Content);
        var view = await scenario.FileViewAsync(id);
        Assert.Equal("RE-2026-0001", view.Number);
        Assert.Equal(1190m, view.Totals.DuePayable);

        await using var db = scenario.Host.CreateDb();
        var document = await db.ArchiveDocuments.SingleAsync(Ct);
        Assert.Equal(kind, document.Kind);
        Assert.Equal(ArchiveDirection.Outgoing, document.Direction);
        Assert.Equal(ArchiveSource.Dispatch, document.Source);
        Assert.Equal("Rechnung RE-2026-0001", document.SourceDetail);
        Assert.Equal((InvoiceState.Open, 1190m), (await scenario.RowAsync(id)) is var row ? (row.State, row.OpenAmount) : default);
    }

    /// <summary>Version 1.0 schickte auch Entwürfe; ging die Mail nicht raus, steht der Fehler noch am Entwurf.</summary>
    [Fact]
    public async Task A_mail_error_of_the_draft_does_not_stick_to_the_issued_invoice()
    {
        using var scenario = await CreateAsync();
        var id = await scenario.DraftAsync();
        await using (var db = scenario.Host.CreateDb())
        {
            await db.Invoices.ExecuteUpdateAsync(update => update.SetProperty(i => i.LastMailError, "Der Server antwortet nicht."), Ct);
        }

        Assert.True((await scenario.RowAsync(id)).MailFailed);

        Succeed(await scenario.Issuer.IssueAsync(id, EInvoiceFormat.ZugferdPdf, Staff, Ct));

        Assert.False((await scenario.RowAsync(id)).MailFailed);
    }

    [Fact]
    public async Task Only_staff_issues_cancels_and_marks_as_paid()
    {
        using var scenario = await CreateAsync();
        var draft = await scenario.DraftAsync();
        var issued = await scenario.IssuedAsync();

        foreach (var actor in new[] { ArchiveTestHost.Reader, Actor.Nobody })
        {
            Assert.Equal(ArchiveService.NotAllowed, Refused(await scenario.Issuer.IssueAsync(draft, EInvoiceFormat.ZugferdPdf, actor, Ct)));
            Assert.Equal(ArchiveService.NotAllowed, Refused(await scenario.Issuer.CancelAsync(issued, null, actor, Ct)));
            Assert.Equal(ArchiveService.NotAllowed, Refused(await scenario.Issuer.ArchiveLaterAsync(issued, actor, Ct)));
            Assert.Equal(ArchiveService.NotAllowed, Refused(await scenario.Invoices.SetPaidAsync(issued, Today, actor, Ct)));
        }

        Assert.False((await scenario.GetAsync(draft)).IsLocked);
        Assert.Equal(InvoiceState.Open, (await scenario.RowAsync(issued)).State);
    }

    [Fact]
    public async Task With_a_wrong_clock_nothing_is_issued()
    {
        using var scenario = await CreateAsync();
        await scenario.IssuedAsync();
        var id = await scenario.DraftAsync();

        // Leere Pufferbatterie: Der Rechner glaubt, es sei wieder 2016.
        scenario.Host.Clock.Now = new DateTimeOffset(2016, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var message = Refused(await scenario.Issuer.IssueAsync(id, EInvoiceFormat.XRechnungUbl, Staff, Ct));

        Assert.Contains("01.01.2016", message);
        Assert.False((await scenario.GetAsync(id)).IsLocked);
        await using var db = scenario.Host.CreateDb();
        Assert.Equal(1, await db.ArchiveDocuments.CountAsync(Ct));
    }

    [Fact]
    public async Task If_the_file_cannot_be_stored_the_invoice_stays_a_draft()
    {
        using var scenario = await CreateAsync();
        var id = await scenario.DraftAsync();
        // Wo der Ordner für die Belege des Jahres hinmüsste, liegt eine Datei: Schreiben ist unmöglich.
        Directory.CreateDirectory(scenario.Host.Paths.Archive);
        await File.WriteAllTextAsync(Path.Combine(scenario.Host.Paths.Archive, "2026"), "kein Ordner", Ct);

        var message = Refused(await scenario.Issuer.IssueAsync(id, EInvoiceFormat.XRechnungUbl, Staff, Ct));

        Assert.Contains("Es ist nichts gestellt", message);
        var invoice = await scenario.GetAsync(id);
        Assert.False(invoice.IsLocked);
        Assert.Null(invoice.ArchiveDocumentId);
    }

    [Fact]
    public async Task What_is_missing_for_the_format_is_said_before_anything_is_issued()
    {
        using var scenario = await CreateAsync();
        await scenario.ChangeCustomerAsync(form => form.Email = null);
        var id = await scenario.DraftAsync();

        var message = Refused(await scenario.Issuer.IssueAsync(id, EInvoiceFormat.XRechnungUbl, Staff, Ct));

        Assert.Contains("E-Mail-Adresse", message);
        Assert.False((await scenario.GetAsync(id)).IsLocked);
        // Als ZUGFeRD-PDF geht dieselbe Rechnung hinaus: Dort ist die Adresse keine Pflicht.
        Succeed(await scenario.Issuer.IssueAsync(id, EInvoiceFormat.ZugferdPdf, Staff, Ct));
    }

    [Fact]
    public async Task Errors_found_by_the_official_check_stop_the_issuing()
    {
        using var scenario = await CreateAsync();
        await using var validator = await FakeValidator.StartAsync(scenario.Host);
        validator.Accepts = false;
        var id = await scenario.DraftAsync();

        var result = await scenario.Issuer.IssueAsync(id, EInvoiceFormat.XRechnungUbl, Staff, Ct);

        Assert.Contains("Die Rechnung ist nicht gestellt", Refused(result));
        Assert.False(result.Report!.IsAcceptable);
        Assert.False((await scenario.GetAsync(id)).IsLocked);
        await using var db = scenario.Host.CreateDb();
        Assert.Equal(0, await db.ArchiveDocuments.CountAsync(Ct));

        validator.Accepts = true;
        Succeed(await scenario.Issuer.IssueAsync(id, EInvoiceFormat.XRechnungUbl, Staff, Ct));
        Assert.Equal(ArchiveValidationState.Valid, (await db.ArchiveDocuments.AsNoTracking().SingleAsync(Ct)).ValidationState);
    }

    [Fact]
    public async Task An_unreachable_validator_does_not_hold_up_the_invoice()
    {
        using var scenario = await CreateAsync();
        scenario.Host.Validator.Url = "http://127.0.0.1:9/";
        var id = await scenario.DraftAsync();

        var result = await scenario.Issuer.IssueAsync(id, EInvoiceFormat.XRechnungUbl, Staff, Ct);

        Succeed(result);
        Assert.StartsWith("Amtlich geprüft ist die Rechnung nicht:", result.Notice);
        await using var db = scenario.Host.CreateDb();
        Assert.Equal(ArchiveValidationState.NotChecked, (await db.ArchiveDocuments.SingleAsync(Ct)).ValidationState);
    }

    [Fact]
    public async Task A_change_during_the_official_check_is_not_issued_unseen()
    {
        using var scenario = await CreateAsync();
        await using var validator = await FakeValidator.StartAsync(scenario.Host);
        var id = await scenario.DraftAsync();
        validator.WhileChecking = async () =>
        {
            var form = (await scenario.Invoices.EditFormAsync(id, Ct))!;
            form.Lines[0].Quantity = 99m;
            Succeed(await scenario.Invoices.SaveAsync(form, ArchiveTestHost.Admin, Ct));
        };

        var message = Refused(await scenario.Issuer.IssueAsync(id, EInvoiceFormat.XRechnungUbl, Staff, Ct));

        Assert.Contains("wurde gerade geändert", message);
        Assert.False((await scenario.GetAsync(id)).IsLocked);
    }

    [Fact]
    public async Task Two_clicks_at_the_same_time_issue_the_invoice_once()
    {
        using var scenario = await CreateAsync();
        var id = await scenario.DraftAsync();

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            Task.Run(() => scenario.Issuer.IssueAsync(id, EInvoiceFormat.ZugferdPdf, Staff, Ct), Ct)));

        Assert.Single(results, r => r.Succeeded);
        Assert.All(results.Where(r => !r.Succeeded), r => Assert.Equal("Diese Rechnung ist schon gestellt.", Refused(r)));
        await using var db = scenario.Host.CreateDb();
        Assert.Equal(1, await db.ArchiveDocuments.CountAsync(Ct));
    }

    [Fact]
    public async Task Attachments_move_into_the_filed_invoice()
    {
        using var scenario = await CreateAsync();
        var sheet = "Tag;Stunden\n01.12.;8\n"u8.ToArray();
        var id = await scenario.DraftAsync(form => Assert.Null(form.AddFile("Stundennachweis März.csv", sheet)));

        Succeed(await scenario.Issuer.IssueAsync(id, EInvoiceFormat.ZugferdPdf, Staff, Ct));

        var file = (await scenario.Issuer.FileAsync(id, Ct))!.Content;
        var reader = new EInvoiceReader();
        var attachment = Assert.Single(reader.Read(file).View.Attachments);
        Assert.Equal(("Stundennachweis_Maerz.csv", "Stundennachweis März"), (attachment.FileName, attachment.Description));
        Assert.Equal(sheet, reader.ReadAttachment(file, attachment.Index, EInvoiceReader.MaxFileBytes).Bytes);
        // In der Datenbank bleibt nur der Name; derselbe Inhalt läge sonst zweimal in jeder Sicherung.
        await using var db = scenario.Host.CreateDb();
        var stored = await db.InvoiceFiles.SingleAsync(Ct);
        Assert.Empty(stored.Content);
        Assert.Equal(sheet.Length, stored.Size);
    }

    [Fact]
    public async Task The_logo_appears_on_new_invoices_and_stays_on_issued_ones()
    {
        using var scenario = await CreateAsync();
        Succeed(await scenario.Companies.SaveLogoAsync(TestInvoices.Pixel, ArchiveTestHost.Admin, Ct));
        var id = await scenario.IssuedAsync(format: EInvoiceFormat.ZugferdPdf);
        var issued = (await scenario.Issuer.FileAsync(id, Ct))!.Content;
        var draft = await scenario.DraftAsync();
        Assert.Equal(TestInvoices.Pixel, (await scenario.Invoices.DocumentAsync(draft, Ct))!.Logo);

        Succeed(await scenario.Companies.SaveLogoAsync(null, ArchiveTestHost.Admin, Ct));

        Assert.Null((await scenario.Invoices.DocumentAsync(draft, Ct))!.Logo);
        Assert.Equal(issued, (await scenario.Issuer.FileAsync(id, Ct))!.Content);
        Assert.NotNull((await scenario.Companies.SaveLogoAsync("GIF89a"u8.ToArray(), ArchiveTestHost.Admin, Ct)).ErrorFor(CompanyService.LogoField));
        Assert.Equal(ArchiveService.NotAllowed, Refused(await scenario.Companies.SaveLogoAsync(TestInvoices.Pixel, Staff, Ct)));
    }

    // ------------------------------------------------------------------ Storno

    [Fact]
    public async Task A_cancellation_reverses_the_invoice_and_is_issued_at_once()
    {
        using var scenario = await CreateAsync();
        var id = await scenario.IssuedAsync(form =>
        {
            form.DiscountPercent = 10m;
            form.OrderReference = "B-77";
        });
        scenario.Host.Clock.Advance(TimeSpan.FromDays(3));

        var cancellationId = Succeed(await scenario.Issuer.CancelAsync(id, " Auftrag zurückgezogen ", Staff, Ct));

        var cancellation = await scenario.GetAsync(cancellationId);
        Assert.Equal((InvoiceKind.Cancellation, "RE-2026-0002", true), (cancellation.Kind, cancellation.Number, cancellation.IsLocked));
        Assert.Equal(new DateOnly(2026, 12, 25), cancellation.IssueDate);
        Assert.Equal((-900m, -1071m, "Auftrag zurückgezogen"), (cancellation.NetTotal, cancellation.GrandTotal, cancellation.Note));
        var view = await scenario.FileViewAsync(cancellationId);
        Assert.Equal(("384", "RE-2026-0002", "B-77"), (view.TypeCode, view.Number, view.OrderReference));
        Assert.Equal(-1071m, view.Totals.GrandTotal);
        Assert.Equal(("RE-2026-0001", (DateOnly?)Today), (Assert.Single(view.PrecedingInvoices).Number, view.PrecedingInvoices[0].IssueDate));

        Assert.Equal((InvoiceState.Cancelled, 0m), (await scenario.RowAsync(id)) is var original ? (original.State, original.OpenAmount) : default);
        Assert.Equal((InvoiceState.Settled, 0m, -1071m), (await scenario.RowAsync(cancellationId)) is var row ? (row.State, row.OpenAmount, row.Amount) : default);
        Assert.Contains("RE-2026-0002", Refused(await scenario.Issuer.CancelAsync(id, null, Staff, Ct)));
        Assert.Contains("nicht noch einmal korrigieren", Refused(await scenario.Issuer.CancelAsync(cancellationId, null, Staff, Ct)));
        // Die nächste Rechnung schließt lückenlos an.
        Assert.Equal("RE-2026-0003", (await scenario.GetAsync(await scenario.DraftAsync())).Number);
    }

    [Fact]
    public async Task A_cancellation_keeps_recipient_tax_status_and_format_of_the_invoice()
    {
        using var scenario = await CreateAsync();
        var id = await scenario.IssuedAsync(format: EInvoiceFormat.XRechnungCii);
        await scenario.ChangeCustomerAsync(form => form.Name = "Umbenannt GmbH");
        await scenario.ChangeCompanyAsync(form =>
        {
            form.IsSmallBusiness = true;
            form.Street = "Neue Straße 5";
        });

        var cancellation = await scenario.GetAsync(Succeed(await scenario.Issuer.CancelAsync(id, null, Staff, Ct)));

        Assert.Equal("Holzbau Beispiel OHG", cancellation.Buyer.Name);
        Assert.Equal(EInvoiceFormat.XRechnungCii, cancellation.IssuedFormat);
        // Die Umsatzsteuer muss genauso wieder heraus, wie sie berechnet wurde.
        Assert.False(cancellation.Seller.IsSmallBusiness);
        Assert.Equal(-1190m, cancellation.GrandTotal);
        Assert.Equal("Neue Straße 5", cancellation.Seller.Street);
    }

    [Fact]
    public async Task A_cancellation_that_fails_uses_up_no_number()
    {
        using var scenario = await CreateAsync();
        var id = await scenario.IssuedAsync();
        await using var validator = await FakeValidator.StartAsync(scenario.Host);
        validator.Accepts = false;

        var result = await scenario.Issuer.CancelAsync(id, null, Staff, Ct);

        Assert.NotNull(result.Report);
        Refused(result);
        Assert.Equal(InvoiceState.Open, (await scenario.RowAsync(id)).State);
        await using var db = scenario.Host.CreateDb();
        Assert.Equal(1, await db.Invoices.CountAsync(Ct));
        Assert.Equal(1, await db.ArchiveDocuments.CountAsync(Ct));
        Assert.Equal(2, (await db.CompanyProfiles.SingleAsync(Ct)).NextInvoiceNumber);
    }

    [Fact]
    public async Task A_cancellation_carries_its_own_number_even_if_another_invoice_came_first()
    {
        using var scenario = await CreateAsync();
        var id = await scenario.IssuedAsync();
        await using var validator = await FakeValidator.StartAsync(scenario.Host);
        // Während der amtlichen Prüfung bekommt ein neuer Entwurf die Nummer, die für das Storno vorgesehen war.
        validator.WhileChecking = () => scenario.DraftAsync();

        var cancellationId = Succeed(await scenario.Issuer.CancelAsync(id, null, Staff, Ct));

        Assert.Equal("RE-2026-0003", (await scenario.GetAsync(cancellationId)).Number);
        Assert.Equal("RE-2026-0003", (await scenario.FileViewAsync(cancellationId)).Number);
    }

    // ------------------------------------------------------------------ Gutschrift

    [Fact]
    public async Task Credit_notes_reduce_what_the_customer_owes_and_never_exceed_the_invoice()
    {
        using var scenario = await CreateAsync();
        var id = await scenario.IssuedAsync();
        var first = await scenario.CreditDraftAsync(id, 4m);
        // Ein Entwurf ändert noch nichts daran, was der Kunde zahlen soll.
        Assert.Equal(1190m, (await scenario.RowAsync(id)).OpenAmount);

        Succeed(await scenario.Issuer.IssueAsync(first, EInvoiceFormat.XRechnungUbl, Staff, Ct));

        Assert.Equal((InvoiceState.Open, 714m), (await scenario.RowAsync(id)) is var row ? (row.State, row.OpenAmount) : default);
        Assert.Equal((InvoiceState.Settled, -476m), (await scenario.RowAsync(first)) is var credit ? (credit.State, credit.Amount) : default);
        var view = await scenario.FileViewAsync(first);
        Assert.Equal(("381", (decimal?)476m, "RE-2026-0001"), (view.TypeCode, view.Totals.GrandTotal, view.PrecedingInvoices[0].Number));

        var tooMuch = await scenario.CreditDraftAsync(id, 7m);
        Assert.Contains("714,00", Refused(await scenario.Issuer.IssueAsync(tooMuch, EInvoiceFormat.XRechnungUbl, Staff, Ct)));
        Assert.Contains("gibt es schon eine Gutschrift", Refused(await scenario.Issuer.CancelAsync(id, null, Staff, Ct)));

        var rest = await scenario.CreditDraftAsync(id, 6m);
        Succeed(await scenario.Issuer.IssueAsync(rest, EInvoiceFormat.XRechnungUbl, Staff, Ct));
        Assert.Equal((InvoiceState.Settled, 0m), (await scenario.RowAsync(id)) is var settled ? (settled.State, settled.OpenAmount) : default);
    }

    [Fact]
    public async Task An_invoice_credited_in_full_offers_no_further_credit_note()
    {
        using var scenario = await CreateAsync();
        var id = await scenario.IssuedAsync();
        Assert.Equal(1190m, await CreditableAsync());
        Succeed(await scenario.Issuer.IssueAsync(await scenario.CreditDraftAsync(id, 4m), EInvoiceFormat.XRechnungUbl, Staff, Ct));
        Assert.Equal(714m, await CreditableAsync());
        Assert.NotNull((await scenario.Invoices.CreditNoteFormAsync(id, Ct)).Form);

        Succeed(await scenario.Issuer.IssueAsync(await scenario.CreditDraftAsync(id, 6m), EInvoiceFormat.XRechnungUbl, Staff, Ct));

        Assert.Equal(0m, await CreditableAsync());
        // Sonst schriebe man einen Entwurf, der sich nie stellen lässt.
        var (form, problem) = await scenario.Invoices.CreditNoteFormAsync(id, Ct);
        Assert.Null(form);
        Assert.Equal("Diese Rechnung ist schon ganz gutgeschrieben.", problem);

        async Task<decimal> CreditableAsync()
        {
            var invoice = await scenario.GetAsync(id);
            return (await scenario.Invoices.LinksAsync(invoice, Ct)).Creditable(invoice);
        }
    }

    [Fact]
    public async Task A_credit_note_goes_to_the_recipient_of_the_invoice_with_its_tax()
    {
        using var scenario = await CreateAsync();
        var id = await scenario.IssuedAsync(format: EInvoiceFormat.XRechnungCii);
        var creditId = await scenario.CreditDraftAsync(id, 1m);
        await scenario.ChangeCustomerAsync(form => form.Name = "Umbenannt GmbH");
        await scenario.ChangeCompanyAsync(form => form.IsSmallBusiness = true);

        var credit = await scenario.GetAsync(creditId);

        Assert.Equal(("Holzbau Beispiel OHG", 119m, EInvoiceFormat.XRechnungCii), (credit.Buyer.Name, credit.GrandTotal, credit.PreferredFormat));
        var form = (await scenario.Invoices.EditFormAsync(creditId, Ct))!;
        Succeed(await scenario.Invoices.SaveAsync(form, Staff, Ct));
        Assert.Equal(119m, (await scenario.GetAsync(creditId)).GrandTotal);
    }

    [Fact]
    public async Task Drafts_and_corrections_cannot_be_credited()
    {
        using var scenario = await CreateAsync();
        var draft = await scenario.DraftAsync();
        var cancelled = await scenario.IssuedAsync();
        var cancellation = Succeed(await scenario.Issuer.CancelAsync(cancelled, null, Staff, Ct));

        Assert.Contains("noch ein Entwurf", (await scenario.Invoices.CreditNoteFormAsync(draft, Ct)).Problem);
        Assert.Contains("schon storniert", (await scenario.Invoices.CreditNoteFormAsync(cancelled, Ct)).Problem);
        Assert.Contains("nicht noch einmal korrigieren", (await scenario.Invoices.CreditNoteFormAsync(cancellation, Ct)).Problem);
        Assert.Contains("gibt es nicht mehr", (await scenario.Invoices.CreditNoteFormAsync(999, Ct)).Problem);
        // Auch an der Seite vorbei nicht: Aus einem Entwurf wird keine Gutschrift und kein Storno.
        foreach (var kind in new[] { InvoiceKind.CreditNote, InvoiceKind.Cancellation })
        {
            var form = (await scenario.Invoices.EditFormAsync(draft, Ct))!;
            form.Kind = kind;
            form.CorrectedInvoiceId = cancelled;
            Refused(await scenario.Invoices.SaveAsync(form, Staff, Ct));
        }
    }

    // ------------------------------------------------------------------ Abschlag und Schlussrechnung

    [Fact]
    public async Task A_final_invoice_deducts_each_partial_invoice_once()
    {
        using var scenario = await CreateAsync();
        void Partial(InvoiceForm form)
        {
            form.Kind = InvoiceKind.Partial;
            form.DeliveryDate = null;
            form.Lines[0].Quantity = 3m;
        }

        var first = await scenario.IssuedAsync(Partial);
        var second = await scenario.IssuedAsync(Partial);
        var draft = await scenario.DraftAsync(Partial);
        var foreign = await scenario.IssuedAsync(form =>
        {
            Partial(form);
            form.CustomerId = scenario.CustomerAsync(c => c.Name = "Andere GmbH").GetAwaiter().GetResult();
        });
        Succeed(await scenario.Invoices.SetPaidAsync(first, new DateOnly(2026, 11, 20), Staff, Ct));
        Assert.Equal([(first, 357m, true), (second, 357m, false)],
            (await scenario.Invoices.OpenPartialInvoicesAsync(scenario.CustomerId, null, Ct)).Select(p => (p.Id, p.Amount, p.IsPaid)));

        void Final(InvoiceForm form)
        {
            form.Kind = InvoiceKind.Final;
            form.PartialInvoiceIds = [first, second];
        }

        var final = await scenario.DraftAsync(Final);

        Assert.Equal((1190m, 476m), (await scenario.GetAsync(final)) is var stored ? (stored.GrandTotal, stored.DuePayable) : default);
        Assert.Empty(await scenario.Invoices.OpenPartialInvoicesAsync(scenario.CustomerId, null, Ct));
        Assert.Equal([first, second], (await scenario.Invoices.EditFormAsync(final, Ct))!.PartialInvoiceIds.Order());
        foreach (var wrong in new[] { first, draft, foreign })
        {
            var form = scenario.Invoices.NewForm((await scenario.Companies.GetAsync(Ct))!);
            (form.CustomerId, form.Kind, form.PartialInvoiceIds) = (scenario.CustomerId, InvoiceKind.Final, [wrong]);
            form.Lines = [new InvoiceLineForm { Name = "Montage", UnitPrice = 1000m }];
            Assert.NotNull((await scenario.Invoices.SaveAsync(form, Staff, Ct)).ErrorFor(nameof(InvoiceForm.PartialInvoiceIds)));
        }

        Succeed(await scenario.Issuer.IssueAsync(final, EInvoiceFormat.XRechnungUbl, Staff, Ct));
        var row = await scenario.RowAsync(final);
        Assert.Equal((InvoiceState.Open, 476m, 476m), (row.State, row.OpenAmount, row.Amount));
        Assert.Equal((decimal?)714m, (await scenario.FileViewAsync(final)).Totals.Prepaid);
        Assert.Contains("Storniere zuerst die Schlussrechnung", Refused(await scenario.Issuer.CancelAsync(first, null, Staff, Ct)));

        // Nach dem Storno der Schlussrechnung sind die Abschläge wieder frei.
        var cancellation = Succeed(await scenario.Issuer.CancelAsync(final, null, Staff, Ct));
        Assert.Equal((-1190m, -476m), (await scenario.RowAsync(cancellation)) is var reversed ? (reversed.Invoice.GrandTotal, reversed.Amount) : default);
        // Verweise nennen denselben Betrag wie die Liste.
        Assert.Equal(-476m, (await scenario.Invoices.LinksAsync(await scenario.GetAsync(final), Ct)).Cancellation?.Amount);
        Assert.Equal([first, second], (await scenario.Invoices.OpenPartialInvoicesAsync(scenario.CustomerId, null, Ct)).Select(p => p.Id));
    }

    [Fact]
    public async Task A_final_invoice_does_not_deduct_a_partial_invoice_cancelled_meanwhile()
    {
        using var scenario = await CreateAsync();
        var partial = await scenario.IssuedAsync(form => form.Kind = InvoiceKind.Partial);
        var final = await scenario.DraftAsync(form => (form.Kind, form.PartialInvoiceIds) = (InvoiceKind.Final, [partial]));

        Succeed(await scenario.Issuer.CancelAsync(partial, null, Staff, Ct));

        Assert.Contains("RE-2026-0001 ist inzwischen storniert", Refused(await scenario.Issuer.IssueAsync(final, EInvoiceFormat.XRechnungUbl, Staff, Ct)));
        var form = (await scenario.Invoices.EditFormAsync(final, Ct))!;
        form.PartialInvoiceIds = [];
        Succeed(await scenario.Invoices.SaveAsync(form, Staff, Ct));
        Succeed(await scenario.Issuer.IssueAsync(final, EInvoiceFormat.XRechnungUbl, Staff, Ct));
        Assert.Equal(1190m, (await scenario.RowAsync(final)).OpenAmount);
    }

    [Fact]
    public async Task A_customer_cannot_be_deleted_while_a_partial_invoice_waits_for_its_final_invoice()
    {
        using var scenario = await CreateAsync();
        var partial = await scenario.IssuedAsync(form => form.Kind = InvoiceKind.Partial);
        await scenario.IssuedAsync();

        // Mit dem Kunden ginge die Verbindung verloren: Der Abschlag ließe sich nie mehr abziehen.
        Assert.Equal("Von diesem Kunden ist noch eine Abschlagsrechnung offen (RE-2026-0001), die in keiner Schlussrechnung steht. Schreib zuerst die Schlussrechnung oder storniere den Abschlag.",
            Refused(await scenario.Customers.DeleteAsync(scenario.CustomerId, Staff, Ct)));
        Assert.NotNull(await scenario.Customers.GetAsync(scenario.CustomerId, Ct));

        Succeed(await scenario.Issuer.CancelAsync(partial, null, Staff, Ct));
        Succeed(await scenario.Customers.DeleteAsync(scenario.CustomerId, Staff, Ct));
        Assert.Null(await scenario.Customers.GetAsync(scenario.CustomerId, Ct));
        Assert.Equal("Holzbau Beispiel OHG", (await scenario.GetAsync(partial)).CustomerName);
    }

    // ------------------------------------------------------------------ Ansicht

    [Fact]
    public async Task The_view_is_the_filed_pdf_or_a_marked_copy()
    {
        using var scenario = await CreateAsync();
        var draft = await scenario.DraftAsync();
        var xml = await scenario.IssuedAsync();
        var pdf = await scenario.IssuedAsync(format: EInvoiceFormat.ZugferdPdf);

        var draftView = await scenario.Issuer.ViewAsync(draft, Ct);
        var xmlView = await scenario.Issuer.ViewAsync(xml, Ct);
        var pdfView = await scenario.Issuer.ViewAsync(pdf, Ct);

        Assert.Equal(["RE-2026-0001_Entwurf.pdf", "RE-2026-0002_Ansicht.pdf", "RE-2026-0003.pdf"], new[] { draftView!, xmlView!, pdfView! }.Select(v => v.FileName));
        Assert.All([draftView!, xmlView!, pdfView!], v => Assert.True(v.Content.AsSpan().StartsWith("%PDF-"u8)));
        Assert.Equal((await scenario.Issuer.FileAsync(pdf, Ct))!.Content, pdfView!.Content);
        // Weder der Entwurf noch die Ansicht darf jemand für die Rechnung selbst halten – oder einlesen können.
        Assert.All([draftView!, xmlView!], v => Assert.Throws<EInvoiceReadException>(() => new EInvoiceReader().Read(v.Content)));
        Assert.Null(await scenario.Issuer.FileAsync(draft, Ct));
        Assert.Null(await scenario.Issuer.ViewAsync(999, Ct));
    }

    [Fact]
    public async Task A_draft_that_cannot_be_issued_yet_can_still_be_viewed()
    {
        using var scenario = await CreateAsync();
        var id = await scenario.DraftAsync(form => form.Lines[0].Tax = TaxChoice.ReverseCharge);
        await scenario.ChangeCustomerAsync(form => (form.VatId, form.Email) = (null, null));
        await using (var db = scenario.Host.CreateDb())
        {
            var stored = await db.Invoices.SingleAsync(Ct);
            stored.Buyer = stored.Buyer with { CountryCode = "UK" };
            await db.SaveChangesAsync(Ct);
        }

        Refused(await scenario.Issuer.IssueAsync(id, EInvoiceFormat.ZugferdPdf, Staff, Ct));

        Assert.NotEmpty((await scenario.Issuer.ViewAsync(id, Ct))!.Content);
    }

    [Fact]
    public async Task A_check_reports_without_issuing()
    {
        using var scenario = await CreateAsync();
        var id = await scenario.DraftAsync();
        Refused(await scenario.Issuer.CheckAsync(id, EInvoiceFormat.XRechnungUbl, Ct));

        await using var validator = await FakeValidator.StartAsync(scenario.Host);
        var good = await scenario.Issuer.CheckAsync(id, EInvoiceFormat.XRechnungUbl, Ct);
        validator.Accepts = false;
        var bad = await scenario.Issuer.CheckAsync(id, EInvoiceFormat.XRechnungUbl, Ct);

        // Auch ein schlechter Bericht ist ein Ergebnis: Die Seite zeigt ihn an.
        Assert.Equal((true, true, true, false), (good.Succeeded, good.Report!.IsAcceptable, bad.Succeeded, bad.Report!.IsAcceptable));
        Assert.False((await scenario.GetAsync(id)).IsLocked);
    }
}
