namespace RechnungsWerk.Core.EInvoice;

/// <summary>
/// Lesbare Darstellung einer empfangenen oder erzeugten E-Rechnung, unabhängig von der Syntax. Die Kürzel BT-… und BG-…
/// sind die Feldnummern der EN 16931.
/// </summary>
public sealed record InvoiceView
{
    public required string FormatLabel { get; init; }
    public required string Syntax { get; init; }
    public string? SpecificationId { get; init; }
    public bool FromPdf { get; init; }

    public string? Number { get; init; }
    public string? TypeCode { get; init; }
    public string TypeLabel { get; init; } = "Rechnung";

    /// <summary>Gutschriften nennen den Betrag positiv – ohne eigene Beschriftung sähe er aus wie eine Forderung.</summary>
    public bool IsCreditNote => TypeCode is "81" or "83" or "261" or "262" or "296" or "308" or "381" or "396" or "420" or "458" or "532";

    /// <summary>
    /// Die Profile Minimum und Basic WL enthalten nur Eckdaten ohne Positionen. Sie gelten in Deutschland nicht als
    /// E-Rechnung; maßgeblich ist das PDF.
    /// </summary>
    public bool IsOnlyBookingAid => SpecificationId is { } spec
                                    && (spec.EndsWith(":minimum", StringComparison.OrdinalIgnoreCase) || spec.EndsWith(":basicwl", StringComparison.OrdinalIgnoreCase));
    public DateOnly? IssueDate { get; init; }
    public DateOnly? DueDate { get; init; }
    public DateOnly? DeliveryDate { get; init; }
    public DateOnly? PeriodStart { get; init; }
    public DateOnly? PeriodEnd { get; init; }

    /// <summary>Wann die Umsatzsteuer entsteht (BT-7) – oder die Regel dafür als Code (BT-8).</summary>
    public DateOnly? TaxPointDate { get; init; }
    public string? TaxPointCode { get; init; }

    public string Currency { get; init; } = "EUR";
    public string? BuyerReference { get; init; }
    public bool BuyerReferenceIsLeitwegId { get; init; }

    /// <summary>Die Rechnungen, auf die sich diese bezieht (BG-3) – bei Korrektur und Gutschrift entscheidend.</summary>
    public IReadOnlyList<PrecedingInvoiceView> PrecedingInvoices { get; init; } = [];

    public string? OrderReference { get; init; }
    public string? ContractReference { get; init; }
    public string? ProjectReference { get; init; }
    public string? SalesOrderReference { get; init; }
    public string? ReceivingAdviceReference { get; init; }
    public string? DespatchAdviceReference { get; init; }
    public string? TenderReference { get; init; }
    public string? ObjectReference { get; init; }
    public string? BuyerAccountingReference { get; init; }

    public required PartyView Seller { get; init; }
    public required PartyView Buyer { get; init; }

    /// <summary>Abweichender Zahlungsempfänger (BG-10), etwa bei Factoring: Dann geht das Geld nicht an den Rechnungssteller.</summary>
    public PartyView? Payee { get; init; }
    public PartyView? TaxRepresentative { get; init; }
    public PartyView? DeliverTo { get; init; }

    public IReadOnlyList<LineView> Lines { get; init; } = [];
    public IReadOnlyList<AllowanceChargeView> AllowanceCharges { get; init; } = [];
    public IReadOnlyList<TaxView> Taxes { get; init; } = [];
    public required TotalsView Totals { get; init; }
    public IReadOnlyList<PrepaymentView> Prepayments { get; init; } = [];
    public required PaymentView Payment { get; init; }
    public IReadOnlyList<string> Notes { get; init; } = [];
    public IReadOnlyList<AttachmentView> Attachments { get; init; } = [];

    /// <summary>Angaben, die in der Datei stehen, sich aber nicht als Datum oder Zahl auswerten lassen.</summary>
    public IReadOnlyList<ExtraValueView> UnreadableValues { get; init; } = [];

    /// <summary>Alles, wofür die Ansicht keinen eigenen Platz hat – damit keine Angabe der Rechnung verschwiegen wird.</summary>
    public IReadOnlyList<ExtraValueView> OtherValues { get; init; } = [];

    /// <summary>So viele weitere Angaben stehen nur noch in der Datei.</summary>
    public int OmittedOtherValues { get; init; }
}

public sealed class PartyView
{
    public string? Name { get; init; }

    /// <summary>Handelsname, wenn er vom Firmennamen abweicht (BT-28, BT-45).</summary>
    public string? TradingName { get; init; }
    public string? Street { get; init; }
    public IReadOnlyList<string> AdditionalLines { get; init; } = [];
    public string? PostalCode { get; init; }
    public string? City { get; init; }
    public string? Region { get; init; }
    public string? CountryCode { get; init; }
    public IReadOnlyList<IdentifierView> Identifiers { get; init; } = [];

    /// <summary>Registereintrag oder andere amtliche Kennung (BT-30, BT-47, BT-61).</summary>
    public IdentifierView? LegalRegistration { get; init; }

    /// <summary>Rechtliche Angaben des Rechnungsstellers wie Registergericht und Geschäftsführung (BT-33).</summary>
    public string? LegalInformation { get; init; }
    public IReadOnlyList<string> VatIds { get; init; } = [];
    public IReadOnlyList<string> TaxNumbers { get; init; } = [];
    public string? ContactName { get; init; }
    public string? ContactPhone { get; init; }
    public string? ContactEmail { get; init; }
    public string? ElectronicAddress { get; init; }
    public string? ElectronicAddressLabel { get; init; }
}

/// <summary>Eine Kennung mit der Bezeichnung ihres Verzeichnisses, zum Beispiel GLN.</summary>
public sealed record IdentifierView(string Value, string? SchemeLabel);

public sealed record PrecedingInvoiceView(string? Number, DateOnly? IssueDate);

public sealed class LineView
{
    public string? Id { get; init; }

    /// <summary>0 für eine eigene Position; Unterpositionen (Erweiterung der XRechnung) zählen nicht zusätzlich zur Summe.</summary>
    public int Level { get; init; }
    public required string Name { get; init; }
    public string? Description { get; init; }
    public decimal? Quantity { get; init; }
    public string? UnitCode { get; init; }
    public decimal? UnitPrice { get; init; }

    /// <summary>Der Preis gilt für so viele Einheiten (BT-149), zum Beispiel je 100 Stück.</summary>
    public decimal? PriceBaseQuantity { get; init; }
    public string? PriceBaseUnitCode { get; init; }
    public decimal? GrossUnitPrice { get; init; }
    public decimal? PriceDiscount { get; init; }
    public decimal? NetAmount { get; init; }
    public decimal? VatRate { get; init; }
    public string? TaxCategoryCode { get; init; }
    public string? ExemptionReason { get; init; }
    public DateOnly? PeriodStart { get; init; }
    public DateOnly? PeriodEnd { get; init; }
    public IReadOnlyList<AllowanceChargeView> AllowanceCharges { get; init; } = [];
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>Artikelnummern, Bestellposition, Klassifizierung und Merkmale – Bezeichnung und Wert.</summary>
    public IReadOnlyList<(string Label, string Value)> Details { get; init; } = [];
}

public sealed record AllowanceChargeView(
    bool IsCharge,
    string? Reason,
    decimal? Amount,
    string? TaxCategoryCode = null,
    decimal? VatRate = null,
    decimal? BaseAmount = null,
    decimal? Percent = null);

public sealed record TaxView(
    string? CategoryCode,
    decimal? Rate,
    decimal? TaxableAmount,
    decimal? TaxAmount,
    string? ExemptionReason,
    string? ExemptionCode = null);

/// <param name="LineTotal">Summe der Positionen (BT-106).</param>
/// <param name="AllowanceTotal">Summe der Abschläge (BT-107).</param>
/// <param name="ChargeTotal">Summe der Zuschläge (BT-108).</param>
/// <param name="TaxBasis">Nettobetrag (BT-109).</param>
/// <param name="TaxTotal">Umsatzsteuer in der Rechnungswährung (BT-110).</param>
/// <param name="GrandTotal">Bruttobetrag (BT-112).</param>
/// <param name="Prepaid">Bereits gezahlt (BT-113).</param>
/// <param name="Rounding">Rundung (BT-114).</param>
/// <param name="DuePayable">Zahlbetrag (BT-115).</param>
/// <param name="TaxCurrency">Abweichende Währung für die Umsatzsteuer (BT-6).</param>
/// <param name="TaxTotalInTaxCurrency">Umsatzsteuer in dieser Währung (BT-111).</param>
public sealed record TotalsView(
    decimal? LineTotal,
    decimal? AllowanceTotal,
    decimal? ChargeTotal,
    decimal? TaxBasis,
    decimal? TaxTotal,
    decimal? GrandTotal,
    decimal? Prepaid,
    decimal? Rounding,
    decimal? DuePayable,
    string? TaxCurrency = null,
    decimal? TaxTotalInTaxCurrency = null);

/// <summary>Einzeln ausgewiesene Zahlung.</summary>
/// <param name="Description">Wofür oder woher.</param>
/// <param name="Amount">Betrag.</param>
/// <param name="Date">Tag des Eingangs.</param>
/// <param name="IsThirdParty">Forderung eines Dritten, die auf dieser Rechnung mit eingezogen wird und den Zahlbetrag erhöht
/// (Erweiterung der XRechnung) – sonst eine Vorauszahlung, die schon in „Bereits gezahlt“ steckt.</param>
public sealed record PrepaymentView(string? Description, decimal? Amount, DateOnly? Date, bool IsThirdParty);

public sealed class PaymentView
{
    public IReadOnlyList<PaymentMeansView> Means { get; init; } = [];
    public string? PaymentReference { get; init; }
    public IReadOnlyList<string> Terms { get; init; } = [];
    public IReadOnlyList<DiscountTermView> DiscountTerms { get; init; } = [];
    public string? CreditorId { get; init; }
    public string? MandateReference { get; init; }

    public string? MeansCode => Means.Count > 0 ? Means[0].Code : null;
    public IReadOnlyList<BankAccountView> Accounts => Means.Select(m => m.Account).OfType<BankAccountView>().ToList();
}

/// <summary>Ein Zahlungsweg (BG-16) mit Konto, Karte oder dem Konto, von dem abgebucht wird.</summary>
public sealed record PaymentMeansView(
    string? Code,
    string? Information,
    BankAccountView? Account,
    string? CardNumber,
    string? CardHolder,
    string? DebitedIban);

public sealed record BankAccountView(string? Iban, string? Bic, string? BankName, string? AccountName);

/// <summary>Skonto oder – mit <paramref name="IsPenalty"/> – Verzugszinsen in der strukturierten Form der XRechnung.</summary>
/// <param name="Days">Frist in Tagen ab dem Rechnungsdatum; sonst gilt <paramref name="Until"/>.</param>
/// <param name="Percent">Nachlass oder Zins.</param>
/// <param name="BaseAmount">Betrag, auf den er sich bezieht, wenn nicht die ganze Rechnung gemeint ist.</param>
/// <param name="IsPenalty">Verzugszinsen statt Skonto.</param>
/// <param name="Until">Letzter Tag, wenn die Datei ein Datum statt einer Frist nennt.</param>
public sealed record DiscountTermView(int? Days, decimal Percent, decimal? BaseAmount, bool IsPenalty, DateOnly? Until = null);

public sealed record ExtraValueView(string Label, string Value);

/// <summary>
/// Anhang aus der Rechnung (BG-24) oder zusätzlich im PDF eingebettete Datei. Die Ansicht behält nur die Größe – der
/// Inhalt bliebe sonst für die ganze Sitzung im Speicher; <see cref="EInvoiceReader.ReadAttachment"/> holt ihn bei Bedarf.
/// </summary>
/// <param name="Index">Stelle des Anhangs in der Datei, für <see cref="EInvoiceReader.ReadAttachment"/>.</param>
/// <param name="Id">Kennung des Dokuments (BT-122).</param>
/// <param name="Description">Beschreibung (BT-123).</param>
/// <param name="FileName">Dateiname aus der Rechnung.</param>
/// <param name="MimeType">Dateityp aus der Rechnung.</param>
/// <param name="Size">Größe in Byte; <c>null</c>, wenn der Inhalt nicht in der Datei steckt.</param>
/// <param name="ExternalUri">Verweis auf ein Dokument im Netz (BT-124).</param>
/// <param name="EmbeddedInPdf">Aus dem PDF statt aus dem Rechnungs-XML.</param>
public sealed record AttachmentView(
    int Index,
    string? Id,
    string? Description,
    string? FileName,
    string? MimeType,
    long? Size,
    string? ExternalUri,
    bool EmbeddedInPdf)
{
    /// <summary>Der Inhalt steckt in der Datei und ist von einer Art, die herausgegeben wird.</summary>
    public bool CanSave => Size is > 0 && AttachmentFiles.Describe(FileName ?? Id, MimeType) is not null;
}

/// <summary>Inhalt eines Anhangs mit einem Namen, der sich gefahrlos speichern lässt.</summary>
public sealed record AttachmentContent(string FileName, string ContentType, byte[] Bytes);
