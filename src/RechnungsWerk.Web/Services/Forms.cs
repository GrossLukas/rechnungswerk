using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;
using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Core.Invoicing;
using RechnungsWerk.Core.Mail;
using RechnungsWerk.Core.Validation;
using RechnungsWerk.Web.Data;

namespace RechnungsWerk.Web.Services;

/// <summary>Eine Meldung zu einem Formularfeld; ohne Feld gilt sie für das ganze Formular.</summary>
public sealed record FieldError(string? Field, string Message);

/// <summary>Ergebnis einer Aktion mit verständlichen Fehlermeldungen für die Oberfläche.</summary>
public sealed record ServiceResult(bool Succeeded, IReadOnlyList<FieldError> Problems, int? Id = null)
{
    /// <summary>Hat geklappt, aber etwas daneben nicht – z. B. gestellt, aber nicht amtlich geprüft.</summary>
    public string? Notice { get; init; }

    /// <summary>Prüfbericht, wenn die amtliche Prüfung der Grund für das Scheitern ist.</summary>
    public ValidationReport? Report { get; init; }

    /// <summary>Abgelehnt, weil die Seite einen überholten Stand gezeigt hat. Vor dem nächsten Versuch soll man den neuen sehen.</summary>
    public bool Outdated { get; init; }

    public IReadOnlyList<string> Errors => Problems.Select(p => p.Message).ToList();

    /// <summary>Meldungen ohne Feldbezug, z. B. „Diese Rechnung gibt es nicht mehr“.</summary>
    public IReadOnlyList<string> GeneralErrors => Problems.Where(p => p.Field is null).Select(p => p.Message).ToList();

    public string? ErrorFor(string field) =>
        Problems.Where(p => p.Field == field).Select(p => p.Message).FirstOrDefault();

    /// <summary>
    /// Ohne die Meldungen zu diesem Feld – es wurde inzwischen geändert. Gehört es zu einer Liste („Lines[1].Tax“), ist auch
    /// überholt, was zur Liste im Ganzen dastand.
    /// </summary>
    public ServiceResult Without(string field)
    {
        var list = field.Split('[')[0];
        var rest = Problems.Where(p => p.Field != field && p.Field != list).ToList();
        return rest.Count == Problems.Count ? this : this with { Problems = rest };
    }

    /// <summary>Ohne die Meldungen zu Feldern, auf die das zutrifft – zu sehen sind sie nicht mehr.</summary>
    public ServiceResult Without(Func<string, bool> hidden) => this with { Problems = Problems.Where(p => p.Field is null || !hidden(p.Field)).ToList() };

    public static ServiceResult Ok(int? id = null) => new(true, [], id);

    public static ServiceResult Fail(params string[] errors) => new(false, errors.Select(e => new FieldError(null, e)).ToList());

    public static ServiceResult Fail(IEnumerable<string> errors) => new(false, errors.Select(e => new FieldError(null, e)).ToList());

    public static ServiceResult Fail(IEnumerable<FieldError> problems) => new(false, problems.ToList());

    public static ServiceResult FailAt(string field, string message) => new(false, [new FieldError(field, message)]);
}

/// <summary>
/// Eine E-Mail-Adresse – oder nichts. <see cref="EmailAddressAttribute"/> lehnt auch das geleerte Feld ab (der Browser liefert
/// dafür ""), und eine Adresse ließe sich nie wieder entfernen. Ob eine da sein muss, sagt <see cref="RequiredAttribute"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
internal sealed class MailAddressAttribute() : ValidationAttribute(FormRules.InvalidEmail)
{
    public override bool IsValid(object? value) => value is not string text || string.IsNullOrWhiteSpace(text) || EmailAddresses.IsValid(text.Trim());
}

internal static partial class FormRules
{
    public const string Required = "Bitte fülle „{0}“ aus.";
    public const string TooLong = "„{0}“ darf höchstens {1} Zeichen lang sein.";
    public const string InvalidEmail = "Bitte gib eine gültige E-Mail-Adresse ein.";
    public const string InvalidIban = "Die IBAN ist ungültig. Bitte prüfe sie noch einmal.";
    public const string UnknownCountry = "Bitte wähle ein Land aus der Liste.";
    public const string UnknownTax = "Bitte wähle eine Umsatzsteuer aus der Liste.";
    public const string InvalidPercent = "Gib einen Satz zwischen 0 und 100\u00A0% an (höchstens zwei Nachkommastellen).";

    public const string CheckDate = "Bitte prüfe das Datum.";

    public static bool IsPercent(decimal value) => value is >= 0m and <= 100m && decimal.Round(value, 2) == value;

    /// <summary>Aus „23.12.26“ macht der Browser das Jahr 26; auch ein Zahlendreher wie 2206 fällt hier auf.</summary>
    public static bool IsPlausible(DateOnly date) => date.Year is >= ArchiveDocument.EarliestInvoiceYear and < 2100;

    /// <summary>Eine Rechnung lässt sich vordatieren, etwa zum Jahreswechsel; weiter voraus ist das Jahr vertippt.</summary>
    public static bool IsPlausibleIssueDate(DateOnly date, DateOnly today) => IsPlausible(date) && date.Year <= today.Year + 1;

    public static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>
    /// Ein Ordner, so wie er gemeint war. „Als Pfad kopieren“ im Explorer liefert ihn in Anführungszeichen; <c>"E:\"</c>
    /// kommt auf der Befehlszeile als <c>E:"</c> an, weil der Schrägstrich das Zeichen dahinter schützt; und <c>E:</c>
    /// allein hieße „der Ordner, der auf E: gerade offen ist“.
    /// </summary>
    public static string? CleanFolder(string? value) => Clean(Clean(value)?.Trim('"')) switch
    {
        [>= 'A' and <= 'Z' or >= 'a' and <= 'z', ':'] drive => drive + '\\',
        var folder => folder,
    };

    [GeneratedRegex(@"^[0-9]{2,12}(-[0-9A-Za-z]{1,30})?-[0-9]{2}$")]
    public static partial Regex LeitwegId();
}

public sealed class CompanyForm : IValidatableObject
{
    [Display(Name = "Firmenname"), Required(ErrorMessage = FormRules.Required), StringLength(200, ErrorMessage = FormRules.TooLong)]
    public string Name { get; set; } = "";

    [Display(Name = "Straße und Hausnummer"), Required(ErrorMessage = FormRules.Required), StringLength(200, ErrorMessage = FormRules.TooLong)]
    public string Street { get; set; } = "";

    [Display(Name = "PLZ"), Required(ErrorMessage = FormRules.Required), StringLength(20, ErrorMessage = FormRules.TooLong)]
    public string PostalCode { get; set; } = "";

    [Display(Name = "Ort"), Required(ErrorMessage = FormRules.Required), StringLength(100, ErrorMessage = FormRules.TooLong)]
    public string City { get; set; } = "";

    [Display(Name = "Land"), Required(ErrorMessage = FormRules.Required)]
    public string CountryCode { get; set; } = "DE";

    [Display(Name = "USt-IdNr."), StringLength(30, ErrorMessage = FormRules.TooLong)]
    public string? VatId { get; set; }

    [Display(Name = "Steuernummer"), StringLength(30, ErrorMessage = FormRules.TooLong)]
    public string? TaxNumber { get; set; }

    [Display(Name = "Ansprechperson"), Required(ErrorMessage = FormRules.Required), StringLength(200, ErrorMessage = FormRules.TooLong)]
    public string ContactName { get; set; } = "";

    [Display(Name = "Telefon"), Required(ErrorMessage = FormRules.Required), StringLength(50, ErrorMessage = FormRules.TooLong)]
    public string Phone { get; set; } = "";

    [Display(Name = "E-Mail"), Required(ErrorMessage = FormRules.Required), MailAddress, StringLength(254, ErrorMessage = FormRules.TooLong)]
    public string Email { get; set => field = EmailAddresses.Readable(value); } = "";

    [Display(Name = "IBAN"), StringLength(42, ErrorMessage = FormRules.TooLong)]
    public string? Iban { get; set; }

    [Display(Name = "BIC"), StringLength(11, ErrorMessage = FormRules.TooLong)]
    public string? Bic { get; set; }

    [Display(Name = "Bank"), StringLength(100, ErrorMessage = FormRules.TooLong)]
    public string? BankName { get; set; }

    [Display(Name = "Kontoinhaber"), StringLength(70, ErrorMessage = FormRules.TooLong)]
    public string? AccountHolder { get; set; }

    public bool IsSmallBusiness { get; set; }

    [Display(Name = "Sitz der Gesellschaft"), StringLength(100, ErrorMessage = FormRules.TooLong)]
    public string? LegalSeat { get; set; }

    [Display(Name = "Registergericht"), StringLength(100, ErrorMessage = FormRules.TooLong)]
    public string? RegisterCourt { get; set; }

    [Display(Name = "Registernummer"), StringLength(50, ErrorMessage = FormRules.TooLong)]
    public string? RegisterNumber { get; set; }

    [Display(Name = "Geschäftsführung"), StringLength(300, ErrorMessage = FormRules.TooLong)]
    public string? Management { get; set; }

    [Display(Name = "Gläubiger-ID"), StringLength(42, ErrorMessage = FormRules.TooLong)]
    public string? CreditorId { get; set; }

    public bool UsesCashAccounting { get; set; }

    [Display(Name = "Vorsatz der Rechnungsnummer"), StringLength(30, ErrorMessage = FormRules.TooLong)]
    public string? InvoiceNumberPrefix { get; set; } = "RE-{Jahr}-";

    public const int MaxInvoiceNumber = 99_999_999;

    [Display(Name = "Nächste laufende Nummer"), Range(1, MaxInvoiceNumber, ErrorMessage = "Die laufende Nummer muss zwischen {1} und {2} liegen.")]
    public int NextInvoiceNumber { get; set; } = 1;

    [Display(Name = "Zahlungsziel in Tagen"), Range(0, 365, ErrorMessage = "Das Zahlungsziel muss zwischen {1} und {2} Tagen liegen.")]
    public int DefaultPaymentDays { get; set; } = 14;

    public EInvoiceFormat DefaultFormat { get; set; } = EInvoiceFormat.ZugferdPdf;

    /// <summary>Der gespeicherte Stand, auf dem dieses Formular beruht; leer bei der Einrichtung.</summary>
    public DateTime? LoadedVersion { get; private init; }

    private int? loadedInvoiceNumber;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (FormRules.Clean(VatId) is null && FormRules.Clean(TaxNumber) is null)
        {
            yield return new ValidationResult("Gib deine USt-IdNr. oder deine Steuernummer an – eine davon ist Pflicht.", [nameof(VatId), nameof(TaxNumber)]);
        }

        if (FormRules.Clean(Iban) is { } iban && !Core.Invoicing.Iban.IsValid(iban))
        {
            yield return new ValidationResult(FormRules.InvalidIban, [nameof(Iban)]);
        }

        if (FormRules.Clean(CreditorId) is { } creditorId && !Core.Invoicing.CreditorId.IsValid(creditorId))
        {
            yield return new ValidationResult("Die Gläubiger-ID ist ungültig. Sie sieht so aus: DE98ZZZ09999999999.", [nameof(CreditorId)]);
        }

        // Beides zusammen macht den Eintrag erst auffindbar; das Gesetz verlangt auch beides (§ 35a GmbHG, § 37a HGB).
        if (FormRules.Clean(RegisterNumber) is null != FormRules.Clean(RegisterCourt) is null)
        {
            yield return FormRules.Clean(RegisterNumber) is null
                ? new ValidationResult("Gib zum Registergericht auch die Registernummer an.", [nameof(RegisterNumber)])
                : new ValidationResult("Gib zur Registernummer auch das Registergericht an.", [nameof(RegisterCourt)]);
        }

        // Dieselbe Codeliste wie beim Schreiben der E-Rechnung – sonst ließe sich die Rechnung später nicht erzeugen.
        if (!Countries.IsKnown(CountryCode))
        {
            yield return new ValidationResult(FormRules.UnknownCountry, [nameof(CountryCode)]);
        }
    }

    public static CompanyForm From(CompanyProfile profile) => new()
    {
        Name = profile.Name,
        Street = profile.Street,
        PostalCode = profile.PostalCode,
        City = profile.City,
        CountryCode = profile.CountryCode,
        VatId = profile.VatId,
        TaxNumber = profile.TaxNumber,
        ContactName = profile.ContactName,
        Phone = profile.Phone,
        Email = profile.Email,
        Iban = profile.Iban,
        Bic = profile.Bic,
        BankName = profile.BankName,
        AccountHolder = profile.AccountHolder,
        IsSmallBusiness = profile.IsSmallBusiness,
        LegalSeat = profile.LegalSeat,
        RegisterCourt = profile.RegisterCourt,
        RegisterNumber = profile.RegisterNumber,
        Management = profile.Management,
        CreditorId = profile.CreditorId,
        UsesCashAccounting = profile.UsesCashAccounting,
        InvoiceNumberPrefix = profile.InvoiceNumberPrefix,
        NextInvoiceNumber = profile.NextInvoiceNumber,
        DefaultPaymentDays = profile.DefaultPaymentDays,
        DefaultFormat = profile.DefaultFormat,
        LoadedVersion = profile.UpdatedAt,
        loadedInvoiceNumber = profile.NextInvoiceNumber,
    };

    public void ApplyTo(CompanyProfile profile)
    {
        profile.Name = Name.Trim();
        profile.Street = Street.Trim();
        profile.PostalCode = PostalCode.Trim();
        profile.City = City.Trim();
        profile.CountryCode = CountryCode.Trim().ToUpperInvariant();
        profile.VatId = FormRules.Clean(VatId)?.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();
        profile.TaxNumber = FormRules.Clean(TaxNumber);
        profile.ContactName = ContactName.Trim();
        profile.Phone = Phone.Trim();
        profile.Email = Email.Trim();
        profile.Iban = FormRules.Clean(Iban) is { } iban ? Core.Invoicing.Iban.Normalize(iban) : null;
        profile.Bic = FormRules.Clean(Bic)?.ToUpperInvariant();
        profile.BankName = FormRules.Clean(BankName);
        profile.AccountHolder = FormRules.Clean(AccountHolder);
        profile.IsSmallBusiness = IsSmallBusiness;
        profile.LegalSeat = FormRules.Clean(LegalSeat);
        profile.RegisterCourt = FormRules.Clean(RegisterCourt);
        profile.RegisterNumber = FormRules.Clean(RegisterNumber);
        profile.Management = FormRules.Clean(Management);
        profile.CreditorId = FormRules.Clean(CreditorId) is { } creditorId ? Core.Invoicing.CreditorId.Normalize(creditorId) : null;
        profile.UsesCashAccounting = UsesCashAccounting;
        profile.InvoiceNumberPrefix = InvoiceNumberPrefix?.Trim() ?? "";
        // Jede neue Rechnung zählt weiter. Nur wer die Nummer hier geändert hat, setzt sie neu – sonst drehte ein Fenster,
        // das schon länger offen ist, den Zähler zurück.
        if (NextInvoiceNumber != loadedInvoiceNumber)
        {
            profile.NextInvoiceNumber = NextInvoiceNumber;
        }

        profile.DefaultPaymentDays = DefaultPaymentDays;
        profile.DefaultFormat = DefaultFormat;
    }
}

public sealed record CustomerForm : IValidatableObject
{
    [Display(Name = "Name"), Required(ErrorMessage = FormRules.Required), StringLength(200, ErrorMessage = FormRules.TooLong)]
    public string Name { get; set; } = "";

    [Display(Name = "Adresszusatz"), StringLength(200, ErrorMessage = FormRules.TooLong)]
    public string? AddressSupplement { get; set; }

    [Display(Name = "Straße und Hausnummer"), Required(ErrorMessage = FormRules.Required), StringLength(200, ErrorMessage = FormRules.TooLong)]
    public string Street { get; set; } = "";

    [Display(Name = "PLZ"), Required(ErrorMessage = FormRules.Required), StringLength(20, ErrorMessage = FormRules.TooLong)]
    public string PostalCode { get; set; } = "";

    [Display(Name = "Ort"), Required(ErrorMessage = FormRules.Required), StringLength(100, ErrorMessage = FormRules.TooLong)]
    public string City { get; set; } = "";

    [Display(Name = "Land"), Required(ErrorMessage = FormRules.Required)]
    public string CountryCode { get; set; } = "DE";

    [Display(Name = "Ansprechperson"), StringLength(200, ErrorMessage = FormRules.TooLong)]
    public string? ContactName { get; set; }

    [Display(Name = "E-Mail"), MailAddress, StringLength(254, ErrorMessage = FormRules.TooLong)]
    public string? Email { get; set => field = EmailAddresses.Readable(value); }

    [Display(Name = "Leitweg-ID"), StringLength(46, ErrorMessage = FormRules.TooLong)]
    public string? LeitwegId { get; set; }

    [Display(Name = "Käuferreferenz"), StringLength(100, ErrorMessage = FormRules.TooLong)]
    public string? BuyerReference { get; set; }

    [Display(Name = "USt-IdNr."), StringLength(30, ErrorMessage = FormRules.TooLong)]
    public string? VatId { get; set; }

    [Display(Name = "Registernummer"), StringLength(50, ErrorMessage = FormRules.TooLong)]
    public string? RegisterNumber { get; set; }

    [Display(Name = "Kundennummer"), StringLength(50, ErrorMessage = FormRules.TooLong)]
    public string? CustomerNumber { get; set; }

    [Display(Name = "Lieferantennummer"), StringLength(50, ErrorMessage = FormRules.TooLong)]
    public string? SupplierNumber { get; set; }

    [Display(Name = "IBAN"), StringLength(42, ErrorMessage = FormRules.TooLong)]
    public string? Iban { get; set; }

    [Display(Name = "Mandatsreferenz"), StringLength(35, ErrorMessage = FormRules.TooLong)]
    public string? MandateReference { get; set; }

    /// <summary>Leer: das Format aus dem Firmenprofil.</summary>
    public EInvoiceFormat? PreferredFormat { get; set; }

    /// <summary>Die gespeicherten Angaben, auf denen dieses Formular beruht.</summary>
    public CustomerForm? Loaded { get; private init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        // Ohne beides bleibt ZUGFeRD: Eine XRechnung muss die elektronische Adresse des Empfängers nennen.
        if (PreferredFormat is EInvoiceFormat.XRechnungUbl or EInvoiceFormat.XRechnungCii
            && FormRules.Clean(Email) is null && FormRules.Clean(LeitwegId) is null)
        {
            yield return new ValidationResult("Eine XRechnung braucht eine E-Mail-Adresse oder Leitweg-ID. Trag eine ein, oder wähle ZUGFeRD.",
                [nameof(PreferredFormat)]);
        }

        if (FormRules.Clean(Iban) is { } iban && !Core.Invoicing.Iban.IsValid(iban))
        {
            yield return new ValidationResult(FormRules.InvalidIban, [nameof(Iban)]);
        }

        if (FormRules.Clean(LeitwegId) is { } leitwegId && !FormRules.LeitwegId().IsMatch(leitwegId))
        {
            yield return new ValidationResult("Die Leitweg-ID hat nicht das übliche Format, z. B. 04011000-1234512345-06.", [nameof(LeitwegId)]);
        }

        // Dieselbe Codeliste wie beim Schreiben der E-Rechnung – sonst ließe sich die Rechnung später nicht erzeugen.
        if (!Countries.IsKnown(CountryCode))
        {
            yield return new ValidationResult(FormRules.UnknownCountry, [nameof(CountryCode)]);
        }
    }

    public static CustomerForm From(Customer customer)
    {
        var loaded = Read(customer);
        return loaded with { Loaded = loaded };
    }

    private static CustomerForm Read(Customer customer) => new()
    {
        Name = customer.Name,
        AddressSupplement = customer.AddressSupplement,
        Street = customer.Street,
        PostalCode = customer.PostalCode,
        City = customer.City,
        CountryCode = customer.CountryCode,
        ContactName = customer.ContactName,
        Email = customer.Email,
        LeitwegId = customer.LeitwegId,
        BuyerReference = customer.BuyerReference,
        VatId = customer.VatId,
        RegisterNumber = customer.RegisterNumber,
        CustomerNumber = customer.CustomerNumber,
        SupplierNumber = customer.SupplierNumber,
        Iban = customer.Iban,
        MandateReference = customer.MandateReference,
        PreferredFormat = customer.PreferredFormat,
    };

    public void ApplyTo(Customer customer)
    {
        customer.Name = Name.Trim();
        customer.AddressSupplement = FormRules.Clean(AddressSupplement);
        customer.Street = Street.Trim();
        customer.PostalCode = PostalCode.Trim();
        customer.City = City.Trim();
        customer.CountryCode = CountryCode.Trim().ToUpperInvariant();
        customer.ContactName = FormRules.Clean(ContactName);
        customer.Email = FormRules.Clean(Email);
        customer.LeitwegId = FormRules.Clean(LeitwegId);
        customer.BuyerReference = FormRules.Clean(BuyerReference);
        customer.VatId = FormRules.Clean(VatId)?.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();
        customer.RegisterNumber = FormRules.Clean(RegisterNumber);
        customer.CustomerNumber = FormRules.Clean(CustomerNumber);
        customer.SupplierNumber = FormRules.Clean(SupplierNumber);
        customer.Iban = FormRules.Clean(Iban) is { } iban ? Core.Invoicing.Iban.Normalize(iban) : null;
        customer.MandateReference = FormRules.Clean(MandateReference);
        customer.PreferredFormat = PreferredFormat;
    }
}

public sealed record ArticleForm : IValidatableObject
{
    [Display(Name = "Bezeichnung"), Required(ErrorMessage = FormRules.Required), StringLength(200, ErrorMessage = FormRules.TooLong)]
    public string Name { get; set; } = "";

    [Display(Name = "Beschreibung"), StringLength(1000, ErrorMessage = FormRules.TooLong)]
    public string? Description { get; set; }

    [Display(Name = "Einheit"), Required(ErrorMessage = FormRules.Required)]
    public string UnitCode { get; set; } = "C62";

    [Display(Name = "Nettopreis"), Range(typeof(decimal), "0", "999999999", ErrorMessage = "Der Preis muss zwischen 0 und 999.999.999 liegen.")]
    public decimal UnitPrice { get; set; }

    public TaxChoice Tax { get; set; } = TaxChoice.Full;

    /// <summary>Die gespeicherten Angaben, auf denen dieses Formular beruht.</summary>
    public ArticleForm? Loaded { get; private init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!UnitCodes.IsKnown(UnitCode))
        {
            yield return new ValidationResult("Bitte wähle eine Einheit aus der Liste.", [nameof(UnitCode)]);
        }

        if (!Enum.IsDefined(Tax))
        {
            yield return new ValidationResult(FormRules.UnknownTax, [nameof(Tax)]);
        }

        if (decimal.Round(UnitPrice, 4) != UnitPrice)
        {
            yield return new ValidationResult("Der Preis darf höchstens vier Nachkommastellen haben.", [nameof(UnitPrice)]);
        }
    }

    public static ArticleForm From(Article article)
    {
        var loaded = Read(article);
        return loaded with { Loaded = loaded };
    }

    private static ArticleForm Read(Article article) => new()
    {
        Name = article.Name,
        Description = article.Description,
        UnitCode = article.UnitCode,
        UnitPrice = Decimals.Normalize(article.UnitPrice),
        Tax = TaxChoices.From(article.VatCategory, article.VatRate),
    };

    public void ApplyTo(Article article)
    {
        article.Name = Name.Trim();
        article.Description = FormRules.Clean(Description);
        article.UnitCode = UnitCode.Trim().ToUpperInvariant();
        article.UnitPrice = UnitPrice;
        article.VatCategory = Tax.Category();
        article.VatRate = Tax.Rate();
    }
}

/// <summary>Umsatzsteuer, wie man sie im Formular wählt: ein Satz – oder der Grund, warum keine anfällt.</summary>
public enum TaxChoice
{
    Full,
    Reduced,
    Exempt,
    ZeroRated,
    ReverseCharge,
    IntraCommunity,
    Export,
    OutOfScope,
    MarginUsedGoods,
    MarginArt,
    MarginCollectibles,
}

public static class TaxChoices
{
    public static readonly IReadOnlyList<TaxChoice> All = Enum.GetValues<TaxChoice>();

    // Das Unterscheidende steht vorn: In der schmalen Spalte der Positionen ist nur der Anfang zu sehen.
    public static string Label(this TaxChoice choice) => choice switch
    {
        TaxChoice.Full => "19 %",
        TaxChoice.Reduced => "7 %",
        TaxChoice.Exempt => "Steuerfrei (§ 4 UStG)",
        TaxChoice.ZeroRated => "0 % Photovoltaik (§ 12 Abs. 3 UStG)",
        TaxChoice.ReverseCharge => "§ 13b oder EU-Dienstleistung: Kunde schuldet die Steuer",
        TaxChoice.IntraCommunity => "EU-Lieferung von Waren, steuerfrei",
        TaxChoice.Export => "Ausfuhr von Waren aus der EU, steuerfrei",
        TaxChoice.OutOfScope => "Nicht steuerbar, z. B. Dienstleistung außerhalb der EU",
        TaxChoice.MarginUsedGoods => "§ 25a Gebrauchtes (Differenzbesteuerung)",
        TaxChoice.MarginArt => "§ 25a Kunst (Differenzbesteuerung)",
        TaxChoice.MarginCollectibles => "§ 25a Sammlerstück oder Antiquität (Differenzbesteuerung)",
        _ => throw new ArgumentOutOfRangeException(nameof(choice)),
    };

    public static VatCategory Category(this TaxChoice choice) => choice switch
    {
        TaxChoice.Full or TaxChoice.Reduced => VatCategory.Standard,
        TaxChoice.Exempt => VatCategory.Exempt,
        TaxChoice.ZeroRated => VatCategory.ZeroRated,
        TaxChoice.ReverseCharge => VatCategory.ReverseCharge,
        TaxChoice.IntraCommunity => VatCategory.IntraCommunity,
        TaxChoice.Export => VatCategory.Export,
        TaxChoice.OutOfScope => VatCategory.OutOfScope,
        TaxChoice.MarginUsedGoods => VatCategory.MarginUsedGoods,
        TaxChoice.MarginArt => VatCategory.MarginArt,
        TaxChoice.MarginCollectibles => VatCategory.MarginCollectibles,
        _ => throw new ArgumentOutOfRangeException(nameof(choice)),
    };

    /// <summary>Der eingegebene Preis ist schon der Endpreis; „netto“ wäre falsch.</summary>
    public static bool IsMarginScheme(this TaxChoice choice) => choice.Category().IsMarginScheme();

    public static decimal Rate(this TaxChoice choice) => choice switch
    {
        TaxChoice.Full => 19m,
        TaxChoice.Reduced => 7m,
        _ => 0m,
    };

    public static TaxChoice From(VatCategory category, decimal rate) => category switch
    {
        VatCategory.Standard => rate == 7m ? TaxChoice.Reduced : TaxChoice.Full,
        VatCategory.ZeroRated => TaxChoice.ZeroRated,
        VatCategory.Exempt => TaxChoice.Exempt,
        VatCategory.ReverseCharge => TaxChoice.ReverseCharge,
        VatCategory.IntraCommunity => TaxChoice.IntraCommunity,
        VatCategory.Export => TaxChoice.Export,
        VatCategory.OutOfScope => TaxChoice.OutOfScope,
        VatCategory.MarginUsedGoods => TaxChoice.MarginUsedGoods,
        VatCategory.MarginArt => TaxChoice.MarginArt,
        VatCategory.MarginCollectibles => TaxChoice.MarginCollectibles,
        _ => throw new ArgumentOutOfRangeException(nameof(category)),
    };
}

/// <summary>Wann geleistet wurde: an einem Tag, über einen Zeitraum oder an jeder Position für sich.</summary>
public enum ServiceDateMode
{
    Date,
    Period,
    PerLine,
}

public sealed class InvoiceForm
{
    public const int MaxCashDiscounts = 3;

    public int? Id { get; set; }

    /// <summary>Der gespeicherte Stand des Entwurfs, auf dem dieses Formular beruht.</summary>
    public DateTime? LoadedVersion { get; private init; }

    /// <summary>Rechnung, Abschlags- oder Schlussrechnung; bei einer Gutschrift steht sie von Anfang an fest.</summary>
    public InvoiceKind Kind { get; set; } = InvoiceKind.Invoice;

    /// <summary>Bei einer Gutschrift: die Rechnung, die sie korrigiert.</summary>
    public int? CorrectedInvoiceId { get; set; }

    /// <summary>Bei einer Schlussrechnung: die Abschlagsrechnungen, die abgezogen werden.</summary>
    public List<int> PartialInvoiceIds { get; set; } = [];

    /// <summary>Wann die gewählten Abschläge bezahlt wurden, die noch als offen gelten. Mit dem Speichern gelten sie als bezahlt.</summary>
    public Dictionary<int, DateOnly?> PartialsPaidAt { get; } = [];

    public int? CustomerId { get; set; }
    public DateOnly IssueDate { get; set; }
    public ServiceDateMode ServiceMode { get; set; } = ServiceDateMode.Date;
    public DateOnly? DeliveryDate { get; set; }
    public DateOnly? ServicePeriodStart { get; set; }
    public DateOnly? ServicePeriodEnd { get; set; }
    public DateOnly? DueDate { get; set; }
    public PaymentMethod PaymentMethod { get; set; } = PaymentMethod.Transfer;

    /// <summary>Wann das Geld da war; zählt nur bei einer Zahlungsart, die „schon bezahlt“ heißt.</summary>
    public DateOnly? PaidAt { get; set; }

    public string? PaymentTerms { get; set; }
    public List<CashDiscountForm> CashDiscounts { get; set; } = [];
    public string? BuyerReference { get; set; }
    public string? OrderReference { get; set; }
    public string? ContractReference { get; set; }
    public string? ProjectReference { get; set; }
    public string? Note { get; set; }
    public string? TaxExemptionReason { get; set; }
    public bool RetentionNotice { get; set; }
    public decimal DiscountPercent { get; set; }

    public bool HasDeliveryAddress { get; set; }
    public string? DeliveryName { get; set; }
    public string? DeliveryStreet { get; set; }
    public string? DeliveryPostalCode { get; set; }
    public string? DeliveryCity { get; set; }
    public string DeliveryCountryCode { get; set; } = "DE";

    public List<InvoiceLineForm> Lines { get; set; } = [];
    public List<InvoiceFileForm> Files { get; set; } = [];

    /// <summary>
    /// Nimmt eine Datei als Beilage auf. Zurück kommt eine Meldung, wenn sie nicht beiliegen kann.
    /// </summary>
    public string? AddFile(string fileName, byte[] content)
    {
        if (OutgoingAttachments.Problem(fileName, content) is { } problem)
        {
            return problem;
        }

        if (Files.Count >= OutgoingAttachments.MaxCount)
        {
            return $"Mehr als {OutgoingAttachments.MaxCount} Dateien können nicht beiliegen.";
        }

        if (Files.Sum(f => f.Size) + content.LongLength > OutgoingAttachments.MaxTotalBytes)
        {
            return $"„{fileName}“ passt nicht mehr dazu: Alle Dateien zusammen dürfen höchstens {OutgoingAttachments.MaxTotalBytes / (1024 * 1024)} MB groß sein.";
        }

        var name = OutgoingAttachments.PortableName(fileName, Files.Select(f => f.FileName).ToList());
        var title = Path.GetFileNameWithoutExtension(fileName);
        Files.Add(new InvoiceFileForm
        {
            FileName = name,
            // Umlaute und Leerzeichen, die im Dateinamen nicht stehen dürfen, liest der Empfänger hier.
            Description = title == Path.GetFileNameWithoutExtension(name) ? null : title[..Math.Min(title.Length, 200)],
            MimeType = InvoiceRules.AttachmentTypes[Path.GetExtension(fileName)],
            Size = content.LongLength,
            Content = content,
        });
        return null;
    }

    public IEnumerable<InvoiceLineItem> ToItems(bool smallBusiness) =>
        Lines.Select(l => new InvoiceLineItem
        {
            Name = l.Name.Trim(),
            Description = FormRules.Clean(l.Description),
            Quantity = l.Quantity,
            UnitCode = l.UnitCode,
            UnitPrice = l.UnitPrice,
            DiscountPercent = l.DiscountPercent,
            VatCategory = smallBusiness ? VatCategory.Exempt : l.Tax.Category(),
            VatRate = smallBusiness ? 0m : l.Tax.Rate(),
            ServicePeriodStart = ServiceMode == ServiceDateMode.PerLine ? l.ServicePeriodStart : null,
            ServicePeriodEnd = ServiceMode == ServiceDateMode.PerLine ? l.ServicePeriodEnd ?? l.ServicePeriodStart : null,
        });

    /// <summary>
    /// Neue leere Position. Was für die letzte galt, gilt in aller Regel auch für sie: § 13b etwa oder der Tag der Leistung.
    /// </summary>
    public void AddLine() => Append(new InvoiceLineForm { Tax = Lines.LastOrDefault()?.Tax ?? TaxChoice.Full });

    /// <summary>Position aus einem Artikel. Sie ersetzt die leere, mit der eine neue Rechnung beginnt.</summary>
    public void AddArticle(Article article)
    {
        Append(InvoiceLineForm.FromArticle(article));
        if (Lines is [{ Name: "" or null, UnitPrice: 0m }, _])
        {
            Lines.RemoveAt(0);
        }
    }

    private void Append(InvoiceLineForm line)
    {
        if (ServiceMode == ServiceDateMode.PerLine && Lines.LastOrDefault() is { } last)
        {
            (line.ServicePeriodStart, line.ServicePeriodEnd) = (last.ServicePeriodStart, last.ServicePeriodEnd);
        }

        Lines.Add(line);
    }

    /// <summary>Wechselt, wo die Leistungszeit steht. Positionen ohne eigene beginnen mit der, die bisher für alle galt.</summary>
    public void ChangeServiceMode(ServiceDateMode mode)
    {
        if (mode == ServiceDateMode.PerLine && ServiceMode != mode)
        {
            var (start, end) = ServiceMode == ServiceDateMode.Period ? (ServicePeriodStart, ServicePeriodEnd) : (DeliveryDate, null);
            foreach (var line in Lines.Where(l => l is { ServicePeriodStart: null, ServicePeriodEnd: null }))
            {
                (line.ServicePeriodStart, line.ServicePeriodEnd) = (start, end);
            }
        }

        ServiceMode = mode;
    }

    /// <summary>Geht es bei diesem Feld darum, wann geleistet wurde – für die ganze Rechnung oder eine Position?</summary>
    public static bool IsServiceDate(string field) => field.Split('.')[^1] is nameof(DeliveryDate) or nameof(ServicePeriodStart) or nameof(ServicePeriodEnd);

    /// <summary>Fachliche Prüfung vor dem Speichern; jede Meldung gehört zu einem Feld (Schlüssel wie „Lines[0].Name“).</summary>
    public List<FieldError> Validate(bool smallBusiness)
    {
        var errors = new List<FieldError>();
        // Unter einem Feld steht nur eine Meldung: die erste.
        void Add(string field, string message)
        {
            if (errors.All(e => e.Field != field))
            {
                errors.Add(new FieldError(field, message));
            }
        }

        if (CustomerId is null && Kind != InvoiceKind.CreditNote)
        {
            Add(nameof(CustomerId), "Bitte wähle einen Kunden.");
        }

        var serviceDateIsOptional = ServiceDateIsOptional(smallBusiness);
        ValidateDates(serviceDateIsOptional, Add);
        ValidatePayment(Add);
        ValidateDelivery(Add);

        if (Lines.Count == 0)
        {
            Add(nameof(Lines), "Die Rechnung braucht mindestens eine Position.");
        }

        for (var i = 0; i < Lines.Count; i++)
        {
            Lines[i].Validate($"{nameof(Lines)}[{i}].", smallBusiness, Add);
            if (ServiceMode == ServiceDateMode.PerLine)
            {
                Lines[i].ValidateServiceDate($"{nameof(Lines)}[{i}].", serviceDateIsOptional, Add);
            }
        }

        if (!FormRules.IsPercent(DiscountPercent))
        {
            Add(nameof(DiscountPercent), FormRules.InvalidPercent);
        }

        if (!smallBusiness && Lines.Any(l => l.Tax == TaxChoice.Exempt) && FormRules.Clean(TaxExemptionReason) is null)
        {
            Add(nameof(TaxExemptionReason), "Für steuerfreie Positionen brauchst du einen Befreiungsgrund, z. B. „Steuerfrei nach § 4 Nr. 21 UStG“.");
        }

        if (!smallBusiness && InvoiceRules.MixedTaxes(Lines.Select(l => l.Tax.Category())) is { } mixed)
        {
            Add(nameof(Lines), mixed);
        }

        foreach (var (field, value, max) in new[]
                 {
                     (nameof(Note), Note, 2000),
                     (nameof(PaymentTerms), PaymentTerms, 500),
                     (nameof(BuyerReference), BuyerReference, 100),
                     (nameof(OrderReference), OrderReference, 100),
                     (nameof(ContractReference), ContractReference, 100),
                     (nameof(ProjectReference), ProjectReference, 100),
                     (nameof(TaxExemptionReason), TaxExemptionReason, 300),
                 })
        {
            if (value?.Length > max)
            {
                Add(field, $"Höchstens {max} Zeichen.");
            }
        }

        return errors;
    }

    private void ValidateDates(bool optional, Action<string, string> add)
    {
        foreach (var (field, date, isShown) in new[]
                 {
                     (nameof(IssueDate), IssueDate, true),
                     (nameof(DueDate), DueDate, AsksForPayment),
                     (nameof(PaidAt), PaidAt, IsPaid),
                     (nameof(DeliveryDate), DeliveryDate, ServiceMode == ServiceDateMode.Date),
                     (nameof(ServicePeriodStart), ServicePeriodStart, ServiceMode == ServiceDateMode.Period),
                     (nameof(ServicePeriodEnd), ServicePeriodEnd, ServiceMode == ServiceDateMode.Period),
                 })
        {
            if (isShown && date is { } day && !FormRules.IsPlausible(day))
            {
                add(field, FormRules.CheckDate);
            }
        }

        if (ServiceMode == ServiceDateMode.Date && DeliveryDate is null && !optional)
        {
            add(nameof(DeliveryDate), "Bitte gib das Leistungsdatum an.");
        }

        if (ServiceMode == ServiceDateMode.Period)
        {
            if (ServicePeriodStart is null != ServicePeriodEnd is null || (ServicePeriodStart is null && !optional))
            {
                add(nameof(ServicePeriodStart), "Bitte gib Beginn und Ende der Leistung an.");
            }
            else if (ServicePeriodStart > ServicePeriodEnd)
            {
                add(nameof(ServicePeriodEnd), "Das Ende liegt vor dem Beginn.");
            }
        }

        if (DueDate is { } due && due < IssueDate && AsksForPayment)
        {
            add(nameof(DueDate), "Die Fälligkeit liegt vor dem Rechnungsdatum.");
        }
    }

    private void ValidatePayment(Action<string, string> add)
    {
        if (IsPaid && (PaidAt is null || PaidAt > IssueDate))
        {
            add(nameof(PaidAt), PaidAt is null ? "Bitte gib ein Datum ein." : "Die Zahlung liegt nach dem Rechnungsdatum.");
        }

        if (!AsksForPayment)
        {
            return;
        }

        for (var i = 0; i < CashDiscounts.Count; i++)
        {
            var discount = CashDiscounts[i];
            var prefix = $"{nameof(CashDiscounts)}[{i}].";
            if (discount.Percent is <= 0m or >= 100m || decimal.Round(discount.Percent, 2) != discount.Percent)
            {
                add(prefix + nameof(discount.Percent), "Gib den Skontosatz in Prozent an, z. B. 2.");
            }

            if (discount.Days is < 1 or > 365)
            {
                add(prefix + nameof(discount.Days), "Gib die Frist in Tagen an, z. B. 10.");
            }
            else if (DueDate is { } due && due.DayNumber - IssueDate.DayNumber < discount.Days)
            {
                add(prefix + nameof(discount.Days), "Die Skontofrist endet nach der Fälligkeit.");
            }
            else if (CashDiscounts.Take(i).Any(d => d.Days == discount.Days))
            {
                add(prefix + nameof(discount.Days), "Diese Frist gibt es schon.");
            }
        }
    }

    private void ValidateDelivery(Action<string, string> add)
    {
        if (!HasDeliveryAddress)
        {
            return;
        }

        foreach (var (field, value, max) in new[]
                 {
                     (nameof(DeliveryStreet), DeliveryStreet, 200),
                     (nameof(DeliveryPostalCode), DeliveryPostalCode, 20),
                     (nameof(DeliveryCity), DeliveryCity, 100),
                 })
        {
            if (FormRules.Clean(value) is not { } text)
            {
                add(field, "Bitte ausfüllen.");
            }
            else if (text.Length > max)
            {
                add(field, $"Höchstens {max} Zeichen.");
            }
        }

        if (DeliveryName?.Length > 200)
        {
            add(nameof(DeliveryName), "Höchstens 200 Zeichen.");
        }

        if (!Countries.IsKnown(DeliveryCountryCode))
        {
            add(nameof(DeliveryCountryCode), FormRules.UnknownCountry);
        }
    }

    /// <summary>Die Fälligkeit rückt mit, solange sie noch der Vorschlag aus dem Zahlungsziel ist.</summary>
    public void ChangeIssueDate(DateOnly date, int paymentDays)
    {
        if (DueDate == After(IssueDate))
        {
            DueDate = After(date);
        }

        IssueDate = date;

        // Gerechnet wird schon beim Tippen, auch vom letzten Tag des Kalenders aus.
        DateOnly After(DateOnly day) => DateOnly.FromDayNumber(Math.Min(day.DayNumber + paymentDays, DateOnly.MaxValue.DayNumber));
    }

    /// <summary>Darf offen bleiben, wann geleistet wurde?</summary>
    public bool ServiceDateIsOptional(bool smallBusiness) =>
        !InvoiceRules.NeedsServiceDate(Kind, smallBusiness ? [] : Lines.Select(l => l.Tax.Category()));

    /// <summary>Fälligkeit und Skonto gibt es nur, wenn der Kunde noch zahlen muss.</summary>
    public bool AsksForPayment => !Kind.IsCorrection() && !PaymentMethod.IsAlreadyPaid();

    /// <summary>Der Kunde hat schon bezahlt; die Rechnung sagt, wann.</summary>
    public bool IsPaid => !Kind.IsCorrection() && PaymentMethod.IsAlreadyPaid();

    public DeliveryAddress? DeliverTo => HasDeliveryAddress
        ? new DeliveryAddress
        {
            Name = FormRules.Clean(DeliveryName),
            Street = FormRules.Clean(DeliveryStreet) ?? "",
            PostalCode = FormRules.Clean(DeliveryPostalCode) ?? "",
            City = FormRules.Clean(DeliveryCity) ?? "",
            CountryCode = DeliveryCountryCode.Trim().ToUpperInvariant(),
        }
        : null;

    public static InvoiceForm From(Invoice invoice) => new()
    {
        Id = invoice.Id,
        LoadedVersion = invoice.UpdatedAt,
        Kind = invoice.Kind,
        CorrectedInvoiceId = invoice.CorrectedInvoiceId,
        CustomerId = invoice.CustomerId,
        IssueDate = invoice.IssueDate,
        ServiceMode = invoice.Lines.Any(l => l.ServicePeriodStart is not null) ? ServiceDateMode.PerLine
            : invoice.ServicePeriodStart is not null ? ServiceDateMode.Period
            : ServiceDateMode.Date,
        DeliveryDate = invoice.DeliveryDate,
        ServicePeriodStart = invoice.ServicePeriodStart,
        ServicePeriodEnd = invoice.ServicePeriodEnd,
        DueDate = invoice.DueDate,
        PaymentMethod = invoice.PaymentMethod,
        PaidAt = invoice.PaidAt ?? invoice.IssueDate,
        // Bis Version 1.1 stand auch der Vorschlag in der Datenbank; er ist keine eigene Eingabe.
        PaymentTerms = invoice.PaymentTerms == InvoiceTexts.DefaultPaymentTerms(invoice.DueDate) ? null : invoice.PaymentTerms,
        CashDiscounts = invoice.CashDiscounts.Select(d => new CashDiscountForm { Days = d.Days, Percent = Decimals.Normalize(d.Percent) }).ToList(),
        BuyerReference = invoice.BuyerReference,
        OrderReference = invoice.OrderReference,
        ContractReference = invoice.ContractReference,
        ProjectReference = invoice.ProjectReference,
        Note = invoice.Note,
        TaxExemptionReason = invoice.TaxExemptionReason,
        RetentionNotice = invoice.RetentionNotice,
        DiscountPercent = Decimals.Normalize(invoice.DiscountPercent),
        HasDeliveryAddress = invoice.DeliverTo is not null,
        DeliveryName = invoice.DeliverTo?.Name,
        DeliveryStreet = invoice.DeliverTo?.Street,
        DeliveryPostalCode = invoice.DeliverTo?.PostalCode,
        DeliveryCity = invoice.DeliverTo?.City,
        DeliveryCountryCode = invoice.DeliverTo?.CountryCode ?? "DE",
        Lines = invoice.Lines.OrderBy(l => l.Position).Select(l => new InvoiceLineForm
        {
            Name = l.Name,
            Description = l.Description,
            Quantity = Decimals.Normalize(l.Quantity),
            UnitCode = l.UnitCode,
            UnitPrice = Decimals.Normalize(l.UnitPrice),
            DiscountPercent = Decimals.Normalize(l.DiscountPercent),
            Tax = TaxChoices.From(l.VatCategory, l.VatRate),
            ServicePeriodStart = l.ServicePeriodStart,
            ServicePeriodEnd = l.ServicePeriodEnd == l.ServicePeriodStart ? null : l.ServicePeriodEnd,
        }).ToList(),
    };
}

/// <summary>Beilage im Formular. Der Inhalt fehlt bei Dateien, die schon gespeichert sind.</summary>
public sealed class InvoiceFileForm
{
    public int? Id { get; set; }
    public string FileName { get; set; } = "";
    public string MimeType { get; set; } = "";
    public string? Description { get; set; }
    public long Size { get; set; }
    public byte[]? Content { get; set; }
}

public sealed class CashDiscountForm
{
    public int Days { get; set; } = 10;
    public decimal Percent { get; set; } = 2m;
}

public sealed class InvoiceLineForm
{
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public decimal Quantity { get; set; } = 1m;
    public string UnitCode { get; set; } = "C62";
    public decimal UnitPrice { get; set; }
    public decimal DiscountPercent { get; set; }
    public TaxChoice Tax { get; set; } = TaxChoice.Full;

    /// <summary>Erster Tag der Leistung; zählt nur, wenn die Rechnung ihre Zeiten je Position nennt.</summary>
    public DateOnly? ServicePeriodStart { get; set; }

    /// <summary>Letzter Tag; leer, wenn sie an einem Tag erbracht wurde.</summary>
    public DateOnly? ServicePeriodEnd { get; set; }

    internal void Validate(string prefix, bool smallBusiness, Action<string, string> add)
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            add(prefix + nameof(Name), "Bitte gib eine Bezeichnung ein.");
        }
        else if (Name.Trim().Length > 200)
        {
            add(prefix + nameof(Name), "Die Bezeichnung darf höchstens 200 Zeichen lang sein.");
        }

        if (Description?.Length > 4000)
        {
            add(prefix + nameof(Description), "Höchstens 4000 Zeichen.");
        }

        // Eine negative Menge ist ein Abzug, etwa für eine Rückgabe; der Gesamtbetrag darf nur nicht negativ werden.
        if (Quantity is 0m or > 1_000_000_000m or < -1_000_000_000m || decimal.Round(Quantity, 4) != Quantity)
        {
            add(prefix + nameof(Quantity), "Die Menge darf nicht 0 sein (höchstens vier Nachkommastellen).");
        }

        if (UnitPrice is < 0m or > 999_999_999m || decimal.Round(UnitPrice, 4) != UnitPrice)
        {
            add(prefix + nameof(UnitPrice), "Der Preis darf nicht negativ sein (höchstens vier Nachkommastellen).");
        }

        if (!UnitCodes.IsKnown(UnitCode))
        {
            add(prefix + nameof(UnitCode), "Bitte wähle eine Einheit aus der Liste.");
        }

        if (!FormRules.IsPercent(DiscountPercent))
        {
            add(prefix + nameof(DiscountPercent), FormRules.InvalidPercent);
        }

        if (!smallBusiness && !Enum.IsDefined(Tax))
        {
            add(prefix + nameof(Tax), FormRules.UnknownTax);
        }
    }

    internal void ValidateServiceDate(string prefix, bool optional, Action<string, string> add)
    {
        foreach (var (field, date) in new[] { (nameof(ServicePeriodStart), ServicePeriodStart), (nameof(ServicePeriodEnd), ServicePeriodEnd) })
        {
            if (date is { } day && !FormRules.IsPlausible(day))
            {
                add(prefix + field, FormRules.CheckDate);
            }
        }

        if (ServicePeriodStart is null && (ServicePeriodEnd is not null || !optional))
        {
            add(prefix + nameof(ServicePeriodStart), "Bitte gib das Leistungsdatum an.");
        }
        else if (ServicePeriodEnd < ServicePeriodStart)
        {
            add(prefix + nameof(ServicePeriodEnd), "Das Ende liegt vor dem Beginn.");
        }
    }

    public static InvoiceLineForm FromArticle(Article article) => new()
    {
        Name = article.Name,
        Description = article.Description,
        Quantity = 1m,
        UnitCode = article.UnitCode,
        UnitPrice = Decimals.Normalize(article.UnitPrice),
        Tax = TaxChoices.From(article.VatCategory, article.VatRate),
    };
}

public sealed partial class SmtpForm : IValidatableObject
{
    /// <summary>Der gespeicherte Stand, auf dem dieses Formular beruht; leer, solange kein Versand eingerichtet ist.</summary>
    public DateTime? LoadedVersion { get; init; }

    public MailTransport Transport { get; set; }

    [Display(Name = "SMTP-Server"), StringLength(253, ErrorMessage = FormRules.TooLong)]
    public string Host { get; set; } = "";

    [Display(Name = "Port"), Range(1, 65535, ErrorMessage = "Der Port muss zwischen {1} und {2} liegen.")]
    public int Port { get; set; } = 587;

    public SmtpSecurity Security { get; set; } = SmtpSecurity.StartTls;

    [Display(Name = "Benutzername"), StringLength(254, ErrorMessage = FormRules.TooLong)]
    public string? UserName { get; set; }

    /// <summary>Nur zum Ändern: bleibt leer, wenn das gespeicherte Passwort weiter gelten soll.</summary>
    [Display(Name = "Passwort"), StringLength(500, ErrorMessage = FormRules.TooLong)]
    public string? NewPassword { get; set; }

    public bool RemovePassword { get; set; }

    [Display(Name = "Verzeichnis-ID"), StringLength(253, ErrorMessage = FormRules.TooLong)]
    public string? TenantId { get; set; }

    [Display(Name = "Anwendungs-ID"), StringLength(50, ErrorMessage = FormRules.TooLong)]
    public string? ClientId { get; set; }

    /// <summary>Nur zum Ändern: bleibt leer, wenn der gespeicherte Schlüssel weiter gelten soll.</summary>
    [Display(Name = "Geheimer Schlüssel"), StringLength(500, ErrorMessage = FormRules.TooLong)]
    public string? NewClientSecret { get; set; }

    [Display(Name = "Postfach"), MailAddress, StringLength(254, ErrorMessage = FormRules.TooLong)]
    public string? Mailbox { get; set => field = EmailAddresses.Readable(value); }

    [Display(Name = "Absendername"), Required(ErrorMessage = FormRules.Required), StringLength(200, ErrorMessage = FormRules.TooLong)]
    public string SenderName { get; set; } = "";

    [Display(Name = "Absenderadresse"), Required(ErrorMessage = FormRules.Required), MailAddress, StringLength(254, ErrorMessage = FormRules.TooLong)]
    public string SenderEmail { get; set => field = EmailAddresses.Readable(value); } = "";

    [Display(Name = "Betreff"), Required(ErrorMessage = FormRules.Required), StringLength(300, ErrorMessage = FormRules.TooLong)]
    public string SubjectTemplate { get; set; } = MailTemplate.DefaultSubject;

    [Display(Name = "Text"), Required(ErrorMessage = FormRules.Required), StringLength(10_000, ErrorMessage = FormRules.TooLong)]
    public string BodyTemplate { get; set; } = MailTemplate.DefaultBody;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Transport == MailTransport.Smtp)
        {
            if (string.IsNullOrWhiteSpace(Host))
            {
                yield return new ValidationResult("Bitte trag den Server ein, z. B. smtp.example.org.", [nameof(Host)]);
            }

            yield break;
        }

        if (!Guid.TryParse(TenantId?.Trim(), out _) && !DomainPattern().IsMatch(TenantId?.Trim() ?? ""))
        {
            yield return new ValidationResult("Bitte trag die Verzeichnis-ID ein. Sie steht in Microsoft Entra in der Übersicht der App-Registrierung.", [nameof(TenantId)]);
        }

        if (!Guid.TryParse(ClientId?.Trim(), out _))
        {
            yield return new ValidationResult("Bitte trag die Anwendungs-ID ein. Sie steht in Microsoft Entra in der Übersicht der App-Registrierung.", [nameof(ClientId)]);
        }

        if (Guid.TryParse(NewClientSecret?.Trim(), out _))
        {
            yield return new ValidationResult("Das ist die ID des Schlüssels. Trag seinen „Wert“ ein – Microsoft zeigt ihn nur einmal, gleich nach dem Anlegen.", [nameof(NewClientSecret)]);
        }
    }

    [GeneratedRegex(@"^[a-z0-9]([a-z0-9-]*[a-z0-9])?(\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DomainPattern();
}

public static class Decimals
{
    /// <summary>Entfernt Nullen hinter dem Komma (SQLite liefert z. B. 95.0) – für ruhige Eingabefelder.</summary>
    public static decimal Normalize(decimal value) =>
        decimal.Parse(value.ToString("0.############", System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture);
}
