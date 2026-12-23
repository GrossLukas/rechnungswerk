using Microsoft.AspNetCore.Identity;
using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Core.Invoicing;
using RechnungsWerk.Core.Mail;

namespace RechnungsWerk.Web.Data;

/// <summary>Was ein Konto darf. Jedes Konto hat genau eine Rolle.</summary>
public enum UserRole
{
    /// <summary>
    /// Nur lesen: Belege ansehen, herunterladen und exportieren – für Prüferinnen und Prüfer. Steht an erster Stelle:
    /// Ein leerer oder unbekannter Wert in der Datenbank gilt damit als die Rolle mit den wenigsten Rechten.
    /// </summary>
    Reader,

    /// <summary>Buchhaltung: archivieren, Angaben pflegen, Rechnungen schreiben.</summary>
    Accountant,

    /// <summary>Administrator: alles, auch Einstellungen, Benutzer und das Löschen nach Fristende.</summary>
    Admin,
}

public sealed class AppUser : IdentityUser
{
    public string DisplayName { get; set; } = "";

    /// <summary>Neue Konten bekommen ihre Rolle ausdrücklich; ohne Angabe gilt die mit den wenigsten Rechten.</summary>
    public UserRole Role { get; set; } = UserRole.Reader;

    /// <summary>Deaktivierte Konten können sich nicht anmelden, bleiben aber im Protokoll nachvollziehbar.</summary>
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// Das Passwort hat ein Administrator vergeben. Bis die Person ein eigenes setzt, kommt sie nur auf die Seite „Konto“ –
    /// sonst könnte der Administrator in ihrem Namen handeln, und das Protokoll belegte nichts mehr.
    /// </summary>
    public bool MustChangePassword { get; set; }
}

/// <summary>Firmenprofil des Rechnungsstellers. Es gibt genau einen Datensatz.</summary>
public sealed class CompanyProfile
{
    public const int SingletonId = 1;

    public int Id { get; set; } = SingletonId;
    public string Name { get; set; } = "";
    public string Street { get; set; } = "";
    public string PostalCode { get; set; } = "";
    public string City { get; set; } = "";
    public string CountryCode { get; set; } = "DE";
    public string? VatId { get; set; }
    public string? TaxNumber { get; set; }
    public string ContactName { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Email { get; set; } = "";
    public string? Iban { get; set; }
    public string? Bic { get; set; }
    public string? BankName { get; set; }

    /// <summary>Name, auf den das Konto läuft, wenn er vom Firmennamen abweicht.</summary>
    public string? AccountHolder { get; set; }

    public bool IsSmallBusiness { get; set; }

    /// <summary>Vorsatz des Nummernkreises; {Jahr} wird durch das Jahr des Rechnungsdatums ersetzt.</summary>
    public string InvoiceNumberPrefix { get; set; } = "RE-{Jahr}-";

    public int NextInvoiceNumber { get; set; } = 1;
    public int DefaultPaymentDays { get; set; } = 14;

    /// <summary>ZUGFeRD kann jeder lesen, auch wer kein Programm für E-Rechnungen hat; Behörden bekommen trotzdem eine XRechnung.</summary>
    public EInvoiceFormat DefaultFormat { get; set; } = EInvoiceFormat.ZugferdPdf;

    /// <summary>Sitz der Gesellschaft, wenn er vom Ort der Anschrift abweicht.</summary>
    public string? LegalSeat { get; set; }

    public string? RegisterCourt { get; set; }
    public string? RegisterNumber { get; set; }

    /// <summary>Geschäftsführung, Vorstand oder Inhaber mit Vor- und Nachnamen.</summary>
    public string? Management { get; set; }

    /// <summary>Gläubiger-Identifikationsnummer für SEPA-Lastschriften.</summary>
    public string? CreditorId { get; set; }

    /// <summary>Versteuerung nach vereinnahmten Entgelten (§ 20 UStG).</summary>
    public bool UsesCashAccounting { get; set; }

    public DateTime UpdatedAt { get; set; }

    public SellerInfo ToSellerInfo() => new()
    {
        Name = Name,
        Street = Street,
        PostalCode = PostalCode,
        City = City,
        CountryCode = CountryCode,
        VatId = Blank(VatId),
        TaxNumber = Blank(TaxNumber),
        ContactName = ContactName,
        Phone = Phone,
        Email = EmailAddresses.Readable(Email),
        Iban = Blank(Iban),
        Bic = Blank(Bic),
        BankName = Blank(BankName),
        AccountHolder = Blank(AccountHolder),
        IsSmallBusiness = IsSmallBusiness,
        LegalSeat = Blank(LegalSeat),
        RegisterCourt = Blank(RegisterCourt),
        RegisterNumber = Blank(RegisterNumber),
        Management = Blank(Management),
        CreditorId = Blank(CreditorId),
        UsesCashAccounting = UsesCashAccounting,
    };

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>Firmenlogo für das PDF. Eigene Tabelle, damit nicht jeder Zugriff auf das Firmenprofil das Bild mitlädt.</summary>
public sealed class CompanyLogo
{
    public int Id { get; set; } = CompanyProfile.SingletonId;
    public byte[] Content { get; set; } = [];
}

public sealed class Customer
{
    public int Id { get; set; }
    public string Name { get; set; } = "";

    /// <summary>Zusatz zur Anschrift, z. B. Abteilung oder Gebäude.</summary>
    public string? AddressSupplement { get; set; }

    public string Street { get; set; } = "";
    public string PostalCode { get; set; } = "";
    public string City { get; set; } = "";
    public string CountryCode { get; set; } = "DE";
    public string? ContactName { get; set; }
    public string? Email { get; set; }

    /// <summary>Leitweg-ID für Rechnungen an Behörden (Käuferreferenz).</summary>
    public string? LeitwegId { get; set; }

    /// <summary>Käuferreferenz, die der Kunde vorgegeben hat (z. B. Kostenstelle).</summary>
    public string? BuyerReference { get; set; }

    public string? VatId { get; set; }

    /// <summary>Registernummer; weist den Kunden bei § 13b UStG aus, wenn er keine USt-IdNr. hat.</summary>
    public string? RegisterNumber { get; set; }

    public string? CustomerNumber { get; set; }

    /// <summary>Nummer, unter der der Kunde uns führt; Bundesbehörden verlangen sie, wenn sie eine vergeben haben.</summary>
    public string? SupplierNumber { get; set; }

    /// <summary>Konto, von dem bei Lastschrift abgebucht wird.</summary>
    public string? Iban { get; set; }

    public string? MandateReference { get; set; }

    /// <summary>Format für diesen Kunden; ohne Angabe gilt das aus dem Firmenprofil.</summary>
    public EInvoiceFormat? PreferredFormat { get; set; }

    public DateTime CreatedAt { get; set; }

    /// <summary>
    /// Das Format, das für diesen Kunden passt. Ohne E-Mail-Adresse und Leitweg-ID gibt es keine XRechnung (sie muss eine
    /// elektronische Adresse nennen), und eine Behörde nimmt kein PDF.
    /// </summary>
    public EInvoiceFormat FormatFor(EInvoiceFormat companyDefault) =>
        PreferredFormat ?? (Blank(LeitwegId), Blank(Email)) switch
        {
            (null, null) => EInvoiceFormat.ZugferdPdf,
            ({ }, _) when companyDefault == EInvoiceFormat.ZugferdPdf => EInvoiceFormat.XRechnungUbl,
            _ => companyDefault,
        };

    public BuyerInfo ToBuyerInfo() => new()
    {
        Name = Name,
        AddressSupplement = Blank(AddressSupplement),
        Street = Street,
        PostalCode = PostalCode,
        City = City,
        CountryCode = CountryCode,
        ContactName = Blank(ContactName),
        Email = EmailAddresses.Readable(Blank(Email)),
        LeitwegId = Blank(LeitwegId),
        VatId = Blank(VatId),
        RegisterNumber = Blank(RegisterNumber),
        CustomerNumber = Blank(CustomerNumber),
        SupplierNumber = Blank(SupplierNumber),
        Iban = Blank(Iban),
        MandateReference = Blank(MandateReference),
    };

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public sealed class Article
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }

    /// <summary>Einheit nach UN/ECE Recommendation 20, z. B. C62 (Stück) oder HUR (Stunde).</summary>
    public string UnitCode { get; set; } = "C62";

    public decimal UnitPrice { get; set; }
    public VatCategory VatCategory { get; set; } = VatCategory.Standard;
    public decimal VatRate { get; set; } = 19m;
    public DateTime CreatedAt { get; set; }
}

public sealed class Invoice
{
    public int Id { get; set; }
    public InvoiceKind Kind { get; set; } = InvoiceKind.Invoice;
    public string Number { get; set; } = "";
    public DateOnly IssueDate { get; set; }
    public DateOnly? DeliveryDate { get; set; }
    public DateOnly? ServicePeriodStart { get; set; }
    public DateOnly? ServicePeriodEnd { get; set; }
    public DateOnly? DueDate { get; set; }

    /// <summary>Eigene Zahlungsbedingungen; ohne Angabe ergibt sich der Satz aus Fälligkeit und Zahlungsart.</summary>
    public string? PaymentTerms { get; set; }

    public PaymentMethod PaymentMethod { get; set; } = PaymentMethod.Transfer;
    public IReadOnlyList<CashDiscount> CashDiscounts { get; set; } = [];
    public string? BuyerReference { get; set; }
    public string? OrderReference { get; set; }
    public string? ContractReference { get; set; }
    public string? ProjectReference { get; set; }
    public string? Note { get; set; }
    public string? TaxExemptionReason { get; set; }

    /// <summary>Hinweis für Privatleute auf die zweijährige Aufbewahrung bei Leistungen an einem Grundstück.</summary>
    public bool RetentionNotice { get; set; }

    /// <summary>Rabatt auf alle Positionen in Prozent.</summary>
    public decimal DiscountPercent { get; set; }

    public string Currency { get; set; } = "EUR";

    /// <summary>Bei Storno und Gutschrift: die Rechnung, um die es geht. Gestellte Rechnungen werden nie gelöscht.</summary>
    public int? CorrectedInvoiceId { get; set; }

    public InvoiceReference? CorrectedInvoice { get; set; }

    /// <summary>Bei einer Schlussrechnung: die Abschlagsrechnungen, die abgezogen werden.</summary>
    public IReadOnlyList<Prepayment> Prepayments { get; set; } = [];

    public DeliveryAddress? DeliverTo { get; set; }

    public int? CustomerId { get; set; }
    public Customer? Customer { get; set; }

    /// <summary>Kundenname zum Zeitpunkt der Rechnung – für Liste und Suche.</summary>
    public string CustomerName { get; set; } = "";

    /// <summary>
    /// Angaben zum Rechnungssteller. Entwürfe folgen dem Firmenprofil; mit dem Stellen werden sie eingefroren
    /// (spätere Profiländerungen ändern gestellte Rechnungen nicht).
    /// </summary>
    public required SellerInfo Seller { get; set; }

    /// <summary>Angaben zum Kunden. Entwürfe folgen auch ihm, bis sie gestellt sind.</summary>
    public required BuyerInfo Buyer { get; set; }

    public decimal NetTotal { get; set; }
    public decimal GrandTotal { get; set; }

    /// <summary>Was der Kunde noch zu zahlen hat: ohne die abgezogenen Abschläge; 0, wenn schon bezahlt ist.</summary>
    public decimal DuePayable { get; set; }

    public EInvoiceFormat PreferredFormat { get; set; } = EInvoiceFormat.XRechnungUbl;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    /// <summary>Wann die Rechnung gestellt wurde. Ab dann ist sie fest; ihre Datei liegt im Archiv.</summary>
    public DateTime? IssuedAt { get; set; }

    public EInvoiceFormat? IssuedFormat { get; set; }

    /// <summary>Bezahlt am: vor der Rechnung, wenn die Zahlungsart das sagt, sonst später von der Buchhaltung vermerkt.</summary>
    public DateOnly? PaidAt { get; set; }

    /// <summary>Zuletzt per E-Mail versendet; leer, wenn die Rechnung auf anderem Weg zum Kunden kam.</summary>
    public DateTime? SentAt { get; set; }
    public string? SentTo { get; set; }
    public DateTime? LastMailAttemptAt { get; set; }
    public string? LastMailError { get; set; }

    /// <summary>Die gestellte Rechnung im Archiv – genau die Bytes, die der Kunde bekommt.</summary>
    public int? ArchiveDocumentId { get; set; }

    public List<InvoiceLine> Lines { get; set; } = [];

    /// <summary>Beilagen. Mit dem Stellen wandert ihr Inhalt in die archivierte Datei; hier bleiben nur die Namen.</summary>
    public List<InvoiceFile> Files { get; set; } = [];

    /// <summary>Gestellte Rechnungen werden nicht mehr verändert; Fehler behebt ein Storno oder eine Gutschrift.</summary>
    public bool IsLocked => IssuedAt is not null;

    /// <summary>Darauf wartet eine Zahlung: gestellt, kein Storno und keine Gutschrift, noch etwas offen.</summary>
    public bool ExpectsPayment => IsLocked && !Kind.IsCorrection() && DuePayable > 0m;

    /// <summary>Das Geld ist da – seit Kurzem oder schon vor der Rechnung.</summary>
    public bool IsPaid => PaidAt is not null || PaymentMethod.IsAlreadyPaid();

    /// <summary>Summen für Liste und Suche aus Positionen und Steuerstatus neu berechnen.</summary>
    public void UpdateTotals()
    {
        var calculation = InvoiceCalculator.Calculate(ToDocument());
        NetTotal = calculation.NetTotal;
        GrandTotal = calculation.GrandTotal;
        DuePayable = calculation.DuePayable;
    }

    /// <summary>Die Rechnung ohne Logo und ohne den Inhalt der Beilagen – die lädt erst, wer die Datei schreibt.</summary>
    public InvoiceDocument ToDocument() => new()
    {
        Kind = Kind,
        Number = Number,
        IssueDate = IssueDate,
        DeliveryDate = DeliveryDate,
        ServicePeriodStart = ServicePeriodStart,
        ServicePeriodEnd = ServicePeriodEnd,
        DueDate = DueDate,
        PaymentTerms = PaymentTerms,
        PaymentMethod = PaymentMethod,
        PaidOn = PaymentMethod.IsAlreadyPaid() ? PaidAt : null,
        CashDiscounts = CashDiscounts,
        BuyerReference = BuyerReference,
        OrderReference = OrderReference,
        ContractReference = ContractReference,
        ProjectReference = ProjectReference,
        Note = Note,
        TaxExemptionReason = TaxExemptionReason,
        RetentionNotice = RetentionNotice,
        DiscountPercent = DiscountPercent,
        Currency = Currency,
        CorrectedInvoice = CorrectedInvoice,
        Prepayments = Prepayments,
        Seller = Seller,
        Buyer = Buyer,
        DeliverTo = DeliverTo,
        Lines = Lines.OrderBy(l => l.Position).Select(l => l.ToItem()).ToList(),
    };
}

public sealed class InvoiceLine
{
    public int Id { get; set; }
    public int InvoiceId { get; set; }
    public int Position { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public decimal Quantity { get; set; }
    public string UnitCode { get; set; } = "C62";
    public decimal UnitPrice { get; set; }

    /// <summary>Rabatt auf diese Position in Prozent.</summary>
    public decimal DiscountPercent { get; set; }

    public VatCategory VatCategory { get; set; } = VatCategory.Standard;
    public decimal VatRate { get; set; }

    /// <summary>Wann diese Leistung erbracht wurde, wenn es nicht für alle Positionen dasselbe ist.</summary>
    public DateOnly? ServicePeriodStart { get; set; }
    public DateOnly? ServicePeriodEnd { get; set; }

    public InvoiceLineItem ToItem() => new()
    {
        Name = Name,
        Description = string.IsNullOrWhiteSpace(Description) ? null : Description.Trim(),
        Quantity = Quantity,
        UnitCode = UnitCode,
        UnitPrice = UnitPrice,
        DiscountPercent = DiscountPercent,
        VatCategory = VatCategory,
        VatRate = VatRate,
        ServicePeriodStart = ServicePeriodStart,
        ServicePeriodEnd = ServicePeriodEnd,
    };
}

/// <summary>Beilage zu einer Rechnung, etwa ein Stundennachweis.</summary>
public sealed class InvoiceFile
{
    public int Id { get; set; }
    public int InvoiceId { get; set; }
    public int Position { get; set; }
    public string FileName { get; set; } = "";
    public string MimeType { get; set; } = "";
    public string? Description { get; set; }
    public long Size { get; set; }

    /// <summary>Leer, sobald die Rechnung gestellt ist: Dann steckt die Beilage in der archivierten Datei.</summary>
    public byte[] Content { get; set; } = [];
}

/// <summary>
/// Zugang für den Mailversand. Es gibt genau einen Datensatz. Er trägt die Angaben beider Wege; es gilt der gewählte. Der
/// Name stammt aus der Zeit, als es nur SMTP gab.
/// </summary>
public sealed class SmtpSettings
{
    public const int SingletonId = 1;

    public int Id { get; set; } = SingletonId;
    public MailTransport Transport { get; set; }
    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;
    public SmtpSecurity Security { get; set; } = SmtpSecurity.StartTls;
    public string? UserName { get; set; }

    /// <summary>Mit DataProtection verschlüsseltes Passwort – niemals im Klartext speichern oder anzeigen.</summary>
    public string? ProtectedPassword { get; set; }

    /// <summary>Verzeichnis-ID (Mandant) in Microsoft Entra.</summary>
    public string? TenantId { get; set; }

    /// <summary>Anwendungs-ID (Client) in Microsoft Entra.</summary>
    public string? ClientId { get; set; }

    /// <summary>Mit DataProtection verschlüsselter Clientschlüssel – niemals im Klartext speichern oder anzeigen.</summary>
    public string? ProtectedClientSecret { get; set; }

    /// <summary>Anmeldename des Postfachs in Microsoft 365, wenn er anders lautet als die Absenderadresse.</summary>
    public string? Mailbox { get; set; }

    public string SenderName { get; set; } = "";
    public string SenderEmail { get; set; } = "";
    public string SubjectTemplate { get; set; } = MailTemplate.DefaultSubject;
    public string BodyTemplate { get; set; } = MailTemplate.DefaultBody;
    public DateTime UpdatedAt { get; set; }
}
