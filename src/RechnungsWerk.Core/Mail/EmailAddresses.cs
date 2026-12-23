using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using MimeKit;

namespace RechnungsWerk.Core.Mail;

/// <summary>E-Mail-Adressen, wie sie jemand eintippt oder hineinkopiert.</summary>
public static class EmailAddresses
{
    private static readonly IdnMapping Domains = new();

    /// <summary>
    /// Genau eine Adresse, ohne Namen, Klammern und Leerzeichen. Gelesen mit der Bibliothek, die später die Mail schreibt: Was
    /// sie nicht versteht, scheiterte sonst erst beim Versand – und da ist die Rechnung schon gestellt.
    /// </summary>
    public static bool IsValid([NotNullWhen(true)] string? address) =>
        address is not null && address.Contains('@') && !address.EndsWith('.') && !address.Any(IsMisplaced) && MailboxAddress.TryParse(address, out _);

    /// <summary>
    /// Ohne Leerraum davor und dahinter, die Domain so, wie man sie liest: Chrome und Edge liefern „info@müller.de“ aus einem
    /// E-Mail-Feld als „info@xn--mller-kva.de“ ab, und so stünde sie dann auf jeder Rechnung.
    /// </summary>
    [return: NotNullIfNotNull(nameof(address))]
    public static string? Readable(string? address) =>
        address is null ? null : ConvertDomain(address, domain => domain.Contains("xn--", StringComparison.OrdinalIgnoreCase) ? Domains.GetUnicode(domain) : domain);

    /// <summary>Dieselbe Adresse mit der Domain in der Schreibweise des Netzes („xn--…“) – zum Vergleichen und für Dienste, die keine Umlaute kennen.</summary>
    public static string Ascii(string address) => ConvertDomain(address, Domains.GetAscii);

    private static string ConvertDomain(string address, Func<string, string> convert)
    {
        var trimmed = address.Trim();
        var domain = trimmed.LastIndexOf('@') + 1;
        if (domain == 0 || domain == trimmed.Length)
        {
            return trimmed;
        }

        try
        {
            return trimmed[..domain] + convert(trimmed[domain..]);
        }
        catch (ArgumentException)
        {
            // Keine Domain, die es geben kann: stehen lassen, die Prüfung meldet sie.
            return trimmed;
        }
    }

    // Unsichtbare Zeichen kommen beim Kopieren aus Webseiten und PDFs mit.
    private static bool IsMisplaced(char c) =>
        char.IsWhiteSpace(c) || char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format || "<>()[],;:\"\\".Contains(c);
}
