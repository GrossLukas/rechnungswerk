namespace RechnungsWerk.Core.Invoicing;

/// <summary>Art des Belegs; sie bestimmt Titel, Typcode (BT-3) und die dazugehörigen Angaben.</summary>
public enum InvoiceKind
{
    Invoice,

    /// <summary>Abschlagsrechnung über einen Teil des Auftrags, bevor er abgeschlossen ist.</summary>
    Partial,

    /// <summary>Schlussrechnung über den ganzen Auftrag; bezahlte Abschläge werden abgezogen.</summary>
    Final,

    /// <summary>Storno: hebt eine gestellte Rechnung vollständig auf. Alle Mengen sind negativ.</summary>
    Cancellation,

    /// <summary>Kaufmännische Gutschrift: korrigiert einen Teil einer gestellten Rechnung. Die Beträge sind positiv.</summary>
    CreditNote,
}

/// <summary>Umsatzsteuerliche Behandlung einer Position (BT-151).</summary>
public enum VatCategory
{
    /// <summary>Steuerpflichtig mit 19 % oder 7 %.</summary>
    Standard,

    /// <summary>Nullsteuersatz für Photovoltaik (§ 12 Abs. 3 UStG) – ein Steuersatz, keine Befreiung.</summary>
    ZeroRated,

    /// <summary>Steuerfrei nach § 4 UStG, auch bei Kleinunternehmern.</summary>
    Exempt,

    /// <summary>Der Leistungsempfänger schuldet die Steuer (§ 13b UStG, Dienstleistungen an Unternehmen in der EU).</summary>
    ReverseCharge,

    /// <summary>Innergemeinschaftliche Lieferung (§ 4 Nr. 1 Buchst. b UStG).</summary>
    IntraCommunity,

    /// <summary>Ausfuhr in ein Drittland (§ 4 Nr. 1 Buchst. a UStG).</summary>
    Export,

    /// <summary>In Deutschland nicht steuerbar, etwa eine Beratung für ein Unternehmen in der Schweiz (§ 3a Abs. 2 UStG).</summary>
    OutOfScope,

    /// <summary>Gebrauchte Gegenstände mit Differenzbesteuerung (§ 25a UStG): Die Steuer steckt im Preis und darf nicht ausgewiesen werden.</summary>
    MarginUsedGoods,

    /// <summary>Kunstgegenstände mit Differenzbesteuerung.</summary>
    MarginArt,

    /// <summary>Sammlungsstücke und Antiquitäten mit Differenzbesteuerung.</summary>
    MarginCollectibles,
}

/// <summary>
/// Wie der Kunde bezahlt. „Bar“ fehlt mit Absicht: Ein Rechnungsprogramm, das Barzahlungen erfassen kann, ist ein
/// Kassensystem und darf ohne technische Sicherheitseinrichtung nicht weitergegeben werden (§ 146a AO).
/// </summary>
public enum PaymentMethod
{
    Transfer,
    DirectDebit,

    /// <summary>Schon bezahlt: per Überweisung, etwa als Vorkasse.</summary>
    TransferReceived,

    /// <summary>Schon bezahlt: mit Karte.</summary>
    Card,

    /// <summary>Schon bezahlt: über einen Online-Dienst wie PayPal.</summary>
    Online,
}

public static class InvoiceKinds
{
    /// <summary>Überschrift des Belegs. „Rechnungskorrektur“ statt „Gutschrift“: So nennt das Umsatzsteuerrecht etwas anderes (§ 14 Abs. 2 UStG).</summary>
    public static string Title(this InvoiceKind kind) => kind switch
    {
        InvoiceKind.Invoice => "Rechnung",
        InvoiceKind.Partial => "Abschlagsrechnung",
        InvoiceKind.Final => "Schlussrechnung",
        InvoiceKind.Cancellation => "Stornorechnung",
        InvoiceKind.CreditNote => "Rechnungskorrektur",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>So heißt der Beleg im Programm – so, wie man über ihn spricht.</summary>
    public static string Label(this InvoiceKind kind) => kind switch
    {
        InvoiceKind.Cancellation => "Storno",
        InvoiceKind.CreditNote => "Gutschrift",
        _ => kind.Title(),
    };

    /// <summary>Typ der Rechnung (BT-3) aus UNTDID 1001, soweit die XRechnung ihn zulässt (BR-DE-17).</summary>
    public static string TypeCode(this InvoiceKind kind) => kind switch
    {
        InvoiceKind.Invoice or InvoiceKind.Final => "380",
        InvoiceKind.Partial => "326",
        InvoiceKind.Cancellation => "384",
        InvoiceKind.CreditNote => "381",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>Storno und Gutschrift ändern eine frühere Rechnung: Sie nennen sie und fordern kein Geld.</summary>
    public static bool IsCorrection(this InvoiceKind kind) => kind is InvoiceKind.Cancellation or InvoiceKind.CreditNote;

    public static string Label(this PaymentMethod method) => method switch
    {
        PaymentMethod.Transfer => "Überweisung",
        PaymentMethod.DirectDebit => "SEPA-Lastschrift",
        PaymentMethod.TransferReceived => "Schon überwiesen",
        PaymentMethod.Card => "Schon mit Karte bezahlt",
        PaymentMethod.Online => "Schon online bezahlt",
        _ => throw new ArgumentOutOfRangeException(nameof(method)),
    };

    public static bool IsAlreadyPaid(this PaymentMethod method) => method is PaymentMethod.TransferReceived or PaymentMethod.Card or PaymentMethod.Online;
}

public static class VatCategories
{
    /// <summary>Code der Steuerkategorie aus UNTDID 5305.</summary>
    public static string Code(this VatCategory category) => category switch
    {
        VatCategory.Standard => "S",
        VatCategory.ZeroRated => "Z",
        VatCategory.Exempt => "E",
        VatCategory.ReverseCharge => "AE",
        VatCategory.IntraCommunity => "K",
        VatCategory.Export => "G",
        VatCategory.OutOfScope => "O",
        VatCategory.MarginUsedGoods or VatCategory.MarginArt or VatCategory.MarginCollectibles => "E",
        _ => throw new ArgumentOutOfRangeException(nameof(category)),
    };

    /// <summary>Die Angabe, die § 14a Abs. 6 UStG bei der Differenzbesteuerung wörtlich vorschreibt; sonst <c>null</c>.</summary>
    public static string? MarginStatement(this VatCategory category) => category switch
    {
        VatCategory.MarginUsedGoods => "Gebrauchtgegenstände/Sonderregelung",
        VatCategory.MarginArt => "Kunstgegenstände/Sonderregelung",
        VatCategory.MarginCollectibles => "Sammlungsstücke und Antiquitäten/Sonderregelung",
        _ => null,
    };

    public static bool IsMarginScheme(this VatCategory category) => category.MarginStatement() is not null;
}
