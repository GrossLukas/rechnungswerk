using System.Text.RegularExpressions;
using RechnungsWerk.Core.Invoicing;
using RechnungsWerk.Core.Pdf;

namespace RechnungsWerk.Tests;

/// <summary>Was der Kunde auf der Rechnung liest – bei der Steuer entscheidet der Wortlaut.</summary>
public sealed class InvoicePdfTests
{
    /// <summary>„Netto“, „steuerfrei“ oder ein Satz wären bei der Differenzbesteuerung falsch: Im Preis steckt Steuer, die niemand nennen darf.</summary>
    [Theory]
    [InlineData("Gebrauchtware § 25a", "Gebrauchtgegenstände/Sonderregelung.")]
    [InlineData("Kunst § 25a mit Rabatt", "Kunstgegenstände/Sonderregelung.")]
    [InlineData("Gutschrift § 25a", "Gebrauchtgegenstände/Sonderregelung.")]
    [InlineData("Schlussrechnung § 25a", "Gebrauchtgegenstände/Sonderregelung.")]
    public void Margin_scheme_names_the_rule_but_no_tax(string name, string words)
    {
        var printed = Print(TestInvoices.BusinessCases[name]);

        Assert.Single(printed, words);
        Assert.DoesNotContain(printed, text => Regex.IsMatch(text, "(?i)netto|USt\\.|Umsatzsteuer|steuerfrei|^frei$|%(?! Rabatt)"));
    }

    [Fact]
    public void Margin_scheme_next_to_taxed_services_keeps_both_apart()
    {
        var document = TestInvoices.BusinessCases["Antiquität § 25a mit Aufarbeitung"];
        var printed = Print(document).Select(text => text.Replace('\u00a0', ' ')).ToList();

        // 8.900,00 differenzbesteuert, 837,90 netto und darauf 159,20 Steuer.
        Assert.Equal("9.737,90 €", printed[printed.IndexOf("Zwischensumme") + 1]);
        Assert.Equal("159,20 €", printed[printed.IndexOf("zuzüglich 19 % USt. auf 837,90 €") + 1]);
        // Kein Betrag dahinter: „0,00 €“ läse sich, als wäre keine Steuer im Preis.
        Assert.Equal("Gesamtbetrag", printed[printed.IndexOf("differenzbesteuert (§ 25a UStG): 8.900,00 €") + 1]);
        Assert.Equal("9.897,10 €", printed[printed.IndexOf("Gesamtbetrag") + 1]);
        Assert.Single(printed, "§ 25a");
        Assert.DoesNotContain("Summe netto", printed);
    }

    /// <summary>Wo keine Steuer ausgewiesen wird, hat auch der Abzug eines Abschlags keine Spalten dafür.</summary>
    [Fact]
    public void Prepayments_without_tax_show_only_their_amount()
    {
        var small = TestInvoices.BusinessCases["Schlussrechnung § 25a"] with { Seller = TestInvoices.Seller(smallBusiness: true) };

        Assert.All([TestInvoices.BusinessCases["Schlussrechnung § 25a"], small], document =>
        {
            Assert.DoesNotContain(Print(document), text => text is "Netto" or "USt." or "Brutto");
            var deduction = Assert.Single(InvoiceTexts.Statements(document), text => text.StartsWith("Abzüglich", StringComparison.Ordinal));
            Assert.Equal("Abzüglich Abschlagsrechnung 2026-0701 vom 03.08.2026: 2.000,00 €.", deduction.Replace('\u00a0', ' '));
        });

        // Wurde für einen Abschlag Steuer ausgewiesen, muss sie auch beim Abzug dastehen (§ 14 Abs. 5 UStG).
        var taxed = small with { Prepayments = [small.Prepayments[0] with { TaxAmount = 380m }] };
        Assert.Contains("USt.", Print(taxed));
        Assert.Contains(InvoiceTexts.Statements(taxed), text => text.Contains("Umsatzsteuer", StringComparison.Ordinal) && text.Contains("380,00", StringComparison.Ordinal));
    }

    /// <summary>Was von einem Abschlag schon gutgeschrieben ist, steht als eigene Zeile dabei – sonst ginge die Rechnung nicht auf.</summary>
    [Fact]
    public void A_credit_note_to_a_prepayment_has_its_own_line()
    {
        var printed = Print(TestInvoices.BusinessCases["Schlussrechnung nach Gutschrift zum Abschlag"]).Select(text => text.Replace('\u00a0', ' ')).ToList();

        var row = printed.IndexOf("Gutschrift 2026-0702");
        Assert.Equal(["Gutschrift 2026-0702", "20.08.2026", "-100,00 €", "-19,00 €", "-119,00 €"], printed.Skip(row).Take(5));
        Assert.Equal("-357,00 €", printed[printed.IndexOf("abzüglich Abschlagsrechnungen") + 1]);
    }

    /// <summary>Wann geleistet wurde, muss auf der Rechnung stehen – bei verschiedenen Zeiten an jeder Position.</summary>
    [Fact]
    public void Every_line_prints_when_its_service_was_rendered()
    {
        var printed = Print(TestInvoices.BusinessCases["Leistungszeit je Position"]);

        Assert.Equal("12.10.2026 – 02.11.2026", printed[printed.IndexOf("Leistungszeitraum") + 1]);
        Assert.Single(printed, "Leistungszeitraum: 12.10.2026 – 14.10.2026");
        Assert.Single(printed, "Leistungsdatum: 02.11.2026");

        // Gilt eine Zeit für alles, steht sie nur oben – ein einzelner Tag auch dann als Datum, wenn er als Zeitraum eingetragen ist.
        var oneDay = Print(TestInvoices.WithServicePeriod() with { ServicePeriodStart = new DateOnly(2026, 10, 31) });
        Assert.Equal("31.10.2026", oneDay[oneDay.IndexOf("Leistungsdatum") + 1]);
        Assert.DoesNotContain(oneDay, text => text.StartsWith("Leistungsdatum:", StringComparison.Ordinal));
    }

    /// <summary>Ist noch nicht vereinbart, wann geleistet wird, muss das aus der Rechnung hervorgehen (UStAE 14.8 Abs. 4 Satz 5).</summary>
    [Fact]
    public void A_partial_invoice_says_that_the_service_date_is_not_agreed_yet()
    {
        const string Statement = "Leistungsdatum: noch nicht vereinbart.";
        var open = TestInvoices.BusinessCases["Abschlag"];
        var printed = Print(open);

        Assert.Equal("noch nicht vereinbart", printed[printed.IndexOf("Leistungsdatum") + 1]);
        Assert.Contains(Statement, InvoiceTexts.Statements(open));
        Assert.All(
        [
            open with { DeliveryDate = open.IssueDate.AddDays(30) },
            open with { ServicePeriodStart = open.IssueDate, ServicePeriodEnd = open.IssueDate.AddDays(30) },
            // Die Rechnung eines Kleinunternehmers muss die Zeit nicht nennen (§ 34a UStDV) – „nicht vereinbart“ wäre dann geraten.
            open with { Seller = TestInvoices.Seller(smallBusiness: true) },
            TestInvoices.BusinessCases["Storno eines Abschlags"],
            TestInvoices.BusinessCases["Gutschrift zu einem Abschlag"],
        ], document =>
        {
            Assert.DoesNotContain(Statement, InvoiceTexts.Statements(document));
            Assert.DoesNotContain("noch nicht vereinbart", Print(document));
        });
    }

    [Theory]
    [InlineData("Vorkasse", "Der Betrag von 1.219,56 € wurde am 25.10.2026 überwiesen. Vielen Dank.")]
    [InlineData("Abschlag, schon überwiesen", "Der Betrag von 1.197,13 € wurde am 29.10.2026 überwiesen. Vielen Dank.")]
    [InlineData("Kartenzahlung", "Der Betrag von 1.219,56 € wurde mit Karte bezahlt. Vielen Dank.")]
    // Den Abschlag über 476,00 € hat der Kunde nicht mit der Karte bezahlt.
    [InlineData("Schlussrechnung, Rest mit Karte bezahlt", "Der Betrag von 743,56 € wurde am 03.11.2026 mit Karte bezahlt. Vielen Dank.")]
    [InlineData("Schlussrechnung mit Guthaben", "Es bleibt ein Guthaben von 565,44 €. Wir erstatten es oder verrechnen es mit der nächsten Rechnung.")]
    public void The_invoice_says_what_has_been_paid_and_when(string name, string sentence)
    {
        var document = TestInvoices.BusinessCases[name];

        Assert.Contains(sentence, string.Join(' ', Print(document)).Replace('\u00a0', ' '), StringComparison.Ordinal);
    }

    private static List<string> Print(InvoiceDocument document) =>
        PdfText.Of(new InvoicePdfRenderer().Render(document, InvoiceCalculator.Calculate(document)));
}
