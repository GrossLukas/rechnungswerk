using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Core.Mail;

namespace RechnungsWerk.Web.Components.Invoices;

/// <summary>Was im Bereich „Rechnung stellen“ gewählt wurde. Ohne Text verschickt der Benutzer die Datei selbst.</summary>
public sealed record IssueRequest(EInvoiceFormat Format, string? Recipient, MailText? Text)
{
    public bool ByMail => Text is not null;
}
