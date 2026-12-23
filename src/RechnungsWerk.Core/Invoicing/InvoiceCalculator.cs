namespace RechnungsWerk.Core.Invoicing;

/// <summary>Eine Position mit ihren Beträgen.</summary>
/// <param name="Position">Laufende Nummer ab 1.</param>
/// <param name="Item">Die Position, wie sie eingegeben wurde.</param>
/// <param name="VatCategory">Steuerliche Behandlung; bei Kleinunternehmern immer steuerfrei.</param>
/// <param name="VatRate">Steuersatz in Prozent, außerhalb des Regelsteuersatzes 0.</param>
/// <param name="AmountBeforeDiscount">Menge × Preis (BT-137).</param>
/// <param name="DiscountAmount">Rabatt auf diese Position (BT-136).</param>
public sealed record CalculatedLine(
    int Position,
    InvoiceLineItem Item,
    VatCategory VatCategory,
    decimal VatRate,
    decimal AmountBeforeDiscount,
    decimal DiscountAmount)
{
    /// <summary>Nettobetrag der Position (BT-131).</summary>
    public decimal NetAmount => AmountBeforeDiscount - DiscountAmount;

    public string TaxCategoryCode => VatCategory.Code();
}

/// <summary>Anteil des Rechnungsrabatts, der auf eine Steuergruppe entfällt (BG-20).</summary>
public sealed record CalculatedDiscount(VatCategory VatCategory, decimal VatRate, decimal BaseAmount, decimal Percent, decimal Amount);

/// <summary>Steueraufschlüsselung (BG-23): eine Zeile je Satz und je Art der Steuerbefreiung.</summary>
public sealed record TaxBreakdownEntry(
    VatCategory VatCategory,
    decimal Rate,
    decimal TaxableAmount,
    decimal TaxAmount,
    string? ExemptionReason,
    string? ExemptionCode)
{
    public string CategoryCode => VatCategory.Code();
}

/// <param name="Lines">Die Positionen.</param>
/// <param name="Discounts">Der Rechnungsrabatt je Steuergruppe.</param>
/// <param name="Taxes">Die Steueraufschlüsselung.</param>
/// <param name="LineTotal">Summe der Positionen (BT-106).</param>
/// <param name="DiscountTotal">Summe des Rechnungsrabatts (BT-107).</param>
/// <param name="NetTotal">Nettobetrag (BT-109).</param>
/// <param name="TaxTotal">Umsatzsteuer (BT-110).</param>
/// <param name="GrandTotal">Bruttobetrag (BT-112).</param>
/// <param name="Prepaid">Was schon bezahlt ist (BT-113): die abgezogenen Abschläge oder alles.</param>
/// <param name="DuePayable">Zahlbetrag (BT-115).</param>
public sealed record InvoiceCalculation(
    IReadOnlyList<CalculatedLine> Lines,
    IReadOnlyList<CalculatedDiscount> Discounts,
    IReadOnlyList<TaxBreakdownEntry> Taxes,
    decimal LineTotal,
    decimal DiscountTotal,
    decimal NetTotal,
    decimal TaxTotal,
    decimal GrandTotal,
    decimal Prepaid,
    decimal DuePayable);

/// <summary>
/// Rechnet Positionen, Rabatte, Steuern und Summen nach EN 16931: Positionsbetrag = Menge × Preis, kaufmännisch auf Cent
/// gerundet, abzüglich Rabatt; Steuer je Satz auf die Summe der Positionen.
/// </summary>
public static class InvoiceCalculator
{
    public const string SmallBusinessExemptionReason = "Gemäß § 19 UStG wird keine Umsatzsteuer berechnet (Kleinunternehmerregelung).";

    public static InvoiceCalculation Calculate(InvoiceDocument document) =>
        Calculate(document.Lines, document.Seller.IsSmallBusiness, document.TaxExemptionReason, document.DiscountPercent,
            document.Prepayments.Sum(p => p.GrossAmount), document.PaymentMethod.IsAlreadyPaid() && !document.Kind.IsCorrection());

    /// <param name="items">Die Positionen.</param>
    /// <param name="isSmallBusiness">Kleinunternehmer: keine Umsatzsteuer, gleich was an der Position steht.</param>
    /// <param name="exemptionReason">Grund für steuerfreie Positionen.</param>
    /// <param name="discountPercent">Rabatt auf alle Positionen.</param>
    /// <param name="prepaid">Summe der Abschlagsrechnungen, die abgezogen werden, brutto.</param>
    /// <param name="isPaid">Die Rechnung ist schon bezahlt; es bleibt nichts offen.</param>
    public static InvoiceCalculation Calculate(IEnumerable<InvoiceLineItem> items, bool isSmallBusiness, string? exemptionReason,
        decimal discountPercent = 0m, decimal prepaid = 0m, bool isPaid = false)
    {
        var lines = items.Select((item, index) => CalculateLine(item, index + 1, isSmallBusiness)).ToList();
        var groups = lines
            .GroupBy(l => (l.VatCategory, l.VatRate))
            .OrderBy(g => g.Key.VatCategory)
            .ThenByDescending(g => g.Key.VatRate)
            .Select(g => (g.Key.VatCategory, g.Key.VatRate, Net: g.Sum(l => l.NetAmount)))
            .ToList();

        var discounts = groups
            .Select(g => new CalculatedDiscount(g.VatCategory, g.VatRate, g.Net, discountPercent, Money.Percent(g.Net, discountPercent)))
            .Where(d => d.Amount != 0m)
            .ToList();

        var taxes = groups
            .Select(g =>
            {
                var taxable = g.Net - discounts.Where(d => d.VatCategory == g.VatCategory && d.VatRate == g.VatRate).Sum(d => d.Amount);
                var (reason, code) = Exemption(g.VatCategory, isSmallBusiness, exemptionReason);
                return new TaxBreakdownEntry(g.VatCategory, g.VatRate, taxable, Money.Percent(taxable, g.VatRate), reason, code);
            })
            .ToList();

        var lineTotal = lines.Sum(l => l.NetAmount);
        var discountTotal = discounts.Sum(d => d.Amount);
        var netTotal = lineTotal - discountTotal;
        var taxTotal = taxes.Sum(t => t.TaxAmount);
        var grandTotal = netTotal + taxTotal;
        // Waren die Abschläge höher als die Rechnung, bleibt auch dann ein Guthaben.
        var settled = isPaid ? Math.Max(grandTotal, prepaid) : prepaid;
        return new InvoiceCalculation(lines, discounts, taxes, lineTotal, discountTotal, netTotal, taxTotal, grandTotal, settled, grandTotal - settled);
    }

    private static CalculatedLine CalculateLine(InvoiceLineItem item, int position, bool isSmallBusiness)
    {
        var category = isSmallBusiness ? VatCategory.Exempt : item.VatCategory;
        var amount = Money.Round(item.Quantity * item.UnitPrice);
        return new CalculatedLine(position, item, category, category == VatCategory.Standard ? item.VatRate : 0m, amount,
            Money.Percent(amount, item.DiscountPercent));
    }

    /// <summary>
    /// Warum keine Steuer dasteht, als Text und Code (BT-120, BT-121). „Steuerschuldnerschaft des Leistungsempfängers“ ist
    /// der Wortlaut, den § 14a Abs. 5 UStG verlangt. Beim Nullsteuersatz verbietet die Norm einen Grund.
    /// </summary>
    private static (string? Reason, string? Code) Exemption(VatCategory category, bool isSmallBusiness, string? exemptionReason) => category switch
    {
        VatCategory.Exempt when isSmallBusiness => (SmallBusinessExemptionReason, null),
        VatCategory.Exempt => (string.IsNullOrWhiteSpace(exemptionReason) ? null : exemptionReason.Trim(), null),
        VatCategory.ReverseCharge => ("Steuerschuldnerschaft des Leistungsempfängers", "VATEX-EU-AE"),
        VatCategory.IntraCommunity => ("Steuerfreie innergemeinschaftliche Lieferung nach § 4 Nr. 1 Buchst. b UStG", "VATEX-EU-IC"),
        VatCategory.Export => ("Steuerfreie Ausfuhrlieferung nach § 4 Nr. 1 Buchst. a UStG", "VATEX-EU-G"),
        VatCategory.OutOfScope => ("In Deutschland nicht steuerbare Leistung", "VATEX-EU-O"),
        VatCategory.MarginUsedGoods => (category.MarginStatement(), "VATEX-EU-F"),
        VatCategory.MarginArt => (category.MarginStatement(), "VATEX-EU-I"),
        VatCategory.MarginCollectibles => (category.MarginStatement(), "VATEX-EU-J"),
        _ => (null, null),
    };
}

public static class Money
{
    /// <summary>Kaufmännische Rundung auf zwei Nachkommastellen (0,005 → 0,01).</summary>
    public static decimal Round(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);

    /// <summary>So viel Prozent eines Betrags, auf Cent gerundet.</summary>
    public static decimal Percent(decimal amount, decimal percent) => Round(amount * percent / 100m);
}
