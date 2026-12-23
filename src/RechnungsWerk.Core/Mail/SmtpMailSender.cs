using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;

namespace RechnungsWerk.Core.Mail;

public enum SmtpSecurity
{
    /// <summary>Unverschlüsselt verbinden, dann per STARTTLS verschlüsseln (meist Port 587).</summary>
    StartTls,

    /// <summary>Sofort verschlüsselt verbinden (SSL/TLS, meist Port 465).</summary>
    SslOnConnect,

    /// <summary>Ohne Verschlüsselung – nur für Server im eigenen Netz.</summary>
    None,
}

public static class SmtpSecurityExtensions
{
    public static string Label(this SmtpSecurity security) => security switch
    {
        SmtpSecurity.StartTls => "STARTTLS",
        SmtpSecurity.SslOnConnect => "SSL/TLS",
        _ => "Keine",
    };
}

public sealed record SmtpConnectionSettings : MailConnection
{
    public required string Host { get; init; }
    public int Port { get; init; } = 587;
    public SmtpSecurity Security { get; init; } = SmtpSecurity.StartTls;
    public string? UserName { get; init; }
    public string? Password { get; init; }
}

/// <summary>Versendet Mails über den SMTP-Server, den die Nutzerin oder der Nutzer eingetragen hat.</summary>
public sealed class SmtpMailSender(ILogger<SmtpMailSender> logger)
{
    public async Task SendAsync(SmtpConnectionSettings settings, OutgoingMail mail, CancellationToken cancellationToken = default)
    {
        var message = MailSender.BuildMessage(settings, mail);

        using var client = new SmtpClient { Timeout = 30_000 };
        try
        {
            await client.ConnectAsync(settings.Host.Trim(), settings.Port, Map(settings.Security), cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(settings.UserName))
            {
                await client.AuthenticateAsync(settings.UserName.Trim(), settings.Password ?? "", cancellationToken).ConfigureAwait(false);
            }

            await client.SendAsync(message, cancellationToken).ConfigureAwait(false);
            await client.DisconnectAsync(true, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Nur Art und Statuscode protokollieren: Servermeldungen können Kontodaten enthalten.
            var status = ex is SmtpCommandException command ? (int)command.StatusCode : (int?)null;
            logger.LogWarning("Mailversand über {Host}:{Port} fehlgeschlagen ({ErrorType}, SMTP-Status {Status})",
                settings.Host, settings.Port, ex.GetType().Name, status);
            throw new MailSendException(SmtpErrorTranslator.Translate(ex, settings), ex);
        }
    }

    private static SecureSocketOptions Map(SmtpSecurity security) => security switch
    {
        SmtpSecurity.SslOnConnect => SecureSocketOptions.SslOnConnect,
        SmtpSecurity.StartTls => SecureSocketOptions.StartTls,
        _ => SecureSocketOptions.None,
    };
}
