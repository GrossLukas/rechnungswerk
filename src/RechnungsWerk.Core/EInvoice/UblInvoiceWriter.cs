using System.Globalization;
using System.Xml.Linq;
using RechnungsWerk.Core.Invoicing;
using static RechnungsWerk.Core.EInvoice.InvoiceXml;

namespace RechnungsWerk.Core.EInvoice;

/// <summary>
/// Schreibt eine Rechnung in der Syntax UBL 2.1 nach der Feldzuordnung der EN 16931-3-2. Gutschriften (Typ 381) sind dort
/// ein eigenes Dokument, <c>CreditNote</c>, mit zum Teil anderen Namen. Die Reihenfolge der Elemente gibt das Schema vor.
/// </summary>
internal static class UblInvoiceWriter
{
    private static readonly XNamespace InvoiceNamespace = "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2";
    private static readonly XNamespace CreditNoteNamespace = "urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2";
    private static readonly XNamespace Cac = "urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2";
    private static readonly XNamespace Cbc = "urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2";

    public static byte[] Write(InvoiceDocument document, InvoiceCalculation calculation, string specification)
    {
        var isCreditNote = document.Kind == InvoiceKind.CreditNote;
        var root = isCreditNote ? CreditNoteNamespace + "CreditNote" : InvoiceNamespace + "Invoice";
        // Storno und Gutschrift haben kein Zahlungsziel. Damit entfällt auch die Frage, wo es in einer CreditNote stünde.
        var dueDate = calculation.DuePayable > 0m && !document.Kind.IsCorrection() ? document.DueDate : null;
        return Save(new XElement(root,
            new XAttribute("xmlns", root.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "cac", Cac),
            new XAttribute(XNamespace.Xmlns + "cbc", Cbc),
            new XElement(Cbc + "CustomizationID", specification),
            new XElement(Cbc + "ProfileID", EInvoiceWriter.BusinessProcessBilling),
            Line(Cbc + "ID", document.Number),
            Date(Cbc + "IssueDate", document.IssueDate),
            Date(Cbc + "DueDate", dueDate),
            new XElement(Cbc + (isCreditNote ? "CreditNoteTypeCode" : "InvoiceTypeCode"), document.Kind.TypeCode()),
            InvoiceTexts.Notes(document).Select(note => Block(Cbc + "Note", note)),
            Date(Cbc + "TaxPointDate", document.TaxPointDate),
            new XElement(Cbc + "DocumentCurrencyCode", document.Currency),
            Line(Cbc + "BuyerReference", document.RequiredBuyerReference),
            Period(document.ServicePeriodStart, document.ServicePeriodEnd),
            Group(Cac + "OrderReference", Line(Cbc + "ID", document.OrderReference)),
            InvoiceFields.PrecedingInvoices(document).Select(r => new XElement(Cac + "BillingReference",
                new XElement(Cac + "InvoiceDocumentReference", Line(Cbc + "ID", r.Number), Date(Cbc + "IssueDate", r.IssueDate)))),
            Group(Cac + "ContractDocumentReference", Line(Cbc + "ID", document.ContractReference)),
            document.Attachments.Select(Attachment),
            Project(document.ProjectReference, isCreditNote),
            Seller(document, calculation),
            Buyer(document.Buyer, calculation),
            Delivery(document, calculation),
            PaymentMeans(document),
            InvoiceFields.PaymentTerms(document, calculation) is { } terms
                ? new XElement(Cac + "PaymentTerms", new XElement(Cbc + "Note", terms))
                : null,
            calculation.Discounts.Select(d => Discount(d.Percent, d.BaseAmount, d.Amount, document.Currency, Tax(Cac + "TaxCategory", d.VatCategory, d.VatRate))),
            new XElement(Cac + "TaxTotal",
                Money(Cbc + "TaxAmount", calculation.TaxTotal, document.Currency),
                calculation.Taxes.Select(t => TaxSubtotal(t, document.Currency))),
            new XElement(Cac + "LegalMonetaryTotal",
                Money(Cbc + "LineExtensionAmount", calculation.LineTotal, document.Currency),
                Money(Cbc + "TaxExclusiveAmount", calculation.NetTotal, document.Currency),
                Money(Cbc + "TaxInclusiveAmount", calculation.GrandTotal, document.Currency),
                calculation.DiscountTotal == 0m ? null : Money(Cbc + "AllowanceTotalAmount", calculation.DiscountTotal, document.Currency),
                calculation.Prepaid == 0m ? null : Money(Cbc + "PrepaidAmount", calculation.Prepaid, document.Currency),
                Money(Cbc + "PayableAmount", calculation.DuePayable, document.Currency)),
            calculation.Lines.Select(l => Item(l, document.Currency, isCreditNote))));
    }

    private static XElement Attachment(InvoiceAttachment attachment) => new(Cac + "AdditionalDocumentReference",
        Line(Cbc + "ID", attachment.FileName),
        Line(Cbc + "DocumentDescription", attachment.Description),
        new XElement(Cac + "Attachment",
            new XElement(Cbc + "EmbeddedDocumentBinaryObject",
                new XAttribute("mimeCode", attachment.MimeType),
                new XAttribute("filename", attachment.FileName),
                Convert.ToBase64String(attachment.Content))));

    /// <summary>Projekt (BT-11). Die CreditNote hat dafür kein Feld; dort ist es ein Verweis mit dem Code 50.</summary>
    private static XElement? Project(string? reference, bool isCreditNote)
    {
        if (SingleLine(reference) is not { } project)
        {
            return null;
        }

        return isCreditNote
            ? new XElement(Cac + "AdditionalDocumentReference", new XElement(Cbc + "ID", project), new XElement(Cbc + "DocumentTypeCode", "50"))
            : new XElement(Cac + "ProjectReference", new XElement(Cbc + "ID", project));
    }

    private static XElement Seller(InvoiceDocument document, InvoiceCalculation calculation)
    {
        var seller = document.Seller;
        var creditorId = document.PaymentMethod == PaymentMethod.DirectDebit && !document.Kind.IsCorrection() ? Compact(seller.CreditorId) : null;
        return new XElement(Cac + "AccountingSupplierParty", new XElement(Cac + "Party",
            Line(Cbc + "EndpointID", seller.Email, new XAttribute("schemeID", "EM")),
            InvoiceFields.SellerIdentifiers(document, calculation).Select(id => new XElement(Cac + "PartyIdentification", new XElement(Cbc + "ID", id))),
            // Die Gläubiger-ID der Lastschrift (BT-90) steht in UBL zwischen den Kennungen des Rechnungsstellers.
            creditorId is null
                ? null
                : new XElement(Cac + "PartyIdentification", new XElement(Cbc + "ID", new XAttribute("schemeID", "SEPA"), creditorId)),
            Address(Cac + "PostalAddress", seller.Street, null, seller.PostalCode, seller.City, seller.CountryCode),
            TaxRegistration(InvoiceFields.VatId(seller.VatId, calculation), "VAT"),
            TaxRegistration(SingleLine(seller.TaxNumber), "FC"),
            new XElement(Cac + "PartyLegalEntity",
                Line(Cbc + "RegistrationName", seller.Name),
                Line(Cbc + "CompanyID", seller.RegisterNumber),
                Line(Cbc + "CompanyLegalForm", InvoiceTexts.LegalInformation(seller))),
            Group(Cac + "Contact",
                Line(Cbc + "Name", seller.ContactName),
                Line(Cbc + "Telephone", seller.Phone),
                Line(Cbc + "ElectronicMail", seller.Email))));
    }

    private static XElement Buyer(BuyerInfo buyer, InvoiceCalculation calculation)
    {
        var address = InvoiceFields.BuyerElectronicAddress(buyer);
        return new XElement(Cac + "AccountingCustomerParty", new XElement(Cac + "Party",
            address is { } electronic ? new XElement(Cbc + "EndpointID", new XAttribute("schemeID", electronic.Scheme), electronic.Address) : null,
            Group(Cac + "PartyIdentification", Line(Cbc + "ID", buyer.CustomerNumber)),
            Address(Cac + "PostalAddress", buyer.Street, buyer.AddressSupplement, buyer.PostalCode, buyer.City, buyer.CountryCode),
            TaxRegistration(InvoiceFields.VatId(buyer.VatId, calculation), "VAT"),
            new XElement(Cac + "PartyLegalEntity",
                Line(Cbc + "RegistrationName", buyer.Name),
                Line(Cbc + "CompanyID", buyer.RegisterNumber)),
            Group(Cac + "Contact", Line(Cbc + "Name", buyer.ContactName))));
    }

    private static XElement? Delivery(InvoiceDocument document, InvoiceCalculation calculation)
    {
        var address = InvoiceFields.DeliverTo(document, calculation);
        return Group(Cac + "Delivery",
            Date(Cbc + "ActualDeliveryDate", document.DeliveryDate),
            address is null
                ? null
                : Group(Cac + "DeliveryLocation", Address(Cac + "Address", address.Street, null, address.PostalCode, address.City, address.CountryCode)),
            Group(Cac + "DeliveryParty", Group(Cac + "PartyName", Line(Cbc + "Name", address?.Name))));
    }

    private static XElement PaymentMeans(InvoiceDocument document)
    {
        var payment = InvoiceFields.Payment(document);
        return new XElement(Cac + "PaymentMeans",
            new XElement(Cbc + "PaymentMeansCode", payment.Label is null ? null : new XAttribute("name", payment.Label), payment.Code),
            Line(Cbc + "PaymentID", InvoiceFields.PaymentReference(document)),
            payment.CreditorIban is null
                ? null
                : new XElement(Cac + "PayeeFinancialAccount",
                    new XElement(Cbc + "ID", payment.CreditorIban),
                    Line(Cbc + "Name", InvoiceFields.AccountHolder(document.Seller)),
                    Group(Cac + "FinancialInstitutionBranch", Line(Cbc + "ID", Compact(document.Seller.Bic)))),
            payment.DebitorIban is null
                ? null
                : new XElement(Cac + "PaymentMandate",
                    Line(Cbc + "ID", document.Buyer.MandateReference),
                    new XElement(Cac + "PayerFinancialAccount", new XElement(Cbc + "ID", payment.DebitorIban))));
    }

    private static XElement TaxSubtotal(TaxBreakdownEntry tax, string currency) => new(Cac + "TaxSubtotal",
        Money(Cbc + "TaxableAmount", tax.TaxableAmount, currency),
        Money(Cbc + "TaxAmount", tax.TaxAmount, currency),
        new XElement(Cac + "TaxCategory",
            new XElement(Cbc + "ID", tax.CategoryCode),
            // Hier verlangt die XRechnung den Satz immer (BR-DE-14), auch bei nicht steuerbaren Leistungen.
            new XElement(Cbc + "Percent", Amount(tax.Rate)),
            Line(Cbc + "TaxExemptionReasonCode", tax.ExemptionCode),
            Line(Cbc + "TaxExemptionReason", tax.ExemptionReason),
            VatScheme()));

    private static XElement Item(CalculatedLine line, string currency, bool isCreditNote) => new(Cac + (isCreditNote ? "CreditNoteLine" : "InvoiceLine"),
        new XElement(Cbc + "ID", line.Position.ToString(CultureInfo.InvariantCulture)),
        new XElement(Cbc + (isCreditNote ? "CreditedQuantity" : "InvoicedQuantity"), new XAttribute("unitCode", line.Item.UnitCode), Number(line.Item.Quantity)),
        Money(Cbc + "LineExtensionAmount", line.NetAmount, currency),
        Period(line.Item.ServicePeriodStart, line.Item.ServicePeriodEnd),
        line.DiscountAmount == 0m ? null : Discount(line.Item.DiscountPercent, line.AmountBeforeDiscount, line.DiscountAmount, currency, tax: null),
        new XElement(Cac + "Item",
            Block(Cbc + "Description", line.Item.Description),
            Line(Cbc + "Name", line.Item.Name),
            Tax(Cac + "ClassifiedTaxCategory", line.VatCategory, line.VatRate)),
        new XElement(Cac + "Price", new XElement(Cbc + "PriceAmount", new XAttribute("currencyID", currency), Number(line.Item.UnitPrice))));

    private static XElement Tax(XName name, VatCategory category, decimal rate) => new(name,
        new XElement(Cbc + "ID", category.Code()),
        Line(Cbc + "Percent", InvoiceFields.Rate(category, rate)),
        VatScheme());

    private static XElement VatScheme() => new(Cac + "TaxScheme", new XElement(Cbc + "ID", "VAT"));

    private static XElement Discount(decimal percent, decimal baseAmount, decimal amount, string currency, XElement? tax) => new(Cac + "AllowanceCharge",
        new XElement(Cbc + "ChargeIndicator", "false"),
        new XElement(Cbc + "AllowanceChargeReasonCode", "95"),
        new XElement(Cbc + "AllowanceChargeReason", "Rabatt"),
        new XElement(Cbc + "MultiplierFactorNumeric", Amount(percent)),
        Money(Cbc + "Amount", amount, currency),
        Money(Cbc + "BaseAmount", baseAmount, currency),
        tax);

    private static XElement? Address(XName name, string street, string? supplement, string postalCode, string city, string countryCode) => Group(name,
        Line(Cbc + "StreetName", street),
        Line(Cbc + "AdditionalStreetName", supplement),
        Line(Cbc + "CityName", city),
        Line(Cbc + "PostalZone", postalCode),
        Group(Cac + "Country", Line(Cbc + "IdentificationCode", Compact(countryCode))));

    private static XElement? TaxRegistration(string? number, string scheme) => number is null
        ? null
        : new XElement(Cac + "PartyTaxScheme",
            new XElement(Cbc + "CompanyID", number),
            new XElement(Cac + "TaxScheme", new XElement(Cbc + "ID", scheme)));

    private static XElement Money(XName name, decimal amount, string currency) => new(name, new XAttribute("currencyID", currency), Amount(amount));

    private static XElement? Period(DateOnly? start, DateOnly? end) =>
        start is null || end is null ? null : new XElement(Cac + "InvoicePeriod", Date(Cbc + "StartDate", start), Date(Cbc + "EndDate", end));

    private static XElement? Date(XName name, DateOnly? date) =>
        date is { } day ? new XElement(name, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) : null;
}
