using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Web.Components.Shared;

namespace RechnungsWerk.Tests;

/// <summary>
/// Liest und zeigt die amtlichen Beispielrechnungen der KoSIT. Wer eine E-Rechnung prüft, muss alles sehen, was in ihr
/// steht – eine Angabe, die nur in der Datei steckt, bemerkt sonst niemand.
/// </summary>
public sealed partial class OfficialInvoiceTests
{
    private const string FullUbl = "03.07a-INVOICE_ubl.xml";
    private const string FullCii = "03.07a-INVOICE_uncefact.xml";

    /// <summary>Codes, die als Wort dastehen („380“ als „Rechnung“), und reine Technik der Formate.</summary>
    private static readonly HashSet<string> ShownAsWords =
    [
        "CustomizationID", "ProfileID", "InvoiceTypeCode", "DocumentCurrencyCode", "InvoiceCurrencyCode", "ChargeIndicator", "Indicator",
        "PaymentMeansCode", "TypeCode", "DocumentTypeCode", "SubjectCode", "AllowanceChargeReasonCode", "ReasonCode",
    ];

    /// <summary>Der Inhalt von Anhängen steht nicht auf der Seite; er lässt sich dort speichern.</summary>
    private static readonly HashSet<string> Binary = ["EmbeddedDocumentBinaryObject", "AttachmentBinaryObject"];

    private readonly EInvoiceReader reader = new();

    internal static byte[] Sample(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Beispiele", "xrechnung", name));

    [Theory]
    [InlineData(FullUbl)]
    [InlineData(FullCii)]
    [InlineData("04.03a-INVOICE_ubl.xml")]
    [InlineData("05.01a-INVOICE_ubl.xml")]
    public async Task Every_value_of_the_invoice_is_on_the_page(string file)
    {
        var result = reader.Read(Sample(file));

        var text = await RenderAsync(result.View);

        var missing = SecureXml.Load(result.Xml).Descendants()
            .Where(e => !e.HasElements && !string.IsNullOrWhiteSpace(e.Value) && !Binary.Contains(e.Name.LocalName))
            .Where(e => !ShownAsWords.Contains(e.Name.LocalName) && e.Parent!.Name.LocalName is not ("TaxScheme" or "GuidelineSpecifiedDocumentContextParameter"
                or "BusinessProcessSpecifiedDocumentContextParameter"))
            // Die CII verlangt zum Projekt einen Namen; „Project reference“ ist der Lückenfüller dafür und sagt nichts.
            .Where(e => e.Value != "Project reference" && !IsShown(e.Value, text))
            .Select(e => $"{e.Parent!.Name.LocalName}/{e.Name.LocalName}: {e.Value.Trim()}")
            .ToList();
        Assert.Empty(missing);
    }

    [Fact]
    public void Both_syntaxes_give_the_same_view()
    {
        var ubl = reader.Read(Sample(FullUbl)).View;
        var cii = reader.Read(Sample(FullCii)).View;

        Assert.Equivalent(ubl.PrecedingInvoices, cii.PrecedingInvoices);
        Assert.Equivalent(ubl.Lines, cii.Lines);
        Assert.Equivalent(ubl.AllowanceCharges, cii.AllowanceCharges);
        Assert.Equivalent(ubl.Taxes, cii.Taxes);
        // Die CII-Datei nennt eine Rundung von 0, die UBL-Datei gar keine.
        Assert.Equal(ubl.Totals with { Rounding = 0 }, cii.Totals);
        Assert.Equivalent(ubl.Notes, cii.Notes);
        Assert.Equal(Facts(ubl), Facts(cii));

        static object Facts(InvoiceView v) => (
            (v.Number, v.IssueDate, v.DueDate, v.DeliveryDate, v.PeriodStart, v.PeriodEnd, v.Currency),
            (v.BuyerReference, v.OrderReference, v.SalesOrderReference, v.ContractReference, v.DespatchAdviceReference, v.ReceivingAdviceReference),
            (v.TenderReference, v.BuyerAccountingReference, v.Seller.Name, v.Seller.LegalInformation, v.Buyer.Name, v.Payee?.Name, v.DeliverTo?.Name),
            (v.TaxRepresentative?.Name, v.Payment.MeansCode, v.Payment.PaymentReference, string.Join(",", v.Payment.Accounts)));
    }

    [Theory]
    [InlineData(FullUbl)]
    [InlineData(FullCii)]
    public void Fields_that_decide_about_payment_and_booking_are_read(string file)
    {
        var view = reader.Read(Sample(file)).View;

        Assert.Equal(("PIR1234567890", new DateOnly(2018, 2, 4)), (view.PrecedingInvoices[0].Number, view.PrecedingInvoices[0].IssueDate));
        Assert.Equal("[Payee name]", view.Payee?.Name);
        Assert.Equal("[Seller address line 1]", view.Seller.Street);
        Assert.Equal(["[Seller address line 2]", "[Seller address line 3]"], view.Seller.AdditionalLines);
        Assert.Contains("Geschäftsführer", view.Seller.LegalInformation, StringComparison.Ordinal);
        Assert.Equal(["DE79000000001234567890", "DE16000000002345678901"], view.Payment.Accounts.Select(a => a.Iban));
        Assert.Equal(("GBP", 2048437.50m), (view.Totals.TaxCurrency, view.Totals.TaxTotalInTaxCurrency));
        Assert.Equal((19m, 2048437.50m), (view.Taxes[0].Rate, view.Taxes[0].TaxAmount));
        Assert.Equal("VATEX-EU-132-1A", view.Taxes[1].ExemptionCode);
        Assert.Equal([true, true, false, false], view.Lines[0].AllowanceCharges.Select(c => c.IsCharge));
        Assert.Empty(view.UnreadableValues);
    }

    [Fact]
    public void Nested_sub_lines_keep_their_level_and_none_is_lost()
    {
        var file = Sample("04.03a-INVOICE_ubl.xml");

        var view = reader.Read(file).View;

        Assert.Equal(SecureXml.Load(file).Descendants().Count(e => e.Name.LocalName is "InvoiceLine" or "SubInvoiceLine"), view.Lines.Count);
        Assert.Equal(3, view.Lines.Max(l => l.Level));
        // Nur die obersten Positionen ergeben die Summe – die darunter gliedern sie auf.
        Assert.Equal(view.Totals.LineTotal, view.Lines.Where(l => l.Level == 0).Sum(l => l.NetAmount));
    }

    [Fact]
    public void Claims_of_third_parties_raise_the_amount_due()
    {
        var view = reader.Read(Sample("05.01a-INVOICE_ubl.xml")).View;

        Assert.Equal([19.96m, 10.00m], view.Prepayments.Select(p => p.Amount));
        Assert.All(view.Prepayments, p => Assert.True(p.IsThirdParty));
        Assert.Equal(view.Totals.DuePayable, view.Totals.GrandTotal + view.Prepayments.Sum(p => p.Amount));
    }

    [Fact]
    public void Structured_discount_becomes_readable()
    {
        var view = reader.Read(Sample("01.10a-INVOICE_ubl.xml")).View;

        Assert.Equal([(7, 2m), (14, 1m), (30, 0m)], view.Payment.DiscountTerms.Select(t => (t.Days, t.Percent)));
        Assert.Empty(view.Payment.Terms);
    }

    [Fact]
    public async Task Date_of_a_discount_step_is_not_the_due_date()
    {
        var xml = Encoding.UTF8.GetString(Sample(FullCii));
        xml = PaymentTerms().Replace(xml, """
            <ram:SpecifiedTradePaymentTerms>
              <ram:DueDateDateTime><udt:DateTimeString format="102">20180423</udt:DateTimeString></ram:DueDateDateTime>
              <ram:ApplicableTradePaymentDiscountTerms><ram:CalculationPercent>3</ram:CalculationPercent></ram:ApplicableTradePaymentDiscountTerms>
            </ram:SpecifiedTradePaymentTerms>
            <ram:SpecifiedTradePaymentTerms>
              <ram:DueDateDateTime><udt:DateTimeString format="102">20180513</udt:DateTimeString></ram:DueDateDateTime>
            </ram:SpecifiedTradePaymentTerms>
            """, 1);

        var view = reader.Read(Encoding.UTF8.GetBytes(xml)).View;

        Assert.Equal(new DateOnly(2018, 5, 13), view.DueDate);
        Assert.Equal((3m, new DateOnly(2018, 4, 23)), (view.Payment.DiscountTerms.Single().Percent, view.Payment.DiscountTerms.Single().Until));
        Assert.Contains("3 % bei Zahlung bis 23.04.2018", await RenderAsync(view), StringComparison.Ordinal);
    }

    /// <summary>Hinter dem 31.12.9999 geht der Kalender nicht weiter. Ansehen lässt sich so eine Rechnung trotzdem.</summary>
    [Theory]
    [InlineData(2026, "2 % bei Zahlung innerhalb von 10 Tagen bis 10.01.2027")]
    [InlineData(9999, "2 % bei Zahlung innerhalb von 10 Tagen")]
    public async Task A_discount_period_may_run_past_the_calendar(int year, string expected)
    {
        var view = reader.Read(Sample(FullUbl)).View with
        {
            IssueDate = new DateOnly(year, 12, 31),
            Payment = new PaymentView { DiscountTerms = [new DiscountTermView(10, 2m, null, IsPenalty: false)] },
        };

        Assert.Contains(expected, await RenderAsync(view), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Credit_notes_do_not_ask_for_a_payment()
    {
        var xml = Encoding.UTF8.GetString(Sample(FullUbl)).Replace("<cbc:InvoiceTypeCode>380<", "<cbc:InvoiceTypeCode>381<", StringComparison.Ordinal);

        var text = await RenderAsync(reader.Read(Encoding.UTF8.GetBytes(xml)).View);

        Assert.Contains("Gutschriftbetrag 12.829.687,50 €", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Zu zahlen", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("urn:factur-x.eu:1p0:minimum", true, "ZUGFeRD/Factur-X Minimum (CII)")]
    [InlineData("urn:factur-x.eu:1p0:basicwl", true, "ZUGFeRD/Factur-X Basic WL (CII)")]
    [InlineData("urn:zugferd.de:2p0:minimum", true, "ZUGFeRD/Factur-X Minimum (CII)")]
    [InlineData("urn:cen.eu:en16931:2017#compliant#urn:factur-x.eu:1p0:basic", false, "ZUGFeRD/Factur-X Basic (CII)")]
    [InlineData("urn:cen.eu:en16931:2017", false, "EN 16931 (CII)")]
    public async Task Files_with_key_figures_only_are_named_as_such(string specification, bool isOnlyBookingAid, string label)
    {
        var xml = SpecificationId().Replace(Encoding.UTF8.GetString(Sample(FullCii)), $"$1{specification}$2", 1);

        var view = reader.Read(Encoding.UTF8.GetBytes(xml)).View;

        Assert.Equal((isOnlyBookingAid, label), (view.IsOnlyBookingAid, view.FormatLabel));
        Assert.Equal(isOnlyBookingAid, (await RenderAsync(view)).Contains("gilt in Deutschland nicht als E-Rechnung", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Prices_with_many_decimals_are_not_rounded()
    {
        var xml = Encoding.UTF8.GetString(Sample(FullUbl)).Replace("158125<", "158125.123456<", StringComparison.Ordinal);

        Assert.Contains("158.125,123456 €", await RenderAsync(reader.Read(Encoding.UTF8.GetBytes(xml)).View), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(FullUbl)]
    [InlineData(FullCii)]
    public void Attachments_of_the_invoice_can_be_saved(string file)
    {
        var content = Sample(file);

        var attachments = reader.Read(content).View.Attachments;

        Assert.Equal(["01_15_Anhang_01.pdf", "01_15_Anhang_02.pdf"], attachments.Select(a => a.FileName));
        Assert.All(attachments, attachment =>
        {
            Assert.True(attachment.CanSave);
            var saved = reader.ReadAttachment(content, attachment.Index, EInvoiceReader.MaxFileBytes);
            Assert.Equal((attachment.FileName, "application/pdf", attachment.Size), (saved.FileName, saved.ContentType, saved.Bytes.LongLength));
            Assert.StartsWith("%PDF", Encoding.ASCII.GetString(saved.Bytes), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Unknown_profile_is_still_readable()
    {
        var xml = Encoding.UTF8.GetString(Sample(FullCii)).Replace("xrechnung_3.0", "xrechnung_9.9", StringComparison.Ordinal);

        var view = reader.Read(Encoding.UTF8.GetBytes(xml)).View;

        Assert.Equal(("XRechnung 9.9 (CII)", "1234567"), (view.FormatLabel, view.Number));
    }

    [Fact]
    public async Task Unreadable_and_unknown_values_are_reported_instead_of_dropped()
    {
        var xml = Encoding.UTF8.GetString(Sample(FullUbl))
            .Replace("<cbc:DueDate>2018-04-13</cbc:DueDate>", "<cbc:DueDate>demnächst</cbc:DueDate>", StringComparison.Ordinal)
            .Replace("<cbc:PayableAmount currencyID=\"EUR\">12829687.50</cbc:PayableAmount>", "<cbc:PayableAmount currencyID=\"EUR\">12.829.687,50</cbc:PayableAmount>",
                StringComparison.Ordinal)
            .Replace("<cbc:BuyerReference>", "<cbc:Kostentraeger>4711</cbc:Kostentraeger><cbc:BuyerReference>", StringComparison.Ordinal);

        var view = reader.Read(Encoding.UTF8.GetBytes(xml)).View;

        Assert.Null(view.DueDate);
        Assert.Null(view.Totals.DuePayable);
        Assert.Equal(["demnächst", "12.829.687,50"], view.UnreadableValues.Select(v => v.Value));
        Assert.Equal(("Kostentraeger", "4711"), (view.OtherValues.Single().Label, view.OtherValues.Single().Value));
        var text = await RenderAsync(view);
        Assert.Contains("demnächst", text, StringComparison.Ordinal);
        Assert.Contains("4711", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Zugferd_1_invoices_from_old_archives_are_read()
    {
        const string xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <rsm:CrossIndustryDocument xmlns:rsm="urn:ferd:CrossIndustryDocument:invoice:1p0" xmlns:ram="urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:12" xmlns:udt="urn:un:unece:uncefact:data:standard:UnqualifiedDataType:15">
              <rsm:SpecifiedExchangedDocumentContext>
                <ram:TestIndicator><udt:Indicator>true</udt:Indicator></ram:TestIndicator>
                <ram:GuidelineSpecifiedDocumentContextParameter><ram:ID>urn:ferd:CrossIndustryDocument:invoice:1p0:comfort</ram:ID></ram:GuidelineSpecifiedDocumentContextParameter>
              </rsm:SpecifiedExchangedDocumentContext>
              <rsm:HeaderExchangedDocument>
                <ram:ID>471102</ram:ID><ram:TypeCode>380</ram:TypeCode>
                <ram:IssueDateTime><udt:DateTimeString format="102">20130305</udt:DateTimeString></ram:IssueDateTime>
              </rsm:HeaderExchangedDocument>
              <rsm:SpecifiedSupplyChainTradeTransaction>
                <ram:ApplicableSupplyChainTradeAgreement>
                  <ram:SellerTradeParty><ram:Name>Lieferant GmbH</ram:Name><ram:PostalTradeAddress><ram:LineOne>Lieferantenstraße 20</ram:LineOne></ram:PostalTradeAddress></ram:SellerTradeParty>
                  <ram:BuyerTradeParty><ram:Name>Kunden AG</ram:Name></ram:BuyerTradeParty>
                </ram:ApplicableSupplyChainTradeAgreement>
                <ram:ApplicableSupplyChainTradeSettlement>
                  <ram:InvoiceCurrencyCode>EUR</ram:InvoiceCurrencyCode>
                  <ram:ApplicableTradeTax><ram:CalculatedAmount currencyID="EUR">19.00</ram:CalculatedAmount><ram:TypeCode>VAT</ram:TypeCode><ram:BasisAmount currencyID="EUR">100.00</ram:BasisAmount><ram:CategoryCode>S</ram:CategoryCode><ram:ApplicablePercent>19.00</ram:ApplicablePercent></ram:ApplicableTradeTax>
                  <ram:SpecifiedTradeSettlementMonetarySummation><ram:TaxTotalAmount currencyID="EUR">19.00</ram:TaxTotalAmount><ram:GrandTotalAmount currencyID="EUR">119.00</ram:GrandTotalAmount></ram:SpecifiedTradeSettlementMonetarySummation>
                </ram:ApplicableSupplyChainTradeSettlement>
                <ram:IncludedSupplyChainTradeLineItem>
                  <ram:AssociatedDocumentLineDocument><ram:LineID>1</ram:LineID></ram:AssociatedDocumentLineDocument>
                  <ram:SpecifiedSupplyChainTradeSettlement><ram:SpecifiedTradeSettlementMonetarySummation><ram:LineTotalAmount currencyID="EUR">100.00</ram:LineTotalAmount></ram:SpecifiedTradeSettlementMonetarySummation></ram:SpecifiedSupplyChainTradeSettlement>
                  <ram:SpecifiedTradeProduct><ram:Name>Trennblätter</ram:Name></ram:SpecifiedTradeProduct>
                </ram:IncludedSupplyChainTradeLineItem>
              </rsm:SpecifiedSupplyChainTradeTransaction>
            </rsm:CrossIndustryDocument>
            """;

        var view = reader.Read(Encoding.UTF8.GetBytes(xml)).View;

        Assert.Equal(("ZUGFeRD 1.0", "471102", new DateOnly(2013, 3, 5), "Lieferantenstraße 20"),
            (view.FormatLabel, view.Number, view.IssueDate, view.Seller.Street));
        Assert.Equal((19m, 19m, 119m), (view.Taxes.Single().Rate, view.Totals.TaxTotal, view.Totals.GrandTotal));
        Assert.Equal(("Trennblätter", 100m), (view.Lines.Single().Name, view.Lines.Single().NetAmount));
        Assert.Contains("Testrechnung", view.Notes[0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("rechnung.exe", "application/pdf")]
    [InlineData("aufmass.pdf.js", "application/pdf")]
    [InlineData("tabelle.xlsm", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")]
    [InlineData("seite.html", "text/html")]
    [InlineData("bild.svg", "image/svg+xml")]
    [InlineData("ohne-endung", "application/x-msdownload")]
    public void Attachments_of_unexpected_kinds_are_listed_but_not_handed_out(string fileName, string mimeType)
    {
        var xml = WithAttachment(fileName, mimeType);

        var attachment = reader.Read(xml).View.Attachments[0];

        Assert.Equal((fileName, false), (attachment.FileName, attachment.CanSave));
        Assert.Contains("nicht herausgegeben",
            Assert.Throws<EInvoiceReadException>(() => reader.ReadAttachment(xml, attachment.Index, EInvoiceReader.MaxFileBytes)).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("..\\..\\Autostart\\aufmass.PDF", "application/pdf", "aufmass.pdf")]
    [InlineData("C:/temp/con.csv", "text/csv", "_con.csv")]
    [InlineData("fdp.gpj\u202E.pdf", "application/pdf", "fdp.gpj.pdf")]
    [InlineData("Stundenzettel", "application/pdf", "Stundenzettel.pdf")]
    public void Attachment_names_cannot_leave_the_download_folder_or_hide_their_kind(string fileName, string mimeType, string expected)
    {
        var xml = WithAttachment(fileName, mimeType);

        Assert.Equal(expected, reader.ReadAttachment(xml, 0, EInvoiceReader.MaxFileBytes).FileName);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    [InlineData(int.MaxValue)]
    public void Attachments_that_do_not_exist_give_a_clear_message(int index)
    {
        var error = Assert.Throws<EInvoiceReadException>(() => reader.ReadAttachment(Sample(FullUbl), index, EInvoiceReader.MaxFileBytes));

        Assert.Equal("Diesen Anhang gibt es in der Datei nicht.", error.Message);
    }

    [Fact]
    public void Damaged_attachment_gives_a_clear_message()
    {
        var xml = Encoding.UTF8.GetString(Sample(FullUbl));
        xml = AttachmentContent().Replace(xml, "$1kein Base64!", 1);

        var error = Assert.Throws<EInvoiceReadException>(() => reader.ReadAttachment(Encoding.UTF8.GetBytes(xml), 0, EInvoiceReader.MaxFileBytes));

        Assert.Equal("Der Anhang ist beschädigt und lässt sich nicht öffnen.", error.Message);
    }

    [Theory]
    [InlineData("<Invoice xmlns=\"urn:oasis:names:specification:ubl:schema:xsd:Invoice-2\"/>")]
    [InlineData("<r:CrossIndustryInvoice xmlns:r=\"urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100\"/>")]
    public void Empty_shell_is_no_invoice(string xml) =>
        Assert.Contains("keine lesbare Rechnung", Assert.Throws<EInvoiceReadException>(() => reader.Read(Encoding.UTF8.GetBytes(xml))).Message, StringComparison.Ordinal);

    private static byte[] WithAttachment(string fileName, string mimeType) => Encoding.UTF8.GetBytes(
        Encoding.UTF8.GetString(Sample(FullUbl))
            .Replace("mimeCode=\"application/pdf\" filename=\"01_15_Anhang_01.pdf\"", $"mimeCode=\"{mimeType}\" filename=\"{fileName}\"", StringComparison.Ordinal));

    /// <summary>Der Text der Seite, wie ihn der Leser sieht – ohne Auszeichnung und mit einfachen Leerzeichen.</summary>
    internal static async Task<string> RenderAsync(InvoiceView view)
    {
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<InvoiceViewer>(ParameterView.FromDictionary(new Dictionary<string, object?> { ["View"] = view }))).ToHtmlString());
        return Normalize(WebUtility.HtmlDecode(Tag().Replace(html, " ")));
    }

    private static bool IsShown(string value, string text)
    {
        var german = CultureInfo.GetCultureInfo("de-DE");
        var plain = Normalize(value);
        if (text.Contains(plain, StringComparison.OrdinalIgnoreCase)
            || text.Replace(" ", "", StringComparison.Ordinal).Contains(plain.Replace(" ", "", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (NoteSubject().Match(plain) is { Success: true } note)
        {
            return text.Contains(note.Groups[1].Value.Trim(), StringComparison.Ordinal);
        }

        if (decimal.TryParse(plain, NumberStyles.Number, CultureInfo.InvariantCulture, out var number)
            && new[] { "#,##0.00", "#,##0.####", "0.####" }.Any(format => text.Contains(Math.Abs(number).ToString(format, german), StringComparison.Ordinal)))
        {
            return true;
        }

        return DateOnly.TryParseExact(plain, ["yyyy-MM-dd", "yyyyMMdd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
               && text.Contains(date.ToString("dd.MM.yyyy", german), StringComparison.Ordinal);
    }

    private static string Normalize(string text) => Whitespace().Replace(text.Replace('\u00A0', ' '), " ").Trim();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex("^#[A-Z]{3}#(.*)$")]
    private static partial Regex NoteSubject();

    [GeneratedRegex("(<cbc:EmbeddedDocumentBinaryObject[^>]*>)[^<]*")]
    private static partial Regex AttachmentContent();

    [GeneratedRegex("<ram:SpecifiedTradePaymentTerms>.*?</ram:SpecifiedTradePaymentTerms>", RegexOptions.Singleline)]
    private static partial Regex PaymentTerms();

    [GeneratedRegex("(<ram:GuidelineSpecifiedDocumentContextParameter>\\s*<ram:ID>)[^<]*(<)")]
    private static partial Regex SpecificationId();
}
