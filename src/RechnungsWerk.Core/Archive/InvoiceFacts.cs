using RechnungsWerk.Core.EInvoice;

namespace RechnungsWerk.Core.Archive;

/// <summary>Die Angaben, nach denen ein Beleg gesucht und sortiert wird.</summary>
public sealed record InvoiceFacts(
    string? Partner,
    string? InvoiceNumber,
    DateOnly? InvoiceDate,
    decimal? GrossAmount,
    string? Currency,
    ArchiveDocumentType Type)
{
    public const int PartnerLength = 200;
    public const int InvoiceNumberLength = 100;

    /// <summary>
    /// Angaben aus einer gelesenen E-Rechnung. Gegenüber ist beim Eingang der Rechnungssteller, beim Ausgang der Empfänger.
    /// Sehr lange Werte werden für die Suche gekürzt – vollständig stehen sie in der Datei.
    /// </summary>
    public static InvoiceFacts FromView(InvoiceView view, ArchiveDirection direction) => new(
        Limit(direction == ArchiveDirection.Outgoing ? view.Buyer.Name : view.Seller.Name, PartnerLength),
        Limit(view.Number, InvoiceNumberLength),
        view.IssueDate,
        view.Totals.GrandTotal ?? view.Totals.DuePayable,
        Limit(view.Currency, 3),
        // UNTDID 1001: 381 Gutschrift, 261 selbst ausgestellte Gutschrift, 396 Gutschrift im Factoring.
        view.TypeCode is "381" or "261" or "396" ? ArchiveDocumentType.CreditNote : ArchiveDocumentType.Invoice);

    private static string? Limit(string? value, int length)
    {
        var text = value?.ReplaceLineEndings(" ").Trim();
        return string.IsNullOrEmpty(text) ? null : text.Length <= length ? text : text[..length];
    }
}
