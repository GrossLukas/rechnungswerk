namespace RechnungsWerk.Core.Invoicing;

/// <summary>Einheiten nach UN/ECE Recommendation 20 und 21 mit deutscher Bezeichnung.</summary>
public static class UnitCodes
{
    /// <param name="Code">Code, wie er in der E-Rechnung steht.</param>
    /// <param name="One">Bezeichnung für genau eins: „1 Stunde“.</param>
    /// <param name="Many">Bezeichnung für alles andere: „0,5 Stunden“.</param>
    /// <param name="Symbol">Kurzform für schmale Spalten, wo eine üblich ist.</param>
    private sealed record Unit(string Code, string One, string Many, string? Symbol = null);

    /// <summary>Stehen in Rechnungen und Artikeln zur Auswahl.</summary>
    private static readonly Unit[] Offered =
    [
        new("C62", "Stück", "Stück"),
        new("HUR", "Stunde", "Stunden"),
        new("MIN", "Minute", "Minuten"),
        new("DAY", "Tag", "Tage"),
        new("WEE", "Woche", "Wochen"),
        new("MON", "Monat", "Monate"),
        new("ANN", "Jahr", "Jahre"),
        new("LS", "Pauschale", "Pauschalen", "pauschal"),
        new("E48", "Einheit", "Einheiten"),
        new("SET", "Satz", "Sätze"),
        new("PR", "Paar", "Paar"),
        new("XPK", "Packung", "Packungen"),
        new("XRO", "Rolle", "Rollen"),
        new("XPX", "Palette", "Paletten"),
        new("MTR", "Meter", "Meter", "m"),
        new("LM", "laufender Meter", "laufende Meter", "lfm"),
        new("KMT", "Kilometer", "Kilometer", "km"),
        new("MTK", "Quadratmeter", "Quadratmeter", "m²"),
        new("MTQ", "Kubikmeter", "Kubikmeter", "m³"),
        new("LTR", "Liter", "Liter", "l"),
        new("KGM", "Kilogramm", "Kilogramm", "kg"),
        new("TNE", "Tonne", "Tonnen", "t"),
        new("KWH", "Kilowattstunde", "Kilowattstunden", "kWh"),
        new("P1", "Prozent", "Prozent", "%"),
        new("H87", "Stück (Teil)", "Stück (Teile)", "Stück"),
    ];

    /// <summary>Weitere Einheiten, die in empfangenen Rechnungen üblich sind; zur Auswahl stehen sie nicht.</summary>
    private static readonly Unit[] Received =
    [
        new("EA", "Stück", "Stück"),
        new("NAR", "Stück", "Stück"),
        new("XPP", "Stück", "Stück"),
        new("NPR", "Paar", "Paar"),
        new("DZN", "Dutzend", "Dutzend"),
        new("SEC", "Sekunde", "Sekunden"),
        new("GRM", "Gramm", "Gramm", "g"),
        new("MMT", "Millimeter", "Millimeter", "mm"),
        new("CMT", "Zentimeter", "Zentimeter", "cm"),
        new("MLT", "Milliliter", "Milliliter", "ml"),
        new("MWH", "Megawattstunde", "Megawattstunden", "MWh"),
        new("XPA", "Päckchen", "Päckchen"),
        new("XBX", "Schachtel", "Schachteln"),
        new("XCT", "Karton", "Kartons"),
        new("XBG", "Beutel", "Beutel"),
        new("XBO", "Flasche", "Flaschen"),
        new("XCR", "Kiste", "Kisten"),
    ];

    private static readonly Dictionary<string, Unit> Units =
        Offered.Concat(Received).ToDictionary(u => u.Code, StringComparer.OrdinalIgnoreCase);

    public static readonly IReadOnlyList<(string Code, string Label)> Common = Offered.Select(u => (u.Code, u.One)).ToList();

    public static bool IsKnown(string? code) => code is not null && Units.ContainsKey(code);

    /// <summary>Deutsche Bezeichnung zur Menge oder der Code selbst, wenn er nicht in der Liste steht.</summary>
    public static string Label(string? code, decimal quantity = 1m) =>
        code is null ? "" : !Units.TryGetValue(code, out var unit) ? code : Math.Abs(quantity) == 1m ? unit.One : unit.Many;

    /// <summary>Kurzform für schmale Spalten („m²“); ohne eine übliche Kurzform die Bezeichnung.</summary>
    public static string Symbol(string? code, decimal quantity) =>
        code is not null && Units.TryGetValue(code, out var unit) && unit.Symbol is { } symbol ? symbol : Label(code, quantity);
}

/// <summary>Bezeichnungen für Codelisten, die in empfangenen Rechnungen vorkommen.</summary>
public static class CodeLabels
{
    private const string MarginScheme = "Differenzbesteuerung";

    public static string TaxCategory(string? code, string? exemptionCode = null) => code switch
    {
        "E" when ExemptionReason(exemptionCode) == MarginScheme => MarginScheme,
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

    /// <summary>Grund der Befreiung samt Code (VATEX). Was schon die Kategorie sagt, steht nicht noch einmal da.</summary>
    public static string? TaxExemption(string? categoryCode, string? reason, string? exemptionCode)
    {
        reason ??= ExemptionReason(exemptionCode);
        if (string.IsNullOrWhiteSpace(reason) || string.Equals(reason, TaxCategory(categoryCode, exemptionCode), StringComparison.OrdinalIgnoreCase))
        {
            return exemptionCode;
        }

        return exemptionCode is null ? reason : $"{reason} ({exemptionCode})";
    }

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

    /// <summary>
    /// Zahlungsart in Worten. Was der Rechnungssteller selbst dazu schreibt, kommt nur dazu, wenn es mehr sagt als der Code;
    /// „nicht festgelegt“ sagt gar nichts und entfällt.
    /// </summary>
    public static string? PaymentMeans(string? code, string? information)
    {
        var label = code == "1" ? "" : PaymentMeans(code);
        if (string.IsNullOrWhiteSpace(information) || label.Contains(information, StringComparison.OrdinalIgnoreCase))
        {
            return label.Length == 0 ? null : label;
        }

        return information.Contains(label, StringComparison.OrdinalIgnoreCase) ? information : $"{label} – {information}";
    }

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
        "VATEX-EU-D" or "VATEX-EU-F" or "VATEX-EU-I" or "VATEX-EU-J" => MarginScheme,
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
}
