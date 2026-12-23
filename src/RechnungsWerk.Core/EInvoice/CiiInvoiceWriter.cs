using System.Globalization;
using System.Xml.Linq;
using RechnungsWerk.Core.Invoicing;
using static RechnungsWerk.Core.EInvoice.InvoiceXml;

namespace RechnungsWerk.Core.EInvoice;

/// <summary>
/// Schreibt eine Rechnung in der Syntax UN/CEFACT Cross Industry Invoice (D16B) nach der Feldzuordnung der EN 16931-3-3 –
/// für die XRechnung in CII und für das XML in ZUGFeRD-PDFs. Die Reihenfolge der Elemente gibt das Schema vor.
/// </summary>
internal static class CiiInvoiceWriter
{
    /// <summary>Verweis auf eine Datei im selben PDF, so wie in den amtlichen ZUGFeRD-Beispielen („#ef=Aufmass.png“).</summary>
    public const string EmbeddedFilePrefix = "#ef=";

    private static readonly XNamespace Rsm = "urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100";
    private static readonly XNamespace Ram = "urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100";
    private static readonly XNamespace Udt = "urn:un:unece:uncefact:data:standard:UnqualifiedDataType:100";
    private static readonly XNamespace Qdt = "urn:un:unece:uncefact:data:standard:QualifiedDataType:100";

    /// <param name="document">Die Rechnung.</param>
    /// <param name="calculation">Ihre Beträge.</param>
    /// <param name="specification">Kennung der Vorgabe, der die Datei folgt (BT-24).</param>
    /// <param name="buyerReference">Käuferreferenz (BT-10); nur die XRechnung besteht auf einer.</param>
    /// <param name="attachmentsInPdf">Beilagen liegen im umgebenden PDF; das XML verweist nur auf sie.</param>
    public static byte[] Write(InvoiceDocument document, InvoiceCalculation calculation, string specification, string? buyerReference, bool attachmentsInPdf) =>
        Save(new XElement(Rsm + "CrossIndustryInvoice",
            new XAttribute(XNamespace.Xmlns + "rsm", Rsm),
            new XAttribute(XNamespace.Xmlns + "ram", Ram),
            new XAttribute(XNamespace.Xmlns + "qdt", Qdt),
            new XAttribute(XNamespace.Xmlns + "udt", Udt),
            new XElement(Rsm + "ExchangedDocumentContext",
                new XElement(Ram + "BusinessProcessSpecifiedDocumentContextParameter", new XElement(Ram + "ID", EInvoiceWriter.BusinessProcessBilling)),
                new XElement(Ram + "GuidelineSpecifiedDocumentContextParameter", new XElement(Ram + "ID", specification))),
            new XElement(Rsm + "ExchangedDocument",
                Line(Ram + "ID", document.Number),
                new XElement(Ram + "TypeCode", document.Kind.TypeCode()),
                Date(Ram + "IssueDateTime", document.IssueDate),
                InvoiceTexts.Notes(document).Select(note => Group(Ram + "IncludedNote", Block(Ram + "Content", note)))),
            new XElement(Rsm + "SupplyChainTradeTransaction",
                calculation.Lines.Select(Item),
                Agreement(document, calculation, buyerReference, attachmentsInPdf),
                // Das Schema verlangt dieses Element auch dann, wenn es nichts zu sagen hat (Leistungszeitraum ohne Lieferanschrift).
                new XElement(Ram + "ApplicableHeaderTradeDelivery",
                    ShipTo(InvoiceFields.DeliverTo(document, calculation)),
                    Group(Ram + "ActualDeliverySupplyChainEvent", Date(Ram + "OccurrenceDateTime", document.DeliveryDate))),
                Settlement(document, calculation))));

    private static XElement Item(CalculatedLine line) => new(Ram + "IncludedSupplyChainTradeLineItem",
        new XElement(Ram + "AssociatedDocumentLineDocument", new XElement(Ram + "LineID", line.Position.ToString(CultureInfo.InvariantCulture))),
        new XElement(Ram + "SpecifiedTradeProduct",
            Line(Ram + "Name", line.Item.Name),
            Block(Ram + "Description", line.Item.Description)),
        new XElement(Ram + "SpecifiedLineTradeAgreement",
            new XElement(Ram + "NetPriceProductTradePrice", new XElement(Ram + "ChargeAmount", Number(line.Item.UnitPrice)))),
        new XElement(Ram + "SpecifiedLineTradeDelivery",
            new XElement(Ram + "BilledQuantity", new XAttribute("unitCode", line.Item.UnitCode), Number(line.Item.Quantity))),
        new XElement(Ram + "SpecifiedLineTradeSettlement",
            Tax(Ram + "ApplicableTradeTax", line.VatCategory, line.VatRate),
            Period(line.Item.ServicePeriodStart, line.Item.ServicePeriodEnd),
            line.DiscountAmount == 0m ? null : Discount(line.Item.DiscountPercent, line.AmountBeforeDiscount, line.DiscountAmount, tax: null),
            new XElement(Ram + "SpecifiedTradeSettlementLineMonetarySummation", new XElement(Ram + "LineTotalAmount", Amount(line.NetAmount)))));

    private static XElement Agreement(InvoiceDocument document, InvoiceCalculation calculation, string? buyerReference, bool attachmentsInPdf) => new(
        Ram + "ApplicableHeaderTradeAgreement",
        Line(Ram + "BuyerReference", buyerReference),
        Seller(document, calculation),
        Buyer(document.Buyer, calculation),
        Group(Ram + "BuyerOrderReferencedDocument", Line(Ram + "IssuerAssignedID", document.OrderReference)),
        Group(Ram + "ContractReferencedDocument", Line(Ram + "IssuerAssignedID", document.ContractReference)),
        document.Attachments.Select(a => Attachment(a, attachmentsInPdf)),
        // Die Syntax verlangt zum Projekt einen Namen; die Norm schreibt dafür diesen festen Wert vor.
        SingleLine(document.ProjectReference) is { } project
            ? new XElement(Ram + "SpecifiedProcuringProject", new XElement(Ram + "ID", project), new XElement(Ram + "Name", "Project reference"))
            : null);

    private static XElement Seller(InvoiceDocument document, InvoiceCalculation calculation)
    {
        var seller = document.Seller;
        return new XElement(Ram + "SellerTradeParty",
            InvoiceFields.SellerIdentifiers(document, calculation).Select(id => new XElement(Ram + "ID", id)),
            Line(Ram + "Name", seller.Name),
            Line(Ram + "Description", InvoiceTexts.LegalInformation(seller)),
            Group(Ram + "SpecifiedLegalOrganization", Line(Ram + "ID", seller.RegisterNumber)),
            Group(Ram + "DefinedTradeContact",
                Line(Ram + "PersonName", seller.ContactName),
                Group(Ram + "TelephoneUniversalCommunication", Line(Ram + "CompleteNumber", seller.Phone)),
                Group(Ram + "EmailURIUniversalCommunication", Line(Ram + "URIID", seller.Email))),
            Address(seller.Street, null, seller.PostalCode, seller.City, seller.CountryCode),
            Group(Ram + "URIUniversalCommunication", Line(Ram + "URIID", seller.Email, new XAttribute("schemeID", "EM"))),
            TaxRegistration(InvoiceFields.VatId(seller.VatId, calculation), "VA"),
            TaxRegistration(SingleLine(seller.TaxNumber), "FC"));
    }

    private static XElement Buyer(BuyerInfo buyer, InvoiceCalculation calculation)
    {
        var address = InvoiceFields.BuyerElectronicAddress(buyer);
        return new XElement(Ram + "BuyerTradeParty",
            Line(Ram + "ID", buyer.CustomerNumber),
            Line(Ram + "Name", buyer.Name),
            Group(Ram + "SpecifiedLegalOrganization", Line(Ram + "ID", buyer.RegisterNumber)),
            Group(Ram + "DefinedTradeContact", Line(Ram + "PersonName", buyer.ContactName)),
            Address(buyer.Street, buyer.AddressSupplement, buyer.PostalCode, buyer.City, buyer.CountryCode),
            address is { } electronic
                ? new XElement(Ram + "URIUniversalCommunication", new XElement(Ram + "URIID", new XAttribute("schemeID", electronic.Scheme), electronic.Address))
                : null,
            TaxRegistration(InvoiceFields.VatId(buyer.VatId, calculation), "VA"));
    }

    private static XElement? ShipTo(DeliveryAddress? address) => address is null
        ? null
        : Group(Ram + "ShipToTradeParty",
            Line(Ram + "Name", address.Name),
            Address(address.Street, null, address.PostalCode, address.City, address.CountryCode));

    private static XElement Settlement(InvoiceDocument document, InvoiceCalculation calculation)
    {
        var payment = InvoiceFields.Payment(document);
        var isDirectDebit = payment.DebitorIban is not null;
        var terms = InvoiceFields.PaymentTerms(document, calculation);
        var preceding = InvoiceFields.PrecedingInvoices(document);
        return new XElement(Ram + "ApplicableHeaderTradeSettlement",
            isDirectDebit ? Line(Ram + "CreditorReferenceID", Compact(document.Seller.CreditorId)) : null,
            Line(Ram + "PaymentReference", InvoiceFields.PaymentReference(document)),
            new XElement(Ram + "InvoiceCurrencyCode", document.Currency),
            new XElement(Ram + "SpecifiedTradeSettlementPaymentMeans",
                new XElement(Ram + "TypeCode", payment.Code),
                Line(Ram + "Information", payment.Label),
                Group(Ram + "PayerPartyDebtorFinancialAccount", Line(Ram + "IBANID", payment.DebitorIban)),
                payment.CreditorIban is null
                    ? null
                    : new XElement(Ram + "PayeePartyCreditorFinancialAccount",
                        new XElement(Ram + "IBANID", payment.CreditorIban),
                        Line(Ram + "AccountName", InvoiceFields.AccountHolder(document.Seller))),
                payment.CreditorIban is null
                    ? null
                    : Group(Ram + "PayeeSpecifiedCreditorFinancialInstitution", Line(Ram + "BICID", Compact(document.Seller.Bic)))),
            // Die Norm erlaubt den Tag nur einmal, auch wenn es mehrere Steuersätze gibt.
            calculation.Taxes.Select((tax, index) => TaxBreakdown(tax, index == 0 ? document.TaxPointDate : null)),
            Period(document.ServicePeriodStart, document.ServicePeriodEnd),
            calculation.Discounts.Select(d => Discount(d.Percent, d.BaseAmount, d.Amount, Tax(Ram + "CategoryTradeTax", d.VatCategory, d.VatRate))),
            Group(Ram + "SpecifiedTradePaymentTerms",
                terms is null ? null : new XElement(Ram + "Description", terms),
                calculation.DuePayable > 0m && !document.Kind.IsCorrection() ? Date(Ram + "DueDateDateTime", document.DueDate) : null,
                isDirectDebit ? Line(Ram + "DirectDebitMandateID", document.Buyer.MandateReference) : null),
            new XElement(Ram + "SpecifiedTradeSettlementHeaderMonetarySummation",
                new XElement(Ram + "LineTotalAmount", Amount(calculation.LineTotal)),
                calculation.DiscountTotal == 0m ? null : new XElement(Ram + "AllowanceTotalAmount", Amount(calculation.DiscountTotal)),
                new XElement(Ram + "TaxBasisTotalAmount", Amount(calculation.NetTotal)),
                new XElement(Ram + "TaxTotalAmount", new XAttribute("currencyID", document.Currency), Amount(calculation.TaxTotal)),
                new XElement(Ram + "GrandTotalAmount", Amount(calculation.GrandTotal)),
                calculation.Prepaid == 0m ? null : new XElement(Ram + "TotalPrepaidAmount", Amount(calculation.Prepaid)),
                new XElement(Ram + "DuePayableAmount", Amount(calculation.DuePayable))),
            // Das Schema erlaubt hier nur einen Verweis. Mehrere Abschläge stehen deshalb nur im Hinweistext, wo sie ohnehin mit
            // Entgelt und Steuer aufgeführt sind – ein einzelner Verweis sähe aus, als gäbe es nur diesen einen Abschlag.
            preceding.Count == 1 ? Preceding(preceding[0]) : null);
    }

    private static XElement Preceding(InvoiceReference reference) => new(Ram + "InvoiceReferencedDocument",
        Line(Ram + "IssuerAssignedID", reference.Number),
        new XElement(Ram + "FormattedIssueDateTime", new XElement(Qdt + "DateTimeString", new XAttribute("format", "102"), Compressed(reference.IssueDate))));

    private static XElement Attachment(InvoiceAttachment attachment, bool inPdf) => new(Ram + "AdditionalReferencedDocument",
        Line(Ram + "IssuerAssignedID", attachment.FileName),
        inPdf ? Line(Ram + "URIID", EmbeddedFilePrefix + attachment.FileName) : null,
        new XElement(Ram + "TypeCode", "916"),
        Line(Ram + "Name", attachment.Description),
        inPdf
            ? null
            : new XElement(Ram + "AttachmentBinaryObject",
                new XAttribute("mimeCode", attachment.MimeType),
                new XAttribute("filename", attachment.FileName),
                Convert.ToBase64String(attachment.Content)));

    private static XElement TaxBreakdown(TaxBreakdownEntry tax, DateOnly? taxPointDate) => new(Ram + "ApplicableTradeTax",
        new XElement(Ram + "CalculatedAmount", Amount(tax.TaxAmount)),
        new XElement(Ram + "TypeCode", "VAT"),
        Line(Ram + "ExemptionReason", tax.ExemptionReason),
        new XElement(Ram + "BasisAmount", Amount(tax.TaxableAmount)),
        new XElement(Ram + "CategoryCode", tax.CategoryCode),
        Line(Ram + "ExemptionReasonCode", tax.ExemptionCode),
        taxPointDate is not { } day ? null
            : new XElement(Ram + "TaxPointDate", new XElement(Udt + "DateString", new XAttribute("format", "102"), Compressed(day))),
        // Hier verlangt die XRechnung den Satz immer (BR-DE-14), auch bei nicht steuerbaren Leistungen.
        new XElement(Ram + "RateApplicablePercent", Amount(tax.Rate)));

    private static XElement Tax(XName name, VatCategory category, decimal rate) => new(name,
        new XElement(Ram + "TypeCode", "VAT"),
        new XElement(Ram + "CategoryCode", category.Code()),
        Line(Ram + "RateApplicablePercent", InvoiceFields.Rate(category, rate)));

    private static XElement Discount(decimal percent, decimal baseAmount, decimal amount, XElement? tax) => new(Ram + "SpecifiedTradeAllowanceCharge",
        new XElement(Ram + "ChargeIndicator", new XElement(Udt + "Indicator", "false")),
        new XElement(Ram + "CalculationPercent", Amount(percent)),
        new XElement(Ram + "BasisAmount", Amount(baseAmount)),
        new XElement(Ram + "ActualAmount", Amount(amount)),
        new XElement(Ram + "ReasonCode", "95"),
        new XElement(Ram + "Reason", "Rabatt"),
        tax);

    private static XElement? Address(string street, string? supplement, string postalCode, string city, string countryCode) => Group(Ram + "PostalTradeAddress",
        Line(Ram + "PostcodeCode", postalCode),
        Line(Ram + "LineOne", street),
        Line(Ram + "LineTwo", supplement),
        Line(Ram + "CityName", city),
        Line(Ram + "CountryID", Compact(countryCode)));

    private static XElement? TaxRegistration(string? number, string scheme) => number is null
        ? null
        : new XElement(Ram + "SpecifiedTaxRegistration", new XElement(Ram + "ID", new XAttribute("schemeID", scheme), number));

    private static XElement? Period(DateOnly? start, DateOnly? end) => start is null || end is null
        ? null
        : new XElement(Ram + "BillingSpecifiedPeriod", Date(Ram + "StartDateTime", start), Date(Ram + "EndDateTime", end));

    private static XElement? Date(XName name, DateOnly? date) => date is not { } day
        ? null
        : new XElement(name, new XElement(Udt + "DateTimeString", new XAttribute("format", "102"), Compressed(day)));

    private static string Compressed(DateOnly date) => date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
}
