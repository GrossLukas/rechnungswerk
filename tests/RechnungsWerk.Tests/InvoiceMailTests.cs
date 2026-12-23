using RechnungsWerk.Core.Invoicing;
using RechnungsWerk.Core.Mail;

namespace RechnungsWerk.Tests;

/// <summary>Der Text zur Rechnung muss zum Beleg passen: Wer nichts mehr zahlen soll, darf nicht zum Überweisen aufgefordert werden.</summary>
public sealed class InvoiceMailTests
{
    private static MailText Suggest(string name) =>
        InvoiceMail.Suggest(TestInvoices.BusinessCases[name], MailTemplate.DefaultSubject, MailTemplate.DefaultBody);

    private static string Plain(string text) => text.Replace('\u00a0', ' ');

    [Fact]
    public void An_open_invoice_uses_the_own_template_with_the_amount_still_due()
    {
        var plain = Suggest("Skonto");
        var final = Suggest("Schlussrechnung mit zwei Abschlägen");

        Assert.Equal("Rechnung 2026-0815 von Muster Software GmbH", plain.Subject);
        Assert.Contains("über 1.219,56 €.\nBitte überweisen Sie den Betrag bis zum 17.11.2026.", Plain(plain.Body).ReplaceLineEndings("\n"));
        Assert.Contains("über 446,06 €.", Plain(final.Body));
    }

    [Theory]
    [InlineData("Storno", "Stornorechnung 2026-0815 von Muster Software GmbH", "Unsere Rechnung 2026-0711 vom 01.09.2026 ist damit vollständig aufgehoben.")]
    [InlineData("Gutschrift", "Rechnungskorrektur 2026-0815 von Muster Software GmbH", "über 35,59 € zu unserer Rechnung 2026-0711 vom 01.09.2026.")]
    [InlineData("Lastschrift", "Rechnung 2026-0815 von Muster Software GmbH", "Wir ziehen den Betrag am 17.11.2026 per SEPA-Lastschrift ein.")]
    [InlineData("Kartenzahlung", "Rechnung 2026-0815 von Muster Software GmbH", "über 1.219,56 €.\nEs ist nichts mehr zu zahlen.")]
    [InlineData("Schlussrechnung mit Guthaben", "Rechnung 2026-0815 von Muster Software GmbH", "Es ist nichts mehr zu zahlen.")]
    public void Without_a_transfer_to_ask_for_the_text_says_what_applies_instead(string name, string subject, string sentence)
    {
        var mail = Suggest(name);

        Assert.Equal(subject, mail.Subject);
        Assert.Contains(sentence, Plain(mail.Body));
        Assert.DoesNotContain("überweisen", mail.Body);
        Assert.DoesNotContain("{", mail.Subject + mail.Body);
        Assert.EndsWith("Mit freundlichen Grüßen\nMuster Software GmbH", mail.Body);
    }
}
