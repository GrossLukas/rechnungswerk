using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Core.Mail;
using RechnungsWerk.Tests.Archive;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;
using RechnungsWerk.Web.Services;

namespace RechnungsWerk.Tests.Web;

public sealed class InvoiceMailServiceTests
{
    [Fact]
    public async Task Sending_an_invoice_attaches_the_file_and_records_the_dispatch()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var smtp = new FakeSmtpServer();
        using var database = new ArchiveTestHost(new DateTimeOffset(2026, 11, 3, 9, 0, 0, TimeSpan.Zero));
        var (_, invoiceId) = await ArrangeAsync(database, smtp.Port, ct);

        var result = await SendAsync(database, invoiceId, EInvoiceFormat.XRechnungUbl);

        Assert.True(result.Succeeded, string.Join(", ", result.Errors));
        var message = Assert.Single(smtp.Messages);
        Assert.Contains("RCPT TO:<einkauf@musterhausen.example>", message.Envelope);
        Assert.Contains("Subject: Rechnung RE-2026-0001 von Muster Software GmbH", message.Data);
        Assert.Contains("RE-2026-0001_xrechnung.xml", message.Data);
        Assert.DoesNotContain("{Rechnungsnummer}", message.Data);

        await using var db = database.CreateDb();
        var invoice = await db.Invoices.FindAsync([invoiceId], ct);
        Assert.NotNull(invoice!.SentAt);
        Assert.Equal("einkauf@musterhausen.example", invoice.SentTo);
        Assert.Equal(EInvoiceFormat.XRechnungUbl, invoice.IssuedFormat);
        Assert.Null(invoice.LastMailError);
        Assert.True(invoice.IsLocked);
    }

    [Fact]
    public async Task An_invoice_goes_out_through_Microsoft_365_and_a_refusal_is_kept_like_any_other()
    {
        var ct = TestContext.Current.CancellationToken;
        using var database = new ArchiveTestHost(new DateTimeOffset(2026, 11, 3, 9, 0, 0, TimeSpan.Zero));
        var (service, invoiceId) = await ArrangeAsync(database, FakeSmtpServer.FreePort(), ct);
        var form = (await database.Get<SmtpSettingsService>().LoadFormAsync(ct)).Form;
        form.Transport = MailTransport.Microsoft365;
        (form.TenantId, form.ClientId) = ("muster.onmicrosoft.com", "5b1c2d3e-4f50-4a6b-8c7d-9e0f1a2b3c4d");
        Assert.NotNull((await service.SendTestAsync(form, "admin@example.org", ArchiveTestHost.Admin, ct)).ErrorFor(nameof(SmtpForm.NewClientSecret)));
        form.NewClientSecret = "geheim~abc.DEF-123_xyz";
        Assert.True((await service.SendTestAsync(form, "admin@example.org", ArchiveTestHost.Admin, ct)).Succeeded);
        Assert.True((await database.Get<SmtpSettingsService>().SaveAsync(form, ArchiveTestHost.Admin, ct)).Succeeded);

        database.Microsoft365.SendAnswer = (System.Net.HttpStatusCode.Forbidden, """{"error":{"code":"ErrorAccessDenied","message":"Access is denied."}}""");
        var refused = await SendAsync(database, invoiceId, EInvoiceFormat.ZugferdPdf);
        Assert.Contains("„Mail.Send“", Assert.Single(refused.GeneralErrors));
        database.Microsoft365.SendAnswer = (System.Net.HttpStatusCode.Accepted, "");
        var sent = await SendAsync(database, invoiceId, EInvoiceFormat.ZugferdPdf);

        Assert.True(sent.Succeeded, string.Join(", ", sent.Errors));
        var mail = database.Microsoft365.Requests[^1];
        Assert.EndsWith("/users/rechnung%40muster.example/sendMail", mail.Line);
        using var bytes = new MemoryStream(Convert.FromBase64String(mail.Body));
        var message = await MimeKit.MimeMessage.LoadAsync(bytes, ct);
        Assert.Equal("RE-2026-0001.pdf", Assert.Single(message.Attachments).ContentDisposition?.FileName);
        await using var db = database.CreateDb();
        var invoice = await db.Invoices.SingleAsync(i => i.Id == invoiceId, ct);
        Assert.Equal(("einkauf@musterhausen.example", null), (invoice.SentTo, invoice.LastMailError));
        Assert.True(await db.ArchiveJournal.AnyAsync(e => e.Action == ArchiveAction.InvoiceSent, ct));
    }

    [Fact]
    public async Task Sending_files_exactly_the_sent_bytes_in_the_archive_and_links_them_to_the_invoice()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var smtp = new FakeSmtpServer();
        using var database = new ArchiveTestHost(new DateTimeOffset(2026, 11, 3, 9, 0, 0, TimeSpan.Zero));
        var (_, invoiceId) = await ArrangeAsync(database, smtp.Port, ct);

        var result = await SendAsync(database, invoiceId, EInvoiceFormat.ZugferdPdf);

        Assert.True(result.Succeeded, string.Join(", ", result.Errors));
        Assert.Null(result.Notice);
        await using var db = database.CreateDb();
        var invoice = await db.Invoices.SingleAsync(i => i.Id == invoiceId, ct);
        var document = await db.ArchiveDocuments.SingleAsync(ct);
        Assert.Equal(document.Id, invoice.ArchiveDocumentId);
        Assert.Equal(ArchiveDirection.Outgoing, document.Direction);
        Assert.Equal(ArchiveSource.Dispatch, document.Source);
        Assert.Equal(ArchiveFileKind.EInvoicePdf, document.Kind);
        Assert.Equal("Stadt Musterhausen", document.Partner);
        Assert.Equal("RE-2026-0001", document.InvoiceNumber);
        Assert.Equal(ArchiveTestHost.Accountant.Name, document.ArchivedBy);
        var sent = await db.ArchiveJournal.SingleAsync(e => e.Action == ArchiveAction.InvoiceSent, ct);
        Assert.Equal(document.Id, sent.DocumentId);
        Assert.Contains("einkauf@musterhausen.example", sent.DataJson);

        // Erneut senden im selben Format: Der Kunde bekommt genau die archivierte Datei, und es entsteht kein zweiter Beleg.
        var archived = (await database.Archive.ReadAsync(document.Id, ct))!.Bytes;
        var again = await SendAsync(database, invoiceId, EInvoiceFormat.ZugferdPdf);
        Assert.True(again.Succeeded, string.Join(", ", again.Errors));
        Assert.Equal(1, await db.ArchiveDocuments.CountAsync(ct));
        Assert.Equal(2, smtp.Messages.Count);
        Assert.Contains(Convert.ToBase64String(archived)[..60], smtp.Messages[1].Data.ReplaceLineEndings(""), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_invoice_sent_before_the_archive_existed_can_be_filed_later()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var smtp = new FakeSmtpServer();
        using var database = new ArchiveTestHost(new DateTimeOffset(2026, 11, 3, 9, 0, 0, TimeSpan.Zero));
        var (_, invoiceId) = await ArrangeAsync(database, smtp.Port, ct);
        await using (var db = database.CreateDb())
        {
            // So steht eine Rechnung da, die mit Version 1.0 versendet wurde.
            var sent = await db.Invoices.SingleAsync(i => i.Id == invoiceId, ct);
            sent.SentAt = new DateTime(2026, 10, 1, 8, 0, 0, DateTimeKind.Utc);
            sent.IssuedAt = sent.SentAt;
            sent.SentTo = "einkauf@musterhausen.example";
            sent.IssuedFormat = EInvoiceFormat.XRechnungUbl;
            await db.SaveChangesAsync(ct);
        }

        var issuer = database.Get<InvoiceIssueService>();
        Assert.False((await issuer.ArchiveLaterAsync(invoiceId, ArchiveTestHost.Reader, ct)).Succeeded);
        var result = await issuer.ArchiveLaterAsync(invoiceId, ArchiveTestHost.Accountant, ct);

        Assert.True(result.Succeeded, string.Join(", ", result.Errors));
        await using var check = database.CreateDb();
        var document = await check.ArchiveDocuments.SingleAsync(ct);
        Assert.Equal(ArchiveFileKind.EInvoiceXml, document.Kind);
        Assert.Contains("nachträglich", document.SourceDetail);
        Assert.Equal(document.Id, (await check.Invoices.SingleAsync(i => i.Id == invoiceId, ct)).ArchiveDocumentId);
    }

    [Fact]
    public async Task An_account_without_the_right_sends_nothing()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var smtp = new FakeSmtpServer();
        using var database = new ArchiveTestHost(new DateTimeOffset(2026, 11, 3, 9, 0, 0, TimeSpan.Zero));
        var (service, invoiceId) = await ArrangeAsync(database, smtp.Port, ct);
        var form = (await database.Get<SmtpSettingsService>().LoadFormAsync(ct)).Form;

        // Geprüft wird vor dem Senden, nicht erst bei der Ablage: Eine Mail lässt sich nicht zurückholen.
        var reader = await SendAsync(database, invoiceId, EInvoiceFormat.XRechnungUbl, "fremd@example.net", actor: ArchiveTestHost.Reader);
        var nobody = await SendAsync(database, invoiceId, EInvoiceFormat.XRechnungUbl, "fremd@example.net", actor: Actor.Nobody);
        // Die Testmail schickt das gespeicherte SMTP-Passwort an den Server aus dem Formular – das darf nur ein Administrator.
        var test = await service.SendTestAsync(form, "fremd@example.net", ArchiveTestHost.Accountant, ct);

        Assert.Equal(ArchiveService.NotAllowed, Assert.Single(reader.Errors));
        Assert.Equal(ArchiveService.NotAllowed, Assert.Single(nobody.Errors));
        Assert.Equal(ArchiveService.NotAllowed, Assert.Single(test.Errors));
        Assert.Empty(smtp.Messages);
        await using var db = database.CreateDb();
        var invoice = await db.Invoices.SingleAsync(i => i.Id == invoiceId, ct);
        Assert.Null(invoice.SentAt);
        Assert.Null(invoice.LastMailAttemptAt);

        Assert.True((await service.SendTestAsync(form, "admin@example.org", ArchiveTestHost.Admin, ct)).Succeeded);
        Assert.Single(smtp.Messages);
    }

    [Fact]
    public async Task An_invoice_whose_mail_fails_stays_issued_and_goes_out_unchanged_on_the_second_try()
    {
        var ct = TestContext.Current.CancellationToken;
        using var database = new ArchiveTestHost(new DateTimeOffset(2026, 11, 3, 9, 0, 0, TimeSpan.Zero));
        // Auf diesem Port lauscht niemand.
        var unusedPort = FakeSmtpServer.FreePort();
        var (_, invoiceId) = await ArrangeAsync(database, unusedPort, ct);

        var result = await SendAsync(database, invoiceId, EInvoiceFormat.ZugferdPdf);

        Assert.False(result.Succeeded);
        Assert.StartsWith("Die Rechnung ist gestellt, die E-Mail ging aber nicht raus.", Assert.Single(result.GeneralErrors));
        await using (var db = database.CreateDb())
        {
            var invoice = await db.Invoices.SingleAsync(i => i.Id == invoiceId, ct);
            Assert.True(invoice.IsLocked);
            Assert.Null(invoice.SentAt);
            Assert.False(string.IsNullOrWhiteSpace(invoice.LastMailError));
            Assert.NotNull(invoice.LastMailAttemptAt);
            Assert.False(await db.ArchiveJournal.AnyAsync(e => e.Action == ArchiveAction.InvoiceSent, ct));
        }

        await using var smtp = new FakeSmtpServer();
        var form = (await database.Get<SmtpSettingsService>().LoadFormAsync(ct)).Form;
        form.Port = smtp.Port;
        await database.Get<SmtpSettingsService>().SaveAsync(form, ArchiveTestHost.Admin, ct);
        // Das Format steht seit dem ersten Versuch fest, gleich was jetzt gewählt ist.
        var again = await SendAsync(database, invoiceId, EInvoiceFormat.XRechnungUbl);

        Assert.True(again.Succeeded, string.Join(", ", again.Errors));
        Assert.Contains("RE-2026-0001.pdf", Assert.Single(smtp.Messages).Data);
        await using var check = database.CreateDb();
        Assert.Null((await check.Invoices.SingleAsync(i => i.Id == invoiceId, ct)).LastMailError);
        Assert.Equal(1, await check.ArchiveDocuments.CountAsync(ct));
    }

    [Fact]
    public async Task A_failed_mail_is_settled_once_someone_delivers_the_invoice_himself()
    {
        var ct = TestContext.Current.CancellationToken;
        using var database = new ArchiveTestHost(new DateTimeOffset(2026, 11, 3, 9, 0, 0, TimeSpan.Zero));
        var (service, invoiceId) = await ArrangeAsync(database, FakeSmtpServer.FreePort(), ct);
        await SendAsync(database, invoiceId, EInvoiceFormat.ZugferdPdf);
        Assert.True(await MailFailedAsync());

        var reader = await service.SettleFailureAsync(invoiceId, ArchiveTestHost.Reader, ct);
        Assert.Equal(ArchiveService.NotAllowed, Assert.Single(reader.Errors));
        Assert.True(await MailFailedAsync());

        Assert.True((await service.SettleFailureAsync(invoiceId, ArchiveTestHost.Accountant, ct)).Succeeded);
        Assert.False(await MailFailedAsync());
        await using var db = database.CreateDb();
        Assert.Null((await db.Invoices.SingleAsync(i => i.Id == invoiceId, ct)).SentAt);

        async Task<bool> MailFailedAsync() => Assert.Single(await database.Get<InvoiceService>().ListAsync(ct)).MailFailed;
    }

    [Fact]
    public async Task The_mail_carries_the_subject_and_text_that_were_edited_before_sending()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var smtp = new FakeSmtpServer();
        using var database = new ArchiveTestHost(new DateTimeOffset(2026, 11, 3, 9, 0, 0, TimeSpan.Zero));
        var (_, invoiceId) = await ArrangeAsync(database, smtp.Port, ct);

        var empty = await SendAsync(database, invoiceId, EInvoiceFormat.ZugferdPdf, text: new MailText(" ", "Text"));
        Assert.NotNull(empty.ErrorFor(InvoiceMailService.SubjectField));
        await using (var db = database.CreateDb())
        {
            // Vor dem Stellen gescheitert: Der Entwurf bleibt einer.
            Assert.False((await db.Invoices.SingleAsync(i => i.Id == invoiceId, ct)).IsLocked);
        }

        var result = await SendAsync(database, invoiceId, EInvoiceFormat.ZugferdPdf,
            text: new MailText("Rechnung wie besprochen", "Hallo Frau Huber, hier die Rechnung."));

        Assert.True(result.Succeeded, string.Join(", ", result.Errors));
        var message = Assert.Single(smtp.Messages).Data;
        Assert.Contains("Subject: Rechnung wie besprochen", message);
        Assert.Contains("Hallo Frau Huber", message);
    }

    [Fact]
    public async Task Invoice_that_cannot_be_written_is_reported_and_not_sent()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var smtp = new FakeSmtpServer();
        using var database = new ArchiveTestHost(new DateTimeOffset(2026, 11, 3, 9, 0, 0, TimeSpan.Zero));
        var (_, invoiceId) = await ArrangeAsync(database, smtp.Port, ct);
        await using (var db = database.CreateDb())
        {
            var stored = await db.Invoices.SingleAsync(i => i.Id == invoiceId, ct);
            stored.Buyer = stored.Buyer with { CountryCode = "UK" };
            await db.SaveChangesAsync(ct);
        }

        var result = await SendAsync(database, invoiceId, EInvoiceFormat.XRechnungUbl);

        Assert.False(result.Succeeded);
        Assert.Contains("„UK“", Assert.Single(result.GeneralErrors), StringComparison.Ordinal);
        Assert.Empty(smtp.Messages);
    }

    [Fact]
    public async Task Draft_with_zero_rate_but_without_exemption_reason_is_not_sent()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var smtp = new FakeSmtpServer();
        using var database = new ArchiveTestHost(new DateTimeOffset(2026, 11, 3, 9, 0, 0, TimeSpan.Zero));
        var (_, invoiceId) = await ArrangeAsync(database, smtp.Port, ct);
        await using (var db = database.CreateDb())
        {
            // So steht ein Entwurf da, der als Kleinunternehmer gespeichert wurde, nachdem die Regelung abgeschaltet ist.
            var line = await db.InvoiceLines.SingleAsync(l => l.InvoiceId == invoiceId, ct);
            line.VatCategory = RechnungsWerk.Core.Invoicing.VatCategory.Exempt;
            line.VatRate = 0m;
            await db.SaveChangesAsync(ct);
        }

        var result = await SendAsync(database, invoiceId, EInvoiceFormat.XRechnungUbl);

        Assert.False(result.Succeeded);
        Assert.Contains("Befreiungsgrund", Assert.Single(result.GeneralErrors), StringComparison.Ordinal);
        Assert.Empty(smtp.Messages);
    }

    [Theory]
    [InlineData("keine-adresse")]
    [InlineData("einkauf@musterhausen,example")]
    [InlineData("frau muster@musterhausen.example")]
    [InlineData("einkauf@musterhausen.example;")]
    public async Task A_mistyped_recipient_is_noticed_before_the_invoice_is_issued(string recipient)
    {
        using var database = new ArchiveTestHost(new DateTimeOffset(2026, 11, 3, 9, 0, 0, TimeSpan.Zero));
        var (_, invoiceId) = await ArrangeAsync(database, FakeSmtpServer.FreePort(), TestContext.Current.CancellationToken);

        var result = await SendAsync(database, invoiceId, EInvoiceFormat.XRechnungUbl, recipient);

        Assert.False(result.Succeeded);
        Assert.Contains("Empfängeradresse", result.ErrorFor(InvoiceMailService.RecipientField));
        Assert.False((await database.Get<InvoiceService>().GetAsync(invoiceId, TestContext.Current.CancellationToken))!.IsLocked);
    }

    [Fact]
    public async Task An_address_with_an_umlaut_domain_reaches_the_server_in_its_ascii_form_and_stays_readable()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var smtp = new FakeSmtpServer();
        using var database = new ArchiveTestHost(new DateTimeOffset(2026, 11, 3, 9, 0, 0, TimeSpan.Zero));
        var (_, invoiceId) = await ArrangeAsync(database, smtp.Port, ct);

        var result = await SendAsync(database, invoiceId, EInvoiceFormat.ZugferdPdf, "einkauf@xn--mller-bau-q9a.example");

        Assert.True(result.Succeeded, string.Join(", ", result.Errors));
        Assert.Contains("RCPT TO:<einkauf@xn--mller-bau-q9a.example>", Assert.Single(smtp.Messages).Envelope);
        Assert.Equal("einkauf@müller-bau.example", (await database.Get<InvoiceService>().GetAsync(invoiceId, ct))!.SentTo);
    }

    /// <summary>Sendet, was die Seite zeigt: einen Entwurf – oder eine schon gestellte Rechnung noch einmal.</summary>
    private static async Task<ServiceResult> SendAsync(ArchiveTestHost host, int id, EInvoiceFormat format,
        string recipient = "einkauf@musterhausen.example", MailText? text = null, Actor? actor = null)
    {
        var ct = TestContext.Current.CancellationToken;
        var invoices = host.Get<InvoiceService>();
        var draft = (await invoices.GetAsync(id, ct))!.IsLocked ? null : await invoices.DocumentAsync(id, ct);
        return await host.Get<InvoiceMailService>().SendInvoiceAsync(id, draft, format, recipient, text, actor ?? ArchiveTestHost.Accountant, ct);
    }

    private static async Task<(InvoiceMailService Service, int InvoiceId)> ArrangeAsync(ArchiveTestHost database, int port, CancellationToken ct)
    {
        await using (var db = database.CreateDb())
        {
            var seller = TestInvoices.Seller();
            db.CompanyProfiles.Add(new CompanyProfile
            {
                Name = seller.Name,
                Street = seller.Street,
                PostalCode = seller.PostalCode,
                City = seller.City,
                VatId = seller.VatId,
                ContactName = seller.ContactName,
                Phone = seller.Phone,
                Email = seller.Email,
                Iban = seller.Iban,
            });
            db.Customers.Add(new Customer
            {
                Name = "Stadt Musterhausen",
                Street = "Rathausplatz 1",
                PostalCode = "20095",
                City = "Hamburg",
                Email = "einkauf@musterhausen.example",
            });
            await db.SaveChangesAsync(ct);
        }

        var smtpSettings = database.Get<SmtpSettingsService>();
        await smtpSettings.SaveAsync(new SmtpForm
        {
            Host = "127.0.0.1",
            Port = port,
            Security = SmtpSecurity.None,
            SenderName = "Muster Software GmbH",
            SenderEmail = "rechnung@muster.example",
        }, ArchiveTestHost.Admin, ct);

        var invoices = database.Get<InvoiceService>();
        var saved = await invoices.SaveAsync(new InvoiceForm
        {
            CustomerId = 1,
            IssueDate = new DateOnly(2026, 11, 3),
            DeliveryDate = new DateOnly(2026, 11, 3),
            DueDate = new DateOnly(2026, 11, 17),
            Lines = [new InvoiceLineForm { Name = "Beratung", Quantity = 2, UnitCode = "HUR", UnitPrice = 95m }],
        }, ArchiveTestHost.Accountant, ct);
        Assert.True(saved.Succeeded, string.Join(", ", saved.Errors));

        return (database.Get<InvoiceMailService>(), saved.Id!.Value);
    }
}
