using RechnungsWerk.Core.Mail;

namespace RechnungsWerk.Tests;

/// <summary>Adressen, wie sie jemand eintippt oder hineinkopiert.</summary>
public sealed class EmailAddressTests
{
    [Theory]
    [InlineData("info@example.org")]
    [InlineData("vor.nach-name+rechnung@sub.example-firma.org")]
    [InlineData("o'neil@example.org")]
    [InlineData("info@müller-bau.example")]
    [InlineData("info@xn--mller-bau-q9a.example")]
    [InlineData("rechnung@server")]
    public void Real_addresses_are_accepted(string address) => Assert.True(EmailAddresses.IsValid(address));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("example.org")]
    [InlineData("info@")]
    [InlineData("info@firma,de")]
    [InlineData("info@firma.de,")]
    [InlineData("info@firma.de;")]
    [InlineData("info@firma.de.")]
    [InlineData("info@firma..de")]
    [InlineData("info@.firma.de")]
    [InlineData(".info@firma.de")]
    [InlineData("max mustermann@firma.de")]
    [InlineData("info@firma .de")]
    [InlineData("info@firma.de, buero@firma.de")]
    [InlineData("Max Muster <info@firma.de>")]
    [InlineData("<info@firma.de>")]
    [InlineData("mailto:info@firma.de")]
    [InlineData("info@fir\u200Bma.de")]
    [InlineData("info@firma.de\r\nBcc: alle@example.org")]
    public void Typing_mistakes_are_noticed(string? address) => Assert.False(EmailAddresses.IsValid(address));

    [Theory]
    // So liefern Chrome und Edge eine Umlaut-Domain aus einem E-Mail-Feld ab.
    [InlineData("info@xn--mller-bau-q9a.example", "info@müller-bau.example")]
    [InlineData("  info@example.org\u00A0", "info@example.org")]
    [InlineData("Info@Example.org", "Info@Example.org")]
    [InlineData("info@xn--kaputt-.example", "info@xn--kaputt-.example")]
    [InlineData("keine-adresse", "keine-adresse")]
    [InlineData("", "")]
    [InlineData(null, null)]
    public void Addresses_are_kept_the_way_people_read_them(string? typed, string? kept) => Assert.Equal(kept, EmailAddresses.Readable(typed));

    [Theory]
    [InlineData("info@müller-bau.example", "info@xn--mller-bau-q9a.example")]
    [InlineData("info@xn--mller-bau-q9a.example", "info@xn--mller-bau-q9a.example")]
    [InlineData("info@example.org", "info@example.org")]
    [InlineData("keine-adresse", "keine-adresse")]
    [InlineData("info@..", "info@..")]
    public void Both_spellings_of_a_domain_have_the_same_ascii_form(string address, string ascii) => Assert.Equal(ascii, EmailAddresses.Ascii(address));
}
