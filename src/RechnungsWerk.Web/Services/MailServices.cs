using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Core.Formatting;
using RechnungsWerk.Core.Mail;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;

namespace RechnungsWerk.Web.Services;

/// <summary>
/// Speichert den SMTP-Zugang. Das Passwort wird mit DataProtection verschlüsselt abgelegt, nie an die Oberfläche
/// zurückgegeben und nur für den eigentlichen Versand entschlüsselt.
/// </summary>
public sealed class SmtpSettingsService(IDbContextFactory<AppDbContext> dbFactory, ArchiveLedger ledger, IDataProtectionProvider dataProtection,
    TimeProvider time)
{
    internal const string ProtectorPurpose = "RechnungsWerk.SmtpPassword.v1";

    private readonly IDataProtector protector = dataProtection.CreateProtector(ProtectorPurpose);

    public async Task<(SmtpForm Form, bool HasStoredPassword, bool IsConfigured)> LoadFormAsync(CancellationToken cancellationToken = default)
    {
        var settings = await LoadAsync(cancellationToken);
        if (settings is null)
        {
            return (new SmtpForm(), false, false);
        }

        var form = new SmtpForm
        {
            Host = settings.Host,
            Port = settings.Port,
            Security = settings.Security,
            UserName = settings.UserName,
            SenderName = settings.SenderName,
            SenderEmail = settings.SenderEmail,
            SubjectTemplate = settings.SubjectTemplate,
            BodyTemplate = settings.BodyTemplate,
        };
        return (form, settings.ProtectedPassword is not null, true);
    }

    /// <summary>
    /// Den Versand richtet nur ein Administrator ein: Server und Zugangsdaten entscheiden, wohin Rechnungen gehen. Jede
    /// Änderung kommt ins Protokoll – das Passwort nur als „neu gesetzt“ oder „entfernt“.
    /// </summary>
    public async Task<ServiceResult> SaveAsync(SmtpForm form, Actor actor, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        if (!await ArchiveService.IsStillAdminAsync(db, actor, cancellationToken))
        {
            return ServiceResult.Fail(ArchiveService.NotAllowed);
        }

        var settings = await db.SmtpSettings.FirstOrDefaultAsync(s => s.Id == SmtpSettings.SingletonId, cancellationToken);
        if (NeedsPasswordAgain(settings, form))
        {
            return ServiceResult.FailAt(nameof(SmtpForm.NewPassword), PasswordAgain);
        }

        var before = settings is null ? null : Facts(settings);
        var (bodyBefore, passwordBefore) = (settings?.BodyTemplate ?? MailTemplate.DefaultBody, settings?.ProtectedPassword);
        if (settings is null)
        {
            settings = new SmtpSettings();
            db.SmtpSettings.Add(settings);
        }

        settings.Host = form.Host.Trim();
        settings.Port = form.Port;
        settings.Security = form.Security;
        settings.UserName = FormRules.Clean(form.UserName);
        settings.SenderName = form.SenderName.Trim();
        settings.SenderEmail = form.SenderEmail.Trim();
        settings.SubjectTemplate = form.SubjectTemplate.Trim();
        settings.BodyTemplate = form.BodyTemplate;
        if (form.RemovePassword)
        {
            settings.ProtectedPassword = null;
        }
        else if (!string.IsNullOrEmpty(form.NewPassword))
        {
            settings.ProtectedPassword = protector.Protect(form.NewPassword);
        }

        settings.UpdatedAt = time.GetUtcNow().UtcDateTime;

        var changes = ChangeLog.Between(before, Facts(settings));
        if (settings.ProtectedPassword != passwordBefore)
        {
            changes.Add("password", null, settings.ProtectedPassword is null ? "entfernt" : "neu gesetzt");
        }

        if (settings.BodyTemplate != bodyBefore)
        {
            changes.Add("bodyTemplate", null, "geändert");
        }

        if (changes.Any)
        {
            await ledger.SaveAsync(db, actor, ArchiveAction.MailSettingsChanged, changes.Data, cancellationToken);
        }
        else
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return ServiceResult.Ok();
    }

    /// <summary>Alle Angaben außer Passwort und Mailtext unter den Namen, unter denen sie im Protokoll stehen.</summary>
    private static Dictionary<string, object?> Facts(SmtpSettings settings) => new(StringComparer.Ordinal)
    {
        ["host"] = settings.Host,
        ["port"] = settings.Port,
        ["security"] = settings.Security,
        ["userName"] = settings.UserName,
        ["senderName"] = settings.SenderName,
        ["senderEmail"] = settings.SenderEmail,
        ["subjectTemplate"] = settings.SubjectTemplate,
    };

    internal const string PasswordAgain = "Die Zugangsdaten haben sich geändert. Gib das Passwort neu ein – das gespeicherte gilt nur für den bisherigen Zugang.";

    /// <summary>
    /// Das gespeicherte Passwort geht nur an den Zugang, für den es eingegeben wurde. Sonst könnte, wer an eine offene
    /// Sitzung kommt, einen eigenen Server eintragen und es sich mit einer Testmail schicken lassen.
    /// </summary>
    internal static bool NeedsPasswordAgain(SmtpSettings? stored, SmtpForm form) =>
        stored?.ProtectedPassword is not null && !form.RemovePassword && string.IsNullOrEmpty(form.NewPassword)
        && (!string.Equals(stored.Host, form.Host.Trim(), StringComparison.OrdinalIgnoreCase) || stored.Port != form.Port || stored.Security != form.Security
            || !string.Equals(stored.UserName, FormRules.Clean(form.UserName), StringComparison.Ordinal));

    internal async Task<SmtpSettings?> LoadAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.SmtpSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == SmtpSettings.SingletonId, cancellationToken);
    }

    /// <summary>Verbindungsdaten für den Versand mit entschlüsseltem Passwort.</summary>
    internal SmtpConnectionSettings ToConnection(SmtpSettings settings) => new()
    {
        Host = settings.Host,
        Port = settings.Port,
        Security = settings.Security,
        UserName = settings.UserName,
        Password = Unprotect(settings.ProtectedPassword),
        SenderName = settings.SenderName,
        SenderEmail = settings.SenderEmail,
    };

    /// <summary>Verbindungsdaten aus dem Formular (für die Testmail); ohne neues Passwort gilt das gespeicherte.</summary>
    internal async Task<SmtpConnectionSettings> ToConnectionAsync(SmtpForm form, CancellationToken cancellationToken = default)
    {
        string? password;
        if (form.RemovePassword)
        {
            password = null;
        }
        else if (!string.IsNullOrEmpty(form.NewPassword))
        {
            password = form.NewPassword;
        }
        else
        {
            password = Unprotect((await LoadAsync(cancellationToken))?.ProtectedPassword);
        }

        return new SmtpConnectionSettings
        {
            Host = form.Host.Trim(),
            Port = form.Port,
            Security = form.Security,
            UserName = FormRules.Clean(form.UserName),
            Password = password,
            SenderName = form.SenderName.Trim(),
            SenderEmail = form.SenderEmail.Trim(),
        };
    }

    private string? Unprotect(string? protectedPassword)
    {
        if (protectedPassword is null)
        {
            return null;
        }

        try
        {
            return protector.Unprotect(protectedPassword);
        }
        catch (CryptographicException ex)
        {
            throw new MailSendException(
                "Das gespeicherte SMTP-Passwort lässt sich nicht mehr entschlüsseln – vermutlich fehlen die Schlüssel im Datenordner. " +
                "Bitte trage das Passwort in den Versand-Einstellungen neu ein.", ex);
        }
    }
}

/// <summary>Versendet Rechnungen und Testmails und merkt sich den Versandstatus je Rechnung.</summary>
public sealed class InvoiceMailService(
    IDbContextFactory<AppDbContext> dbFactory,
    InvoiceService invoices,
    SmtpSettingsService smtpSettings,
    SmtpMailSender sender,
    ArchiveService archive,
    TimeProvider time,
    ILogger<InvoiceMailService> logger)
{
    public const string RecipientField = "Recipient";

    private static readonly EmailAddressAttribute EmailCheck = new();

    /// <param name="invoiceId">Die Rechnung.</param>
    /// <param name="format">Format der angehängten Datei.</param>
    /// <param name="recipient">Empfängeradresse.</param>
    /// <param name="actor">Wer sendet – entscheidet, ob es erlaubt ist, und steht beim archivierten Beleg im Protokoll.</param>
    /// <param name="cancellationToken">Bricht den Versand ab.</param>
    public async Task<ServiceResult> SendInvoiceAsync(int invoiceId, EInvoiceFormat format, string? recipient, Actor actor,
        CancellationToken cancellationToken = default)
    {
        // Vor dem Senden, nicht erst bei der Ablage: Eine Mail lässt sich nicht zurückholen.
        if (!actor.CanWrite)
        {
            return ServiceResult.Fail(ArchiveService.NotAllowed);
        }

        var to = recipient?.Trim();
        if (string.IsNullOrEmpty(to) || !EmailCheck.IsValid(to))
        {
            return ServiceResult.FailAt(RecipientField, "Bitte gib eine gültige Empfängeradresse ein.");
        }

        var settings = await smtpSettings.LoadAsync(cancellationToken);
        if (settings is null)
        {
            return ServiceResult.Fail("Richte zuerst den Versand ein (Einstellungen → Versand).");
        }

        var invoice = await invoices.GetAsync(invoiceId, cancellationToken);
        if (invoice is null)
        {
            return ServiceResult.Fail("Diese Rechnung gibt es nicht mehr.");
        }

        if (!invoice.IsLocked && invoice.LacksExemptionReason)
        {
            return ServiceResult.Fail("Für die Positionen mit 0 % Umsatzsteuer fehlt der Befreiungsgrund. Bearbeite die Rechnung und speichere sie, bevor du sie sendest.");
        }

        var values = new MailTemplateValues(
            invoice.Number,
            invoice.CustomerName,
            GermanFormat.Money(invoice.GrandTotal, invoice.Currency),
            invoice.DueDate is { } due ? GermanFormat.Date(due) : null,
            invoice.Seller.Name);
        GeneratedFile file;
        try
        {
            // Erneut senden im selben Format: genau die Datei aus dem Archiv, die der Kunde schon bekommen hat – nicht eine
            // neu erzeugte, die sich in Kleinigkeiten unterscheiden könnte.
            file = invoice.ArchiveDocumentId is { } archivedId && invoice.SentFormat == format
                   && await archive.ReadAsync(archivedId, cancellationToken) is { } archived
                ? new GeneratedFile(format.FileName(invoice.Number), format.ContentType(), archived.Bytes)
                : invoices.Render(invoice, format);
        }
        catch (EInvoiceWriteException ex)
        {
            return ServiceResult.Fail(ex.Message);
        }
        catch (ArchiveIntegrityException ex)
        {
            return ServiceResult.Fail(ex.Message);
        }

        var mail = new OutgoingMail(
            to,
            invoice.Buyer.ContactName ?? invoice.CustomerName,
            MailTemplate.RenderSubject(settings.SubjectTemplate, values),
            MailTemplate.Render(settings.BodyTemplate, values),
            [new MailAttachment(file.FileName, file.ContentType, file.Content)]);

        string? error = null;
        try
        {
            await sender.SendAsync(smtpSettings.ToConnection(settings), mail, cancellationToken);
        }
        catch (MailSendException ex)
        {
            error = ex.Message;
        }

        // Ab hier ohne Abbruch: Die Mail ist raus (oder endgültig gescheitert). Schließt jemand in diesem Augenblick den
        // Tab, müssen Versandvermerk und Ablage trotzdem entstehen – sonst ginge dieselbe Rechnung ein zweites Mal raus.
        await RecordAttemptAsync(invoiceId, to, format, error, CancellationToken.None);
        if (error is not null)
        {
            return ServiceResult.Fail(error);
        }

        var notice = await ArchiveSentFileAsync(invoice, file, to, actor, CancellationToken.None);
        return ServiceResult.Ok(invoiceId) with { Notice = notice };
    }

    /// <summary>
    /// Für Rechnungen, die versendet wurden, bevor es das Archiv gab, oder deren Ablage beim Versand gescheitert ist: die
    /// Datei im versendeten Format aus den festgeschriebenen Rechnungsdaten erzeugen und ablegen.
    /// </summary>
    public async Task<ServiceResult> ArchiveSentAsync(int invoiceId, Actor actor, CancellationToken cancellationToken = default)
    {
        if (!actor.CanWrite)
        {
            return ServiceResult.Fail(ArchiveService.NotAllowed);
        }

        var invoice = await invoices.GetAsync(invoiceId, cancellationToken);
        if (invoice is null || !invoice.IsLocked)
        {
            return ServiceResult.Fail("Diese Rechnung ist nicht versendet.");
        }

        if (invoice.ArchiveDocumentId is not null)
        {
            return ServiceResult.Ok(invoiceId);
        }

        GeneratedFile file;
        try
        {
            file = invoices.Render(invoice, invoice.SentFormat ?? invoice.PreferredFormat);
        }
        catch (EInvoiceWriteException ex)
        {
            return ServiceResult.Fail(ex.Message);
        }

        try
        {
            var result = await archive.ArchiveAsync(
                new ArchiveUpload(file.FileName, file.Content, ArchiveSource.Dispatch,
                    $"Rechnung {invoice.Number} an {invoice.SentTo}, nachträglich aus den Rechnungsdaten erzeugt", ArchiveDirection.Outgoing),
                actor, cancellationToken);
            if (result.Outcome == ArchiveOutcome.Rejected || result.DocumentId is not { } documentId)
            {
                return ServiceResult.Fail(result.Message ?? "Die Datei ließ sich nicht archivieren.");
            }

            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            await db.Invoices.Where(i => i.Id == invoiceId).ExecuteUpdateAsync(update => update.SetProperty(i => i.ArchiveDocumentId, documentId), cancellationToken);
            return ServiceResult.Ok(invoiceId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DbUpdateException or InvalidOperationException
                                       or Microsoft.Data.Sqlite.SqliteException)
        {
            logger.LogError(ex, "Versendete Rechnung {InvoiceId} ließ sich nicht archivieren", invoiceId);
            return ServiceResult.Fail("Die Datei ließ sich nicht archivieren.");
        }
    }

    /// <summary>
    /// Legt genau die versendete Datei ins Archiv – nicht eine später neu erzeugte. Scheitert das, bleibt die Rechnung
    /// versendet; die Seite sagt dann, was zu tun ist.
    /// </summary>
    private async Task<string?> ArchiveSentFileAsync(Invoice invoice, GeneratedFile file, string recipient, Actor actor, CancellationToken cancellationToken)
    {
        const string manual = "Hole das auf dieser Seite mit „Archivieren“ nach.";
        try
        {
            var result = await archive.ArchiveAsync(
                new ArchiveUpload(file.FileName, file.Content, ArchiveSource.Dispatch, $"Rechnung {invoice.Number} an {recipient}", ArchiveDirection.Outgoing),
                actor, cancellationToken);
            if (result.Outcome == ArchiveOutcome.Rejected || result.DocumentId is not { } documentId)
            {
                logger.LogError("Versendete Rechnung {InvoiceId} wurde nicht archiviert: {Reason}", invoice.Id, result.Message);
                return $"Die Rechnung ist versendet, wurde aber nicht archiviert: {result.Message} {manual}";
            }

            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            await db.Invoices.Where(i => i.Id == invoice.Id).ExecuteUpdateAsync(update => update.SetProperty(i => i.ArchiveDocumentId, documentId), cancellationToken);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DbUpdateException or InvalidOperationException
                                       or Microsoft.Data.Sqlite.SqliteException)
        {
            logger.LogError(ex, "Versendete Rechnung {InvoiceId} ließ sich nicht archivieren", invoice.Id);
            return $"Die Rechnung ist versendet, ließ sich aber nicht archivieren. {manual}";
        }
    }

    /// <summary>
    /// Testmail mit den Angaben aus dem Formular. Nur für Administratoren; das gespeicherte Passwort gilt dabei nur für den
    /// Zugang, für den es gespeichert wurde.
    /// </summary>
    public async Task<ServiceResult> SendTestAsync(SmtpForm form, string? recipient, Actor actor, CancellationToken cancellationToken = default)
    {
        await using (var db = await dbFactory.CreateDbContextAsync(cancellationToken))
        {
            if (!await ArchiveService.IsStillAdminAsync(db, actor, cancellationToken))
            {
                return ServiceResult.Fail(ArchiveService.NotAllowed);
            }
        }

        if (SmtpSettingsService.NeedsPasswordAgain(await smtpSettings.LoadAsync(cancellationToken), form))
        {
            return ServiceResult.FailAt(nameof(SmtpForm.NewPassword), SmtpSettingsService.PasswordAgain);
        }

        var to = recipient?.Trim();
        if (string.IsNullOrEmpty(to) || !EmailCheck.IsValid(to))
        {
            return ServiceResult.FailAt(RecipientField, "Bitte gib eine gültige Adresse ein.");
        }

        try
        {
            var connection = await smtpSettings.ToConnectionAsync(form, cancellationToken);
            var mail = new OutgoingMail(to, null, "Testmail von RechnungsWerk",
                "Hallo,\n\ndiese Testmail zeigt: Der Versand aus RechnungsWerk funktioniert.\n\nViele Grüße\nRechnungsWerk", []);
            await sender.SendAsync(connection, mail, cancellationToken);
            return ServiceResult.Ok();
        }
        catch (MailSendException ex)
        {
            return ServiceResult.Fail(ex.Message);
        }
    }

    private async Task RecordAttemptAsync(int invoiceId, string recipient, EInvoiceFormat format, string? error, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var invoice = await db.Invoices.FirstOrDefaultAsync(i => i.Id == invoiceId, cancellationToken);
        if (invoice is null)
        {
            return;
        }

        var now = time.GetUtcNow().UtcDateTime;
        invoice.LastMailAttemptAt = now;
        invoice.LastMailError = error;
        if (error is null)
        {
            invoice.SentAt = now;
            invoice.SentTo = recipient;
            invoice.SentFormat = format;
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
