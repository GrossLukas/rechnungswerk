using RechnungsWerk.Core.Invoicing;
using RechnungsWerk.Web.Components.Pages.Archive;
using RechnungsWerk.Web.Components.Pages.Business;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Services;

namespace RechnungsWerk.Tests.Web;

/// <summary>Was das Rechnungsformular annimmt und meldet – ohne Datenbank.</summary>
public sealed class InvoiceFormTests
{
    private static InvoiceForm Valid() => new()
    {
        CustomerId = 1,
        IssueDate = new DateOnly(2026, 12, 22),
        DeliveryDate = new DateOnly(2026, 12, 22),
        DueDate = new DateOnly(2027, 1, 5),
        PaidAt = new DateOnly(2026, 12, 22),
        Lines = [new InvoiceLineForm { Name = "Montage", UnitPrice = 100m }],
    };

    private static List<string?> Fields(Action<InvoiceForm> change, bool smallBusiness = false)
    {
        var form = Valid();
        change(form);
        return form.Validate(smallBusiness).Select(e => e.Field).ToList();
    }

    [Fact]
    public void A_plain_invoice_is_fine() => Assert.Empty(Fields(_ => { }));

    [Fact]
    public void Every_wrong_entry_is_reported_at_its_field()
    {
        Assert.Equal(["CustomerId"], Fields(f => f.CustomerId = null));
        Assert.Equal(["Lines"], Fields(f => f.Lines.Clear()));
        Assert.Equal(["DeliveryDate"], Fields(f => f.DeliveryDate = null));
        Assert.Equal(["DueDate"], Fields(f => f.DueDate = f.IssueDate.AddDays(-1)));
        Assert.Equal(["ServicePeriodStart"], Fields(f => (f.ServiceMode, f.ServicePeriodStart) = (ServiceDateMode.Period, f.IssueDate)));
        Assert.Equal(["ServicePeriodEnd"], Fields(f => (f.ServiceMode, f.ServicePeriodStart, f.ServicePeriodEnd) = (ServiceDateMode.Period, f.IssueDate, f.IssueDate.AddDays(-1))));
        Assert.Equal(["DiscountPercent"], Fields(f => f.DiscountPercent = 101m));
        Assert.Equal(["Lines[0].DiscountPercent"], Fields(f => f.Lines[0].DiscountPercent = 1.234m));
        Assert.Equal(["Lines[0].Quantity"], Fields(f => f.Lines[0].Quantity = 0m));
        Assert.Equal(["Lines[0].UnitPrice"], Fields(f => f.Lines[0].UnitPrice = -1m));
        Assert.Equal(["TaxExemptionReason"], Fields(f => f.Lines[0].Tax = TaxChoice.Exempt));
        Assert.Equal(["Note"], Fields(f => f.Note = new string('x', 2001)));
        Assert.Equal(["CashDiscounts[0].Percent", "CashDiscounts[1].Days", "CashDiscounts[2].Days"], Fields(f => f.CashDiscounts =
        [
            new CashDiscountForm { Days = 7, Percent = 0m }, new CashDiscountForm { Days = 15, Percent = 2m }, new CashDiscountForm { Days = 7, Percent = 1m },
        ]));
        Assert.Equal(["DeliveryStreet", "DeliveryPostalCode", "DeliveryCity", "DeliveryCountryCode"],
            Fields(f => (f.HasDeliveryAddress, f.DeliveryCountryCode) = (true, "UK")));
    }

    [Fact]
    public void A_message_goes_away_once_its_field_has_changed()
    {
        var result = ServiceResult.Fail([new FieldError("CustomerId", "Bitte wähle einen Kunden."), new FieldError("Lines[0].Name", "Bitte gib eine Bezeichnung ein."), new FieldError(null, "Allgemein")]);

        var changed = result.Without("CustomerId");

        Assert.Equal(["Bitte gib eine Bezeichnung ein.", "Allgemein"], changed.Errors);
        Assert.Same(changed, changed.Without("Note"));
    }

    /// <summary>Wer eine der Positionen ändert, die nicht zusammenpassen, soll die Meldung nicht bis zum nächsten Speichern sehen.</summary>
    [Fact]
    public void A_message_about_all_lines_goes_away_once_one_of_them_has_changed()
    {
        var result = ServiceResult.Fail([new FieldError("Lines", "Schreib dafür zwei Rechnungen."), new FieldError("Lines[0].Name", "Bitte gib eine Bezeichnung ein.")]);

        Assert.Equal(["Bitte gib eine Bezeichnung ein."], result.Without("Lines[1].Tax").Errors);
    }

    [Theory]
    [InlineData(InvoiceKind.Invoice, InvoiceState.Open, "22.12.2026 · Holzbau Beispiel OHG")]
    [InlineData(InvoiceKind.Final, InvoiceState.Paid, "22.12.2026 · Holzbau Beispiel OHG · Schlussrechnung")]
    [InlineData(InvoiceKind.CreditNote, InvoiceState.Draft, "22.12.2026 · Holzbau Beispiel OHG · Gutschrift")]
    // Der Status daneben heißt schon „Gutschrift“ und „Storno“.
    [InlineData(InvoiceKind.CreditNote, InvoiceState.Settled, "22.12.2026 · Holzbau Beispiel OHG")]
    [InlineData(InvoiceKind.Cancellation, InvoiceState.Settled, "22.12.2026 · Holzbau Beispiel OHG")]
    public void The_list_names_the_kind_unless_the_status_does(InvoiceKind kind, InvoiceState state, string detail) =>
        Assert.Equal(detail, InvoiceList.Detail(new InvoiceRow(new Invoice
        {
            Number = "RE-2026-0001", Kind = kind, IssueDate = new DateOnly(2026, 12, 22), CustomerName = "Holzbau Beispiel OHG",
            Seller = TestInvoices.Seller(), Buyer = TestInvoices.Sample().Buyer,
            IssuedAt = state == InvoiceState.Draft ? null : DateTime.UnixEpoch, ArchiveDocumentId = 1,
        }, state, 0m)));

    [Fact]
    public void Some_rules_do_not_apply_to_every_kind_of_invoice()
    {
        // Bei einem Abschlag steht die Leistung noch aus, und eine Gutschrift nennt die Rechnung, um die es geht.
        Assert.Empty(Fields(f => (f.Kind, f.DeliveryDate) = (InvoiceKind.Partial, null)));
        Assert.Empty(Fields(f => (f.Kind, f.DeliveryDate) = (InvoiceKind.CreditNote, null)));
        // Eine Lieferung in ein anderes EU-Land braucht ihr Datum trotzdem.
        Assert.Equal(["DeliveryDate"], Fields(f => (f.Kind, f.DeliveryDate, f.Lines[0].Tax) = (InvoiceKind.Partial, null, TaxChoice.IntraCommunity)));
        // Schon bezahlt: Fälligkeit und Skonto fragt niemand mehr.
        Assert.Empty(Fields(f => (f.PaymentMethod, f.DueDate, f.CashDiscounts) = (PaymentMethod.Card, f.IssueDate.AddDays(-9), [new CashDiscountForm { Days = 0 }])));
        // Beim Kleinunternehmer steht der Grund der Befreiung fest.
        Assert.Empty(Fields(f => f.Lines[0].Tax = TaxChoice.Exempt, smallBusiness: true));
        // Eine negative Menge ist ein Abzug.
        Assert.Empty(Fields(f => f.Lines.Add(new InvoiceLineForm { Name = "Rückgabe", Quantity = -1m, UnitPrice = 20m })));
    }

    [Fact]
    public void An_invoice_that_is_already_paid_says_since_when()
    {
        Assert.All(Enum.GetValues<PaymentMethod>().Where(m => m.IsAlreadyPaid()), method =>
        {
            Assert.Empty(Fields(f => (f.PaymentMethod, f.PaidAt) = (method, f.IssueDate.AddDays(-9))));
            Assert.Equal(["PaidAt"], Fields(f => (f.PaymentMethod, f.PaidAt) = (method, null)));
            Assert.Equal(["PaidAt"], Fields(f => (f.PaymentMethod, f.PaidAt) = (method, f.IssueDate.AddDays(1))));
        });
        // Wer noch zahlen muss, den fragt niemand danach.
        Assert.Empty(Fields(f => f.PaidAt = null));
        Assert.Empty(Fields(f => (f.Kind, f.PaymentMethod, f.PaidAt) = (InvoiceKind.CreditNote, PaymentMethod.Card, null)));
    }

    /// <summary>Die Fälligkeit rückt mit, solange sie noch der Vorschlag ist. Wann das Geld kam, ändert ein anderes Rechnungsdatum nicht.</summary>
    [Fact]
    public void The_proposed_due_date_follows_the_invoice_date()
    {
        var form = Valid();

        form.ChangeIssueDate(Day(23), paymentDays: 14);
        Assert.Equal((Day(23), new DateOnly(2027, 1, 6), Day(22)), (form.IssueDate, form.DueDate, form.PaidAt));

        form.DueDate = Day(31);
        form.ChangeIssueDate(Day(24), paymentDays: 14);
        Assert.Equal((Day(24), Day(31)), (form.IssueDate, form.DueDate));
    }

    /// <summary>Aus „23.12.26“ macht der Browser das Jahr 26. Ohne Prüfung stünde 23.12.0026 auf der Rechnung.</summary>
    [Fact]
    public void A_date_from_another_century_is_questioned()
    {
        var typed = new DateOnly(26, 12, 22);

        Assert.All(new (string Field, Action<InvoiceForm> Change)[]
        {
            ("IssueDate", f => f.IssueDate = typed),
            ("IssueDate", f => f.IssueDate = new DateOnly(2206, 12, 22)),
            ("DueDate", f => f.DueDate = typed),
            ("DeliveryDate", f => f.DeliveryDate = typed),
            ("ServicePeriodStart", f => (f.ServiceMode, f.ServicePeriodStart, f.ServicePeriodEnd) = (ServiceDateMode.Period, typed, Day(22))),
            ("ServicePeriodEnd", f => (f.ServiceMode, f.ServicePeriodStart, f.ServicePeriodEnd) = (ServiceDateMode.Period, Day(1), typed)),
            ("PaidAt", f => (f.PaymentMethod, f.PaidAt) = (PaymentMethod.Card, typed)),
            ("Lines[0].ServicePeriodStart", f => (f.ServiceMode, f.Lines[0].ServicePeriodStart) = (ServiceDateMode.PerLine, typed)),
            ("Lines[0].ServicePeriodEnd", f =>
                (f.ServiceMode, f.Lines[0].ServicePeriodStart, f.Lines[0].ServicePeriodEnd) = (ServiceDateMode.PerLine, Day(1), typed)),
        }, wrong =>
        {
            var form = Valid();
            wrong.Change(form);
            Assert.Contains(new FieldError(wrong.Field, "Bitte prüfe das Datum."), form.Validate(smallBusiness: false));
        });
        // Was gerade nicht zu sehen ist, kann auch niemand verbessern.
        Assert.Empty(Fields(f => (f.ServicePeriodStart, f.PaidAt, f.Lines[0].ServicePeriodStart) = (typed, typed, typed)));
    }

    /// <summary>Fälligkeit und Skontofrist werden schon beim Tippen mitgerechnet, auch vom letzten Tag des Kalenders aus.</summary>
    [Fact]
    public void The_last_day_of_the_calendar_breaks_nothing()
    {
        var form = Valid();
        form.CashDiscounts = [new CashDiscountForm { Days = 7, Percent = 2m }];

        form.ChangeIssueDate(DateOnly.MaxValue, paymentDays: 14);
        Assert.Contains(new FieldError("IssueDate", "Bitte prüfe das Datum."), form.Validate(smallBusiness: false));

        form.ChangeIssueDate(Day(23), paymentDays: 14);
        Assert.Equal((Day(23), new DateOnly(2027, 1, 6)), (form.IssueDate, form.DueDate));
        Assert.Empty(form.Validate(smallBusiness: false));
    }

    private static readonly Article Lath = new() { Name = "Dachlatte", UnitPrice = 1.5m, UnitCode = "MTR", VatCategory = VatCategory.Standard, VatRate = 19m };

    private static DateOnly Day(int day) => new(2026, 12, day);

    private static IEnumerable<(DateOnly? Start, DateOnly? End)> Times(InvoiceForm form) => form.Lines.Select(l => (l.ServicePeriodStart, l.ServicePeriodEnd));

    [Fact]
    public void Every_line_can_have_its_own_service_date()
    {
        static List<string?> PerLine(Action<InvoiceForm> change) => Fields(form =>
        {
            (form.ServiceMode, form.DeliveryDate, form.Lines[0].ServicePeriodStart) = (ServiceDateMode.PerLine, null, Day(3));
            change(form);
        });

        Assert.Empty(PerLine(_ => { }));
        Assert.Empty(PerLine(f => f.Lines[0].ServicePeriodEnd = Day(5)));
        Assert.Equal(["Lines[0].ServicePeriodStart"], PerLine(f => f.Lines[0].ServicePeriodStart = null));
        Assert.Equal(["Lines[1].ServicePeriodStart"], PerLine(f => f.Lines.Add(new InvoiceLineForm { Name = "Anfahrt" })));
        Assert.Equal(["Lines[0].ServicePeriodEnd"], PerLine(f => f.Lines[0].ServicePeriodEnd = Day(2)));
        // Bei einem Abschlag darf die Zeit fehlen – ein Ende ohne Beginn sagt aber nichts.
        Assert.Empty(PerLine(f => (f.Kind, f.Lines[0].ServicePeriodStart) = (InvoiceKind.Partial, null)));
        Assert.Equal(["Lines[0].ServicePeriodStart"], PerLine(f => (f.Kind, f.Lines[0].ServicePeriodStart, f.Lines[0].ServicePeriodEnd) = (InvoiceKind.Partial, null, Day(5))));
        // Gilt eine Zeit für alles, zählt nicht mehr, was an den Positionen stand.
        Assert.Empty(PerLine(f => (f.ServiceMode, f.DeliveryDate, f.Lines[0].ServicePeriodEnd) = (ServiceDateMode.Date, Day(3), Day(2))));
    }

    [Fact]
    public void Lines_start_with_the_service_date_of_the_whole_invoice()
    {
        var form = Valid();
        form.Lines.Add(new InvoiceLineForm { Name = "Anfahrt", ServicePeriodStart = Day(20) });

        form.ChangeServiceMode(ServiceDateMode.PerLine);
        Assert.Equal([(Day(22), null), (Day(20), null)], Times(form));

        (form.ServiceMode, form.ServicePeriodStart, form.ServicePeriodEnd) = (ServiceDateMode.Period, Day(1), Day(15));
        form.Lines[0].ServicePeriodStart = null;
        form.ChangeServiceMode(ServiceDateMode.PerLine);
        Assert.Equal([(Day(1), Day(15)), (Day(20), null)], Times(form));
    }

    [Fact]
    public void A_new_line_continues_with_the_last_service_date()
    {
        var form = Valid();
        form.Lines[0].Tax = TaxChoice.ReverseCharge;
        form.AddLine();
        form.ChangeServiceMode(ServiceDateMode.PerLine);
        (form.Lines[1].ServicePeriodStart, form.Lines[1].ServicePeriodEnd) = (Day(3), Day(4));

        form.AddLine();
        form.AddArticle(Lath);

        Assert.Equal([(Day(22), null), (Day(3), Day(4)), (Day(3), Day(4)), (Day(3), Day(4))], Times(form));
        Assert.Equal([TaxChoice.ReverseCharge, TaxChoice.ReverseCharge, TaxChoice.ReverseCharge, TaxChoice.Full], form.Lines.Select(l => l.Tax));
    }

    /// <summary>Ein Artikel nimmt den Platz der leeren Position ein, mit der eine neue Rechnung beginnt – samt ihrer Zeit.</summary>
    [Fact]
    public void An_article_replaces_the_empty_line_an_invoice_starts_with()
    {
        var form = Valid();
        form.Lines = [new InvoiceLineForm()];
        form.ChangeServiceMode(ServiceDateMode.PerLine);

        form.AddArticle(Lath);
        form.AddArticle(Lath);

        Assert.Equal(["Dachlatte", "Dachlatte"], form.Lines.Select(l => l.Name));
        Assert.Equal([(Day(22), null), (Day(22), null)], Times(form));
    }

    /// <summary>Wer umschaltet, sieht die Zeitfelder der Positionen nicht mehr – ihre Meldungen dürfen dann nicht stehen bleiben.</summary>
    [Fact]
    public void Messages_about_the_service_date_go_with_their_fields()
    {
        var form = Valid();
        form.CustomerId = null;
        form.ServiceMode = ServiceDateMode.PerLine;
        form.Lines[0].Name = "";

        var result = ServiceResult.Fail(form.Validate(false)).Without(InvoiceForm.IsServiceDate);

        Assert.Equal(["CustomerId", "Lines[0].Name"], result.Problems.Select(p => p.Field));
        Assert.True(InvoiceForm.IsServiceDate("DeliveryDate"));
        Assert.False(InvoiceForm.IsServiceDate("Lines"));
    }

    [Fact]
    public void Only_the_chosen_service_dates_go_onto_the_invoice()
    {
        var form = Valid();
        form.Lines[0].ServicePeriodStart = Day(1);

        Assert.Null(form.ToItems(false).Single().ServicePeriodStart);

        form.ChangeServiceMode(ServiceDateMode.PerLine);
        var item = form.ToItems(false).Single();
        Assert.Equal((Day(1), Day(1)), (item.ServicePeriodStart, item.ServicePeriodEnd));
    }

    [Fact]
    public void Services_outside_the_scope_of_vat_need_their_own_invoice()
    {
        var mixed = Fields(f => f.Lines.Add(new InvoiceLineForm { Name = "Beratung", UnitPrice = 1m, Tax = TaxChoice.OutOfScope }));

        Assert.Equal(["Lines"], mixed);
        Assert.Empty(Fields(f => f.Lines[0].Tax = TaxChoice.OutOfScope));
    }

    [Fact]
    public void Only_one_reason_for_leaving_out_the_tax_fits_on_an_invoice()
    {
        IEnumerable<string?> Mixed(TaxChoice first, TaxChoice second, bool smallBusiness = false) => Fields(f =>
        {
            f.TaxExemptionReason = "Steuerfrei nach § 4 Nr. 12 UStG";
            f.Lines[0].Tax = first;
            f.Lines.Add(new InvoiceLineForm { Name = "Truhe", UnitPrice = 1m, Tax = second });
        }, smallBusiness);

        Assert.Equal(["Lines"], Mixed(TaxChoice.Exempt, TaxChoice.MarginUsedGoods));
        Assert.Equal(["Lines"], Mixed(TaxChoice.MarginArt, TaxChoice.MarginCollectibles));
        Assert.Empty(Mixed(TaxChoice.MarginUsedGoods, TaxChoice.Full));
        Assert.Empty(Mixed(TaxChoice.MarginArt, TaxChoice.MarginCollectibles, smallBusiness: true));
    }

    [Fact]
    public void Every_tax_treatment_can_be_chosen()
    {
        Assert.Equal(Enum.GetValues<VatCategory>(), TaxChoices.All.Select(c => c.Category()).Distinct().Order());
    }

    [Fact]
    public void Tax_choices_survive_the_way_into_the_database_and_back()
    {
        Assert.All(TaxChoices.All, choice => Assert.Equal(choice, TaxChoices.From(choice.Category(), choice.Rate())));
    }

    [Fact]
    public void Tax_choices_can_be_told_apart_in_a_narrow_column() =>
        Assert.Equal(TaxChoices.All.Count, TaxChoices.All.Select(c => c.Label()).Select(l => l[..Math.Min(l.Length, 8)]).Distinct().Count());

    [Fact]
    public void Only_files_that_may_travel_with_an_invoice_are_attached()
    {
        var form = Valid();

        Assert.Contains("kann nicht beiliegen", form.AddFile("programm.exe", "MZ"u8.ToArray()));
        Assert.Contains("ist leer", form.AddFile("leer.pdf", []));
        Assert.Contains("passt nicht zur Endung", form.AddFile("bild.pdf", TestInvoices.Pixel));
        Assert.Null(form.AddFile("Aufmaß 1. OG.pdf", "%PDF-1.7"u8.ToArray()));
        Assert.Null(form.AddFile("Aufmaß 1. OG.PDF", "%PDF-1.7"u8.ToArray()));
        Assert.Equal([("Aufmass_1._OG.pdf", "Aufmaß 1. OG"), ("Aufmass_1._OG-2.pdf", "Aufmaß 1. OG")], form.Files.Select(f => (f.FileName, f.Description)));
        Assert.All(form.Files, f => Assert.Equal("application/pdf", f.MimeType));

        var big = new byte[OutgoingAttachments.MaxTotalBytes];
        "%PDF-1.7"u8.CopyTo(big);
        Assert.Contains("10 MB", form.AddFile("groß.pdf", big));
        while (form.Files.Count < OutgoingAttachments.MaxCount)
        {
            Assert.Null(form.AddFile("a.csv", "x"u8.ToArray()));
        }

        Assert.Contains("Mehr als 20", form.AddFile("a.csv", "x"u8.ToArray()));
        Assert.Equal(OutgoingAttachments.MaxCount, form.Files.Select(f => f.FileName).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void The_list_filter_lives_in_the_address()
    {
        static InvoiceRow Row(string number, string customer, InvoiceState state) => new(
            new Invoice { Number = number, CustomerName = customer, Seller = TestInvoices.Seller(), Buyer = TestInvoices.Sample().Buyer }, state, 0m);
        InvoiceRow[] rows =
        [
            Row("RE-1", "Huber GmbH", InvoiceState.Draft), Row("RE-2", "Müller KG", InvoiceState.Open), Row("RE-3", "Huber GmbH", InvoiceState.Overdue),
            Row("RE-4", "Huber GmbH", InvoiceState.Paid), Row("RE-5", "Müller KG", InvoiceState.Cancelled), Row("RE-6", "Müller KG", InvoiceState.Settled),
        ];
        string Numbers(string? q, string? status) => string.Join(' ', InvoiceListState.Parse(q, status).Apply(rows).Select(r => r.Invoice.Number[3..]));

        Assert.Equal("1 2 3 4 5 6", Numbers(null, null));
        Assert.Equal("1 2 3 4 5 6", Numbers("  ", "unsinn"));
        Assert.Equal("1", Numbers(null, "entwurf"));
        Assert.Equal("2 3", Numbers(null, "offen"));
        Assert.Equal("3", Numbers(null, "UEBERFAELLIG"));
        Assert.Equal("4", Numbers(null, "bezahlt"));
        Assert.Equal("5", Numbers(null, "storniert"));
        Assert.Equal("3", Numbers("huber", "offen"));
        Assert.Equal("3", Numbers("re-3 hub", null));

        Assert.Equal("", InvoiceListState.Parse(null, null).ToQueryString());
        Assert.Equal("?status=ueberfaellig&q=M%C3%BCller%20%26%20Co", new InvoiceListState(" Müller & Co ", InvoiceFilter.Overdue).ToQueryString());
        Assert.All(Enum.GetValues<InvoiceFilter>().Skip(1), filter =>
            Assert.Equal(filter, InvoiceListState.Parse(null, new InvoiceListState("", filter).ToQueryString()["?status=".Length..]).Filter));
    }

    [Fact]
    public void A_printed_list_says_what_it_shows()
    {
        var day = new DateOnly(2026, 12, 23);

        Assert.Equal("1 Rechnung · Stand 23.12.2026", new InvoiceListState(" ", InvoiceFilter.All).PrintTitle(1, day));
        Assert.Equal("7 Rechnungen · Überfällig · Suche „Müller“ · Stand 23.12.2026", new InvoiceListState(" Müller ", InvoiceFilter.Overdue).PrintTitle(7, day));
        Assert.Equal("Archiv · 18 Belege · Stand 23.12.2026", ArchiveListState.Empty.PrintTitle(18, 18, day));
        // „Mehr anzeigen“ gibt es auf Papier nicht: Ein Ausschnitt muss dort als solcher zu erkennen sein.
        Assert.Equal("Archiv · die neuesten 50 von 120 Belegen · Angaben fehlen · 2025 · Suche „Strom“ · Stand 23.12.2026",
            new ArchiveListState("Strom", ArchiveFilter.LacksDetails, 2025).PrintTitle(50, 120, day));
    }
}
