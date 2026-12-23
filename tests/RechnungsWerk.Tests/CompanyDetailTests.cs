using System.Buffers.Binary;
using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Core.Invoicing;
using RechnungsWerk.Core.Pdf;

namespace RechnungsWerk.Tests;

/// <summary>Angaben, die einmal in den Einstellungen stehen und dann auf jeder Rechnung: Fehler fielen erst dort auf.</summary>
public sealed class CompanyDetailTests
{
    [Theory]
    [InlineData("DE98ZZZ09999999999", true)]
    [InlineData("de98 zzz 0999 9999 999", true)]
    // Die Geschäftsbereichskennung (Stellen 5 bis 7) wählt der Gläubiger selbst; sie zählt nicht zur Prüfziffer.
    [InlineData("DE98ABC09999999999", true)]
    [InlineData("AT61ZZZ01234567890", true)]
    [InlineData("DE99ZZZ09999999999", false)]
    [InlineData("DE98ZZZ0999999999", false)]
    [InlineData("DE98", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Creditor_ids_are_checked_by_their_check_digits(string? value, bool valid) => Assert.Equal(valid, CreditorId.IsValid(value));

    [Theory]
    [InlineData("Anna Beispiel, Max Muster", "Geschäftsführung: Anna Beispiel, Max Muster")]
    [InlineData("Geschäftsführerin: Anna Beispiel", "Geschäftsführerin: Anna Beispiel")]
    [InlineData("Vorstand: Anna Beispiel; Aufsichtsrat: Max Muster", "Vorstand: Anna Beispiel; Aufsichtsrat: Max Muster")]
    public void Names_of_the_management_never_stand_without_their_role(string entered, string expected)
    {
        var seller = TestInvoices.Seller() with { RegisterCourt = "Amtsgericht Stuttgart", RegisterNumber = "HRB 12345", LegalSeat = "Stuttgart", Management = entered };

        Assert.Equal($"Sitz: Stuttgart; Amtsgericht Stuttgart; {expected}", InvoiceTexts.LegalInformation(seller));
        Assert.Equal($"Sitz: Stuttgart · Amtsgericht Stuttgart · HRB 12345 · {expected}", InvoiceTexts.LegalLine(seller));
        Assert.Null(InvoiceTexts.LegalInformation(TestInvoices.Seller()));
    }

    /// <summary>Banken vergleichen bei jeder Überweisung den Namen mit dem Konto; steht der falsche da, warnen sie den Kunden.</summary>
    [Theory]
    [InlineData(null, "Muster Software GmbH")]
    [InlineData("Erika Mustermann", "Erika Mustermann")]
    public void The_invoice_names_the_person_the_account_belongs_to(string? entered, string expected)
    {
        var document = TestInvoices.BusinessCases["Skonto"] with { Seller = TestInvoices.Seller() with { AccountHolder = entered } };

        Assert.All(Enum.GetValues<EInvoiceFormat>(), format =>
        {
            var view = new EInvoiceReader().Read(new EInvoiceWriter().Write(document, format)).View;
            Assert.Equal(expected, Assert.Single(view.Payment.Accounts).AccountName);
        });
        var printed = PdfText.Of(new InvoicePdfRenderer().Render(document, InvoiceCalculator.Calculate(document)));
        Assert.Equal(expected, printed[printed.IndexOf("Kontoinhaber") + 1]);
    }

    [Fact]
    public void A_logo_that_would_break_the_next_invoice_is_turned_away_at_once()
    {
        var huge = TestInvoices.Pixel.ToArray();
        BinaryPrimitives.WriteInt32BigEndian(huge.AsSpan(16), 9000);
        byte[] cmyk = [0xFF, 0xD8, 0xFF, 0xC0, 0, 20, 8, 0, 10, 0, 10, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

        Assert.Null(LogoImage.Problem(TestInvoices.Pixel));
        Assert.Contains("PNG- oder JPEG", LogoImage.Problem("<svg/>"u8.ToArray()));
        Assert.Contains("PNG- oder JPEG", LogoImage.Problem([]));
        Assert.Contains("höchstens 1 MB", LogoImage.Problem(new byte[LogoImage.MaxBytes + 1]));
        Assert.Contains("9000 × 1", LogoImage.Problem(huge));
        Assert.Contains("CMYK", LogoImage.Problem(cmyk));
        Assert.Contains("kein PDF schreiben", LogoImage.Problem(TestInvoices.Pixel[..40]));
    }

    [Theory]
    [InlineData("Übersicht für Ärzte (final).PDF", "Uebersicht_fuer_Aerzte_final.pdf")]
    [InlineData("Écran à côté.png", "Ecran_a_cote.png")]
    [InlineData("報告書.pdf", "Anhang.pdf")]
    [InlineData("..\\..\\geheim.csv", "geheim.csv")]
    [InlineData("../../geheim.csv", "geheim.csv")]
    [InlineData("Plan v1.2.pdf", "Plan_v1.2.pdf")]
    public void File_names_become_names_every_portal_accepts(string name, string expected) =>
        Assert.Equal(expected, OutgoingAttachments.PortableName(name, []));

    [Fact]
    public void Equal_file_names_are_numbered()
    {
        Assert.Equal("a-3.csv", OutgoingAttachments.PortableName("ä.csv".Replace('ä', 'a'), ["A.csv", "a-2.csv"]));
        Assert.True(OutgoingAttachments.PortableName(new string('x', 300) + ".csv", []).Length <= 84);
    }
}
