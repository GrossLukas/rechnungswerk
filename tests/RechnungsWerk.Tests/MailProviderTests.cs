using MailKit.Net.Smtp;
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

    [Theory]
    [InlineData("535: 5.7.139 Authentication unsuccessful, basic authentication is disabled. [FR0P281CA0001.DEUP281.PROD.OUTLOOK.COM]")]
    [InlineData("550: 5.7.30 Basic authentication is not supported for Client Submission.")]
    public void A_mailbox_that_takes_no_passwords_is_not_sent_to_look_for_another_password(string answer)
    {
        var hint = Hint(answer);

        Assert.Contains("keine Anmeldung mit Passwort", hint);
        // Dasselbe melden Microsoft 365 und das private Outlook.com; nur für das erste gibt es einen anderen Weg.
        Assert.Contains("Versand über „Microsoft 365“", hint);
        Assert.Contains("Mailprogramm", hint);
        Assert.DoesNotContain("App-Passwort", hint);
        Assert.DoesNotContain("freischalten", hint);
    }

    [Fact]
    public void The_refusal_counts_the_same_when_it_comes_after_the_sign_in()
    {
        var refusal = new SmtpCommandException(SmtpErrorCode.MessageNotAccepted, SmtpStatusCode.MailboxUnavailable, "5.7.30 Basic authentication is not supported for Client Submission.");

        Assert.Contains("keine Anmeldung mit Passwort", SmtpErrorTranslator.Translate(refusal, Settings));
    }

    [Theory]
    [InlineData("535: 5.7.139 Authentication unsuccessful, SmtpClientAuthentication is disabled for the Tenant. Visit https://aka.ms/smtp_auth_disabled")]
    [InlineData("535: 5.7.139 Authentication unsuccessful, user is locked by your organization's security defaults policy. Contact your administrator.")]
    public void A_mailbox_of_microsoft_365_is_shown_the_way_without_a_password(string answer)
    {
        var hint = Hint(answer);

        Assert.Contains("Versand über „Microsoft 365“", hint);
        Assert.DoesNotContain("App-Passwort", hint);
    }

    [Fact]
    public void A_wrong_password_at_microsoft_365_is_called_a_wrong_password()
    {
        Assert.Contains("Benutzername oder Passwort stimmen nicht", Hint("535: 5.7.139 Authentication unsuccessful, the user credentials were incorrect."));
    }

    [Theory]
    [InlineData("smtp.office365.com", "Versand über „Microsoft 365“")]
    [InlineData(" SMTP.Office365.com ", "Januar 2027")]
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
