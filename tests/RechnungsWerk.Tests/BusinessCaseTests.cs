using System.Globalization;
using System.Text;
using System.Xml.Linq;
using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Core.Invoicing;

namespace RechnungsWerk.Tests;

/// <summary>Jeder Geschäftsvorfall in jedem Format: schreiben, wieder einlesen, Beträge und Angaben vergleichen.</summary>
public sealed class BusinessCaseTests
{
    private readonly EInvoiceWriter writer = new();
    private readonly EInvoiceReader reader = new();

    public static TheoryData<string, EInvoiceFormat> All()
    {
        var data = new TheoryData<string, EInvoiceFormat>();
        foreach (var name in TestInvoices.BusinessCases.Keys)
        {
            foreach (var format in Enum.GetValues<EInvoiceFormat>())
            {
                data.Add(name, format);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(All))]
    public void Reads_back_with_identical_amounts(string name, EInvoiceFormat format)
    {
        var document = TestInvoices.BusinessCases[name];
        var expected = InvoiceCalculator.Calculate(document);

        var view = reader.Read(writer.Write(document, format)).View;

        Assert.Equal(document.Number, view.Number);
        Assert.Equal(document.Kind.TypeCode(), view.TypeCode);
        Assert.Equal(expected.LineTotal, view.Totals.LineTotal);
        Assert.Equal(expected.NetTotal, view.Totals.TaxBasis);
        Assert.Equal(expected.TaxTotal, view.Totals.TaxTotal);
        Assert.Equal(expected.GrandTotal, view.Totals.GrandTotal);
        Assert.Equal(expected.DuePayable, view.Totals.DuePayable);
        Assert.Equal(
            expected.Lines.Select(l => ((decimal?)l.Item.Quantity, (decimal?)l.Item.UnitPrice, (decimal?)l.NetAmount)),
            view.Lines.Select(l => (l.Quantity, l.UnitPrice, l.NetAmount)));
        Assert.Equal(
            expected.Taxes.Select(t => ((string?)t.CategoryCode, (decimal?)t.Rate, (decimal?)t.TaxableAmount, (decimal?)t.TaxAmount, t.ExemptionReason)),
            view.Taxes.Select(t => (t.CategoryCode, t.Rate, t.TaxableAmount, t.TaxAmount, t.ExemptionReason)));
    }

    /// <summary>Einzelne Leistungen aus verschiedenen Monaten: Jede Position nennt ihren eigenen Tag oder Zeitraum.</summary>
    [Theory]
    [MemberData(nameof(All))]
    public void Every_line_keeps_its_own_service_date(string name, EInvoiceFormat format)
    {
        var document = TestInvoices.BusinessCases[name];

        var view = reader.Read(writer.Write(document, format)).View;

        Assert.Equal((document.ServicePeriodStart, document.ServicePeriodEnd), (view.PeriodStart, view.PeriodEnd));
        Assert.Equal(document.Lines.Select(l => (l.ServicePeriodStart, l.ServicePeriodEnd)), view.Lines.Select(l => (l.PeriodStart, l.PeriodEnd)));
    }

    [Theory]
    [MemberData(nameof(All))]
    public void Contains_no_empty_elements(string name, EInvoiceFormat format)
    {
        var xml = SecureXml.Load(reader.ExtractXml(writer.Write(TestInvoices.BusinessCases[name], format)));

        // Leere Elemente verbietet die XRechnung; einzig die Lieferangaben müssen in CII auch leer dastehen.
        var empty = xml.Descendants().Where(e => !e.HasElements && string.IsNullOrWhiteSpace(e.Value) && e.Name.LocalName != "ApplicableHeaderTradeDelivery");

        Assert.Empty(empty.Select(e => e.Name.LocalName));
    }

    [Fact]
    public void Discounts_reduce_the_net_amount_per_tax_group()
    {
        var calculation = InvoiceCalculator.Calculate(TestInvoices.BusinessCases["Rabatte"]);

        // 712,50 − 12,5 % = 623,44 (89,06 Rabatt) · 1,01 · 250,00 − 12,5 % = 218,75; davon je 3 %.
        Assert.Equal([623.44m, 1.01m, 218.75m], calculation.Lines.Select(l => l.NetAmount));
        Assert.Equal([18.70m, 0.03m, 6.56m], calculation.Discounts.Select(d => d.Amount));
        Assert.Equal(843.20m, calculation.LineTotal);
        Assert.Equal(25.29m, calculation.DiscountTotal);
        Assert.Equal(817.91m, calculation.NetTotal);
        Assert.Equal([604.74m, 0.98m, 212.19m], calculation.Taxes.Select(t => t.TaxableAmount));
        Assert.Equal([114.90m, 0.07m, 0m], calculation.Taxes.Select(t => t.TaxAmount));
        Assert.Equal(932.88m, calculation.GrandTotal);
    }

    [Fact]
    public void Final_invoice_deducts_the_prepayments_from_the_amount_due()
    {
        var calculation = InvoiceCalculator.Calculate(TestInvoices.BusinessCases["Schlussrechnung mit zwei Abschlägen"]);

        // 837,90 + 186,94 = 1.024,84 netto; mit 19 % 1.219,56; abzüglich 476,00 und 297,50.
        Assert.Equal(1219.56m, calculation.GrandTotal);
        Assert.Equal(773.50m, calculation.Prepaid);
        Assert.Equal(446.06m, calculation.DuePayable);
    }

    [Fact]
    public void Cancellation_mirrors_the_cancelled_invoice()
    {
        var cancellation = TestInvoices.BusinessCases["Storno"];
        var cancelled = cancellation with { Kind = InvoiceKind.Invoice, Lines = cancellation.Lines.Select(l => l with { Quantity = -l.Quantity }).ToList() };

        var original = InvoiceCalculator.Calculate(cancelled);
        var mirrored = InvoiceCalculator.Calculate(cancellation);

        Assert.Equal(-original.NetTotal, mirrored.NetTotal);
        Assert.Equal(-original.TaxTotal, mirrored.TaxTotal);
        Assert.Equal(-original.GrandTotal, mirrored.GrandTotal);
    }

    /// <summary>
    /// Ein Rechnungsprogramm, das Barzahlungen erfassen kann, ist ein Kassensystem: Es braucht eine technische
    /// Sicherheitseinrichtung und darf ohne sie weder beworben noch weitergegeben werden (§ 146a AO, AEAO zu § 146a Nr. 1.2).
    /// </summary>
    [Fact]
    public void No_payment_method_records_cash()
    {
        var plain = TestInvoices.BusinessCases["Kartenzahlung"];

        Assert.All(Enum.GetValues<PaymentMethod>(), method =>
        {
            var document = plain with { PaymentMethod = method };
            Assert.NotEqual("10", InvoiceFields.Payment(document).Code);
            Assert.DoesNotMatch("(?i)\\bbar", $"{method.Label()} {InvoiceFields.Payment(document).Label}");
        });
    }

    [Theory]
    [InlineData("Kartenzahlung")]
    [InlineData("Online bezahlt")]
    [InlineData("Vorkasse")]
    [InlineData("Schlussrechnung, Rest mit Karte bezahlt")]
    public void Paid_invoice_leaves_nothing_to_pay(string name)
    {
        var calculation = InvoiceCalculator.Calculate(TestInvoices.BusinessCases[name]);

        Assert.Equal(1219.56m, calculation.GrandTotal);
        Assert.Equal(1219.56m, calculation.Prepaid);
        Assert.Equal(0m, calculation.DuePayable);
    }

    /// <summary>Was die Abschläge zu viel waren, bekommt der Kunde zurück – auch wenn die Schlussrechnung „schon bezahlt“ sagt.</summary>
    [Fact]
    public void A_credit_balance_survives_a_payment_method_that_is_already_paid()
    {
        var calculation = InvoiceCalculator.Calculate(TestInvoices.BusinessCases["Schlussrechnung mit Guthaben"] with { PaymentMethod = PaymentMethod.Card });

        Assert.Equal((1785m, -565.44m), (calculation.Prepaid, calculation.DuePayable));
    }

    /// <summary>
    /// War das Geld schon vor der Rechnung und vor der Leistung da, muss der Tag daraufstehen (§ 14 Abs. 4 Satz 1 Nr. 6 UStG).
    /// In die E-Rechnung gehört er als BT-7, so die Empfehlung von KoSIT und FeRD vom 25.07.2025.
    /// </summary>
    [Theory]
    [InlineData(EInvoiceFormat.XRechnungUbl)]
    [InlineData(EInvoiceFormat.XRechnungCii)]
    [InlineData(EInvoiceFormat.ZugferdPdf)]
    public void An_invoice_paid_in_advance_states_when(EInvoiceFormat format)
    {
        var paid = TestInvoices.BusinessCases["Abschlag, schon überwiesen"];
        var day = paid.IssueDate.AddDays(-5);

        Assert.Equal(day, TaxPoint(paid));
        // Am Tag der Rechnung bezahlt: Dann genügt das Rechnungsdatum.
        Assert.Null(TaxPoint(paid with { PaidOn = paid.IssueDate }));
        Assert.Null(TaxPoint(paid with { PaymentMethod = PaymentMethod.Transfer }));
        // Wer keine Umsatzsteuer berechnet, bei dem entsteht sie auch nicht.
        Assert.Null(TaxPoint(paid with { Seller = TestInvoices.Seller(smallBusiness: true) }));

        // Vorkasse über alles: Erst nach der Leistung bezahlt, zählt wieder der Tag der Leistung.
        var whole = paid with { Kind = InvoiceKind.Invoice, DeliveryDate = day.AddDays(1) };
        Assert.Equal(day, TaxPoint(whole));
        Assert.Null(TaxPoint(whole with { DeliveryDate = day }));
        Assert.Equal(day, TaxPoint(whole with { DeliveryDate = null, ServicePeriodStart = day.AddDays(-9), ServicePeriodEnd = day.AddDays(9) }));
        // Teils davor, teils danach geleistet, oder schon Abschläge bezahlt: Dann gibt es nicht den einen Tag.
        var before = whole.Lines[0] with { ServicePeriodStart = day.AddDays(-9), ServicePeriodEnd = day.AddDays(-9) };
        var after = whole.Lines[1] with { ServicePeriodStart = day.AddDays(9), ServicePeriodEnd = day.AddDays(9) };
        Assert.Null(TaxPoint(whole with { DeliveryDate = null, ServicePeriodStart = day.AddDays(-9), ServicePeriodEnd = day.AddDays(9), Lines = [before, after] }));
        Assert.Null(TaxPoint(TestInvoices.BusinessCases["Schlussrechnung, Rest mit Karte bezahlt"] with { PaidOn = day, DeliveryDate = day.AddDays(1) }));

        DateOnly? TaxPoint(InvoiceDocument document) => reader.Read(writer.Write(document, format)).View.TaxPointDate;
    }

    [Theory]
    [InlineData(EInvoiceFormat.XRechnungUbl)]
    [InlineData(EInvoiceFormat.XRechnungCii)]
    [InlineData(EInvoiceFormat.ZugferdPdf)]
    public void Cash_discounts_follow_the_notation_of_the_xrechnung(EInvoiceFormat format)
    {
        var terms = Single(Xml("Skonto", format), format == EInvoiceFormat.XRechnungUbl ? "PaymentTerms/Note" : "SpecifiedTradePaymentTerms/Description");

        Assert.Equal("Zahlbar bis 17.11.2026 ohne Abzug.\n#SKONTO#TAGE=7#PROZENT=3.50#\n#SKONTO#TAGE=14#PROZENT=2.00#\n", terms);
    }

    [Theory]
    [InlineData(EInvoiceFormat.XRechnungUbl)]
    [InlineData(EInvoiceFormat.XRechnungCii)]
    [InlineData(EInvoiceFormat.ZugferdPdf)]
    public void Final_invoice_names_net_and_tax_of_every_prepayment(EInvoiceFormat format)
    {
        var view = reader.Read(writer.Write(TestInvoices.BusinessCases["Schlussrechnung mit zwei Abschlägen"], format)).View;

        Assert.Equal(
        [
            "Abzüglich Abschlagsrechnung 2026-0701 vom 03.08.2026: 400,00 € netto, 76,00 € Umsatzsteuer, 476,00 € brutto.",
            "Abzüglich Abschlagsrechnung 2026-0744 vom 14.09.2026: 250,00 € netto, 47,50 € Umsatzsteuer, 297,50 € brutto.",
        ], view.Notes.Select(n => n.Replace('\u00a0', ' ')));
    }

    [Theory]
    [InlineData(EInvoiceFormat.XRechnungUbl)]
    [InlineData(EInvoiceFormat.XRechnungCii)]
    [InlineData(EInvoiceFormat.ZugferdPdf)]
    public void Out_of_scope_invoice_carries_no_vat_ids_but_the_tax_number(EInvoiceFormat format)
    {
        var xml = Encoding.UTF8.GetString(reader.ExtractXml(writer.Write(TestInvoices.BusinessCases["Nicht steuerbar"], format)));

        Assert.DoesNotContain("DE123456789", xml, StringComparison.Ordinal);
        Assert.Contains("12/345/67890", xml, StringComparison.Ordinal);
    }

    public static TheoryData<string, EInvoiceFormat, string, string> MarginSchemes()
    {
        var data = new TheoryData<string, EInvoiceFormat, string, string>();
        foreach (var format in Enum.GetValues<EInvoiceFormat>())
        {
            data.Add("Gebrauchtware § 25a", format, "Gebrauchtgegenstände/Sonderregelung", "VATEX-EU-F");
            data.Add("Kunst § 25a mit Rabatt", format, "Kunstgegenstände/Sonderregelung", "VATEX-EU-I");
            data.Add("Antiquität § 25a mit Aufarbeitung", format, "Sammlungsstücke und Antiquitäten/Sonderregelung", "VATEX-EU-J");
        }

        return data;
    }

    /// <summary>§ 14a Abs. 6 UStG schreibt die Worte vor; wer dazu Umsatzsteuer nennt, schuldet sie zusätzlich (§ 14c UStG).</summary>
    [Theory]
    [MemberData(nameof(MarginSchemes))]
    public void Margin_scheme_carries_the_words_of_the_law_and_no_tax(string name, EInvoiceFormat format, string words, string code)
    {
        var view = reader.Read(writer.Write(TestInvoices.BusinessCases[name], format)).View;

        var tax = Assert.Single(view.Taxes, t => t.CategoryCode == "E");
        Assert.Equal((words, code, 0m, 0m), (tax.ExemptionReason, tax.ExemptionCode, tax.Rate, tax.TaxAmount));
        // Die Empfehlung zu den Pflichtangaben verlangt die Worte als Hinweis (BT-22).
        Assert.Equal([words], view.Notes);
    }

    [Theory]
    [InlineData(EInvoiceFormat.XRechnungUbl)]
    [InlineData(EInvoiceFormat.XRechnungCii)]
    [InlineData(EInvoiceFormat.ZugferdPdf)]
    public void Attachments_can_be_taken_out_again(EInvoiceFormat format)
    {
        var expected = TestInvoices.BusinessCases["Anhänge"].Attachments;
        var file = writer.Write(TestInvoices.BusinessCases["Anhänge"], format);

        var attachments = reader.Read(file).View.Attachments;

        // Im ZUGFeRD-PDF liegen die Dateien offen, und das XML verweist auf sie – das ist je ein Anhang, nicht zwei.
        Assert.Equal(expected.Select(a => ((string?)a.FileName, a.Description)), attachments.Select(a => (a.FileName, a.Description)));
        Assert.All(attachments, a => Assert.True(a.CanSave));
        Assert.Equal(expected.Select(a => a.Content), attachments.Select(a => reader.ReadAttachment(file, a.Index, EInvoiceReader.MaxFileBytes).Bytes));
    }

    [Theory]
    [InlineData(EInvoiceFormat.XRechnungUbl)]
    [InlineData(EInvoiceFormat.XRechnungCii)]
    [InlineData(EInvoiceFormat.ZugferdPdf)]
    public void Special_characters_survive_and_control_characters_are_dropped(EInvoiceFormat format)
    {
        var view = reader.Read(writer.Write(TestInvoices.BusinessCases["Sonderzeichen"], format)).View;

        Assert.Equal("Łódź & Søn \"Ærø\" <GmbH>", view.Buyer.Name);
        Assert.Equal("Straße mit Umbruch 5", view.Buyer.Street);
        Assert.Equal("Kabel ⌀ 5 mm – „Spezial“ 日本", Assert.Single(view.Lines).Name);
        Assert.Equal("Erste Zeile\nZweite Zeile mit <Tag> & \"Anführung\"\nDritte Zeile 🚀 Ende", Assert.Single(view.Notes));
    }

    [Fact]
    public void Output_does_not_depend_on_the_language_of_the_computer()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            var expected = writer.Write(TestInvoices.BusinessCases["Rabatte"], EInvoiceFormat.XRechnungCii);
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ar-SA");
            Assert.Equal(expected, writer.Write(TestInvoices.BusinessCases["Rabatte"], EInvoiceFormat.XRechnungCii));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    private XDocument Xml(string name, EInvoiceFormat format) =>
        SecureXml.Load(reader.ExtractXml(writer.Write(TestInvoices.BusinessCases[name], format)));

    /// <summary>Der eine Wert unter einem Pfad aus zwei Elementnamen.</summary>
    private static string Single(XDocument xml, string path)
    {
        var parts = path.Split('/');
        return xml.Descendants().Single(e => e.Name.LocalName == parts[0]).Elements().Single(e => e.Name.LocalName == parts[1]).Value;
    }
}
