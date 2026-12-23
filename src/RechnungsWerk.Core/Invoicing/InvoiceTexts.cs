using RechnungsWerk.Core.Formatting;

namespace RechnungsWerk.Core.Invoicing;

/// <summary>
/// Sätze, die im PDF und in der E-Rechnung gleich lauten. Beide sind dieselbe Rechnung – stünde in einer Fassung etwas
/// anderes, wären es zwei.
/// </summary>
public static class InvoiceTexts
{
    /// <summary>Wortlaut aus § 14 Abs. 4 Satz 1 Nr. 6a UStG, Pflicht ab dem 01.01.2028.</summary>
    public const string CashAccounting = "Versteuerung nach vereinnahmten Entgelten";

    /// <summary>Hinweis nach § 14 Abs. 4 Satz 1 Nr. 9 UStG für Leistungen an einem Grundstück.</summary>
    public const string Retention =
        "Privatpersonen müssen diese Rechnung, einen Zahlungsbeleg oder eine andere beweiskräftige Unterlage zwei Jahre lang aufbewahren " +
        "(§ 14b Abs. 1 Satz 5 UStG).";

    public const string DefaultCreditTerms = "Der Betrag wird mit offenen Rechnungen verrechnet oder erstattet.";

    public static string DefaultPaymentTerms(DateOnly? dueDate) =>
        dueDate is { } due ? $"Zahlbar ohne Abzug bis zum {GermanFormat.Date(due)}." : "Zahlbar sofort ohne Abzug.";

    public static string DefaultDirectDebitTerms(DateOnly? dueDate) =>
        dueDate is { } due ? $"Wir ziehen den Betrag am {GermanFormat.Date(due)} per SEPA-Lastschrift ein." : "Wir ziehen den Betrag per SEPA-Lastschrift ein.";

    /// <summary>Wann geleistet wurde: an einem Tag oder über einen Zeitraum.</summary>
    public static (string Label, string Value) ServiceDate(DateOnly? start, DateOnly? end) =>
        (start == end ? "Leistungsdatum" : "Leistungszeitraum", GermanFormat.Period(start, end));

    /// <summary>
    /// Wann die Leistungen der ganzen Rechnung erbracht wurden. Ist das bei einem Abschlag noch nicht vereinbart, muss die
    /// Rechnung es sagen (UStAE 14.8 Abs. 4 Satz 5).
    /// </summary>
    public static (string Label, string Value) ServiceDate(InvoiceDocument document) => IsServiceDateOpen(document)
        ? ("Leistungsdatum", "noch nicht vereinbart")
        : ServiceDate(document.ServicePeriodStart ?? document.DeliveryDate, document.ServicePeriodEnd ?? document.DeliveryDate);

    // Kleinunternehmer müssen die Zeit nicht nennen (§ 34a UStDV); fehlt sie bei ihnen, sagt das nichts darüber, was vereinbart ist.
    private static bool IsServiceDateOpen(InvoiceDocument document) =>
        document is { Kind: InvoiceKind.Partial, DeliveryDate: null, ServicePeriodStart: null, Seller.IsSmallBusiness: false };

    /// <summary>Alle Hinweise der Rechnung (BT-22): zuerst der eigene, dann die, die sich aus den Angaben ergeben.</summary>
    public static IReadOnlyList<string> Notes(InvoiceDocument document) =>
        string.IsNullOrWhiteSpace(document.Note) ? Statements(document) : [document.Note.Trim(), .. Statements(document)];

    /// <summary>Hinweise, die sich aus den Angaben der Rechnung ergeben.</summary>
    public static IReadOnlyList<string> Statements(InvoiceDocument document)
    {
        var statements = new List<string>();
        if (Correction(document) is { } correction)
        {
            statements.Add(correction);
        }

        if (IsServiceDateOpen(document))
        {
            var (label, value) = ServiceDate(document);
            statements.Add($"{label}: {value}.");
        }

        // Die Norm kennt für Abschläge nur eine Summe. § 14 Abs. 5 UStG verlangt aber Entgelt und Steuer der Teilbeträge; bis
        // Mitte 2030 dürfen sie als Text dabeistehen (BMF vom 15.10.2026, Rn. 3).
        statements.AddRange(document.Prepayments.Select(p => p.CreditTo is { } partial
            ? $"Zuzüglich Gutschrift {p.Number} vom {GermanFormat.Date(p.IssueDate)} zur Abschlagsrechnung {partial}: {Amounts(-p.NetAmount, -p.TaxAmount)}."
            : $"Abzüglich Abschlagsrechnung {p.Number} vom {GermanFormat.Date(p.IssueDate)}: {Amounts(p.NetAmount, p.TaxAmount)}."));

        // Kleinunternehmer weisen aus einem anderen Grund keine Steuer aus.
        if (!document.Seller.IsSmallBusiness)
        {
            statements.AddRange(document.Lines.Select(l => l.VatCategory.MarginStatement()).OfType<string>().Distinct());
        }

        // Wer als Kleinunternehmer keine Steuer berechnet, versteuert auch nicht nach vereinnahmten Entgelten.
        if (document.Seller is { UsesCashAccounting: true, IsSmallBusiness: false })
        {
            statements.Add(CashAccounting);
        }

        if (document.RetentionNotice)
        {
            statements.Add(Retention);
        }

        return statements;

        string Amounts(decimal net, decimal tax) => document.StatesPrepaidVat
            ? $"{GermanFormat.Money(net, document.Currency)} netto, {GermanFormat.Money(tax, document.Currency)} Umsatzsteuer, " +
              $"{GermanFormat.Money(net + tax, document.Currency)} brutto"
            : GermanFormat.Money(net + tax, document.Currency);
    }

    /// <summary>Worauf sich Storno oder Korrektur beziehen: Die Angabe muss eindeutig sein (§ 31 Abs. 5 UStDV).</summary>
    public static string? Correction(InvoiceDocument document) => document switch
    {
        { Kind: InvoiceKind.Cancellation, CorrectedInvoice: { } original } =>
            $"Storno der Rechnung {original.Number} vom {GermanFormat.Date(original.IssueDate)}. Die Rechnung ist damit vollständig aufgehoben.",
        { Kind: InvoiceKind.CreditNote, CorrectedInvoice: { } original } =>
            $"Korrektur der Rechnung {original.Number} vom {GermanFormat.Date(original.IssueDate)}.",
        _ => null,
    };

    /// <summary>Zahlungsbedingungen (BT-20) ohne Skonto; <c>null</c>, wenn nichts mehr zu zahlen ist.</summary>
    public static string? PaymentTerms(InvoiceDocument document, InvoiceCalculation calculation)
    {
        if (document.Kind == InvoiceKind.Cancellation || calculation.DuePayable <= 0m)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(document.PaymentTerms))
        {
            return document.PaymentTerms.Trim();
        }

        return document switch
        {
            { Kind: InvoiceKind.CreditNote } => DefaultCreditTerms,
            { PaymentMethod: PaymentMethod.DirectDebit } => DefaultDirectDebitTerms(document.DueDate),
            _ => DefaultPaymentTerms(document.DueDate),
        };
    }

    /// <summary>Skonto gibt es nur, solange etwas zu zahlen ist.</summary>
    public static IReadOnlyList<CashDiscount> CashDiscounts(InvoiceDocument document, InvoiceCalculation calculation) =>
        document.Kind.IsCorrection() || calculation.DuePayable <= 0m ? [] : document.CashDiscounts.OrderBy(d => d.Days).ToList();

    /// <summary>Rechtliche Angaben eingetragener Firmen (BT-33). Die Registernummer hat in der E-Rechnung ein eigenes Feld.</summary>
    public static string? LegalInformation(SellerInfo seller) => Join("; ", Seat(seller), seller.RegisterCourt, Management(seller));

    /// <summary>Dieselben Angaben für die Fußzeile des PDFs, dort mit Registernummer.</summary>
    public static string? LegalLine(SellerInfo seller) => Join(" · ", Seat(seller), seller.RegisterCourt, seller.RegisterNumber, Management(seller));

    // Der Sitz ist nur bei eingetragenen Firmen eine Angabe für sich; sonst steht er schon in der Anschrift.
    private static string? Seat(SellerInfo seller)
    {
        var seat = string.IsNullOrWhiteSpace(seller.LegalSeat)
            ? string.IsNullOrWhiteSpace(seller.RegisterNumber) ? null : seller.City
            : seller.LegalSeat;
        return seat is null ? null : $"Sitz: {seat.Trim()}";
    }

    // Wer nur Namen einträgt, bekommt die Funktion dazu; „Vorstand: …“ oder „Geschäftsführerin: …“ bleibt, wie es ist.
    private static string? Management(SellerInfo seller) =>
        string.IsNullOrWhiteSpace(seller.Management) || seller.Management.Contains(':') ? seller.Management : $"Geschäftsführung: {seller.Management.Trim()}";

    private static string? Join(string separator, params string?[] parts)
    {
        var filled = parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()).ToList();
        return filled.Count == 0 ? null : string.Join(separator, filled);
    }
}
