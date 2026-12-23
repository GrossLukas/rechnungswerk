namespace RechnungsWerk.Core.Invoicing;

/// <summary>Rechnungssteller, so wie er auf der Rechnung erscheint.</summary>
public sealed record SellerInfo
{
    public required string Name { get; init; }
    public required string Street { get; init; }
    public required string PostalCode { get; init; }
    public required string City { get; init; }
    public string CountryCode { get; init; } = "DE";
    public string? VatId { get; init; }
    public string? TaxNumber { get; init; }
    public required string ContactName { get; init; }
    public required string Phone { get; init; }
    public required string Email { get; init; }
    public string? Iban { get; init; }
    public string? Bic { get; init; }
    public string? BankName { get; init; }

    /// <summary>Name, auf den das Konto läuft, wenn er vom Firmennamen abweicht – etwa bei Einzelunternehmen.</summary>
    public string? AccountHolder { get; init; }

    /// <summary>Kleinunternehmer nach § 19 UStG: keine Umsatzsteuer, Steuerkategorie E.</summary>
    public bool IsSmallBusiness { get; init; }

    /// <summary>Sitz der Gesellschaft, wenn er vom Ort der Anschrift abweicht (§ 35a GmbHG, § 37a HGB).</summary>
    public string? LegalSeat { get; init; }

    /// <summary>Registergericht, z. B. „Amtsgericht Charlottenburg“.</summary>
    public string? RegisterCourt { get; init; }

    /// <summary>Registernummer, z. B. „HRB 12345 B“.</summary>
    public string? RegisterNumber { get; init; }

    /// <summary>Geschäftsführung, Vorstand oder Inhaber mit Vor- und Nachnamen.</summary>
    public string? Management { get; init; }

    /// <summary>Gläubiger-Identifikationsnummer für SEPA-Lastschriften.</summary>
    public string? CreditorId { get; init; }

    /// <summary>Versteuerung nach vereinnahmten Entgelten (§ 20 UStG) – ab 2028 eine Pflichtangabe.</summary>
    public bool UsesCashAccounting { get; init; }
}

/// <summary>Rechnungsempfänger.</summary>
public sealed record BuyerInfo
{
    public required string Name { get; init; }

    /// <summary>Zusatz zur Anschrift, z. B. Abteilung oder Gebäude.</summary>
    public string? AddressSupplement { get; init; }

    public required string Street { get; init; }
    public required string PostalCode { get; init; }
    public required string City { get; init; }
    public string CountryCode { get; init; } = "DE";
    public string? ContactName { get; init; }
    public string? Email { get; init; }
    public string? LeitwegId { get; init; }
    public string? VatId { get; init; }

    /// <summary>Registernummer des Kunden; weist ihn bei § 13b UStG aus, wenn er keine USt-IdNr. hat.</summary>
    public string? RegisterNumber { get; init; }

    public string? CustomerNumber { get; init; }

    /// <summary>Nummer, unter der der Kunde den Rechnungssteller führt – Bundesbehörden verlangen sie, wenn sie eine vergeben haben.</summary>
    public string? SupplierNumber { get; init; }

    /// <summary>Konto, von dem bei Lastschrift abgebucht wird.</summary>
    public string? Iban { get; init; }

    public string? MandateReference { get; init; }
}

/// <summary>Abweichende Liefer- oder Baustellenanschrift.</summary>
public sealed record DeliveryAddress
{
    public string? Name { get; init; }
    public required string Street { get; init; }
    public required string PostalCode { get; init; }
    public required string City { get; init; }
    public string CountryCode { get; init; } = "DE";
}

/// <summary>Eine Rechnungsposition mit Nettopreis.</summary>
public sealed record InvoiceLineItem
{
    public required string Name { get; init; }
    public string? Description { get; init; }
    public decimal Quantity { get; init; }

    /// <summary>Einheit nach UN/ECE Recommendation 20, z. B. C62 (Stück) oder HUR (Stunde).</summary>
    public string UnitCode { get; init; } = "C62";

    public decimal UnitPrice { get; init; }

    /// <summary>Rabatt auf diese Position in Prozent.</summary>
    public decimal DiscountPercent { get; init; }

    public VatCategory VatCategory { get; init; } = VatCategory.Standard;

    /// <summary>Umsatzsteuersatz in Prozent (19 oder 7); außerhalb des Regelsteuersatzes ohne Bedeutung.</summary>
    public decimal VatRate { get; init; }

    /// <summary>Erster Tag dieser Leistung (BG-26), wenn nicht alle Positionen zur selben Zeit erbracht wurden.</summary>
    public DateOnly? ServicePeriodStart { get; init; }

    /// <summary>Letzter Tag dieser Leistung; bei einem einzelnen Tag derselbe.</summary>
    public DateOnly? ServicePeriodEnd { get; init; }
}

/// <summary>Skonto: Nachlass bei Zahlung innerhalb einer Frist ab dem Rechnungsdatum.</summary>
public sealed record CashDiscount(int Days, decimal Percent);

/// <summary>Verweis auf eine frühere Rechnung (BG-3), etwa die stornierte.</summary>
public sealed record InvoiceReference(string Number, DateOnly IssueDate);

/// <summary>Was die Schlussrechnung abzieht: eine bezahlte Abschlagsrechnung – oder, mit negativen Beträgen, eine Gutschrift dazu.</summary>
public sealed record Prepayment(string Number, DateOnly IssueDate, decimal NetAmount, decimal TaxAmount)
{
    /// <summary>Bei einer Gutschrift: die Abschlagsrechnung, von der sie etwas zurückgibt.</summary>
    public string? CreditTo { get; init; }

    public decimal GrossAmount => NetAmount + TaxAmount;
}

/// <summary>Beilage zur Rechnung (BG-24), etwa ein Stundennachweis.</summary>
public sealed record InvoiceAttachment(string FileName, string MimeType, byte[] Content, string? Description = null);

/// <summary>Alle Angaben, aus denen XRechnung, ZUGFeRD und das sichtbare PDF entstehen.</summary>
public sealed record InvoiceDocument
{
    public InvoiceKind Kind { get; init; } = InvoiceKind.Invoice;
    public required string Number { get; init; }
    public required DateOnly IssueDate { get; init; }
    public DateOnly? DeliveryDate { get; init; }
    public DateOnly? ServicePeriodStart { get; init; }
    public DateOnly? ServicePeriodEnd { get; init; }
    public DateOnly? DueDate { get; init; }
    public string? PaymentTerms { get; init; }
    public IReadOnlyList<CashDiscount> CashDiscounts { get; init; } = [];
    public PaymentMethod PaymentMethod { get; init; } = PaymentMethod.Transfer;

    /// <summary>Wann der Kunde bezahlt hat, wenn er es schon vor der Rechnung getan hat.</summary>
    public DateOnly? PaidOn { get; init; }

    /// <summary>Käuferreferenz (BT-10), bei Behörden die Leitweg-ID.</summary>
    public string? BuyerReference { get; init; }

    public string? OrderReference { get; init; }
    public string? ContractReference { get; init; }
    public string? ProjectReference { get; init; }
    public string? Note { get; init; }

    /// <summary>Grund für steuerfreie Positionen, z. B. „Steuerfrei nach § 4 Nr. 21 UStG“.</summary>
    public string? TaxExemptionReason { get; init; }

    /// <summary>Hinweis auf die zweijährige Aufbewahrungspflicht von Privatleuten bei Leistungen an einem Grundstück.</summary>
    public bool RetentionNotice { get; init; }

    /// <summary>Rabatt auf alle Positionen in Prozent.</summary>
    public decimal DiscountPercent { get; init; }

    public string Currency { get; init; } = "EUR";

    /// <summary>Die Rechnung, die storniert oder korrigiert wird.</summary>
    public InvoiceReference? CorrectedInvoice { get; init; }

    public IReadOnlyList<Prepayment> Prepayments { get; init; } = [];
    public required SellerInfo Seller { get; init; }
    public required BuyerInfo Buyer { get; init; }
    public DeliveryAddress? DeliverTo { get; init; }
    public required IReadOnlyList<InvoiceLineItem> Lines { get; init; }
    public IReadOnlyList<InvoiceAttachment> Attachments { get; init; } = [];

    /// <summary>Firmenlogo (PNG oder JPEG) für das PDF.</summary>
    public byte[]? Logo { get; init; }

    /// <summary>
    /// Nennt die Rechnung Umsatzsteuer? Kleinunternehmer dürfen das nicht, und bei der Differenzbesteuerung steckt sie im
    /// Preis, ohne dass sie jemand ausweisen darf (§ 14a Abs. 6 UStG).
    /// </summary>
    public bool StatesVat => !Seller.IsSmallBusiness && Lines.Any(l => !l.VatCategory.IsMarginScheme());

    /// <summary>Wurde für einen Abschlag Steuer ausgewiesen, steht sie auch bei seinem Abzug (§ 14 Abs. 5 UStG).</summary>
    public bool StatesPrepaidVat => StatesVat || Prepayments.Any(p => p.TaxAmount != 0m);

    /// <summary>
    /// Wann die Umsatzsteuer entsteht (BT-7), soweit es nicht der Tag der Leistung ist: Bezahlt der Kunde vorher, zählt der Tag
    /// des Geldeingangs. War das schon vor der Rechnung, muss er daraufstehen (§ 14 Abs. 4 Satz 1 Nr. 6 UStG).
    /// </summary>
    public DateOnly? TaxPointDate => PaymentMethod.IsAlreadyPaid() && !Seller.IsSmallBusiness && PaidOn < IssueDate && IsPaidInAdvance ? PaidOn : null;

    // Bei einer Schlussrechnung hat jeder Abschlag seinen eigenen Tag, die Norm lässt aber nur einen zu.
    private bool IsPaidInAdvance => Kind switch
    {
        InvoiceKind.Partial => true,
        InvoiceKind.Invoice => Lines.All(l => (l.ServicePeriodEnd ?? ServicePeriodEnd ?? DeliveryDate) > PaidOn),
        _ => false,
    };

    /// <summary>Käuferreferenz, soweit eine eingetragen ist; die Leitweg-ID geht vor.</summary>
    public string? GivenBuyerReference => FirstFilled(Buyer.LeitwegId, BuyerReference);

    /// <summary>
    /// Käuferreferenz für die XRechnung, die sie immer verlangt (BR-DE-15): ohne eine eigene die Kundennummer, zuletzt die
    /// Rechnungsnummer.
    /// </summary>
    public string RequiredBuyerReference => FirstFilled(GivenBuyerReference, Buyer.CustomerNumber) ?? Number;

    private static string? FirstFilled(params string?[] values) =>
        values.Select(v => v?.Trim()).FirstOrDefault(v => !string.IsNullOrEmpty(v));
}
