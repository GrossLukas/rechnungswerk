namespace RechnungsWerk.Core.Invoicing;

/// <summary>
/// Länder nach ISO 3166-1 – genau die Codes, die eine E-Rechnung enthalten darf (Codeliste der EN 16931), mit deutschem
/// Namen. Dazu gehören „XI“ für Nordirland und „1A“ für den Kosovo.
/// </summary>
public static class Countries
{
    private const string Table =
        "1A Kosovo|AD Andorra|AE Vereinigte Arabische Emirate|AF Afghanistan|AG Antigua und Barbuda|AI Anguilla|AL Albanien|AM Armenien|" +
        "AO Angola|AQ Antarktis|AR Argentinien|AS Amerikanisch-Samoa|AT Österreich|AU Australien|AW Aruba|AX Ålandinseln|AZ Aserbaidschan|" +
        "BA Bosnien und Herzegowina|BB Barbados|BD Bangladesch|BE Belgien|BF Burkina Faso|BG Bulgarien|BH Bahrain|BI Burundi|BJ Benin|" +
        "BL Saint-Barthélemy|BM Bermuda|BN Brunei|BO Bolivien|BQ Bonaire, Sint Eustatius und Saba|BR Brasilien|BS Bahamas|BT Bhutan|" +
        "BV Bouvetinsel|BW Botsuana|BY Belarus|BZ Belize|CA Kanada|CC Kokosinseln|CD Demokratische Republik Kongo|" +
        "CF Zentralafrikanische Republik|CG Kongo|CH Schweiz|CI Côte d’Ivoire|CK Cookinseln|CL Chile|CM Kamerun|CN China|CO Kolumbien|" +
        "CR Costa Rica|CU Kuba|CV Cabo Verde|CW Curaçao|CX Weihnachtsinsel|CY Zypern|CZ Tschechien|DE Deutschland|DJ Dschibuti|DK Dänemark|" +
        "DM Dominica|DO Dominikanische Republik|DZ Algerien|EC Ecuador|EE Estland|EG Ägypten|EH Westsahara|ER Eritrea|ES Spanien|" +
        "ET Äthiopien|FI Finnland|FJ Fidschi|FK Falklandinseln|FM Mikronesien|FO Färöer|FR Frankreich|GA Gabun|GB Vereinigtes Königreich|" +
        "GD Grenada|GE Georgien|GF Französisch-Guayana|GG Guernsey|GH Ghana|GI Gibraltar|GL Grönland|GM Gambia|GN Guinea|GP Guadeloupe|" +
        "GQ Äquatorialguinea|GR Griechenland|GS Südgeorgien und die Südlichen Sandwichinseln|GT Guatemala|GU Guam|GW Guinea-Bissau|" +
        "GY Guyana|HK Hongkong|HM Heard und McDonaldinseln|HN Honduras|HR Kroatien|HT Haiti|HU Ungarn|ID Indonesien|IE Irland|IL Israel|" +
        "IM Isle of Man|IN Indien|IO Britisches Territorium im Indischen Ozean|IQ Irak|IR Iran|IS Island|IT Italien|JE Jersey|JM Jamaika|" +
        "JO Jordanien|JP Japan|KE Kenia|KG Kirgisistan|KH Kambodscha|KI Kiribati|KM Komoren|KN St. Kitts und Nevis|KP Nordkorea|" +
        "KR Südkorea|KW Kuwait|KY Kaimaninseln|KZ Kasachstan|LA Laos|LB Libanon|LC St. Lucia|LI Liechtenstein|LK Sri Lanka|LR Liberia|" +
        "LS Lesotho|LT Litauen|LU Luxemburg|LV Lettland|LY Libyen|MA Marokko|MC Monaco|MD Moldau|ME Montenegro|MF Saint-Martin|" +
        "MG Madagaskar|MH Marshallinseln|MK Nordmazedonien|ML Mali|MM Myanmar|MN Mongolei|MO Macau|MP Nördliche Marianen|MQ Martinique|" +
        "MR Mauretanien|MS Montserrat|MT Malta|MU Mauritius|MV Malediven|MW Malawi|MX Mexiko|MY Malaysia|MZ Mosambik|NA Namibia|" +
        "NC Neukaledonien|NE Niger|NF Norfolkinsel|NG Nigeria|NI Nicaragua|NL Niederlande|NO Norwegen|NP Nepal|NR Nauru|NU Niue|" +
        "NZ Neuseeland|OM Oman|PA Panama|PE Peru|PF Französisch-Polynesien|PG Papua-Neuguinea|PH Philippinen|PK Pakistan|PL Polen|" +
        "PM Saint-Pierre und Miquelon|PN Pitcairninseln|PR Puerto Rico|PS Palästinensische Gebiete|PT Portugal|PW Palau|PY Paraguay|" +
        "QA Katar|RE Réunion|RO Rumänien|RS Serbien|RU Russland|RW Ruanda|SA Saudi-Arabien|SB Salomonen|SC Seychellen|SD Sudan|SE Schweden|" +
        "SG Singapur|SH St. Helena|SI Slowenien|SJ Spitzbergen und Jan Mayen|SK Slowakei|SL Sierra Leone|SM San Marino|SN Senegal|" +
        "SO Somalia|SR Suriname|SS Südsudan|ST São Tomé und Príncipe|SV El Salvador|SX Sint Maarten|SY Syrien|SZ Eswatini|" +
        "TC Turks- und Caicosinseln|TD Tschad|TF Französische Südgebiete|TG Togo|TH Thailand|TJ Tadschikistan|TK Tokelau|TL Timor-Leste|" +
        "TM Turkmenistan|TN Tunesien|TO Tonga|TR Türkei|TT Trinidad und Tobago|TV Tuvalu|TW Taiwan|TZ Tansania|UA Ukraine|UG Uganda|" +
        "UM Amerikanische Überseeinseln|US Vereinigte Staaten|UY Uruguay|UZ Usbekistan|VA Vatikanstadt|" +
        "VC St. Vincent und die Grenadinen|VE Venezuela|VG Britische Jungferninseln|VI Amerikanische Jungferninseln|VN Vietnam|VU Vanuatu|" +
        "WF Wallis und Futuna|WS Samoa|XI Nordirland|YE Jemen|YT Mayotte|ZA Südafrika|ZM Sambia|ZW Simbabwe";

    private static readonly HashSet<string> EuropeanUnion = new(
        ["AT", "BE", "BG", "CY", "CZ", "DE", "DK", "EE", "ES", "FI", "FR", "GR", "HR", "HU", "IE", "IT", "LT", "LU", "LV", "MT", "NL", "PL", "PT", "RO", "SE",
            "SI", "SK"], StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string> Names =
        Table.Split('|').ToDictionary(entry => entry[..2], entry => entry[3..], StringComparer.OrdinalIgnoreCase);

    /// <summary>Alle Länder nach Namen sortiert, Deutschland zuerst.</summary>
    public static IReadOnlyList<(string Code, string Name)> All { get; } =
        Names.Select(n => (Code: n.Key, Name: n.Value))
            .OrderBy(n => n.Code == "DE" ? 0 : 1)
            .ThenBy(n => n.Name, StringComparer.Create(Formatting.GermanFormat.Culture, ignoreCase: true))
            .ToList();

    public static bool IsKnown(string? code) => code is not null && Names.ContainsKey(code.Trim());

    /// <summary>Deutscher Name oder der Code selbst, wenn er nicht in der Liste steht.</summary>
    public static string Name(string? code) => code is null ? "" : Names.GetValueOrDefault(code.Trim(), code);

    public static bool IsInEuropeanUnion(string? code) => code is not null && EuropeanUnion.Contains(code.Trim());
}
