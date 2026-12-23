using System.Xml.Linq;
using RechnungsWerk.Core.Invoicing;
using static RechnungsWerk.Core.EInvoice.InvoiceMapping;

namespace RechnungsWerk.Core.EInvoice;

/// <summary>Liest UBL-Rechnungen (Invoice und CreditNote) nach der Feldzuordnung der EN 16931-3-2.</summary>
internal static class UblInvoiceMapper
{
    public static InvoiceView Map(XElement root, InvoiceSource source)
    {
        var values = new XmlValues();
        var binaryObjects = BinaryObjects(root);
        var isCreditNote = root.Name.LocalName == "CreditNote";
        values.Skip(root.At("InvoiceTypeCode"));
        values.Skip(root.At("CreditNoteTypeCode"));

        var totals = root.At("LegalMonetaryTotal");
        var currency = values.Text(root, "DocumentCurrencyCode") ?? XmlValues.Attribute(totals.At("PayableAmount"), "currencyID") ?? "EUR";
        var taxCurrency = values.Text(root, "TaxCurrencyCode");

        // Weicht die Währung der Umsatzsteuer ab, gibt es zwei Summen: BT-110 in Rechnungswährung und BT-111 in der anderen.
        var taxTotals = root.All("TaxTotal").ToList();
        var taxTotal = taxTotals.FirstOrDefault(t => XmlValues.Attribute(t.At("TaxAmount"), "currencyID") == currency) ?? taxTotals.FirstOrDefault();
        var foreignTaxTotal = taxCurrency is null || taxCurrency == currency
            ? null
            : taxTotals.FirstOrDefault(t => t != taxTotal && XmlValues.Attribute(t.At("TaxAmount"), "currencyID") == taxCurrency);

        var buyerReference = values.Text(root, "BuyerReference");
        var supplier = root.At("AccountingSupplierParty", "Party");
        var payee = root.At("PayeeParty");
        var delivery = root.At("Delivery");
        var (terms, discounts) = PaymentTerms(root.All("PaymentTerms").SelectMany(t => t.All("Note")).Select(e => values.Text(e)).OfType<string>());
        var documents = MapDocuments(root, values, binaryObjects, isCreditNote);
        var means = root.All("PaymentMeans").ToList();

        var view = new InvoiceView
        {
            FormatLabel = source.FormatLabel,
            Syntax = source.Syntax,
            SpecificationId = source.SpecificationId,
            FromPdf = source.FromPdf,
            Number = values.Text(root, "ID"),
            TypeCode = source.TypeCode,
            TypeLabel = CodeLabels.InvoiceType(source.TypeCode),
            IssueDate = values.Date(root, "IssueDate"),
            // Die Gutschrift kennt kein eigenes Feld für die Fälligkeit; dort steht sie beim Zahlungsweg.
            DueDate = values.Date(root, "DueDate") ?? values.Date(root, "PaymentMeans", "PaymentDueDate"),
            DeliveryDate = values.Date(delivery, "ActualDeliveryDate"),
            PeriodStart = values.Date(root, "InvoicePeriod", "StartDate"),
            PeriodEnd = values.Date(root, "InvoicePeriod", "EndDate"),
            TaxPointDate = values.Date(root, "TaxPointDate"),
            TaxPointCode = values.Text(root, "InvoicePeriod", "DescriptionCode"),
            Currency = currency,
            BuyerReference = buyerReference,
            BuyerReferenceIsLeitwegId = IsLeitwegId(buyerReference),
            PrecedingInvoices = root.All("BillingReference").Elements()
                .Where(e => e.Name.LocalName is "InvoiceDocumentReference" or "CreditNoteDocumentReference")
                .Select(e => new PrecedingInvoiceView(values.Text(e, "ID"), values.Date(e, "IssueDate")))
                .ToList(),
            OrderReference = values.Text(root, "OrderReference", "ID"),
            SalesOrderReference = values.Text(root, "OrderReference", "SalesOrderID"),
            ContractReference = values.Text(root, "ContractDocumentReference", "ID"),
            ProjectReference = values.Text(root, "ProjectReference", "ID") ?? documents.Project,
            ReceivingAdviceReference = values.Text(root, "ReceiptDocumentReference", "ID"),
            DespatchAdviceReference = values.Text(root, "DespatchDocumentReference", "ID"),
            TenderReference = values.Text(root, "OriginatorDocumentReference", "ID"),
            ObjectReference = documents.Object,
            BuyerAccountingReference = values.Text(root, "AccountingCost"),
            Seller = MapParty(supplier, values),
            Buyer = MapParty(root.At("AccountingCustomerParty", "Party"), values),
            Payee = payee is null ? null : MapParty(payee, values),
            TaxRepresentative = root.At("TaxRepresentativeParty") is { } representative ? MapParty(representative, values) : null,
            DeliverTo = MapDelivery(delivery, values),
            Lines = MapLines(root, 0, values),
            AllowanceCharges = root.All("AllowanceCharge").Select(c => MapAllowanceCharge(c, values)).ToList(),
            Taxes = taxTotal.All("TaxSubtotal").Select(t => MapTax(t, values)).ToList(),
            Totals = new TotalsView(
                values.Number(totals, "LineExtensionAmount"),
                values.Number(totals, "AllowanceTotalAmount"),
                values.Number(totals, "ChargeTotalAmount"),
                values.Number(totals, "TaxExclusiveAmount"),
                values.Number(taxTotal, "TaxAmount"),
                values.Number(totals, "TaxInclusiveAmount"),
                values.Number(totals, "PrepaidAmount"),
                values.Number(totals, "PayableRoundingAmount"),
                values.Number(totals, "PayableAmount"),
                taxCurrency,
                values.Number(foreignTaxTotal, "TaxAmount")),
            Prepayments = root.All("PrepaidPayment").Select(p => new PrepaymentView(
                Join(values.Text(p, "InstructionID"), values.Text(p, "ID")), values.Number(p, "PaidAmount"), values.Date(p, "ReceivedDate"),
                source.SpecificationId?.Contains(":extension:xrechnung", StringComparison.OrdinalIgnoreCase) == true)).ToList(),
            Payment = new PaymentView
            {
                Means = means.Select(m => MapMeans(m, values)).ToList(),
                PaymentReference = FirstReference(means, values),
                Terms = terms,
                DiscountTerms = discounts,
                CreditorId = CreditorId(payee, values) ?? CreditorId(supplier, values),
                MandateReference = means.Select(m => values.Text(m, "PaymentMandate", "ID")).FirstOrDefault(id => id is not null),
            },
            Notes = root.All("Note").Select(e => values.Text(e)).OfType<string>().Select(text => Note(text, null)).ToList(),
            Attachments = Complete(values, binaryObjects, documents.Attachments, source),
        };
        return WithLeftovers(view, values, root);
    }

    private static (List<AttachmentView> Attachments, string? Object, string? Project) MapDocuments(XElement root, XmlValues values,
        List<XElement> binaryObjects, bool isCreditNote)
    {
        var attachments = new List<AttachmentView>();
        string? invoicedObject = null;
        string? project = null;
        foreach (var document in root.All("AdditionalDocumentReference"))
        {
            // Derselbe Verweis dient je nach Code für das abgerechnete Objekt (BT-18), in der Gutschrift für das Projekt (BT-11)
            // und sonst für Anhänge (BG-24).
            switch (values.Text(document, "DocumentTypeCode"))
            {
                case "130" when invoicedObject is null:
                    invoicedObject = WithScheme(document.At("ID"), values);
                    break;
                case "50" when isCreditNote && project is null:
                    project = values.Text(document, "ID");
                    break;
                default:
                    attachments.Add(Attachment(values, binaryObjects, document.At("Attachment", "EmbeddedDocumentBinaryObject"), values.Text(document, "ID"),
                        values.Text(document, "DocumentDescription"), values.Text(document, "Attachment", "ExternalReference", "URI")));
                    break;
            }
        }

        return (attachments, invoicedObject, project);
    }

    private static List<LineView> MapLines(XElement parent, int level, XmlValues values)
    {
        var lines = new List<LineView>();
        foreach (var line in parent.Elements())
        {
            if (line.Name.LocalName is not ("InvoiceLine" or "CreditNoteLine" or "SubInvoiceLine" or "SubCreditNoteLine"))
            {
                continue;
            }

            var item = line.At("Item");
            var quantity = line.At("InvoicedQuantity") ?? line.At("CreditedQuantity");
            var baseQuantity = line.At("Price", "BaseQuantity");
            var details = new List<(string, string)>();
            details.Add("Artikelnummer", values.Text(item, "SellersItemIdentification", "ID"));
            details.Add("Artikelnummer des Käufers", values.Text(item, "BuyersItemIdentification", "ID"));
            details.Add("Artikelkennung", WithScheme(item.At("StandardItemIdentification", "ID"), values));
            foreach (var code in item.All("CommodityClassification").All("ItemClassificationCode"))
            {
                details.Add("Klassifizierung", values.Text(code));
            }

            details.Add("Ursprungsland", CodeLabels.Country(values.Text(item, "OriginCountry", "IdentificationCode")) is { Length: > 0 } country ? country : null);
            foreach (var property in item.All("AdditionalItemProperty"))
            {
                details.Add(values.Text(property, "Name") ?? "Merkmal", values.Text(property, "Value"));
            }

            details.Add("Bestellposition", values.Text(line, "OrderLineReference", "LineID"));
            details.Add("Buchungsreferenz", values.Text(line, "AccountingCost"));
            foreach (var document in line.All("DocumentReference").Where(d => d.At("DocumentTypeCode")?.Value.Trim() == "130"))
            {
                values.Skip(document.At("DocumentTypeCode"));
                details.Add("Abgerechnetes Objekt", WithScheme(document.At("ID"), values));
            }

            lines.Add(new LineView
            {
                Id = values.Text(line, "ID"),
                Level = level,
                Name = values.Text(item, "Name") ?? "Position",
                Description = values.Text(item, "Description"),
                Quantity = values.Number(quantity),
                UnitCode = XmlValues.Attribute(quantity, "unitCode"),
                UnitPrice = values.Number(line, "Price", "PriceAmount"),
                PriceBaseQuantity = values.Number(baseQuantity),
                PriceBaseUnitCode = XmlValues.Attribute(baseQuantity, "unitCode"),
                GrossUnitPrice = values.Number(line, "Price", "AllowanceCharge", "BaseAmount"),
                PriceDiscount = values.Number(line, "Price", "AllowanceCharge", "Amount"),
                NetAmount = values.Number(line, "LineExtensionAmount"),
                VatRate = values.Number(item, "ClassifiedTaxCategory", "Percent"),
                TaxCategoryCode = values.Text(item, "ClassifiedTaxCategory", "ID"),
                PeriodStart = values.Date(line, "InvoicePeriod", "StartDate"),
                PeriodEnd = values.Date(line, "InvoicePeriod", "EndDate"),
                AllowanceCharges = line.All("AllowanceCharge").Select(c => MapAllowanceCharge(c, values)).ToList(),
                Notes = line.All("Note").Select(e => values.Text(e)).OfType<string>().Select(text => Note(text, null)).ToList(),
                Details = details,
            });
            lines.AddRange(MapLines(line, level + 1, values));
        }

        return lines;
    }

    private static AllowanceChargeView MapAllowanceCharge(XElement element, XmlValues values)
    {
        var isCharge = IsTrue(values.Text(element, "ChargeIndicator"));
        var code = values.Text(element, "AllowanceChargeReasonCode");
        return new AllowanceChargeView(
            isCharge,
            values.Text(element, "AllowanceChargeReason") ?? (isCharge ? CodeLabels.ChargeReason(code) : CodeLabels.AllowanceReason(code)),
            values.Number(element, "Amount"),
            values.Text(element, "TaxCategory", "ID"),
            values.Number(element, "TaxCategory", "Percent"),
            values.Number(element, "BaseAmount"),
            values.Number(element, "MultiplierFactorNumeric"));
    }

    private static TaxView MapTax(XElement element, XmlValues values) => new(
        values.Text(element, "TaxCategory", "ID"),
        values.Number(element, "TaxCategory", "Percent"),
        values.Number(element, "TaxableAmount"),
        values.Number(element, "TaxAmount"),
        values.Text(element, "TaxCategory", "TaxExemptionReason"),
        values.Text(element, "TaxCategory", "TaxExemptionReasonCode"));

    private static PaymentMeansView MapMeans(XElement means, XmlValues values)
    {
        var code = means.At("PaymentMeansCode");
        var account = means.At("PayeeFinancialAccount");
        return new PaymentMeansView(
            values.Text(code),
            XmlValues.Attribute(code, "name"),
            account is null
                ? null
                : new BankAccountView(values.Text(account, "ID"), values.Text(account, "FinancialInstitutionBranch", "ID"), null, values.Text(account, "Name")),
            values.Text(means, "CardAccount", "PrimaryAccountNumberID"),
            values.Text(means, "CardAccount", "HolderName"),
            values.Text(means, "PaymentMandate", "PayerFinancialAccount", "ID"));
    }

    /// <summary>Der Verwendungszweck steht an jedem Zahlungsweg noch einmal; weicht einer ab, erscheint er unter „weitere Angaben“.</summary>
    private static string? FirstReference(List<XElement> means, XmlValues values)
    {
        string? reference = null;
        foreach (var element in means.SelectMany(m => m.All("PaymentID")))
        {
            if (reference is null || XmlValues.Clean(element.Value) == reference)
            {
                reference = values.Text(element);
            }
        }

        return reference;
    }

    private static string? CreditorId(XElement? party, XmlValues values) =>
        values.Text(party.All("PartyIdentification").All("ID").FirstOrDefault(IsCreditorId));

    /// <summary>Die Gläubiger-ID der Lastschrift (BT-90) steht in UBL zwischen den Kennungen des Rechnungsstellers.</summary>
    private static bool IsCreditorId(XElement id) => XmlValues.Attribute(id, "schemeID") == "SEPA";

    private static PartyView MapParty(XElement? party, XmlValues values)
    {
        var legal = party.At("PartyLegalEntity");
        var tradingName = values.Text(party, "PartyName", "Name");
        var name = values.Text(legal, "RegistrationName") ?? tradingName;
        var endpoint = party.At("EndpointID");
        var registrations = party.All("PartyTaxScheme")
            .Select(t => (Number: values.Text(t, "CompanyID"), IsVat: string.Equals(t.At("TaxScheme", "ID")?.Value.Trim(), "VAT", StringComparison.OrdinalIgnoreCase)))
            .Where(t => t.Number is not null)
            .ToList();
        var address = MapAddress(party.At("PostalAddress"), values);
        return new PartyView
        {
            Name = name,
            TradingName = tradingName == name ? null : tradingName,
            Street = address.Street,
            AdditionalLines = address.AdditionalLines,
            PostalCode = address.PostalCode,
            City = address.City,
            Region = address.Region,
            CountryCode = address.CountryCode,
            Identifiers = party.All("PartyIdentification").All("ID").Where(id => !IsCreditorId(id)).Select(id => Identifier(id, values)).OfType<IdentifierView>().ToList(),
            LegalRegistration = Identifier(legal.At("CompanyID"), values),
            LegalInformation = values.Text(legal, "CompanyLegalForm"),
            VatIds = registrations.Where(r => r.IsVat).Select(r => r.Number!).ToList(),
            TaxNumbers = registrations.Where(r => !r.IsVat).Select(r => r.Number!).ToList(),
            ContactName = values.Text(party, "Contact", "Name"),
            ContactPhone = values.Text(party, "Contact", "Telephone"),
            ContactEmail = values.Text(party, "Contact", "ElectronicMail"),
            ElectronicAddress = values.Text(endpoint),
            ElectronicAddressLabel = endpoint is null ? null : CodeLabels.ElectronicAddressScheme(XmlValues.Attribute(endpoint, "schemeID")),
        };
    }

    private static PartyView? MapDelivery(XElement? delivery, XmlValues values)
    {
        var location = delivery.At("DeliveryLocation");
        var address = MapAddress(location.At("Address"), values);
        var party = new PartyView
        {
            Name = values.Text(delivery, "DeliveryParty", "PartyName", "Name"),
            Street = address.Street,
            AdditionalLines = address.AdditionalLines,
            PostalCode = address.PostalCode,
            City = address.City,
            Region = address.Region,
            CountryCode = address.CountryCode,
            Identifiers = Identifier(location.At("ID"), values) is { } id ? [id] : [],
        };
        return HasContent(party) ? party : null;
    }

    private static (string? Street, IReadOnlyList<string> AdditionalLines, string? PostalCode, string? City, string? Region, string? CountryCode)
        MapAddress(XElement? address, XmlValues values) => (
            values.Text(address, "StreetName"),
            new[] { values.Text(address, "AdditionalStreetName") }
                .Concat(address.All("AddressLine").Select(l => values.Text(l, "Line")))
                .OfType<string>().ToList(),
            values.Text(address, "PostalZone"),
            values.Text(address, "CityName"),
            values.Text(address, "CountrySubentity"),
            values.Text(address, "Country", "IdentificationCode"));
}
