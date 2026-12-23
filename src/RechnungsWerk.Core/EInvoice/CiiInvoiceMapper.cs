using System.Globalization;
using System.Xml.Linq;
using RechnungsWerk.Core.Invoicing;
using static RechnungsWerk.Core.EInvoice.InvoiceMapping;

namespace RechnungsWerk.Core.EInvoice;

/// <summary>
/// Liest CII-Rechnungen nach der Feldzuordnung der EN 16931-3-3: XRechnung in CII, ZUGFeRD/Factur-X und – nach
/// Umbenennung seiner Elemente – das alte ZUGFeRD 1.0, das noch in vielen Ablagen liegt.
/// </summary>
internal static class CiiInvoiceMapper
{
    /// <summary>ZUGFeRD 1.0 beruht auf einem Vorentwurf der CII: gleicher Aufbau, andere Namen.</summary>
    private static readonly Dictionary<string, string> Zugferd1Names = new(StringComparer.Ordinal)
    {
        ["SpecifiedExchangedDocumentContext"] = "ExchangedDocumentContext",
        ["HeaderExchangedDocument"] = "ExchangedDocument",
        ["SpecifiedSupplyChainTradeTransaction"] = "SupplyChainTradeTransaction",
        ["ApplicableSupplyChainTradeAgreement"] = "ApplicableHeaderTradeAgreement",
        ["ApplicableSupplyChainTradeDelivery"] = "ApplicableHeaderTradeDelivery",
        ["ApplicableSupplyChainTradeSettlement"] = "ApplicableHeaderTradeSettlement",
        ["SpecifiedSupplyChainTradeAgreement"] = "SpecifiedLineTradeAgreement",
        ["SpecifiedSupplyChainTradeDelivery"] = "SpecifiedLineTradeDelivery",
        ["SpecifiedSupplyChainTradeSettlement"] = "SpecifiedLineTradeSettlement",
        ["ApplicablePercent"] = "RateApplicablePercent",
    };

    public static void RenameZugferd1(XElement root)
    {
        foreach (var element in root.DescendantsAndSelf().ToList())
        {
            var name = element.Name.LocalName;
            var renamed = name switch
            {
                "SpecifiedTradeSettlementMonetarySummation" when element.Parent?.Name.LocalName == "SpecifiedLineTradeSettlement" =>
                    "SpecifiedTradeSettlementLineMonetarySummation",
                "SpecifiedTradeSettlementMonetarySummation" => "SpecifiedTradeSettlementHeaderMonetarySummation",
                // Verweise auf andere Belege: 1.0 nennt die Nummer schlicht ID.
                "ID" when element.Parent?.Name.LocalName.EndsWith("ReferencedDocument", StringComparison.Ordinal) == true => "IssuerAssignedID",
                _ => Zugferd1Names.GetValueOrDefault(name),
            };
            if (renamed is not null)
            {
                element.Name = element.Name.Namespace + renamed;
            }
        }
    }

    public static InvoiceView Map(XElement root, InvoiceSource source)
    {
        var values = new XmlValues();
        var binaryObjects = BinaryObjects(root);
        var document = root.At("ExchangedDocument");
        var transaction = root.At("SupplyChainTradeTransaction");
        var agreement = transaction.At("ApplicableHeaderTradeAgreement");
        var delivery = transaction.At("ApplicableHeaderTradeDelivery");
        var settlement = transaction.At("ApplicableHeaderTradeSettlement");
        var totals = settlement.At("SpecifiedTradeSettlementHeaderMonetarySummation");
        values.Skip(document.At("TypeCode"));

        var taxAmounts = totals.All("TaxTotalAmount").ToList();
        var currency = values.Text(settlement, "InvoiceCurrencyCode") ?? XmlValues.Attribute(taxAmounts.FirstOrDefault(), "currencyID") ?? "EUR";
        var taxCurrency = values.Text(settlement, "TaxCurrencyCode");

        // Weicht die Währung der Umsatzsteuer ab, gibt es zwei Summen: BT-110 in Rechnungswährung und BT-111 in der anderen.
        var taxAmount = taxAmounts.FirstOrDefault(t => XmlValues.Attribute(t, "currencyID") == currency) ?? taxAmounts.FirstOrDefault();
        var foreignTaxAmount = taxCurrency is null || taxCurrency == currency
            ? null
            : taxAmounts.FirstOrDefault(t => t != taxAmount && XmlValues.Attribute(t, "currencyID") == taxCurrency);

        var buyerReference = values.Text(agreement, "BuyerReference");
        var paymentTerms = settlement.All("SpecifiedTradePaymentTerms").ToList();
        var (terms, discounts) = PaymentTerms(paymentTerms.All("Description").Select(t => values.Text(t)).OfType<string>());
        var dueDate = DueDate(paymentTerms, values);
        discounts.AddRange(paymentTerms
            .SelectMany(t => t.All("ApplicableTradePaymentDiscountTerms").Select(d => DiscountTerm(d, values.Date(t, "DueDateDateTime"), dueDate, values)))
            .OfType<DiscountTermView>());
        var taxes = settlement.All("ApplicableTradeTax").ToList();
        foreach (var code in taxes.All("TypeCode"))
        {
            values.Skip(code);
        }

        var documents = MapDocuments(agreement, values, binaryObjects);
        var means = settlement.All("SpecifiedTradeSettlementPaymentMeans").ToList();
        var shipTo = delivery.At("ShipToTradeParty") is { } recipient ? MapParty(recipient, values) : null;

        var view = new InvoiceView
        {
            FormatLabel = source.FormatLabel,
            Syntax = source.Syntax,
            SpecificationId = source.SpecificationId,
            FromPdf = source.FromPdf,
            Number = values.Text(document, "ID"),
            TypeCode = source.TypeCode,
            TypeLabel = CodeLabels.InvoiceType(source.TypeCode),
            IssueDate = values.Date(document, "IssueDateTime"),
            DueDate = dueDate,
            DeliveryDate = values.Date(delivery, "ActualDeliverySupplyChainEvent", "OccurrenceDateTime"),
            PeriodStart = values.Date(settlement, "BillingSpecifiedPeriod", "StartDateTime"),
            PeriodEnd = values.Date(settlement, "BillingSpecifiedPeriod", "EndDateTime"),
            // Beides steht an jeder Steuerzeile noch einmal und ist überall gleich.
            TaxPointDate = taxes.Select(t => values.Date(t, "TaxPointDate")).ToList().Find(d => d is not null),
            TaxPointCode = taxes.Select(t => values.Text(t, "DueDateTypeCode")).ToList().Find(c => c is not null),
            Currency = currency,
            BuyerReference = buyerReference,
            BuyerReferenceIsLeitwegId = IsLeitwegId(buyerReference),
            PrecedingInvoices = settlement.All("InvoiceReferencedDocument")
                .Select(e => new PrecedingInvoiceView(values.Text(e, "IssuerAssignedID"), values.Date(e, "FormattedIssueDateTime") ?? values.Date(e, "IssueDateTime")))
                .ToList(),
            OrderReference = values.Text(agreement, "BuyerOrderReferencedDocument", "IssuerAssignedID"),
            SalesOrderReference = values.Text(agreement, "SellerOrderReferencedDocument", "IssuerAssignedID"),
            ContractReference = values.Text(agreement, "ContractReferencedDocument", "IssuerAssignedID"),
            ProjectReference = MapProject(agreement.At("SpecifiedProcuringProject"), values),
            ReceivingAdviceReference = values.Text(delivery, "ReceivingAdviceReferencedDocument", "IssuerAssignedID"),
            // Den Lieferschein nennt erst ZUGFeRD Extended; die Norm kennt nur das Lieferavis.
            DespatchAdviceReference = values.Text(delivery, "DespatchAdviceReferencedDocument", "IssuerAssignedID")
                                      ?? values.Text(delivery, "DeliveryNoteReferencedDocument", "IssuerAssignedID"),
            TenderReference = documents.Tender,
            ObjectReference = documents.Object,
            BuyerAccountingReference = values.Text(settlement, "ReceivableSpecifiedTradeAccountingAccount", "ID"),
            Seller = MapParty(agreement.At("SellerTradeParty"), values),
            Buyer = MapParty(agreement.At("BuyerTradeParty"), values),
            Payee = settlement.At("PayeeTradeParty") is { } payee ? MapParty(payee, values) : null,
            TaxRepresentative = agreement.At("SellerTaxRepresentativeTradeParty") is { } representative ? MapParty(representative, values) : null,
            DeliverTo = shipTo is not null && HasContent(shipTo) ? shipTo : null,
            Lines = MapLines(transaction, values),
            AllowanceCharges = settlement.All("SpecifiedTradeAllowanceCharge").Select(c => MapAllowanceCharge(c, values))
                .Concat(settlement.All("SpecifiedLogisticsServiceCharge").Select(c => MapLogisticsCharge(c, values)))
                .ToList(),
            Taxes = taxes.Select(t => MapTax(t, values)).ToList(),
            Totals = new TotalsView(
                values.Number(totals, "LineTotalAmount"),
                values.Number(totals, "AllowanceTotalAmount"),
                values.Number(totals, "ChargeTotalAmount"),
                values.Number(totals, "TaxBasisTotalAmount"),
                values.Number(taxAmount),
                values.Number(totals, "GrandTotalAmount"),
                values.Number(totals, "TotalPrepaidAmount"),
                values.Number(totals, "RoundingAmount"),
                values.Number(totals, "DuePayableAmount"),
                taxCurrency,
                values.Number(foreignTaxAmount)),
            Prepayments = settlement.All("SpecifiedAdvancePayment")
                .Select(p => new PrepaymentView(null, values.Number(p, "PaidAmount"), values.Date(p, "FormattedReceivedDateTime"), IsThirdParty: false))
                .ToList(),
            Payment = new PaymentView
            {
                Means = means.Select(m => MapMeans(m, values)).ToList(),
                PaymentReference = values.Text(settlement, "PaymentReference"),
                Terms = terms,
                DiscountTerms = discounts,
                CreditorId = values.Text(settlement, "CreditorReferenceID"),
                MandateReference = paymentTerms.Select(t => values.Text(t, "DirectDebitMandateID")).FirstOrDefault(id => id is not null),
            },
            Notes = MapNotes(root, document, values),
            Attachments = Complete(values, binaryObjects, documents.Attachments, source),
        };
        return WithLeftovers(view, values, root);
    }

    private static List<string> MapNotes(XElement root, XElement? document, XmlValues values)
    {
        var notes = document.All("IncludedNote")
            .Select(n => (Text: values.Text(n, "Content"), Code: values.Text(n, "SubjectCode")))
            .Where(n => n.Text is not null)
            .Select(n => Note(n.Text!, n.Code))
            .ToList();
        if (IsTrue(root.At("ExchangedDocumentContext", "TestIndicator")?.Value.Trim()))
        {
            notes.Insert(0, "Die Datei ist als Testrechnung gekennzeichnet.");
        }

        return notes;
    }

    private static string? MapProject(XElement? project, XmlValues values)
    {
        // Die CII verlangt einen Namen zum Projekt; ohne eigenen steht dort üblicherweise „Project reference“.
        var name = values.Text(project, "Name");
        return Join(values.Text(project, "ID"), name is "Project reference" or "Project" ? null : name);
    }

    private static (List<AttachmentView> Attachments, string? Object, string? Tender) MapDocuments(XElement? agreement, XmlValues values,
        List<XElement> binaryObjects)
    {
        var attachments = new List<AttachmentView>();
        string? invoicedObject = null;
        string? tender = null;
        foreach (var document in agreement.All("AdditionalReferencedDocument"))
        {
            var number = document.At("IssuerAssignedID");
            var type = values.Text(document, "TypeCode");
            var scheme = CodeLabels.IdentifierScheme(values.Text(document, "ReferenceTypeCode"));
            switch (type)
            {
                case "130" when invoicedObject is null:
                    invoicedObject = Join(values.Text(number), scheme);
                    break;
                case "50" when tender is null:
                    tender = values.Text(number);
                    break;
                default:
                    attachments.Add(Attachment(values, binaryObjects, document.At("AttachmentBinaryObject"), values.Text(number), values.Text(document, "Name"),
                        values.Text(document, "URIID")));
                    break;
            }
        }

        return (attachments, invoicedObject, tender);
    }

    private static List<LineView> MapLines(XElement? transaction, XmlValues values)
    {
        var lines = new List<LineView>();
        var levels = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var line in transaction.All("IncludedSupplyChainTradeLineItem"))
        {
            var lineDocument = line.At("AssociatedDocumentLineDocument");
            var product = line.At("SpecifiedTradeProduct");
            var agreement = line.At("SpecifiedLineTradeAgreement");
            var settlement = line.At("SpecifiedLineTradeSettlement");
            var tax = settlement.At("ApplicableTradeTax");
            values.Skip(tax.At("TypeCode"));
            var quantity = line.At("SpecifiedLineTradeDelivery", "BilledQuantity");
            var notes = lineDocument.All("IncludedNote")
                .Select(n => (Text: values.Text(n, "Content"), Code: values.Text(n, "SubjectCode")))
                .Where(n => n.Text is not null)
                .Select(n => Note(n.Text!, n.Code))
                .ToList();

            // In alten ZUGFeRD-Rechnungen steht die Leistung als Hinweis an der Position statt als Bezeichnung.
            var name = values.Text(product, "Name");
            if (name is null && notes.Count > 0)
            {
                name = notes[0];
                notes.RemoveAt(0);
            }

            var id = values.Text(lineDocument, "LineID");
            var level = values.Text(lineDocument, "ParentLineID") is { } parent && levels.TryGetValue(parent, out var parentLevel) ? parentLevel + 1 : 0;
            if (id is not null)
            {
                levels[id] = level;
            }

            var netPrice = agreement.At("NetPriceProductTradePrice");
            var grossPrice = agreement.At("GrossPriceProductTradePrice");
            var baseQuantity = netPrice.At("BasisQuantity") ?? grossPrice.At("BasisQuantity");
            if (XmlValues.Clean(grossPrice.At("BasisQuantity")?.Value) == XmlValues.Clean(baseQuantity?.Value))
            {
                values.Skip(grossPrice.At("BasisQuantity"));
            }

            lines.Add(new LineView
            {
                Id = id,
                Level = level,
                Name = name ?? "Position",
                Description = values.Text(product, "Description"),
                Quantity = values.Number(quantity),
                UnitCode = XmlValues.Attribute(quantity, "unitCode"),
                UnitPrice = values.Number(netPrice, "ChargeAmount"),
                PriceBaseQuantity = values.Number(baseQuantity),
                PriceBaseUnitCode = XmlValues.Attribute(baseQuantity, "unitCode"),
                GrossUnitPrice = values.Number(grossPrice, "ChargeAmount"),
                PriceDiscount = values.Number(grossPrice, "AppliedTradeAllowanceCharge", "ActualAmount"),
                NetAmount = values.Number(settlement, "SpecifiedTradeSettlementLineMonetarySummation", "LineTotalAmount"),
                VatRate = values.Number(tax, "RateApplicablePercent"),
                TaxCategoryCode = values.Text(tax, "CategoryCode"),
                ExemptionReason = values.Text(tax, "ExemptionReason"),
                PeriodStart = values.Date(settlement, "BillingSpecifiedPeriod", "StartDateTime"),
                PeriodEnd = values.Date(settlement, "BillingSpecifiedPeriod", "EndDateTime"),
                AllowanceCharges = settlement.All("SpecifiedTradeAllowanceCharge").Select(c => MapAllowanceCharge(c, values)).ToList(),
                Notes = notes,
                Details = MapDetails(lineDocument, product, agreement, settlement, values),
            });
        }

        return lines;
    }

    private static List<(string Label, string Value)> MapDetails(XElement? lineDocument, XElement? product, XElement? agreement, XElement? settlement,
        XmlValues values)
    {
        var details = new List<(string, string)>();
        details.Add("Artikelnummer", values.Text(product, "SellerAssignedID"));
        details.Add("Artikelnummer des Käufers", values.Text(product, "BuyerAssignedID"));
        details.Add("Artikelkennung", WithScheme(product.At("GlobalID"), values));
        foreach (var classification in product.All("DesignatedProductClassification"))
        {
            details.Add("Klassifizierung", Join(values.Text(classification, "ClassCode"), values.Text(classification, "ClassName")));
        }

        details.Add("Ursprungsland", CodeLabels.Country(values.Text(product, "OriginTradeCountry", "ID")) is { Length: > 0 } country ? country : null);
        foreach (var characteristic in product.All("ApplicableProductCharacteristic"))
        {
            details.Add(values.Text(characteristic, "Description") ?? "Merkmal", values.Text(characteristic, "Value"));
        }

        details.Add("Bestellposition", values.Text(agreement, "BuyerOrderReferencedDocument", "LineID"));
        details.Add("Buchungsreferenz", values.Text(settlement, "ReceivableSpecifiedTradeAccountingAccount", "ID"));
        foreach (var document in settlement.All("AdditionalReferencedDocument").Where(d => d.At("TypeCode")?.Value.Trim() == "130"))
        {
            values.Skip(document.At("TypeCode"));
            details.Add("Abgerechnetes Objekt",
                Join(values.Text(document, "IssuerAssignedID"), CodeLabels.IdentifierScheme(values.Text(document, "ReferenceTypeCode"))));
        }

        // Factur-X Extended gliedert Positionen: Gruppen fassen zusammen, reine Informationszeilen haben keinen Preis.
        details.Add("Art der Position", values.Text(lineDocument, "LineStatusReasonCode") switch
        {
            "GROUP" => "Gruppe",
            "INFORMATION" => "nur zur Information",
            "DETAIL" or null => null,
            var other => other,
        });
        return details;
    }

    private static AllowanceChargeView MapAllowanceCharge(XElement element, XmlValues values)
    {
        var isCharge = IsTrue(element.At("ChargeIndicator", "Indicator")?.Value.Trim());
        var code = values.Text(element, "ReasonCode");
        values.Skip(element.At("CategoryTradeTax", "TypeCode"));
        return new AllowanceChargeView(
            isCharge,
            values.Text(element, "Reason") ?? (isCharge ? CodeLabels.ChargeReason(code) : CodeLabels.AllowanceReason(code)),
            values.Number(element, "ActualAmount"),
            values.Text(element, "CategoryTradeTax", "CategoryCode"),
            values.Number(element, "CategoryTradeTax", "RateApplicablePercent"),
            values.Number(element, "BasisAmount"),
            values.Number(element, "CalculationPercent"));
    }

    /// <summary>Versandkosten haben in ZUGFeRD Extended ein eigenes Feld, zählen aber zu den Zuschlägen.</summary>
    private static AllowanceChargeView MapLogisticsCharge(XElement element, XmlValues values)
    {
        values.Skip(element.At("AppliedTradeTax", "TypeCode"));
        return new AllowanceChargeView(
            IsCharge: true,
            values.Text(element, "Description") ?? "Versandkosten",
            values.Number(element, "AppliedAmount"),
            values.Text(element, "AppliedTradeTax", "CategoryCode"),
            values.Number(element, "AppliedTradeTax", "RateApplicablePercent"));
    }

    private static TaxView MapTax(XElement element, XmlValues values) => new(
        values.Text(element, "CategoryCode"),
        values.Number(element, "RateApplicablePercent"),
        values.Number(element, "BasisAmount"),
        values.Number(element, "CalculatedAmount"),
        values.Text(element, "ExemptionReason"),
        values.Text(element, "ExemptionReasonCode"));

    /// <summary>
    /// Bei mehreren Zahlungsbedingungen hat jede ihr eigenes Datum. Das einer Skontostufe ist nicht die Fälligkeit – sonst
    /// sähe es so aus, als sei die Rechnung schon mit dem Ende der Skontofrist fällig.
    /// </summary>
    private static DateOnly? DueDate(List<XElement> paymentTerms, XmlValues values)
    {
        var dates = paymentTerms.Select(t => (Date: values.Date(t, "DueDateDateTime"), HasDiscount: t.At("ApplicableTradePaymentDiscountTerms") is not null)).ToList();
        return dates.Where(d => !d.HasDiscount).Max(d => d.Date) ?? dates.Max(d => d.Date);
    }

    private static DiscountTermView? DiscountTerm(XElement element, DateOnly? termDate, DateOnly? dueDate, XmlValues values)
    {
        var period = element.At("BasisPeriodMeasure");
        int? days = XmlValues.Attribute(period, "unitCode") is null or "DAY"
                    && int.TryParse(period?.Value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
        var until = days is null && termDate != dueDate ? termDate : null;
        if ((days is null && until is null) || element.At("CalculationPercent") is null || values.Number(element, "CalculationPercent") is not { } percent)
        {
            // Andere Fristen und feste Beträge stehen unter „weitere Angaben“.
            return null;
        }

        if (days is not null)
        {
            values.Skip(period);
        }

        return new DiscountTermView(days, percent, values.Number(element, "BasisAmount"), IsPenalty: false, until);
    }

    private static PaymentMeansView MapMeans(XElement means, XmlValues values)
    {
        var account = means.At("PayeePartyCreditorFinancialAccount");
        var institution = means.At("PayeeSpecifiedCreditorFinancialInstitution");
        return new PaymentMeansView(
            values.Text(means, "TypeCode"),
            values.Text(means, "Information"),
            account is null && institution is null
                ? null
                : new BankAccountView(values.Text(account, "IBANID") ?? values.Text(account, "ProprietaryID"), values.Text(institution, "BICID"),
                    values.Text(institution, "Name"), values.Text(account, "AccountName")),
            values.Text(means, "ApplicableTradeSettlementFinancialCard", "ID"),
            values.Text(means, "ApplicableTradeSettlementFinancialCard", "CardholderName"),
            values.Text(means, "PayerPartyDebtorFinancialAccount", "IBANID"));
    }

    private static PartyView MapParty(XElement? party, XmlValues values)
    {
        var address = party.At("PostalTradeAddress");
        var contact = party.At("DefinedTradeContact");
        var organization = party.At("SpecifiedLegalOrganization");
        var endpoint = party.At("URIUniversalCommunication", "URIID");
        var name = values.Text(party, "Name");
        var tradingName = values.Text(organization, "TradingBusinessName");
        var registrations = party.All("SpecifiedTaxRegistration").All("ID")
            .Select(id => (Number: values.Text(id), IsVat: XmlValues.Attribute(id, "schemeID") is "VA" or "VAT"))
            .Where(r => r.Number is not null)
            .ToList();
        return new PartyView
        {
            Name = name ?? tradingName,
            TradingName = tradingName == (name ?? tradingName) ? null : tradingName,
            Street = values.Text(address, "LineOne"),
            AdditionalLines = new[] { values.Text(address, "LineTwo"), values.Text(address, "LineThree") }.OfType<string>().ToList(),
            PostalCode = values.Text(address, "PostcodeCode"),
            City = values.Text(address, "CityName"),
            Region = values.Text(address, "CountrySubDivisionName"),
            CountryCode = values.Text(address, "CountryID"),
            Identifiers = party.All("ID").Concat(party.All("GlobalID")).Select(id => Identifier(id, values)).OfType<IdentifierView>().ToList(),
            LegalRegistration = Identifier(organization.At("ID"), values),
            LegalInformation = values.Text(party, "Description"),
            VatIds = registrations.Where(r => r.IsVat).Select(r => r.Number!).ToList(),
            TaxNumbers = registrations.Where(r => !r.IsVat).Select(r => r.Number!).ToList(),
            ContactName = Join(values.Text(contact, "PersonName"), values.Text(contact, "DepartmentName")),
            ContactPhone = values.Text(contact, "TelephoneUniversalCommunication", "CompleteNumber"),
            ContactEmail = values.Text(contact, "EmailURIUniversalCommunication", "URIID"),
            ElectronicAddress = values.Text(endpoint),
            ElectronicAddressLabel = endpoint is null ? null : CodeLabels.ElectronicAddressScheme(XmlValues.Attribute(endpoint, "schemeID")),
        };
    }
}
