using System.Globalization;
using RechnungsWerk.Core.Invoicing;

namespace RechnungsWerk.Core.EInvoice;

/// <summary>Zahlungsweg (BG-16): Code aus UNTDID 4461 und Bezeichnung.</summary>
internal sealed record PaymentMeans(string Code, string? Label, string? CreditorIban = null, string? DebitorIban = null);

/// <summary>Angaben, die in beiden Schreibweisen (UBL und CII) gleich sind und sich nicht direkt ablesen lassen.</summary>
internal static class InvoiceFields
{
    /// <summary>
    /// Zahlungsweg. Kartenzahlung hat eigene Codes, die aber die Kartennummer verlangen (BR-DE-24-a) – sie steht hier nicht
    /// zur Verfügung, also bleibt es bei „nicht festgelegt“ mit dem Text dazu.
    /// </summary>
    public static PaymentMeans Payment(InvoiceDocument document) => document switch
    {
        _ when document.Kind.IsCorrection() => new PaymentMeans("1", null),
        { PaymentMethod: PaymentMethod.DirectDebit } => new PaymentMeans("59", "SEPA-Lastschrift", DebitorIban: InvoiceXml.Compact(document.Buyer.Iban)),
        { PaymentMethod: PaymentMethod.Card } => new PaymentMeans("1", "Kartenzahlung"),
        { PaymentMethod: PaymentMethod.Online } => new PaymentMeans("68", "Online-Zahlungsdienst"),
        _ when InvoiceXml.Compact(document.Seller.Iban) is { } iban => new PaymentMeans("58", "Überweisung", CreditorIban: iban),
        _ => new PaymentMeans("1", null),
    };

    /// <summary>
    /// Name des Kontoinhabers (BT-85), meist die Firma selbst. Banken vergleichen ihn bei jeder Überweisung mit dem Konto
    /// (Verordnung (EU) 2024/886) und warnen den Kunden, wenn er nicht passt.
    /// </summary>
    public static string AccountHolder(SellerInfo seller) => string.IsNullOrWhiteSpace(seller.AccountHolder) ? seller.Name : seller.AccountHolder.Trim();

    /// <summary>Verwendungszweck (BT-83) – nur, wo noch Geld fließt.</summary>
    public static string? PaymentReference(InvoiceDocument document) =>
        document.Kind.IsCorrection() || document.PaymentMethod.IsAlreadyPaid() ? null : document.Number;

    /// <summary>
    /// Zahlungsbedingungen (BT-20) mit Skonto in der Schreibweise der XRechnung. Nach der letzten Skontozeile muss ein
    /// Umbruch folgen (BR-DE-18).
    /// </summary>
    public static string? PaymentTerms(InvoiceDocument document, InvoiceCalculation calculation)
    {
        var text = InvoiceXml.Clean(InvoiceTexts.PaymentTerms(document, calculation));
        var discounts = InvoiceTexts.CashDiscounts(document, calculation);
        if (discounts.Count == 0)
        {
            return text;
        }

        var lines = discounts.Select(d => string.Create(CultureInfo.InvariantCulture, $"#SKONTO#TAGE={d.Days}#PROZENT={d.Percent:0.00}#\n"));
        return (text is null ? "" : text + "\n") + string.Concat(lines);
    }

    /// <summary>
    /// USt-IdNr. des Rechnungsstellers oder Kunden. Bei nicht steuerbaren Leistungen verbietet die Norm beide (BR-O-02).
    /// </summary>
    public static string? VatId(string? vatId, InvoiceCalculation calculation) =>
        calculation.Lines.Any(l => l.VatCategory == VatCategory.OutOfScope) ? null : InvoiceXml.Compact(vatId);

    /// <summary>
    /// Kennungen des Rechnungsstellers (BT-29): die Nummer, unter der ihn der Kunde führt, und – wenn sonst nichts ihn
    /// ausweist – die Steuernummer. BR-CO-26 verlangt BT-29, Registernummer oder USt-IdNr.; das Feld für die Steuernummer
    /// zählt dort nicht mit, und Kleinunternehmer haben oft nichts anderes.
    /// </summary>
    public static IEnumerable<string> SellerIdentifiers(InvoiceDocument document, InvoiceCalculation calculation)
    {
        if (InvoiceXml.SingleLine(document.Buyer.SupplierNumber) is { } supplierNumber)
        {
            yield return supplierNumber;
        }

        var seller = document.Seller;
        if (VatId(seller.VatId, calculation) is null && InvoiceXml.SingleLine(seller.RegisterNumber) is null
            && InvoiceXml.SingleLine(seller.TaxNumber) is { } taxNumber)
        {
            yield return taxNumber;
        }
    }

    /// <summary>Adresse für die elektronische Zustellung an den Kunden (BT-49) mit dem Code ihres Verzeichnisses.</summary>
    public static (string Address, string Scheme)? BuyerElectronicAddress(BuyerInfo buyer) =>
        InvoiceXml.SingleLine(buyer.LeitwegId) is { } leitwegId ? (leitwegId, "0204")
        : InvoiceXml.SingleLine(buyer.Email) is { } email ? (email, "EM")
        : null;

    /// <summary>
    /// Lieferanschrift. Bei innergemeinschaftlichen Lieferungen muss das Zielland dastehen (BR-IC-12); ohne eigene
    /// Lieferanschrift ging die Ware an den Kunden.
    /// </summary>
    public static DeliveryAddress? DeliverTo(InvoiceDocument document, InvoiceCalculation calculation)
    {
        if (document.DeliverTo is not null)
        {
            return document.DeliverTo;
        }

        var buyer = document.Buyer;
        return calculation.Lines.Any(l => l.VatCategory == VatCategory.IntraCommunity)
            ? new DeliveryAddress { Name = buyer.Name, Street = buyer.Street, PostalCode = buyer.PostalCode, City = buyer.City, CountryCode = buyer.CountryCode }
            : null;
    }

    /// <summary>Frühere Rechnungen (BG-3): die korrigierte oder die abgezogenen Abschläge.</summary>
    public static IReadOnlyList<InvoiceReference> PrecedingInvoices(InvoiceDocument document) =>
        document.CorrectedInvoice is { } original
            ? [original]
            : document.Prepayments.Where(p => p.CreditTo is null).Select(p => new InvoiceReference(p.Number, p.IssueDate)).ToList();

    /// <summary>Steuersatz an Position und Rabatt; nicht steuerbare Leistungen haben keinen (BR-O-05, BR-O-06).</summary>
    public static string? Rate(VatCategory category, decimal rate) => category == VatCategory.OutOfScope ? null : InvoiceXml.Amount(rate);
}
