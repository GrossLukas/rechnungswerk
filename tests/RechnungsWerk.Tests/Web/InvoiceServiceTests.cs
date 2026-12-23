using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Core.Invoicing;
using RechnungsWerk.Tests.Archive;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;
using RechnungsWerk.Web.Services;

namespace RechnungsWerk.Tests.Web;

public sealed class InvoiceServiceTests
{
    private static readonly TimeProvider Time = new FixedTimeProvider(new DateTimeOffset(2026, 11, 3, 9, 0, 0, TimeSpan.Zero));
    private static readonly Actor Staff = new("buchhaltung@example.org", UserRole.Accountant);

    private static async Task<int> SeedAsync(TestDatabase database, bool smallBusiness = false)
    {
        await using var db = database.Create();
        var seller = TestInvoices.Seller(smallBusiness);
        db.CompanyProfiles.Add(new CompanyProfile
        {
            Name = seller.Name,
            Street = seller.Street,
            PostalCode = seller.PostalCode,
            City = seller.City,
            VatId = seller.VatId,
            TaxNumber = seller.TaxNumber,
            ContactName = seller.ContactName,
            Phone = seller.Phone,
            Email = seller.Email,
            Iban = seller.Iban,
            Bic = seller.Bic,
            BankName = seller.BankName,
            IsSmallBusiness = smallBusiness,
        });
        var customer = new Customer
        {
            Name = "Stadt Musterhausen",
            Street = "Rathausplatz 1",
            PostalCode = "20095",
            City = "Hamburg",
            Email = "einkauf@musterhausen.example",
            LeitwegId = "04011000-1234512345-06",
        };
        db.Customers.Add(customer);
        await db.SaveChangesAsync();
        return customer.Id;
    }

    private static InvoiceForm Form(int customerId) => new()
    {
        CustomerId = customerId,
        IssueDate = new DateOnly(2026, 11, 3),
        DeliveryDate = new DateOnly(2026, 10, 31),
        DueDate = new DateOnly(2026, 11, 17),
        Lines =
        [
            new InvoiceLineForm { Name = "Beratung", Quantity = 7.5m, UnitCode = "HUR", UnitPrice = 95m },
            new InvoiceLineForm { Name = "Fachbuch", Quantity = 3m, UnitCode = "C62", UnitPrice = 0.335m, Tax = TaxChoice.Reduced },
        ],
    };

    private static InvoiceService Service(TestDatabase database) => new(database.Factory, database.Ledger(Time), Time);

    private static InvoiceView Written(Invoice invoice) =>
        new EInvoiceReader().Read(new EInvoiceWriter().Write(invoice.ToDocument(), EInvoiceFormat.XRechnungUbl)).View;

    [Fact]
    public async Task Invoice_numbers_are_sequential_and_totals_match_the_generated_xrechnung()
    {
        using var database = new TestDatabase();
        var customerId = await SeedAsync(database);
        var service = Service(database);
        var ct = TestContext.Current.CancellationToken;

        var first = await service.SaveAsync(Form(customerId), Staff, ct);
        var second = await service.SaveAsync(Form(customerId), Staff, ct);

        Assert.True(first.Succeeded, string.Join(", ", first.Errors));
        Assert.True(second.Succeeded, string.Join(", ", second.Errors));
        var invoice = await service.GetAsync(first.Id!.Value, ct);
        Assert.Equal("RE-2026-0001", invoice!.Number);
        Assert.Equal("RE-2026-0002", (await service.GetAsync(second.Id!.Value, ct))!.Number);
        await using (var db = database.Create())
        {
            Assert.Equal(3, (await db.CompanyProfiles.SingleAsync(ct)).NextInvoiceNumber);
        }

        // 7,5 × 95 = 712,50 (19 %) und 3 × 0,335 = 1,01 (7 %, kaufmännisch gerundet)
        Assert.Equal(713.51m, invoice.NetTotal);
        Assert.Equal(713.51m + 135.38m + 0.07m, invoice.GrandTotal);
        Assert.Equal(invoice.GrandTotal, invoice.DuePayable);

        var view = Written(invoice);
        Assert.Equal("RE-2026-0001", view.Number);
        Assert.Equal(invoice.GrandTotal, view.Totals.GrandTotal);
        Assert.Equal("04011000-1234512345-06", view.BuyerReference);
        Assert.Contains("Zahlbar ohne Abzug bis zum 17.11.2026.", view.Payment.Terms);
    }

    [Fact]
    public async Task Issued_invoices_can_neither_be_changed_nor_deleted()
    {
        using var database = new TestDatabase();
        var customerId = await SeedAsync(database);
        var service = Service(database);
        var ct = TestContext.Current.CancellationToken;
        var id = (await service.SaveAsync(Form(customerId), Staff, ct)).Id!.Value;

        await MarkIssuedAsync(database, id, ct);

        var edit = Form(customerId);
        edit.Id = id;
        edit.Note = "geändert";

        Assert.False((await service.SaveAsync(edit, Staff, ct)).Succeeded);
        Assert.False((await service.DeleteAsync(id, Staff, ct)).Succeeded);
        Assert.Null((await service.GetAsync(id, ct))!.Note);
    }

    [Fact]
    public async Task Small_business_invoices_contain_no_vat()
    {
        using var database = new TestDatabase();
        var customerId = await SeedAsync(database, smallBusiness: true);
        var service = Service(database);
        var ct = TestContext.Current.CancellationToken;

        var result = await service.SaveAsync(Form(customerId), Staff, ct);

        var invoice = await service.GetAsync(result.Id!.Value, ct);
        Assert.All(invoice!.Lines, line => Assert.Equal(0m, line.VatRate));
        Assert.Equal(invoice.NetTotal, invoice.GrandTotal);
        var tax = Assert.Single(InvoiceCalculator.Calculate(invoice.ToDocument()).Taxes);
        Assert.Equal("E", tax.CategoryCode);
        Assert.Equal(InvoiceCalculator.SmallBusinessExemptionReason, tax.ExemptionReason);
    }

    [Fact]
    public async Task Zero_rate_without_exemption_reason_is_rejected_with_a_clear_message()
    {
        using var database = new TestDatabase();
        var customerId = await SeedAsync(database);
        var service = Service(database);
        var form = Form(customerId);
        form.Lines[1].Tax = TaxChoice.Exempt;

        var result = await service.SaveAsync(form, Staff, TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Contains("Befreiungsgrund", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Stored_unknown_country_code_gives_a_readable_error_instead_of_a_crash()
    {
        using var database = new TestDatabase();
        var customerId = await SeedAsync(database);
        var service = Service(database);
        var ct = TestContext.Current.CancellationToken;
        var id = (await service.SaveAsync(Form(customerId), Staff, ct)).Id!.Value;
        await using (var db = database.Create())
        {
            // Ältere Daten konnten Codes enthalten, die keine E-Rechnung kennt.
            var stored = await db.Invoices.SingleAsync(i => i.Id == id, ct);
            stored.Buyer = stored.Buyer with { CountryCode = "UK" };
            await db.SaveChangesAsync(ct);
        }

        var invoice = await service.GetAsync(id, ct);

        var error = Assert.Throws<EInvoiceWriteException>(() => Written(invoice!));
        Assert.Contains("„UK“", error.Message, StringComparison.Ordinal);
        Assert.Contains("beim Kunden", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Drafts_follow_a_changed_company_profile_while_issued_invoices_keep_theirs()
    {
        using var database = new TestDatabase();
        var customerId = await SeedAsync(database);
        var service = Service(database);
        var ct = TestContext.Current.CancellationToken;
        var draftId = (await service.SaveAsync(Form(customerId), Staff, ct)).Id!.Value;
        var issuedId = (await service.SaveAsync(Form(customerId), Staff, ct)).Id!.Value;
        await MarkIssuedAsync(database, issuedId, ct);

        await ChangeProfileAsync(database, form =>
        {
            form.Name = "Umbenannt Software GmbH";
            form.Iban = "DE89 3704 0044 0532 0130 00";
        }, ct);

        var draft = await service.GetAsync(draftId, ct);
        var issued = await service.GetAsync(issuedId, ct);
        Assert.Equal("Umbenannt Software GmbH", draft!.Seller.Name);
        Assert.Equal("DE89370400440532013000", draft.Seller.Iban);
        Assert.Equal("Muster Software GmbH", issued!.Seller.Name);
        Assert.Equal("Umbenannt Software GmbH", Written(draft).Seller.Name);
    }

    [Fact]
    public async Task Switching_to_the_small_business_rule_recalculates_drafts()
    {
        using var database = new TestDatabase();
        var customerId = await SeedAsync(database);
        var service = Service(database);
        var ct = TestContext.Current.CancellationToken;
        var draftId = (await service.SaveAsync(Form(customerId), Staff, ct)).Id!.Value;

        await ChangeProfileAsync(database, form => form.IsSmallBusiness = true, ct);

        var draft = await service.GetAsync(draftId, ct);
        Assert.True(draft!.Seller.IsSmallBusiness);
        Assert.Equal(draft.NetTotal, draft.GrandTotal);
        var view = Written(draft);
        Assert.Equal(0m, view.Totals.TaxTotal);
        Assert.Equal(draft.GrandTotal, view.Totals.GrandTotal);
    }

    [Fact]
    public async Task Suggested_payment_terms_follow_a_changed_due_date()
    {
        using var database = new TestDatabase();
        var customerId = await SeedAsync(database);
        var service = Service(database);
        var ct = TestContext.Current.CancellationToken;
        var id = (await service.SaveAsync(Form(customerId), Staff, ct)).Id!.Value;

        var edit = InvoiceForm.From((await service.GetAsync(id, ct))!);
        edit.DueDate = new DateOnly(2026, 12, 2);
        await service.SaveAsync(edit, Staff, ct);

        Assert.Contains("Zahlbar ohne Abzug bis zum 02.12.2026.", Written((await service.GetAsync(id, ct))!).Payment.Terms);
    }

    [Fact]
    public async Task Own_payment_terms_stay_when_the_due_date_changes()
    {
        using var database = new TestDatabase();
        var customerId = await SeedAsync(database);
        var service = Service(database);
        var ct = TestContext.Current.CancellationToken;
        var form = Form(customerId);
        form.PaymentTerms = "Zahlbar innerhalb von 30 Tagen.";
        var id = (await service.SaveAsync(form, Staff, ct)).Id!.Value;

        var edit = InvoiceForm.From((await service.GetAsync(id, ct))!);
        edit.DueDate = new DateOnly(2026, 12, 2);
        await service.SaveAsync(edit, Staff, ct);

        Assert.Equal("Zahlbar innerhalb von 30 Tagen.", edit.PaymentTerms);
        Assert.Equal("Zahlbar innerhalb von 30 Tagen.", (await service.GetAsync(id, ct))!.PaymentTerms);
    }

    [Fact]
    public async Task An_open_invoice_becomes_overdue_and_is_settled_by_the_payment()
    {
        using var scenario = await InvoiceScenario.CreateAsync();
        var ct = TestContext.Current.CancellationToken;
        var draft = await scenario.DraftAsync();
        var id = await scenario.IssuedAsync();
        Assert.Equal(InvoiceState.Draft, (await scenario.RowAsync(draft)).State);

        // Fällig am 05.01.2027: An diesem Tag ist noch nichts versäumt.
        scenario.Host.Clock.Now = new DateTimeOffset(2027, 1, 5, 20, 0, 0, TimeSpan.Zero);
        Assert.Equal(InvoiceState.Open, (await scenario.RowAsync(id)).State);
        scenario.Host.Clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(InvoiceState.Overdue, (await scenario.RowAsync(id)).State);

        var tomorrow = await scenario.Invoices.SetPaidAsync(id, new DateOnly(2027, 1, 7), ArchiveTestHost.Accountant, ct);
        Assert.NotNull(tomorrow.ErrorFor(nameof(Invoice.PaidAt)));
        InvoiceScenario.Refused(await scenario.Invoices.SetPaidAsync(draft, new DateOnly(2027, 1, 6), ArchiveTestHost.Accountant, ct));

        InvoiceScenario.Succeed(await scenario.Invoices.SetPaidAsync(id, new DateOnly(2027, 1, 6), ArchiveTestHost.Accountant, ct));
        var paid = await scenario.RowAsync(id);
        Assert.Equal((InvoiceState.Paid, 0m), (paid.State, paid.OpenAmount));

        InvoiceScenario.Succeed(await scenario.Invoices.SetPaidAsync(id, null, ArchiveTestHost.Accountant, ct));
        Assert.Equal(InvoiceState.Overdue, (await scenario.RowAsync(id)).State);
    }

    [Fact]
    public async Task An_invoice_paid_on_the_spot_is_paid_as_soon_as_it_is_issued()
    {
        using var scenario = await InvoiceScenario.CreateAsync();
        var ct = TestContext.Current.CancellationToken;

        var id = await scenario.IssuedAsync(form => form.PaymentMethod = PaymentMethod.Card);

        var row = await scenario.RowAsync(id);
        Assert.Equal((InvoiceState.Paid, 0m, 1190m), (row.State, row.OpenAmount, row.Amount));
        Assert.Equal((null, InvoiceScenario.Today), (row.Invoice.DueDate, row.Invoice.PaidAt));
        InvoiceScenario.Refused(await scenario.Invoices.SetPaidAsync(id, InvoiceScenario.Today, ArchiveTestHost.Accountant, ct));
    }

    /// <summary>Vorkasse: Das Geld war da, bevor es die Rechnung gab. Bei einem Abschlag gehört der Tag darauf (§ 14 Abs. 4 Satz 1 Nr. 6 UStG).</summary>
    [Fact]
    public async Task A_payment_received_before_the_invoice_keeps_its_date()
    {
        using var scenario = await InvoiceScenario.CreateAsync();
        var ct = TestContext.Current.CancellationToken;
        var received = InvoiceScenario.Today.AddDays(-4);
        void Prepaid(InvoiceForm form) =>
            (form.Kind, form.DeliveryDate, form.PaymentMethod, form.PaidAt) = (InvoiceKind.Partial, null, PaymentMethod.TransferReceived, received);

        var id = await scenario.IssuedAsync(Prepaid);

        var row = await scenario.RowAsync(id);
        Assert.Equal((InvoiceState.Paid, 0m, received), (row.State, row.OpenAmount, row.Invoice.PaidAt));
        var view = await scenario.FileViewAsync(id);
        Assert.Equal((received, (decimal?)0m), (view.TaxPointDate, view.Totals.DuePayable));

        // Eine Rechnung lässt sich vordatieren, der Eingang des Geldes nicht.
        var draft = (await scenario.Invoices.EditFormAsync(await scenario.DraftAsync(Prepaid), ct))!;
        (draft.IssueDate, draft.PaidAt) = (InvoiceScenario.Today.AddDays(3), InvoiceScenario.Today.AddDays(1));
        Assert.Equal("Das Zahlungsdatum liegt in der Zukunft.", (await scenario.Invoices.SaveAsync(draft, ArchiveTestHost.Accountant, ct)).ErrorFor(nameof(InvoiceForm.PaidAt)));

        var open = await scenario.IssuedAsync();
        Assert.Equal("Bitte prüfe das Datum.", InvoiceScenario.Refused(await scenario.Invoices.SetPaidAsync(open, new DateOnly(26, 12, 22), ArchiveTestHost.Accountant, ct)));

        // Doch noch nicht bezahlt: Dann darf die Rechnung das auch nicht behaupten.
        draft.PaymentMethod = PaymentMethod.Transfer;
        var changed = InvoiceScenario.Succeed(await scenario.Invoices.SaveAsync(draft, ArchiveTestHost.Accountant, ct));
        Assert.Null((await scenario.GetAsync(changed)).PaidAt);
    }

    /// <summary>2062 statt 2026: Das Jahr gibt es, nur nicht für eine Rechnung von heute. Zum Jahreswechsel vordatieren geht weiter.</summary>
    [Fact]
    public async Task An_invoice_is_not_dated_beyond_next_year()
    {
        using var scenario = await InvoiceScenario.CreateAsync();
        var ct = TestContext.Current.CancellationToken;
        var form = (await scenario.Invoices.EditFormAsync(await scenario.DraftAsync(), ct))!;

        (form.IssueDate, form.DueDate) = (new DateOnly(2062, 12, 22), new DateOnly(2063, 1, 5));
        Assert.Equal("Bitte prüfe das Datum.", (await scenario.Invoices.SaveAsync(form, ArchiveTestHost.Accountant, ct)).ErrorFor(nameof(InvoiceForm.IssueDate)));

        (form.IssueDate, form.DueDate) = (new DateOnly(2027, 1, 2), new DateOnly(2027, 1, 16));
        InvoiceScenario.Succeed(await scenario.Invoices.SaveAsync(form, ArchiveTestHost.Accountant, ct));
    }

    private static readonly DateOnly November = new(2026, 11, 30);
    private static readonly DateOnly DecemberStart = new(2026, 12, 14);
    private static readonly DateOnly DecemberEnd = new(2026, 12, 18);

    /// <summary>Zwei Leistungen aus verschiedenen Monaten: eine an einem Tag, eine über fünf Tage.</summary>
    private static void TwoMonths(InvoiceForm form)
    {
        form.ServiceMode = ServiceDateMode.PerLine;
        form.Lines[0].ServicePeriodStart = November;
        form.Lines.Add(new InvoiceLineForm { Name = "Wartung", UnitPrice = 50m, ServicePeriodStart = DecemberStart, ServicePeriodEnd = DecemberEnd });
    }

    private static IEnumerable<(DateOnly?, DateOnly?)> Times(Invoice invoice) => invoice.Lines.OrderBy(l => l.Position).Select(l => (l.ServicePeriodStart, l.ServicePeriodEnd));

    [Fact]
    public async Task Service_dates_of_the_lines_frame_the_whole_invoice()
    {
        using var scenario = await InvoiceScenario.CreateAsync();
        var ct = TestContext.Current.CancellationToken;
        (DateOnly?, DateOnly?)[] expected = [(November, November), (DecemberStart, DecemberEnd)];

        var id = await scenario.DraftAsync(TwoMonths);

        var draft = await scenario.GetAsync(id);
        Assert.Equal(expected, Times(draft));
        Assert.Equal((null, November, DecemberEnd), (draft.DeliveryDate, draft.ServicePeriodStart, draft.ServicePeriodEnd));

        // Beim Bearbeiten steht wieder da, was eingetragen war: ein einzelner Tag ohne Ende.
        var form = (await scenario.Invoices.EditFormAsync(id, ct))!;
        Assert.Equal((ServiceDateMode.PerLine, November, null), (form.ServiceMode, form.Lines[0].ServicePeriodStart, form.Lines[0].ServicePeriodEnd));
        Assert.Equal((DecemberStart, DecemberEnd), (form.Lines[1].ServicePeriodStart, form.Lines[1].ServicePeriodEnd));

        InvoiceScenario.Succeed(await scenario.IssueAsync(id, EInvoiceFormat.ZugferdPdf));
        var file = await scenario.FileViewAsync(id);
        Assert.Equal((November, DecemberEnd), (file.PeriodStart, file.PeriodEnd));
        Assert.Equal(expected, file.Lines.Select(l => (l.PeriodStart, l.PeriodEnd)));

        // Ein Storno nennt dieselben Zeiten.
        var cancellation = await scenario.GetAsync(InvoiceScenario.Succeed(await scenario.Issuer.CancelAsync(id, null, ArchiveTestHost.Accountant, ct)));
        Assert.Equal(expected, Times(cancellation));
        Assert.Equal((November, DecemberEnd), (cancellation.ServicePeriodStart, cancellation.ServicePeriodEnd));
    }

    [Fact]
    public async Task A_credit_note_names_the_time_of_what_it_gives_back()
    {
        using var scenario = await InvoiceScenario.CreateAsync();
        var ct = TestContext.Current.CancellationToken;
        var (form, _) = await scenario.Invoices.CreditNoteFormAsync(await scenario.IssuedAsync(TwoMonths), ct);

        form!.Lines.RemoveAt(1);
        var creditNote = await scenario.GetAsync(InvoiceScenario.Succeed(await scenario.Invoices.SaveAsync(form, ArchiveTestHost.Accountant, ct)));

        Assert.Equal([(November, November)], Times(creditNote));
        Assert.Equal((November, November), (creditNote.ServicePeriodStart, creditNote.ServicePeriodEnd));
    }

    [Fact]
    public async Task One_date_for_everything_replaces_the_dates_of_the_lines()
    {
        using var scenario = await InvoiceScenario.CreateAsync();
        var ct = TestContext.Current.CancellationToken;
        var id = await scenario.DraftAsync(TwoMonths);
        var form = (await scenario.Invoices.EditFormAsync(id, ct))!;

        (form.ServiceMode, form.DeliveryDate) = (ServiceDateMode.Date, DecemberEnd);
        InvoiceScenario.Succeed(await scenario.Invoices.SaveAsync(form, ArchiveTestHost.Accountant, ct));

        var draft = await scenario.GetAsync(id);
        Assert.Equal((DecemberEnd, null, null), (draft.DeliveryDate, draft.ServicePeriodStart, draft.ServicePeriodEnd));
        Assert.All(Times(draft), time => Assert.Equal((null, null), time));
    }

    /// <summary>Wer noch keine Zeit kennt, lässt sie bei einem Abschlag offen – auch an nur einer Position.</summary>
    [Fact]
    public async Task A_partial_invoice_may_leave_service_dates_open()
    {
        using var scenario = await InvoiceScenario.CreateAsync();

        var some = await scenario.GetAsync(await scenario.IssuedAsync(form =>
        {
            TwoMonths(form);
            (form.Kind, form.Lines[0].ServicePeriodStart) = (InvoiceKind.Partial, null);
        }));
        var none = await scenario.GetAsync(await scenario.IssuedAsync(form => (form.Kind, form.ServiceMode, form.DeliveryDate) = (InvoiceKind.Partial, ServiceDateMode.PerLine, null)));

        Assert.Equal([(null, null), (DecemberStart, DecemberEnd)], Times(some));
        Assert.Equal((DecemberStart, DecemberEnd), (some.ServicePeriodStart, some.ServicePeriodEnd));
        Assert.Equal((null, null, null), (none.DeliveryDate, none.ServicePeriodStart, none.ServicePeriodEnd));
    }

    [Fact]
    public async Task A_copy_asks_anew_when_each_service_was_rendered()
    {
        using var scenario = await InvoiceScenario.CreateAsync();
        var ct = TestContext.Current.CancellationToken;
        var id = await scenario.DraftAsync(TwoMonths);

        var copy = (await scenario.Invoices.CopyFormAsync(id, (await scenario.Companies.GetAsync(ct))!, ct))!;

        Assert.Equal((ServiceDateMode.Date, InvoiceScenario.Today), (copy.ServiceMode, copy.DeliveryDate));
        Assert.All(copy.Lines, line => Assert.Equal((null, null), (line.ServicePeriodStart, line.ServicePeriodEnd)));
    }

    [Fact]
    public async Task A_copy_takes_over_the_work_but_neither_dates_nor_files_nor_deductions()
    {
        using var scenario = await InvoiceScenario.CreateAsync();
        var ct = TestContext.Current.CancellationToken;
        var partial = await scenario.PaidPartialAsync();
        var id = await scenario.IssuedAsync(form =>
        {
            (form.Kind, form.PartialInvoiceIds) = (InvoiceKind.Final, [partial]);
            (form.ServiceMode, form.ServicePeriodStart, form.ServicePeriodEnd) = (ServiceDateMode.Period, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 20));
            (form.Note, form.PaymentTerms, form.ProjectReference) = ("Danke!", "Sofort fällig.", "Halle 3");
            form.CashDiscounts = [new CashDiscountForm { Days = 7, Percent = 2.5m }];
            form.Lines[0].DiscountPercent = 5m;
            Assert.Null(form.AddFile("nachweis.csv", "a;b"u8.ToArray()));
        });
        scenario.Host.Clock.Advance(TimeSpan.FromDays(30));
        var profile = (await scenario.Companies.GetAsync(ct))!;

        var copy = (await scenario.Invoices.CopyFormAsync(id, profile, ct))!;

        Assert.Equal((null, new DateOnly(2027, 1, 21), new DateOnly(2027, 2, 4)), (copy.Id, copy.IssueDate, copy.DueDate));
        Assert.Equal(new DateOnly(2027, 1, 21), copy.PaidAt);
        Assert.Equal((ServiceDateMode.Date, new DateOnly(2027, 1, 21), null), (copy.ServiceMode, copy.DeliveryDate, copy.ServicePeriodStart));
        Assert.Equal(("Danke!", "Sofort fällig.", "Halle 3", 5m), (copy.Note, copy.PaymentTerms, copy.ProjectReference, copy.Lines[0].DiscountPercent));
        Assert.Equal((7, 2.5m), (copy.CashDiscounts[0].Days, copy.CashDiscounts[0].Percent));
        Assert.Empty(copy.Files);
        Assert.Empty(copy.PartialInvoiceIds);
        Assert.Null(await scenario.Invoices.CopyFormAsync(999, profile, ct));

        // Aus einem Storno wird keine Rechnung mit negativen Mengen, sondern eine neue nach der ursprünglichen.
        var cancellation = InvoiceScenario.Succeed(await scenario.Issuer.CancelAsync(id, null, ArchiveTestHost.Accountant, ct));
        Assert.Equal(10m, (await scenario.Invoices.CopyFormAsync(cancellation, profile, ct))!.Lines[0].Quantity);
    }

    [Fact]
    public async Task Drafts_follow_their_customer_and_take_the_format_that_suits()
    {
        using var scenario = await InvoiceScenario.CreateAsync();
        var draft = await scenario.DraftAsync();
        var issued = await scenario.IssuedAsync();
        Assert.Equal(EInvoiceFormat.ZugferdPdf, (await scenario.GetAsync(draft)).PreferredFormat);

        // Eine Behörde nimmt kein PDF.
        await scenario.ChangeCustomerAsync(form => (form.Name, form.LeitwegId) = ("Stadt Freiburg", "04011000-1234512345-06"));
        var followed = await scenario.GetAsync(draft);
        Assert.Equal(("Stadt Freiburg", "Stadt Freiburg", EInvoiceFormat.XRechnungUbl), (followed.CustomerName, followed.Buyer.Name, followed.PreferredFormat));
        Assert.Equal("Holzbau Beispiel OHG", (await scenario.GetAsync(issued)).Buyer.Name);

        await scenario.ChangeCustomerAsync(form => form.PreferredFormat = EInvoiceFormat.XRechnungCii);
        Assert.Equal(EInvoiceFormat.XRechnungCii, (await scenario.GetAsync(draft)).PreferredFormat);

        await scenario.ChangeCustomerAsync(form => (form.PreferredFormat, form.LeitwegId) = (null, null));
        await scenario.ChangeCompanyAsync(form => form.DefaultFormat = EInvoiceFormat.XRechnungUbl);
        Assert.Equal(EInvoiceFormat.XRechnungUbl, (await scenario.GetAsync(draft)).PreferredFormat);
        // Ohne elektronische Adresse kann es keine XRechnung geben.
        await scenario.ChangeCustomerAsync(form => form.Email = null);
        Assert.Equal(EInvoiceFormat.ZugferdPdf, (await scenario.GetAsync(draft)).PreferredFormat);
    }

    [Fact]
    public async Task A_deleted_draft_leaves_its_number_in_the_journal()
    {
        using var scenario = await InvoiceScenario.CreateAsync();
        var ct = TestContext.Current.CancellationToken;
        var id = await scenario.DraftAsync(form => Assert.Null(form.AddFile("nachweis.csv", "a;b"u8.ToArray())));

        InvoiceScenario.Succeed(await scenario.Invoices.DeleteAsync(id, ArchiveTestHost.Accountant, ct));

        await using var db = scenario.Host.CreateDb();
        Assert.Equal((0, 0, 0), (await db.Invoices.CountAsync(ct), await db.InvoiceLines.CountAsync(ct), await db.InvoiceFiles.CountAsync(ct)));
        var entry = await db.ArchiveJournal.SingleAsync(e => e.Action == ArchiveAction.DraftDeleted, ct);
        Assert.Equal(ArchiveTestHost.Accountant.Name, entry.Actor);
        Assert.Contains("RE-2026-0001", entry.DataJson);
    }

    [Fact]
    public async Task Attachments_of_a_draft_can_be_exchanged()
    {
        using var scenario = await InvoiceScenario.CreateAsync();
        var ct = TestContext.Current.CancellationToken;
        var id = await scenario.DraftAsync(form =>
        {
            Assert.Null(form.AddFile("eins.csv", "1"u8.ToArray()));
            Assert.Null(form.AddFile("zwei.csv", "2"u8.ToArray()));
        });

        var edit = (await scenario.Invoices.EditFormAsync(id, ct))!;
        Assert.Equal([("eins.csv", 1L, false), ("zwei.csv", 1L, false)], edit.Files.Select(f => (f.FileName, f.Size, f.Content is not null)));
        edit.Files.RemoveAt(0);
        Assert.Null(edit.AddFile("drei.csv", "3"u8.ToArray()));
        InvoiceScenario.Succeed(await scenario.Invoices.SaveAsync(edit, ArchiveTestHost.Accountant, ct));

        var attachments = (await scenario.Invoices.DocumentAsync(id, ct))!.Attachments;
        Assert.Equal([("zwei.csv", "2"), ("drei.csv", "3")], attachments.Select(a => (a.FileName, System.Text.Encoding.UTF8.GetString(a.Content))));
    }

    [Fact]
    public async Task Every_field_of_the_form_comes_back_when_editing()
    {
        using var scenario = await InvoiceScenario.CreateAsync();
        var ct = TestContext.Current.CancellationToken;
        await scenario.ChangeCompanyAsync(form => form.CreditorId = "DE98 ZZZ 09999999999");
        await scenario.ChangeCustomerAsync(form => (form.Iban, form.MandateReference) = ("DE89 3704 0044 0532 0130 00", "M-1"));
        var id = await scenario.DraftAsync(form =>
        {
            (form.PaymentMethod, form.PaymentTerms, form.DiscountPercent) = (PaymentMethod.DirectDebit, "Wir buchen ab.", 1.5m);
            (form.BuyerReference, form.OrderReference, form.ContractReference, form.ProjectReference) = ("KST 1", "B-1", "V-1", "P-1");
            (form.Note, form.RetentionNotice, form.TaxExemptionReason) = ("Hinweis", true, "Steuerfrei nach § 4 Nr. 12 UStG");
            (form.HasDeliveryAddress, form.DeliveryName, form.DeliveryStreet) = (true, "Baustelle", "Feldweg 3");
            (form.DeliveryPostalCode, form.DeliveryCity, form.DeliveryCountryCode) = ("5020", "Salzburg", "AT");
            form.CashDiscounts = [new CashDiscountForm { Days = 10, Percent = 2m }, new CashDiscountForm { Days = 5, Percent = 3m }];
            form.Lines.Add(new InvoiceLineForm { Name = "Miete", Description = "Zeile 1\nZeile 2", Quantity = 1m, UnitPrice = 0.125m, DiscountPercent = 2.5m, Tax = TaxChoice.Exempt });
        });

        var form = (await scenario.Invoices.EditFormAsync(id, ct))!;

        Assert.Equal((PaymentMethod.DirectDebit, "Wir buchen ab.", 1.5m), (form.PaymentMethod, form.PaymentTerms, form.DiscountPercent));
        Assert.Equal(("KST 1", "B-1", "V-1", "P-1"), (form.BuyerReference, form.OrderReference, form.ContractReference, form.ProjectReference));
        Assert.Equal(("Hinweis", true, "Steuerfrei nach § 4 Nr. 12 UStG"), (form.Note, form.RetentionNotice, form.TaxExemptionReason));
        Assert.Equal((true, "Baustelle", "Feldweg 3"), (form.HasDeliveryAddress, form.DeliveryName, form.DeliveryStreet));
        Assert.Equal(("5020", "Salzburg", "AT"), (form.DeliveryPostalCode, form.DeliveryCity, form.DeliveryCountryCode));
        Assert.Equal([(5, 3m), (10, 2m)], form.CashDiscounts.Select(d => (d.Days, d.Percent)));
        var line = form.Lines[1];
        Assert.Equal(("Miete", "Zeile 1\nZeile 2", 0.125m, 2.5m, TaxChoice.Exempt), (line.Name, line.Description, line.UnitPrice, line.DiscountPercent, line.Tax));
    }

    private static async Task MarkIssuedAsync(TestDatabase database, int id, CancellationToken ct)
    {
        await using var db = database.Create();
        var stored = await db.Invoices.SingleAsync(i => i.Id == id, ct);
        stored.IssuedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    private static async Task ChangeProfileAsync(TestDatabase database, Action<CompanyForm> change, CancellationToken ct)
    {
        var companies = new CompanyService(database.Factory, database.Ledger(Time), Time);
        var form = CompanyForm.From((await companies.GetAsync(ct))!);
        change(form);
        Assert.True((await companies.SaveAsync(form, Actor.System, ct)).Succeeded);
    }

    [Fact]
    public void Number_prefix_replaces_the_year_placeholder()
    {
        Assert.Equal("RE-2026-0042", InvoiceService.FormatNumber("RE-{Jahr}-", 42, 2026));
        Assert.Equal("0007", InvoiceService.FormatNumber(null, 7, 2026));
        Assert.Equal("2026/12345", InvoiceService.FormatNumber("{jahr}/", 12345, 2026));
    }
}
