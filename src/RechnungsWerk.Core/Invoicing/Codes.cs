namespace RechnungsWerk.Core.Invoicing;

/// <summary>Häufige Einheiten nach UN/ECE Recommendation 20 mit deutscher Bezeichnung.</summary>
public static class UnitCodes
{
    public static readonly IReadOnlyList<(string Code, string Label)> Common =
    [
        ("C62", "Stück"),
        ("HUR", "Stunde"),
        ("MIN", "Minute"),
        ("DAY", "Tag"),
        ("WEE", "Woche"),
        ("MON", "Monat"),
        ("ANN", "Jahr"),
        ("LS", "Pauschale"),
        ("SET", "Satz"),
        ("E48", "Serviceeinheit"),
        ("KGM", "Kilogramm"),
        ("TNE", "Tonne"),
        ("MTR", "Meter"),
        ("KMT", "Kilometer"),
        ("MTK", "Quadratmeter"),
        ("MTQ", "Kubikmeter"),
        ("LTR", "Liter"),
        ("P1", "Prozent"),
        ("H87", "Stück (Teil)"),
    ];

    /// <summary>Weitere Einheiten, die in empfangenen Rechnungen üblich sind; zur Auswahl stehen sie nicht.</summary>
    private static readonly (string Code, string Label)[] Received =
    [
        ("EA", "Stück"),
        ("NAR", "Stück"),
        ("XPP", "Stück"),
        ("PR", "Paar"),
        ("NPR", "Paar"),
        ("DZN", "Dutzend"),
        ("SEC", "Sekunde"),
        ("GRM", "Gramm"),
        ("MMT", "Millimeter"),
        ("CMT", "Zentimeter"),
        ("LM", "laufender Meter"),
        ("MLT", "Milliliter"),
        ("KWH", "Kilowattstunde"),
        ("MWH", "Megawattstunde"),
        ("XPK", "Packung"),
        ("XPA", "Päckchen"),
        ("XBX", "Schachtel"),
        ("XCT", "Karton"),
        ("XPX", "Palette"),
        ("XBG", "Beutel"),
        ("XBO", "Flasche"),
        ("XCR", "Kiste"),
        ("XRO", "Rolle"),
    ];

    private static readonly Dictionary<string, string> Labels =
        Common.Concat(Received).ToDictionary(u => u.Code, u => u.Label, StringComparer.OrdinalIgnoreCase);

    public static bool IsKnown(string? code) => code is not null && Labels.ContainsKey(code);

    /// <summary>Deutsche Bezeichnung oder der Code selbst, wenn er nicht in der Liste steht.</summary>
    public static string Label(string? code) =>
        code is null ? "" : Labels.TryGetValue(code, out var label) ? label : code;
}

/// <summary>Bezeichnungen für Codelisten, die in empfangenen Rechnungen vorkommen.</summary>
public static class CodeLabels
{
    public static string TaxCategory(string? code) => code switch
    {
        "S" => "Regelsteuersatz",
        "Z" => "Nullsatz",
        "E" => "Steuerbefreit",
        "AE" => "Steuerschuldnerschaft des Leistungsempfängers",
        "K" => "Innergemeinschaftliche Lieferung",
        "G" => "Ausfuhr (steuerfrei)",
        "O" => "Nicht steuerbar",
        "L" => "Kanarische Inseln (IGIC)",
        "M" => "Ceuta und Melilla (IPSI)",
        null or "" => "",
        _ => code,
    };

    public static string InvoiceType(string? code) => code switch
    {
        "380" => "Rechnung",
        "381" => "Gutschrift",
        "384" => "Korrigierte Rechnung",
        "389" => "Selbst ausgestellte Rechnung (Gutschriftverfahren)",
        "326" => "Teilrechnung",
        "386" => "Vorauszahlungsrechnung",
        "875" => "Abschlagsrechnung (Bauleistung)",
        "876" => "Teilschlussrechnung (Bauleistung)",
        "877" => "Schlussrechnung (Bauleistung)",
        "261" => "Selbst ausgestellte Gutschrift",
        "383" => "Belastungsanzeige",
        null or "" => "Rechnung",
        _ => $"Rechnung (Typ {code})",
    };

    public static string PaymentMeans(string? code) => code switch
    {
        "1" => "Nicht festgelegt",
        "10" => "Barzahlung",
        "20" => "Scheck",
        "30" => "Überweisung",
        "31" => "Überweisung",
        "42" => "Zahlung auf Bankkonto",
        "48" => "Kartenzahlung",
        "49" => "Lastschrift",
        "54" => "Kreditkarte",
        "55" => "Debitkarte",
        "57" => "Dauerauftrag",
        "58" => "SEPA-Überweisung",
        "59" => "SEPA-Lastschrift",
        "68" => "Online-Zahlungsdienst",
        "97" => "Verrechnung",
        null or "" => "",
        _ => $"Zahlungsart {code}",
    };

    /// <summary>Verzeichnis einer elektronischen Adresse (EAS) – wohin die Rechnung ging.</summary>
    public static string ElectronicAddressScheme(string? code) => code switch
    {
        "0204" => "Leitweg-ID",
        "9930" => "USt-IdNr.",
        "0088" => "GLN",
        "0060" => "DUNS-Nummer",
        // „EM“ steht für eine E-Mail-Adresse; das sieht man ihr an. „E-Mail“ heißt schon die Zeile des Ansprechpartners.
        null or "" or "EM" => "Elektronische Adresse",
        _ => $"Elektronische Adresse ({code})",
    };

    /// <summary>Verzeichnis einer Kennung (ISO 6523); ohne Angabe ist es eine vereinbarte Nummer wie die Kundennummer.</summary>
    public static string? IdentifierScheme(string? code) => code switch
    {
        null or "" => null,
        "0204" => "Leitweg-ID",
        "0088" => "GLN",
        "0060" => "DUNS-Nummer",
        "0160" => "GTIN",
        _ => $"Verzeichnis {code}",
    };

    /// <summary>Wann die Umsatzsteuer entsteht: Codes aus UNTDID 2005 (UBL) und 2475 (CII).</summary>
    public static string TaxPoint(string? code) => code switch
    {
        "3" or "5" => "mit dem Rechnungsdatum",
        "35" or "29" => "mit der Lieferung",
        "432" or "72" => "mit der Zahlung",
        null or "" => "",
        _ => $"nach Code {code}",
    };

    /// <summary>Befreiungsgrund aus der VATEX-Codeliste; der Code steht in der Ansicht zusätzlich dabei.</summary>
    public static string? ExemptionReason(string? code) => code?.ToUpperInvariant() switch
    {
        "VATEX-EU-AE" => "Steuerschuldnerschaft des Leistungsempfängers",
        "VATEX-EU-IC" => "Innergemeinschaftliche Lieferung",
        "VATEX-EU-G" => "Ausfuhr aus der EU",
        "VATEX-EU-O" => "Nicht steuerbar",
        "VATEX-EU-D" or "VATEX-EU-F" or "VATEX-EU-I" or "VATEX-EU-J" => "Differenzbesteuerung",
        "VATEX-EU-309" => "Reiseleistungen",
        _ => null,
    };

    /// <summary>Grund eines Abschlags (UNTDID 5189), wenn die Rechnung nur den Code nennt.</summary>
    public static string AllowanceReason(string? code) => code switch
    {
        "41" => "Bonus für vorzeitige Fertigstellung",
        "42" => "Bonus",
        "60" => "Herstellerrabatt",
        "64" => "Sondervereinbarung",
        "65" => "Nachlass wegen Produktionsfehler",
        "67" => "Musterrabatt",
        "68" => "Auslaufrabatt",
        "70" => "Incoterm-Rabatt",
        "71" => "Rabatt ab Umsatzschwelle",
        "88" => "Materialabzug",
        "95" => "Rabatt",
        "100" => "Sonderrabatt",
        "102" => "Langfristige Vereinbarung",
        "103" => "Befristeter Rabatt",
        "104" => "Standardrabatt",
        "105" => "Jahresumsatzbonus",
        null or "" => "",
        _ => $"Grund-Code {code}",
    };

    /// <summary>Grund eines Zuschlags (UNTDID 7161), wenn die Rechnung nur den Code nennt.</summary>
    public static string ChargeReason(string? code) => code switch
    {
        "ABL" => "Zusätzliche Verpackung",
        "ADR" => "Sonstige Leistungen",
        "ADT" => "Abholung",
        "DL" => "Lieferung",
        "FC" => "Fracht",
        "FI" => "Finanzierung",
        "HD" => "Handling",
        "LA" => "Etikettierung",
        "PC" => "Verpackung",
        "SH" => "Sonderbehandlung",
        null or "" => "",
        _ => $"Grund-Code {code}",
    };

    /// <summary>Thema eines Hinweises (UNTDID 4451); allgemeine Hinweise brauchen keine Überschrift.</summary>
    public static string? NoteSubject(string? code) => code switch
    {
        null or "" or "AAI" or "ADU" => null,
        "AAB" => "Zahlungsbedingungen",
        "AAK" => "Preiskonditionen",
        "ABL" => "Rechtliche Angaben",
        "CUS" => "Zoll",
        "PMT" => "Zahlung",
        "REG" => "Vorschriften",
        "SUR" => "Anmerkung des Rechnungsstellers",
        "TXD" => "Steuer",
        _ => $"Hinweis {code}",
    };

    public static string Country(string? code) => code is null ? "" : Countries.GetValueOrDefault(code, code);

    /// <summary>Die Staaten der EU und die häufigsten Handelspartner; andere erscheinen mit ihrem Code.</summary>
    private static readonly Dictionary<string, string> Countries = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AT"] = "Österreich",
        ["BE"] = "Belgien",
        ["BG"] = "Bulgarien",
        ["CA"] = "Kanada",
        ["CH"] = "Schweiz",
        ["CN"] = "China",
        ["CY"] = "Zypern",
        ["CZ"] = "Tschechien",
        ["DE"] = "Deutschland",
        ["DK"] = "Dänemark",
        ["EE"] = "Estland",
        ["ES"] = "Spanien",
        ["FI"] = "Finnland",
        ["FR"] = "Frankreich",
        ["GB"] = "Vereinigtes Königreich",
        ["GR"] = "Griechenland",
        ["HR"] = "Kroatien",
        ["HU"] = "Ungarn",
        ["IE"] = "Irland",
        ["IT"] = "Italien",
        ["JP"] = "Japan",
        ["LI"] = "Liechtenstein",
        ["LT"] = "Litauen",
        ["LU"] = "Luxemburg",
        ["LV"] = "Lettland",
        ["MT"] = "Malta",
        ["NL"] = "Niederlande",
        ["NO"] = "Norwegen",
        ["PL"] = "Polen",
        ["PT"] = "Portugal",
        ["RO"] = "Rumänien",
        ["RS"] = "Serbien",
        ["SE"] = "Schweden",
        ["SI"] = "Slowenien",
        ["SK"] = "Slowakei",
        ["TR"] = "Türkei",
        ["UA"] = "Ukraine",
        ["US"] = "Vereinigte Staaten",
    };
}
