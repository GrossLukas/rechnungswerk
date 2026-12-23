using RechnungsWerk.Core.Formatting;
using RechnungsWerk.Core.Invoicing;

namespace RechnungsWerk.Core.Mail;

/// <summary>Betreff und Text einer Mail an den Kunden.</summary>
public sealed record MailText(string Subject, string Body);

/// <summary>
/// Schlägt vor, was in der Mail zu einer Rechnung steht. Die eigene Vorlage bittet um eine Überweisung; ist nichts zu
/// überweisen – Storno, Gutschrift, Lastschrift, schon bezahlt –, passt sie nicht, und ein eigener Text tritt an ihre Stelle.
/// </summary>
public static class InvoiceMail
{
    private const string Closing = "\n\nMit freundlichen Grüßen\n{Firma}";
    private const string Thanks = "\n\nVielen Dank für Ihren Auftrag!" + Closing;

    public static MailText Suggest(InvoiceDocument document, string subjectTemplate, string bodyTemplate)
    {
        var calculation = InvoiceCalculator.Calculate(document);
        var toPay = calculation.DuePayable > 0m && !document.Kind.IsCorrection();
        var values = new MailTemplateValues(
            document.Number,
            document.Buyer.Name,
            GermanFormat.Money(toPay ? calculation.DuePayable : Math.Abs(calculation.GrandTotal), document.Currency),
            document.DueDate is { } due ? GermanFormat.Date(due) : null,
            document.Seller.Name);

        var title = $"{document.Kind.Title()} {{Rechnungsnummer}}";
        var original = document.CorrectedInvoice is { } corrected ? $"{corrected.Number} vom {GermanFormat.Date(corrected.IssueDate)}" : "";
        var (subject, body) = document switch
        {
            { Kind: InvoiceKind.Cancellation } => ($"{title} von {{Firma}}",
                $"Guten Tag,\n\nanbei erhalten Sie die {title}. Unsere Rechnung {original} ist damit vollständig aufgehoben." + Closing),
            { Kind: InvoiceKind.CreditNote } => ($"{title} von {{Firma}}",
                $"Guten Tag,\n\nanbei erhalten Sie die {title} über {{Betrag}} zu unserer Rechnung {original}.\n{InvoiceTexts.DefaultCreditTerms}" + Closing),
            _ when !toPay => (subjectTemplate,
                $"Guten Tag,\n\nanbei erhalten Sie unsere {title} über {{Betrag}}.\nEs ist nichts mehr zu zahlen." + Thanks),
            { PaymentMethod: PaymentMethod.DirectDebit } => (subjectTemplate,
                $"Guten Tag,\n\nanbei erhalten Sie unsere {title} über {{Betrag}}.\n{InvoiceTexts.DefaultDirectDebitTerms(document.DueDate)}" + Thanks),
            _ => (subjectTemplate, bodyTemplate),
        };
        return new MailText(MailTemplate.RenderSubject(subject, values), MailTemplate.Render(body, values));
    }
}
