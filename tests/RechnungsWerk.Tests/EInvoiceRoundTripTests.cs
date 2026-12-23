using System.Text;
using System.Xml.Linq;
using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Core.Invoicing;

namespace RechnungsWerk.Tests;

public sealed class EInvoiceRoundTripTests
{
    private static readonly XNamespace Rsm = "urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100";
    private static readonly XNamespace Ram = "urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100";
    private static readonly XNamespace Udt = "urn:un:unece:uncefact:data:standard:UnqualifiedDataType:100";
    private static readonly XNamespace Cac = "urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2";
    private static readonly XNamespace Cbc = "urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2";

    private readonly EInvoiceWriter writer = new();
    private readonly EInvoiceReader reader = new();

    public static TheoryData<EInvoiceFormat, bool> AllFormats()
    {
        var data = new TheoryData<EInvoiceFormat, bool>();
        foreach (var format in Enum.GetValues<EInvoiceFormat>())
        {
            data.Add(format, false);
            data.Add(format, true);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(AllFormats))]
    public void Written_invoice_reads_back_with_identical_amounts(EInvoiceFormat format, bool smallBusiness)
    {
        var document = TestInvoices.Sample(smallBusiness);
        var expected = InvoiceCalculator.Calculate(document);

        var view = reader.Read(writer.Write(document, format)).View;

        Assert.Equal(document.Number, view.Number);
        Assert.Equal(document.IssueDate, view.IssueDate);
        Assert.Equal(document.DueDate, view.DueDate);
        Assert.Equal(document.DeliveryDate, view.DeliveryDate);
        Assert.Equal("EUR", view.Currency);
        Assert.Equal(format == EInvoiceFormat.ZugferdPdf, view.FromPdf);

        Assert.Equal(expected.LineTotal, view.Totals.LineTotal);
        Assert.Equal(expected.LineTotal, view.Totals.TaxBasis);
        Assert.Equal(expected.TaxTotal, view.Totals.TaxTotal);
        Assert.Equal(expected.GrandTotal, view.Totals.GrandTotal);
        Assert.Equal(expected.DuePayable, view.Totals.DuePayable);

        Assert.Equal(
            expected.Taxes.Select(t => ((string?)t.CategoryCode, (decimal?)t.Rate, (decimal?)t.TaxableAmount, (decimal?)t.TaxAmount, t.ExemptionReason)),
            view.Taxes.Select(t => (t.CategoryCode, t.Rate, t.TaxableAmount, t.TaxAmount, t.ExemptionReason)));

        Assert.Equal(
            expected.Lines.Select(l => (l.Item.Name, (decimal?)l.Item.Quantity, (string?)l.Item.UnitCode, (decimal?)l.Item.UnitPrice, (decimal?)l.NetAmount, (decimal?)l.VatRate)),
            view.Lines.Select(l => (l.Name, l.Quantity, l.UnitCode, l.UnitPrice, l.NetAmount, l.VatRate)));

        Assert.Equal(document.Seller.Name, view.Seller.Name);
        Assert.Equal(document.Buyer.Name, view.Buyer.Name);
        Assert.Equal("04011000-1234512345-06", view.BuyerReference);
        Assert.True(view.BuyerReferenceIsLeitwegId);
        Assert.Equal("DE02120300000000202051", Assert.Single(view.Payment.Accounts).Iban);
        Assert.Equal("58", view.Payment.MeansCode);
        Assert.Equal(document.Number, view.Payment.PaymentReference);
    }

    [Theory]
    [InlineData(EInvoiceFormat.XRechnungUbl, "<cbc:CustomizationID>urn:cen.eu:en16931:2017#compliant#urn:xeinkauf.de:kosit:xrechnung_3.0</cbc:CustomizationID>")]
    [InlineData(EInvoiceFormat.XRechnungCii, "<ram:ID>urn:cen.eu:en16931:2017#compliant#urn:xeinkauf.de:kosit:xrechnung_3.0</ram:ID>")]
    public void XRechnung_carries_the_version_3_specification_identifier(EInvoiceFormat format, string expected)
    {
        var xml = Encoding.UTF8.GetString(writer.Write(TestInvoices.Sample(), format));

        Assert.Contains(expected, xml, StringComparison.Ordinal);
        Assert.Contains(EInvoiceWriter.BusinessProcessBilling, xml, StringComparison.Ordinal);
    }

    [Fact]
    public void Small_business_without_vat_id_uses_tax_number_as_seller_identifier()
    {
        var xml = Encoding.UTF8.GetString(writer.Write(TestInvoices.Sample(smallBusiness: true), EInvoiceFormat.XRechnungUbl));

        Assert.Contains("<cbc:ID>12/345/67890</cbc:ID>", xml, StringComparison.Ordinal);
        Assert.Contains("<cbc:ID>E</cbc:ID>", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("DE123456789", xml, StringComparison.Ordinal);
    }

    [Fact]
    public void Buyer_without_leitweg_id_gets_email_as_electronic_address_and_customer_number_as_reference()
    {
        var document = TestInvoices.Sample() with
        {
            Buyer = TestInvoices.Sample().Buyer with { LeitwegId = null },
        };

        var view = reader.Read(writer.Write(document, EInvoiceFormat.XRechnungUbl)).View;

        Assert.Equal("K-0007", view.BuyerReference);
        Assert.False(view.BuyerReferenceIsLeitwegId);
        Assert.Equal("einkauf@musterhausen.example", view.Buyer.ElectronicAddress);
        Assert.Equal("Elektronische Adresse", view.Buyer.ElectronicAddressLabel);
    }

    [Theory]
    [InlineData(EInvoiceFormat.XRechnungUbl, null, "2026-0042")]
    [InlineData(EInvoiceFormat.XRechnungCii, null, "2026-0042")]
    [InlineData(EInvoiceFormat.ZugferdPdf, null, null)]
    [InlineData(EInvoiceFormat.ZugferdPdf, "KST 4711", "KST 4711")]
    public void Only_XRechnung_makes_up_a_buyer_reference_because_it_insists_on_one(EInvoiceFormat format, string? given, string? expected)
    {
        var document = TestInvoices.Sample() with
        {
            Number = "2026-0042",
            BuyerReference = given,
            Buyer = TestInvoices.Sample().Buyer with { LeitwegId = null, CustomerNumber = null },
        };

        Assert.Equal(expected, reader.Read(writer.Write(document, format)).View.BuyerReference);
        // Die Vorschau zeigt nur, was wirklich eingetragen ist.
        Assert.Equal(given, reader.Read(EInvoiceWriter.WritePreview(document)).View.BuyerReference);
    }

    [Theory]
    [InlineData(EInvoiceFormat.XRechnungCii)]
    [InlineData(EInvoiceFormat.ZugferdPdf)]
    public void Service_period_keeps_the_mandatory_cii_delivery_element(EInvoiceFormat format)
    {
        var xml = reader.ExtractXml(writer.Write(TestInvoices.WithServicePeriod(), format));

        var transaction = SecureXml.Load(xml).Root?.Element(Rsm + "SupplyChainTradeTransaction");
        Assert.NotNull(transaction);
        // Das CII-Schema verlangt die Lieferangaben zwischen Vereinbarung und Abrechnung – auch wenn sie leer sind.
        Assert.Equal(
            ["ApplicableHeaderTradeAgreement", "ApplicableHeaderTradeDelivery", "ApplicableHeaderTradeSettlement"],
            transaction.Elements().Select(e => e.Name.LocalName).Where(name => name.StartsWith("ApplicableHeaderTrade", StringComparison.Ordinal)));

        // Kein erfundenes Lieferdatum und keine Lieferanschrift: Der Zeitraum steht als Abrechnungszeitraum (BG-14) in der Abrechnung.
        Assert.Empty(transaction.Element(Ram + "ApplicableHeaderTradeDelivery")!.Elements());
        var period = transaction.Element(Ram + "ApplicableHeaderTradeSettlement")?.Element(Ram + "BillingSpecifiedPeriod");
        Assert.Equal(["20261001", "20261031"], period?.Descendants(Udt + "DateTimeString").Select(d => d.Value) ?? []);
    }

    [Fact]
    public void Ubl_payment_terms_hold_only_the_text()
    {
        var document = TestInvoices.Sample() with { PaymentTerms = "Zahlbar innerhalb von 14 Tagen ohne Abzug." };

        var xml = SecureXml.Load(writer.Write(document, EInvoiceFormat.XRechnungUbl));

        var note = xml.Descendants(Cac + "PaymentTerms").Elements(Cbc + "Note").Single();
        Assert.Equal("Zahlbar innerhalb von 14 Tagen ohne Abzug.", note.Value);
    }

    [Theory]
    [MemberData(nameof(AllFormats))]
    public void Service_period_reads_back_without_a_delivery_date(EInvoiceFormat format, bool smallBusiness)
    {
        var document = TestInvoices.WithServicePeriod(smallBusiness);

        var view = reader.Read(writer.Write(document, format)).View;

        Assert.Null(view.DeliveryDate);
        Assert.Equal(document.ServicePeriodStart, view.PeriodStart);
        Assert.Equal(document.ServicePeriodEnd, view.PeriodEnd);
    }

    [Theory]
    [InlineData("Behörde", true)]
    [InlineData("Kartenzahlung", true)]
    // Ein Storno fordert nichts und sagt deshalb nichts zur Zahlung – auch keine leere Überschrift.
    [InlineData("Storno", false)]
    public async Task The_payment_section_appears_only_with_something_in_it(string name, bool expected)
    {
        var view = reader.Read(writer.Write(TestInvoices.BusinessCases[name], EInvoiceFormat.ZugferdPdf)).View;

        Assert.Equal(expected, (await OfficialInvoiceTests.RenderAsync(view)).Contains(" Zahlung ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_viewer_tells_a_single_day_from_a_period()
    {
        var view = reader.Read(writer.Write(TestInvoices.BusinessCases["Leistungszeit je Position"], EInvoiceFormat.XRechnungUbl)).View;

        var text = await OfficialInvoiceTests.RenderAsync(view);

        Assert.Contains("Leistungszeitraum: 12.10.2026 – 14.10.2026", text, StringComparison.Ordinal);
        Assert.Contains("Leistungsdatum: 02.11.2026", text, StringComparison.Ordinal);
    }
}
