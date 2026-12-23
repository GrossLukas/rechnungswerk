using System.Text;
using RechnungsWerk.Core.Invoicing;

namespace RechnungsWerk.Tests;

/// <summary>Beispielrechnungen für Tests: eine an eine Behörde mit drei Steuersätzen und eine für jeden Geschäftsvorfall.</summary>
internal static class TestInvoices
{
    public static SellerInfo Seller(bool smallBusiness = false) => new()
    {
        Name = "Muster Software GmbH",
        Street = "Musterstraße 1",
        PostalCode = "10115",
        City = "Berlin",
        VatId = smallBusiness ? null : "DE123456789",
        TaxNumber = "12/345/67890",
        ContactName = "Erika Mustermann",
        Phone = "+49 30 1234567",
        Email = "rechnung@muster.example",
        Iban = "DE02 1203 0000 0000 2020 51",
        Bic = "BYLADEM1001",
        BankName = "Deutsche Kreditbank",
        IsSmallBusiness = smallBusiness,
    };

    public static InvoiceDocument Sample(bool smallBusiness = false) => new()
    {
        Number = "RE-2026-0042",
        IssueDate = new DateOnly(2026, 11, 3),
        DeliveryDate = new DateOnly(2026, 10, 31),
        DueDate = new DateOnly(2026, 11, 17),
        Note = "Vielen Dank für Ihren Auftrag.",
        TaxExemptionReason = "Steuerfrei nach § 4 Nr. 21 UStG",
        Seller = Seller(smallBusiness),
        Buyer = new BuyerInfo
        {
            Name = "Stadt Musterhausen",
            Street = "Rathausplatz 1",
            PostalCode = "20095",
            City = "Hamburg",
            ContactName = "Amt für Digitales",
            Email = "einkauf@musterhausen.example",
            LeitwegId = "04011000-1234512345-06",
            CustomerNumber = "K-0007",
        },
        Lines =
        [
            new InvoiceLineItem { Name = "Beratung Digitalisierung", Description = "Workshop vor Ort", Quantity = 7.5m, UnitCode = "HUR", UnitPrice = 95m, VatRate = 19m },
            new InvoiceLineItem { Name = "Fachbuch E-Rechnung", Quantity = 3m, UnitCode = "C62", UnitPrice = 0.335m, VatRate = 7m },
            new InvoiceLineItem { Name = "Schulung Mitarbeitende", Quantity = 1m, UnitCode = "LS", UnitPrice = 250m, VatCategory = VatCategory.Exempt },
        ],
    };

    /// <summary>Dieselbe Rechnung mit Leistungszeitraum statt Leistungsdatum – ohne Lieferdatum und ohne Lieferanschrift.</summary>
    public static InvoiceDocument WithServicePeriod(bool smallBusiness = false) => Sample(smallBusiness) with
    {
        DeliveryDate = null,
        ServicePeriodStart = new DateOnly(2026, 10, 1),
        ServicePeriodEnd = new DateOnly(2026, 10, 31),
    };

    /// <summary>Kleinste gültige PNG-Datei: ein Bildpunkt.</summary>
    public static readonly byte[] Pixel = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGNg+M8AAAICAQB7CYF4AAAAAElFTkSuQmCC");

    /// <summary>
    /// Ein Beispiel für jeden Geschäftsvorfall, den eine Rechnung abbilden kann. Jedes muss in allen Formaten die amtliche
    /// Prüfung bestehen und mit denselben Beträgen wieder einzulesen sein.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, InvoiceDocument> BusinessCases = CreateBusinessCases();

    private static Dictionary<string, InvoiceDocument> CreateBusinessCases()
    {
        var business = new BuyerInfo
        {
            Name = "Holzbau Beispiel OHG",
            Street = "Sägewerkstraße 12",
            PostalCode = "79098",
            City = "Freiburg",
            Email = "buchhaltung@holzbau.example",
            VatId = "DE987654321",
            CustomerNumber = "K-0100",
        };
        var service = new InvoiceLineItem { Name = "Montage", Quantity = 12.25m, UnitCode = "HUR", UnitPrice = 68.40m, VatRate = 19m };
        var goods = new InvoiceLineItem { Name = "Dachlatte 40 × 60 mm", Description = "Fichte, imprägniert", Quantity = 125m, UnitCode = "MTR", UnitPrice = 1.4955m, VatRate = 19m };
        var plain = Sample() with
        {
            Number = "2026-0815",
            Note = null,
            TaxExemptionReason = null,
            Buyer = business,
            Lines = [service, goods],
        };
        var original = new InvoiceReference("2026-0711", new DateOnly(2026, 9, 1));
        var austria = business with { Name = "Alpenbau GmbH", Street = "Getreidegasse 9", PostalCode = "5020", City = "Salzburg", CountryCode = "AT", VatId = "ATU12345675" };
        var switzerland = business with { Name = "Uhrwerk AG", Street = "Bahnhofstrasse 1", PostalCode = "8001", City = "Zürich", CountryCode = "CH", VatId = null };
        var refund = plain with { Kind = InvoiceKind.CreditNote, CorrectedInvoice = original, DueDate = null, PaymentTerms = null, Lines = [goods with { Quantity = 20m }] };
        var car = new InvoiceLineItem { Name = "Gebrauchtwagen, Erstzulassung 2019", Quantity = 1m, UnitPrice = 8900m, VatCategory = VatCategory.MarginUsedGoods };
        var partial = new Prepayment("2026-0701", new DateOnly(2026, 8, 3), 400m, 76m);
        var october = service with { DiscountPercent = 5m, ServicePeriodStart = new DateOnly(2026, 10, 12), ServicePeriodEnd = new DateOnly(2026, 10, 14) };
        var november = goods with { ServicePeriodStart = new DateOnly(2026, 11, 2), ServicePeriodEnd = new DateOnly(2026, 11, 2) };

        return new Dictionary<string, InvoiceDocument>
        {
            ["Behörde"] = Sample(),
            ["Kleinunternehmer"] = Sample(smallBusiness: true),
            ["Leistungszeitraum"] = WithServicePeriod(),
            ["Leistungszeit je Position"] = plain with
            {
                DeliveryDate = null,
                ServicePeriodStart = october.ServicePeriodStart,
                ServicePeriodEnd = november.ServicePeriodEnd,
                DiscountPercent = 2m,
                Lines = [october, november],
            },
            ["Lieferungen in die EU an mehreren Tagen"] = plain with
            {
                Buyer = austria,
                DeliveryDate = null,
                ServicePeriodStart = october.ServicePeriodStart,
                ServicePeriodEnd = november.ServicePeriodEnd,
                Lines =
                [
                    november with { VatCategory = VatCategory.IntraCommunity },
                    goods with { VatCategory = VatCategory.IntraCommunity, ServicePeriodStart = october.ServicePeriodStart, ServicePeriodEnd = october.ServicePeriodEnd },
                ],
            },
            ["Gutschrift mit Leistungszeit je Position"] = refund with
            {
                DeliveryDate = null,
                ServicePeriodStart = november.ServicePeriodStart,
                ServicePeriodEnd = november.ServicePeriodEnd,
                Lines = [november with { Quantity = 20m, DiscountPercent = 5m }],
            },
            ["Rabatte"] = Sample() with
            {
                DiscountPercent = 3m,
                Lines = Sample().Lines.Select((l, i) => l with { DiscountPercent = i == 1 ? 0m : 12.5m }).ToList(),
            },
            ["Alle Einheiten"] = plain with { Lines = UnitCodes.Common.Select(u => goods with { Name = u.Label, UnitCode = u.Code }).ToList() },
            ["Skonto"] = plain with { CashDiscounts = [new CashDiscount(14, 2m), new CashDiscount(7, 3.5m)], PaymentTerms = "Zahlbar bis 17.11.2026 ohne Abzug." },
            ["Bauleistung § 13b"] = plain with { Lines = [service with { VatCategory = VatCategory.ReverseCharge }, goods with { VatCategory = VatCategory.ReverseCharge }] },
            ["§ 13b ohne USt-IdNr."] = plain with
            {
                Buyer = business with { VatId = null, RegisterNumber = "HRA 700123" },
                Lines = [service with { VatCategory = VatCategory.ReverseCharge }],
            },
            ["Photovoltaik"] = plain with { Lines = [goods with { Name = "Solarmodul 440 W", UnitCode = "C62", VatCategory = VatCategory.ZeroRated }] },
            ["Lieferung in die EU"] = plain with { Buyer = austria, Lines = [goods with { VatCategory = VatCategory.IntraCommunity }] },
            ["Ausfuhr"] = plain with { Buyer = switzerland, Lines = [goods with { VatCategory = VatCategory.Export }] },
            ["Nicht steuerbar"] = plain with { Buyer = switzerland, Lines = [service with { Name = "Beratung", VatCategory = VatCategory.OutOfScope }] },
            ["Gebrauchtware § 25a"] = plain with { Lines = [car] },
            ["Kunst § 25a mit Rabatt"] = plain with
            {
                DiscountPercent = 5m,
                Lines = [car with { Name = "Ölgemälde, 1974", VatCategory = VatCategory.MarginArt }],
            },
            ["Antiquität § 25a mit Aufarbeitung"] = plain with
            {
                Lines = [car with { Name = "Biedermeier-Sekretär", VatCategory = VatCategory.MarginCollectibles }, service with { Name = "Politur" }],
            },
            ["Gutschrift § 25a"] = refund with { Lines = [car with { Name = "Preisnachlass wegen eines Mangels", UnitPrice = 400m }] },
            ["Schlussrechnung § 25a"] = plain with { Kind = InvoiceKind.Final, Lines = [car], Prepayments = [partial with { NetAmount = 2000m, TaxAmount = 0m }] },
            ["Gemischte Steuern"] = plain with
            {
                TaxExemptionReason = "Steuerfrei nach § 4 Nr. 12 UStG",
                DiscountPercent = 2m,
                Lines =
                [
                    service, goods with { VatRate = 7m }, goods with { VatCategory = VatCategory.ZeroRated },
                    goods with { VatCategory = VatCategory.Exempt }, service with { VatCategory = VatCategory.ReverseCharge },
                ],
            },
            ["Abschlag"] = plain with { Kind = InvoiceKind.Partial, DeliveryDate = null, Lines = [service with { Name = "1. Abschlag", Quantity = 1m, UnitCode = "LS", UnitPrice = 400m }] },
            ["Abschlag, schon überwiesen"] = plain with
            {
                Kind = InvoiceKind.Partial,
                DeliveryDate = null,
                DueDate = null,
                PaymentMethod = PaymentMethod.TransferReceived,
                PaidOn = plain.IssueDate.AddDays(-5),
                Lines = [service, goods with { VatRate = 7m }],
            },
            ["Schlussrechnung"] = plain with { Kind = InvoiceKind.Final, Prepayments = [partial] },
            ["Schlussrechnung, Rest mit Karte bezahlt"] = plain with
            {
                Kind = InvoiceKind.Final,
                DueDate = null,
                PaymentMethod = PaymentMethod.Card,
                PaidOn = plain.IssueDate,
                Prepayments = [partial],
            },
            ["Schlussrechnung mit zwei Abschlägen"] = plain with
            {
                Kind = InvoiceKind.Final,
                Prepayments = [partial, partial with { Number = "2026-0744", IssueDate = new DateOnly(2026, 9, 14), NetAmount = 250m, TaxAmount = 47.5m }],
            },
            ["Schlussrechnung nach Gutschrift zum Abschlag"] = plain with
            {
                Kind = InvoiceKind.Final,
                Prepayments = [partial, new Prepayment("2026-0702", new DateOnly(2026, 8, 20), -100m, -19m) { CreditTo = partial.Number }],
            },
            ["Schlussrechnung mit Guthaben"] = plain with { Kind = InvoiceKind.Final, Prepayments = [partial with { NetAmount = 1500m, TaxAmount = 285m }] },
            ["Storno"] = plain with
            {
                Kind = InvoiceKind.Cancellation,
                CorrectedInvoice = original,
                DueDate = null,
                PaymentTerms = null,
                DiscountPercent = 5m,
                Lines = [service with { Quantity = -12.25m, DiscountPercent = 10m }, goods with { Quantity = -125m }],
            },
            ["Storno einer Schlussrechnung"] = plain with
            {
                Kind = InvoiceKind.Cancellation,
                CorrectedInvoice = original,
                DueDate = null,
                Lines = [service with { Quantity = -12.25m }, goods with { Quantity = -125m }],
                Prepayments = [partial with { NetAmount = -400m, TaxAmount = -76m }],
            },
            ["Storno eines Abschlags"] = plain with
            {
                Kind = InvoiceKind.Cancellation,
                CorrectedInvoice = original,
                DeliveryDate = null,
                DueDate = null,
                Lines = [service with { Name = "1. Abschlag", Quantity = -1m, UnitCode = "LS", UnitPrice = 400m }],
            },
            ["Gutschrift zu einem Abschlag"] = refund with { DeliveryDate = null },
            ["Gutschrift"] = refund,
            ["Gutschrift mit allen Angaben"] = refund with
            {
                OrderReference = "B-77",
                ContractReference = "V-2026-3",
                ProjectReference = "Neubau Nord",
                DiscountPercent = 1.5m,
                DeliverTo = new DeliveryAddress { Name = "Baustelle Nord", Street = "Feldweg 3", PostalCode = "79100", City = "Freiburg" },
                Attachments = [new InvoiceAttachment("Aufmaß.csv", "text/csv", Encoding.UTF8.GetBytes("Raum;Fläche\nFlur;12,5\n"), "Aufmaß der Baustelle")],
                Note = "Rücknahme nicht benötigter Ware.",
            },
            ["Lastschrift"] = plain with
            {
                PaymentMethod = PaymentMethod.DirectDebit,
                Seller = Seller() with { CreditorId = "DE98 ZZZ 09999999999" },
                Buyer = business with { Iban = "DE89 3704 0044 0532 0130 00", MandateReference = "MANDAT-2026-17" },
            },
            ["Kartenzahlung"] = plain with { PaymentMethod = PaymentMethod.Card, DueDate = null },
            ["Online bezahlt"] = plain with { PaymentMethod = PaymentMethod.Online, DueDate = null },
            ["Vorkasse"] = plain with { PaymentMethod = PaymentMethod.TransferReceived, PaidOn = plain.IssueDate.AddDays(-9), DueDate = null },
            ["Ohne Bankverbindung"] = plain with { Seller = Seller() with { Iban = null, Bic = null, BankName = null } },
            ["Eingetragene Firma"] = plain with
            {
                Seller = Seller() with
                {
                    LegalSeat = "Potsdam",
                    RegisterCourt = "Amtsgericht Potsdam",
                    RegisterNumber = "HRB 12345 P",
                    Management = "Geschäftsführung: Erika Mustermann, Max Beispiel",
                    UsesCashAccounting = true,
                },
                Buyer = business with { AddressSupplement = "Tor 3", SupplierNumber = "70012345", ContactName = "Frau Beispiel" },
                BuyerReference = "KST 4711",
                OrderReference = "B-2026-118",
                ContractReference = "RV-2025-04",
                ProjectReference = "Dachsanierung Rathaus",
                DeliverTo = new DeliveryAddress { Name = "Baustelle Rathaus", Street = "Rathausgasse 1", PostalCode = "79098", City = "Freiburg" },
                RetentionNotice = true,
                Note = "Vielen Dank für den Auftrag.",
            },
            ["Umlaut-Domain"] = plain with
            {
                Seller = Seller() with { Email = "rechnung@müller-söhne.example" },
                Buyer = business with { Email = "einkauf@straßenbau-köln.example" },
            },
            ["Kleinunternehmer mit Lieferantennummer"] = plain with { Seller = Seller(smallBusiness: true), Buyer = business with { SupplierNumber = "70012345" } },
            ["Anhänge"] = plain with
            {
                Attachments =
                [
                    new InvoiceAttachment("Stundennachweis.pdf", "application/pdf", "%PDF-1.4\n%Platzhalter"u8.ToArray(), "Stundennachweis Oktober"),
                    new InvoiceAttachment("Foto der Baustelle.png", "image/png", Pixel),
                ],
            },
            ["Sonderzeichen"] = plain with
            {
                Note = "Erste Zeile\r\nZweite Zeile\u0007 mit <Tag> & \"Anführung\"\rDritte Zeile 🚀\ud83d Ende",
                PaymentTerms = "Zahlbar #sofort# & ohne Abzug",
                Buyer = business with { Name = "Łódź & Søn \"Ærø\" <GmbH>", Street = "Straße\tmit\nUmbruch 5" },
                Lines = [service with { Name = "Kabel ⌀ 5 mm – „Spezial“ 日本", Description = "Zeile 1\r\nZeile 2 \u200b\u0000" }],
            },
        };
    }
}
