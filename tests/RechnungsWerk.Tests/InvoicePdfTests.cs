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

    private static List<string> Print(InvoiceDocument document) =>
        PdfText.Of(new InvoicePdfRenderer().Render(document, InvoiceCalculator.Calculate(document)));
}
