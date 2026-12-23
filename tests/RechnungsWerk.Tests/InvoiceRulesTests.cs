using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Core.Invoicing;

namespace RechnungsWerk.Tests;

/// <summary>Was Gesetz oder Norm verlangen, muss vor dem Stellen auffallen – und die Meldung muss sagen, wo es zu beheben ist.</summary>
public sealed class InvoiceRulesTests
{
    private static readonly InvoiceDocument Valid = TestInvoices.BusinessCases["Schlussrechnung"] with { Kind = InvoiceKind.Invoice, Prepayments = [] };

    public static TheoryData<string> Cases() => [.. TestInvoices.BusinessCases.Keys];

    [Theory]
    [MemberData(nameof(Cases))]
    public void Complete_invoices_have_no_problems(string name)
    {
        Assert.All(Enum.GetValues<EInvoiceFormat>(), format => Assert.Empty(InvoiceRules.Check(TestInvoices.BusinessCases[name], format)));
    }

    [Fact]
    public void Company_needs_a_tax_number_or_vat_id() =>
        AssertProblem(InvoiceProblemSource.Company, "Steuernummer und USt-IdNr.", Valid with { Seller = Valid.Seller with { VatId = null, TaxNumber = " " } });

    [Fact]
    public void Company_needs_address_and_contact()
    {
        AssertProblem(InvoiceProblemSource.Company, "Name oder Anschrift", Valid with { Seller = Valid.Seller with { City = "" } });
        AssertProblem(InvoiceProblemSource.Company, "Ansprechperson", Valid with { Seller = Valid.Seller with { Phone = "" } });
    }

    [Fact]
    public void Unknown_countries_are_named()
    {
        AssertProblem(InvoiceProblemSource.Company, "„XX“", Valid with { Seller = Valid.Seller with { CountryCode = "XX" } });
        AssertProblem(InvoiceProblemSource.Customer, "„D“", Valid with { Buyer = Valid.Buyer with { CountryCode = "D" } });
    }

    /// <summary>Die Norm kennt für alles ohne Steuer nur eine Gruppe mit einem Grund.</summary>
    [Theory]
    [InlineData(VatCategory.Exempt, VatCategory.MarginUsedGoods, false)]
    [InlineData(VatCategory.MarginArt, VatCategory.MarginCollectibles, false)]
    [InlineData(VatCategory.MarginArt, VatCategory.MarginArt, true)]
    [InlineData(VatCategory.MarginUsedGoods, VatCategory.Standard, true)]
    [InlineData(VatCategory.MarginUsedGoods, VatCategory.ZeroRated, true)]
    public void Only_one_reason_for_leaving_out_the_tax_fits_on_an_invoice(VatCategory first, VatCategory second, bool allowed)
    {
        var document = Valid with
        {
            TaxExemptionReason = "Steuerfrei nach § 4 Nr. 12 UStG",
            Lines = [Valid.Lines[0] with { VatCategory = first }, Valid.Lines[0] with { VatCategory = second }],
        };

        if (allowed)
        {
            Assert.Empty(Check(document));
            return;
        }

        AssertProblem(InvoiceProblemSource.Invoice, "zwei Rechnungen", document);
        // Beim Kleinunternehmer steht der Grund fest, gleich was an den Positionen steht.
        Assert.Empty(Check(document with { Seller = document.Seller with { IsSmallBusiness = true } }));
    }

    [Theory]
    [InlineData(VatCategory.IntraCommunity)]
    [InlineData(VatCategory.Export)]
    public void Deliveries_abroad_need_the_vat_id_of_the_company(VatCategory category)
    {
        var document = Valid with
        {
            Seller = Valid.Seller with { VatId = null },
            Buyer = Valid.Buyer with { CountryCode = category == VatCategory.Export ? "CH" : "FR", VatId = "FR12345678901" },
            Lines = [Valid.Lines[0] with { VatCategory = category }],
        };

        AssertProblem(InvoiceProblemSource.Company, "deine USt-IdNr.", document);
    }

    [Fact]
    public void Out_of_scope_needs_a_tax_or_register_number()
    {
        var document = Valid with { Seller = Valid.Seller with { TaxNumber = null }, Lines = [Valid.Lines[0] with { VatCategory = VatCategory.OutOfScope }] };

        AssertProblem(InvoiceProblemSource.Company, "nicht steuerbare", document);
        Assert.Empty(Check(document with { Seller = document.Seller with { RegisterNumber = "HRB 1" } }));
    }

    [Fact]
    public void Direct_debit_needs_creditor_id_iban_and_mandate()
    {
        var document = Valid with { PaymentMethod = PaymentMethod.DirectDebit, Buyer = Valid.Buyer with { Iban = "DE00" } };

        Assert.Equal(["Gläubiger-ID", "gültige IBAN", "Mandatsreferenz"],
            Check(document).Select(p => new[] { "Gläubiger-ID", "gültige IBAN", "Mandatsreferenz" }.Single(p.Message.Contains)));
    }

    [Fact]
    public void Xrechnung_needs_an_electronic_address_zugferd_does_not()
    {
        var document = Valid with { Buyer = Valid.Buyer with { Email = null, LeitwegId = null } };

        Assert.Contains("E-Mail-Adresse oder Leitweg-ID", Assert.Single(InvoiceRules.Check(document, EInvoiceFormat.XRechnungUbl)).Message, StringComparison.Ordinal);
        Assert.Contains("E-Mail-Adresse oder Leitweg-ID", Assert.Single(InvoiceRules.Check(document, EInvoiceFormat.XRechnungCii)).Message, StringComparison.Ordinal);
        Assert.Empty(InvoiceRules.Check(document, EInvoiceFormat.ZugferdPdf));
    }

    [Fact]
    public void Reverse_charge_needs_vat_id_or_register_number_of_the_customer()
    {
        var document = Valid with { Buyer = Valid.Buyer with { VatId = null }, Lines = [Valid.Lines[0] with { VatCategory = VatCategory.ReverseCharge }] };

        AssertProblem(InvoiceProblemSource.Customer, "Schuldet der Kunde die Steuer", document);
        Assert.Empty(Check(document with { Buyer = document.Buyer with { RegisterNumber = "HRB 1" } }));
    }

    [Fact]
    public void Services_for_a_company_elsewhere_in_the_union_need_both_vat_ids()
    {
        var document = Valid with
        {
            Buyer = Valid.Buyer with { CountryCode = "AT", VatId = "ATU12345675", RegisterNumber = "FN 123456a" },
            Lines = [Valid.Lines[0] with { VatCategory = VatCategory.ReverseCharge }],
        };

        Assert.Empty(Check(document));
        AssertProblem(InvoiceProblemSource.Customer, "seine USt-IdNr.", document with { Buyer = document.Buyer with { VatId = null } });
        AssertProblem(InvoiceProblemSource.Company, "deine USt-IdNr.", document with { Seller = document.Seller with { VatId = null } });
    }

    [Theory]
    [InlineData("AT", true)]
    [InlineData("XI", true)]
    [InlineData("DE", false)]
    [InlineData("CH", false)]
    [InlineData("GB", false)]
    public void Intra_community_delivery_goes_to_another_member_state(string country, bool allowed)
    {
        var document = Valid with
        {
            Buyer = Valid.Buyer with { CountryCode = country, VatId = "ATU12345675" },
            Lines = [Valid.Lines[0] with { VatCategory = VatCategory.IntraCommunity }],
        };

        Assert.Equal(allowed, Check(document).Count == 0);
    }

    [Theory]
    [InlineData("CH", true)]
    [InlineData("GB", true)]
    [InlineData("FR", false)]
    [InlineData("XI", false)]
    [InlineData("DE", false)]
    public void Export_leaves_the_european_union(string country, bool allowed)
    {
        // Entscheidend ist, wohin die Ware geht – nicht, wo der Kunde sitzt.
        var document = Valid with
        {
            DeliverTo = new DeliveryAddress { Street = "Hafen 1", PostalCode = "1000", City = "Ort", CountryCode = country },
            Lines = [Valid.Lines[0] with { VatCategory = VatCategory.Export }],
        };

        Assert.Equal(allowed, Check(document).Count == 0);
    }

    [Fact]
    public void Lines_need_name_price_unit_and_rate()
    {
        var line = Valid.Lines[0];
        AssertProblem(InvoiceProblemSource.Invoice, "mindestens eine Position", Valid with { Lines = [] });
        AssertProblem(InvoiceProblemSource.Invoice, "Position 2 hat keine Bezeichnung", Valid with { Lines = [line, line with { Name = " " }] });
        AssertProblem(InvoiceProblemSource.Invoice, "negativen Preis", Valid with { Lines = [line, line with { UnitPrice = -5m }] });
        AssertProblem(InvoiceProblemSource.Invoice, "„QQQ“", Valid with { Lines = [line with { UnitCode = "QQQ" }] });
        AssertProblem(InvoiceProblemSource.Invoice, "keinen Steuersatz", Valid with { Lines = [line with { VatRate = 0m }] });
    }

    [Fact]
    public void Exempt_lines_need_a_reason_except_for_small_businesses()
    {
        var document = Valid with { Lines = [Valid.Lines[0] with { VatCategory = VatCategory.Exempt }] };

        AssertProblem(InvoiceProblemSource.Invoice, "Befreiungsgrund", document);
        Assert.Empty(Check(document with { Seller = document.Seller with { IsSmallBusiness = true } }));
    }

    [Fact]
    public void Out_of_scope_does_not_mix_with_other_lines() =>
        AssertProblem(InvoiceProblemSource.Invoice, "zwei Rechnungen", Valid with { Lines = [Valid.Lines[0], Valid.Lines[1] with { VatCategory = VatCategory.OutOfScope }] });

    [Fact]
    public void Service_date_is_required_except_for_partial_invoices_and_corrections()
    {
        var document = Valid with { DeliveryDate = null, ServicePeriodStart = new DateOnly(2026, 10, 1) };

        AssertProblem(InvoiceProblemSource.Invoice, "Leistungsdatum", document);
        AssertProblem(InvoiceProblemSource.Invoice, "Leistungsdatum", document with { Kind = InvoiceKind.Final });
        Assert.Empty(Check(document with { Kind = InvoiceKind.Partial }));
        var corrected = new InvoiceReference("1", new DateOnly(2026, 1, 1));
        Assert.Empty(Check(document with { Kind = InvoiceKind.CreditNote, CorrectedInvoice = corrected }));
        Assert.Empty(Check(document with { Kind = InvoiceKind.Cancellation, CorrectedInvoice = corrected }));
    }

    /// <summary>Ohne Lieferzeitpunkt weist der Empfänger die Datei ab (BR-IC-11) – auch die für einen Abschlag.</summary>
    [Fact]
    public void Supplies_to_other_member_states_always_need_the_service_date()
    {
        var supply = TestInvoices.BusinessCases["Lieferung in die EU"];

        Assert.Empty(Check(supply with { Kind = InvoiceKind.Partial }));
        AssertProblem(InvoiceProblemSource.Invoice, "Leistungsdatum",
            supply with { Kind = InvoiceKind.Partial, DeliveryDate = null, ServicePeriodStart = null, ServicePeriodEnd = null });
    }

    [Fact]
    public void Corrections_name_the_corrected_invoice() =>
        AssertProblem(InvoiceProblemSource.Invoice, "welche Rechnung", Valid with { Kind = InvoiceKind.CreditNote });

    [Fact]
    public void Negative_totals_are_left_to_cancellations()
    {
        var document = Valid with { Lines = [Valid.Lines[0] with { Quantity = -1m }] };

        AssertProblem(InvoiceProblemSource.Invoice, "Gesamtbetrag ist negativ", document);
        Assert.Empty(Check(document with { Kind = InvoiceKind.Cancellation, CorrectedInvoice = new InvoiceReference("1", new DateOnly(2026, 1, 1)) }));
    }

    [Fact]
    public void Attachments_have_unique_names_and_allowed_types()
    {
        var pdf = new InvoiceAttachment("Nachweis.pdf", "application/pdf", [1]);
        AssertProblem(InvoiceProblemSource.Invoice, "denselben Namen", Valid with { Attachments = [pdf, pdf with { FileName = "NACHWEIS.PDF" }] });
        AssertProblem(InvoiceProblemSource.Invoice, "Setup.exe", Valid with { Attachments = [new InvoiceAttachment("Setup.exe", "application/octet-stream", [1])] });
    }

    [Fact]
    public void Writer_refuses_incomplete_invoices_with_the_same_message()
    {
        var document = Valid with { DeliveryDate = null };

        var error = Assert.Throws<EInvoiceWriteException>(() => new EInvoiceWriter().Write(document, EInvoiceFormat.ZugferdPdf));

        Assert.Equal(Assert.Single(Check(document)).Message, error.Message);
    }

    private static IReadOnlyList<InvoiceProblem> Check(InvoiceDocument document) => InvoiceRules.Check(document, EInvoiceFormat.XRechnungUbl);

    private static void AssertProblem(InvoiceProblemSource source, string message, InvoiceDocument document)
    {
        var problem = Assert.Single(Check(document));
        Assert.Equal(source, problem.Source);
        Assert.Contains(message, problem.Message, StringComparison.Ordinal);
    }
}
