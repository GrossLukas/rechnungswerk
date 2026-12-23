using MailKit.Security;
using RechnungsWerk.Core.Mail;

namespace RechnungsWerk.Tests;

/// <summary>Meldungen der großen Anbieter, bei denen die Anmeldung mit Passwort scheitert oder bald scheitert.</summary>
public sealed class MailProviderTests
{
    private static readonly SmtpConnectionSettings Settings = new()
    {
        Host = "smtp.example.org",
        SenderName = "Muster GmbH",
        SenderEmail = "rechnung@example.org",
    };

    private static string Hint(string serverMessage) => SmtpErrorTranslator.Translate(new AuthenticationException(serverMessage), Settings);

    [Fact]
    public void A_mailbox_that_takes_no_passwords_is_not_sent_to_its_administrator()
    {
        var hint = Hint("535: 5.7.139 Authentication unsuccessful, basic authentication is disabled. [FR0P281CA0001.DEUP281.PROD.OUTLOOK.COM]");

        Assert.Contains("keine Anmeldung mit Passwort", hint);
        Assert.Contains("Mailprogramm", hint);
        Assert.DoesNotContain("App-Passwort", hint);
        Assert.DoesNotContain("freischalten", hint);
    }

    [Fact]
    public void An_administrator_can_still_open_a_mailbox_of_microsoft_365_but_not_for_good()
    {
        var hint = Hint("535: 5.7.139 Authentication unsuccessful, SmtpClientAuthentication is disabled for the Tenant. Visit https://aka.ms/smtp_auth_disabled");

        Assert.Contains("Administrator", hint);
        Assert.Contains("2027", hint);
    }

    [Fact]
    public void A_wrong_password_at_microsoft_365_is_called_a_wrong_password()
    {
        Assert.Contains("Benutzername oder Passwort stimmen nicht", Hint("535: 5.7.139 Authentication unsuccessful, the user credentials were incorrect."));
    }

    [Theory]
    [InlineData("smtp.office365.com", "31. März 2027")]
    [InlineData(" SMTP.Office365.com ", "31. März 2027")]
    [InlineData("smtp-mail.outlook.com", "keine Anmeldung mit Passwort")]
    [InlineData("smtp.gmail.com", "App-Passwort")]
    public void The_settings_warn_before_the_first_invoice_fails(string host, string expected) =>
        Assert.Contains(expected, MailProviderHints.For(host));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("mail.example.org")]
    [InlineData("example-org.mail.protection.outlook.com")]
    public void Other_servers_get_no_warning(string? host) => Assert.Null(MailProviderHints.For(host));
}
