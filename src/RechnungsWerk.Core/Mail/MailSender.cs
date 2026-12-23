using MimeKit;

namespace RechnungsWerk.Core.Mail;

/// <summary>Weg, auf dem Mails hinausgehen. Die Namen stehen in Datenbank und Protokoll – sie dürfen sich nie mehr ändern.</summary>
public enum MailTransport
{
    /// <summary>Über einen SMTP-Server, angemeldet mit Benutzername und Passwort.</summary>
    Smtp,

    /// <summary>Über Microsoft 365, angemeldet als Anwendung aus Microsoft Entra – ohne Passwort eines Postfachs.</summary>
    Microsoft365,
}

public static class MailTransportExtensions
{
    public static string Label(this MailTransport transport) => transport switch
    {
        MailTransport.Smtp => "SMTP-Server",
        MailTransport.Microsoft365 => "Microsoft 365",
        _ => throw new ArgumentOutOfRangeException(nameof(transport)),
    };
}

/// <summary>Zugang, über den eine Mail hinausgeht, samt Absender.</summary>
public abstract record MailConnection
{
    public required string SenderName { get; init; }
    public required string SenderEmail { get; init; }
}

public sealed record MailAttachment(string FileName, string ContentType, byte[] Content);

public sealed record OutgoingMail(string ToAddress, string? ToName, string Subject, string Body, IReadOnlyList<MailAttachment> Attachments);

/// <summary>Versand ist fehlgeschlagen; <see cref="Exception.Message"/> ist eine verständliche deutsche Erklärung.</summary>
public sealed class MailSendException(string message, Exception? innerException) : Exception(message, innerException);

/// <summary>Versendet Mails auf dem Weg, den die Nutzerin oder der Nutzer eingerichtet hat.</summary>
public sealed class MailSender(SmtpMailSender smtp, Microsoft365MailSender microsoft365)
{
    public Task SendAsync(MailConnection connection, OutgoingMail mail, CancellationToken cancellationToken = default) => connection switch
    {
        SmtpConnectionSettings settings => smtp.SendAsync(settings, mail, cancellationToken),
        Microsoft365ConnectionSettings settings => microsoft365.SendAsync(settings, mail, cancellationToken),
        _ => throw new ArgumentOutOfRangeException(nameof(connection)),
    };

    internal static MimeMessage BuildMessage(MailConnection connection, OutgoingMail mail)
    {
        if (!MailboxAddress.TryParse(connection.SenderEmail.Trim(), out var sender))
        {
            throw new MailSendException("Die Absenderadresse ist keine gültige E-Mail-Adresse.", null);
        }

        if (!MailboxAddress.TryParse(mail.ToAddress.Trim(), out var recipient))
        {
            throw new MailSendException($"Die Empfängeradresse „{mail.ToAddress}“ ist keine gültige E-Mail-Adresse.", null);
        }

        sender.Name = connection.SenderName.Trim();
        if (!string.IsNullOrWhiteSpace(mail.ToName))
        {
            recipient.Name = mail.ToName.Trim();
        }

        var message = new MimeMessage();
        message.From.Add(sender);
        message.To.Add(recipient);
        message.Subject = mail.Subject.ReplaceLineEndings(" ").Trim();

        var body = new BodyBuilder { TextBody = mail.Body };
        foreach (var attachment in mail.Attachments)
        {
            body.Attachments.Add(attachment.FileName, attachment.Content, ContentType.Parse(attachment.ContentType));
        }

        message.Body = body.ToMessageBody();
        return message;
    }
}
