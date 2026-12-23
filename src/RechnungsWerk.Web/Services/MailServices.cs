using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Core.Formatting;
using RechnungsWerk.Core.Invoicing;
using RechnungsWerk.Core.Mail;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;

namespace RechnungsWerk.Web.Services;

/// <summary>
/// Speichert den Zugang für den Versand. Passwort und Clientschlüssel werden mit DataProtection verschlüsselt abgelegt, nie
/// an die Oberfläche zurückgegeben und nur für den eigentlichen Versand entschlüsselt.
/// </summary>
public sealed class SmtpSettingsService(IDbContextFactory<AppDbContext> dbFactory, ArchiveLedger ledger, IDataProtectionProvider dataProtection,
    TimeProvider time)
{
    internal const string ProtectorPurpose = "RechnungsWerk.SmtpPassword.v1";
    internal const string SecretProtectorPurpose = "RechnungsWerk.Microsoft365Secret.v1";

    private readonly IDataProtector protector = dataProtection.CreateProtector(ProtectorPurpose);
    private readonly IDataProtector secretProtector = dataProtection.CreateProtector(SecretProtectorPurpose);

    public async Task<(SmtpForm Form, bool HasStoredPassword, bool HasStoredSecret, bool IsConfigured)> LoadFormAsync(CancellationToken cancellationToken = default)
    {
        var settings = await LoadAsync(cancellationToken);
        if (settings is null)
        {
            return (new SmtpForm(), false, false, false);
        }

        var form = new SmtpForm
        {
            Transport = settings.Transport,
            Host = settings.Host,
            Port = settings.Port,
            Security = settings.Security,
            UserName = settings.UserName,
            TenantId = settings.TenantId,
            ClientId = settings.ClientId,
            Mailbox = settings.Mailbox,
            SenderName = settings.SenderName,
            SenderEmail = settings.SenderEmail,
            SubjectTemplate = settings.SubjectTemplate,
            BodyTemplate = settings.BodyTemplate,
            LoadedVersion = settings.UpdatedAt,
        };
        return (form, settings.ProtectedPassword is not null, settings.ProtectedClientSecret is not null, true);
    }

    /// <summary>
    /// Den Versand richtet nur ein Administrator ein: Server und Zugangsdaten entscheiden, wohin Rechnungen gehen. Jede
    /// Änderung kommt ins Protokoll – Passwort und Schlüssel nur als „neu gesetzt“ oder „entfernt“. Die Angaben zum nicht
    /// gewählten Weg bleiben, wie sie sind: Wer den anderen nur ausprobiert, kommt ohne neue Eingabe zurück.
    /// </summary>
    public async Task<ServiceResult> SaveAsync(SmtpForm form, Actor actor, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        if (!await ArchiveService.IsStillAdminAsync(db, actor, cancellationToken))
        {
            return ServiceResult.Fail(ArchiveService.NotAllowed);
        }

        if (ModelCheck.Validate(form) is { Count: > 0 } problems)
        {
            return ServiceResult.Fail(problems);
        }

        var settings = await db.SmtpSettings.FirstOrDefaultAsync(s => s.Id == SmtpSettings.SingletonId, cancellationToken);
        if (form.LoadedVersion is { } loaded && loaded != settings?.UpdatedAt)
        {
            return ServiceResult.Fail(ArchiveSettingsService.ChangedMeanwhile);
        }

        if (AccessProblem(settings, form) is { } problem)
        {
            return problem;
        }

        var before = settings is null ? null : Facts(settings);
        var (bodyBefore, passwordBefore, secretBefore) = (settings?.BodyTemplate ?? MailTemplate.DefaultBody, settings?.ProtectedPassword, settings?.ProtectedClientSecret);
        if (settings is null)
        {
            settings = new SmtpSettings();
            db.SmtpSettings.Add(settings);
        }

        settings.Transport = form.Transport;
        if (form.Transport == MailTransport.Smtp)
        {
            settings.Host = form.Host.Trim();
            settings.Port = form.Port;
            settings.Security = form.Security;
            settings.UserName = FormRules.Clean(form.UserName);
            if (form.RemovePassword)
            {
                settings.ProtectedPassword = null;
            }
            else if (!string.IsNullOrEmpty(form.NewPassword))
            {
                settings.ProtectedPassword = protector.Protect(form.NewPassword);
            }
        }
        else
        {
            settings.TenantId = FormRules.Clean(form.TenantId);
            settings.ClientId = FormRules.Clean(form.ClientId);
            settings.Mailbox = FormRules.Clean(form.Mailbox);
            if (FormRules.Clean(form.NewClientSecret) is { } secret)
            {
                settings.ProtectedClientSecret = secretProtector.Protect(secret);
            }
        }

        settings.SenderName = form.SenderName.Trim();
        settings.SenderEmail = form.SenderEmail.Trim();
        settings.SubjectTemplate = form.SubjectTemplate.Trim();
        settings.BodyTemplate = form.BodyTemplate;
        settings.UpdatedAt = time.GetUtcNow().UtcDateTime;

        var changes = ChangeLog.Between(before, Facts(settings));
        if (settings.ProtectedPassword != passwordBefore)
        {
            changes.Add("password", null, settings.ProtectedPassword is null ? "entfernt" : "neu gesetzt");
        }

        if (settings.ProtectedClientSecret != secretBefore)
        {
            changes.Add("clientSecret", null, "neu gesetzt");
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

    /// <summary>
    /// Die Angaben zum gewählten Weg unter den Namen, unter denen sie im Protokoll stehen – ohne Passwort, Schlüssel und
    /// Mailtext.
    /// </summary>
    private static Dictionary<string, object?> Facts(SmtpSettings settings)
    {
        var facts = new Dictionary<string, object?>(StringComparer.Ordinal) { ["transport"] = settings.Transport };
        if (settings.Transport == MailTransport.Smtp)
        {
            facts["host"] = settings.Host;
            facts["port"] = settings.Port;
            facts["security"] = settings.Security;
            facts["userName"] = settings.UserName;
        }
        else
        {
            facts["tenantId"] = settings.TenantId;
            facts["clientId"] = settings.ClientId;
            facts["mailbox"] = settings.Mailbox;
        }

        facts["senderName"] = settings.SenderName;
        facts["senderEmail"] = settings.SenderEmail;
        facts["subjectTemplate"] = settings.SubjectTemplate;
        return facts;
    }

    internal const string PasswordAgain = "Die Zugangsdaten haben sich geändert. Gib das Passwort neu ein – das gespeicherte gilt nur für den bisherigen Zugang.";
    internal const string SecretAgain = "Die IDs haben sich geändert. Gib den geheimen Schlüssel neu ein – der gespeicherte gehört zur bisherigen Anwendung.";

    /// <summary>Fehlt zum gewählten Weg das Passwort oder der Schlüssel? Gilt fürs Speichern und für die Testmail.</summary>
    internal static ServiceResult? AccessProblem(SmtpSettings? stored, SmtpForm form)
    {
        if (form.Transport == MailTransport.Smtp)
        {
            return NeedsPasswordAgain(stored, form) ? ServiceResult.FailAt(nameof(SmtpForm.NewPassword), PasswordAgain) : null;
        }

        if (!string.IsNullOrWhiteSpace(form.NewClientSecret))
        {
            return null;
        }

        if (stored?.ProtectedClientSecret is null)
        {
            return ServiceResult.FailAt(nameof(SmtpForm.NewClientSecret), "Bitte gib den geheimen Schlüssel ein.");
        }

        return Same(stored.TenantId, form.TenantId) && Same(stored.ClientId, form.ClientId) ? null : ServiceResult.FailAt(nameof(SmtpForm.NewClientSecret), SecretAgain);

        static bool Same(string? left, string? right) => string.Equals(left?.Trim(), right?.Trim(), StringComparison.OrdinalIgnoreCase);
    }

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

    /// <summary>Verbindungsdaten für den Versand mit entschlüsseltem Passwort oder Schlüssel.</summary>
    internal MailConnection ToConnection(SmtpSettings settings) => settings.Transport == MailTransport.Microsoft365
        ? new Microsoft365ConnectionSettings
        {
            TenantId = settings.TenantId ?? "",
            ClientId = settings.ClientId ?? "",
            ClientSecret = UnprotectSecret(settings.ProtectedClientSecret) ?? "",
            Mailbox = settings.Mailbox,
            SenderName = settings.SenderName,
            SenderEmail = settings.SenderEmail,
        }
        : new SmtpConnectionSettings
        {
            Host = settings.Host,
            Port = settings.Port,
            Security = settings.Security,
            UserName = settings.UserName,
            Password = UnprotectPassword(settings.ProtectedPassword),
            SenderName = settings.SenderName,
            SenderEmail = settings.SenderEmail,
        };

    /// <summary>Verbindungsdaten aus dem Formular (für die Testmail); ohne neues Passwort oder neuen Schlüssel gilt der gespeicherte.</summary>
    internal async Task<MailConnection> ToConnectionAsync(SmtpForm form, CancellationToken cancellationToken = default)
    {
        if (form.Transport == MailTransport.Microsoft365)
        {
            return new Microsoft365ConnectionSettings
            {
                TenantId = form.TenantId ?? "",
                ClientId = form.ClientId ?? "",
                ClientSecret = FormRules.Clean(form.NewClientSecret) ?? UnprotectSecret((await LoadAsync(cancellationToken))?.ProtectedClientSecret) ?? "",
                Mailbox = FormRules.Clean(form.Mailbox),
                SenderName = form.SenderName.Trim(),
                SenderEmail = form.SenderEmail.Trim(),
            };
        }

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
            password = UnprotectPassword((await LoadAsync(cancellationToken))?.ProtectedPassword);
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

    private string? UnprotectPassword(string? value) => Unprotect(protector, value,
        "Das gespeicherte SMTP-Passwort lässt sich nicht mehr entschlüsseln – vermutlich fehlen die Schlüssel im Datenordner. " +
        "Bitte trage das Passwort in den Versand-Einstellungen neu ein.");

    private string? UnprotectSecret(string? value) => Unprotect(secretProtector, value,
        "Der gespeicherte geheime Schlüssel für Microsoft 365 lässt sich nicht mehr entschlüsseln – vermutlich fehlen die Schlüssel im Datenordner. " +
        "Bitte trage ihn in den Versand-Einstellungen neu ein.");

    private static string? Unprotect(IDataProtector protector, string? value, string problem)
    {
        if (value is null)
        {
            return null;
        }

        try
        {
            return protector.Unprotect(value);
        }
        catch (CryptographicException ex)
        {
            throw new MailSendException(problem, ex);
        }
    }
}

/// <summary>Versendet gestellte Rechnungen und Testmails und merkt sich den Versandstatus je Rechnung.</summary>
public sealed class InvoiceMailService(
    IDbContextFactory<AppDbContext> dbFactory,
    InvoiceService invoices,
    InvoiceIssueService issuer,
    SmtpSettingsService smtpSettings,
    MailSender sender,
    ArchiveLedger ledger,
    TimeProvider time,
    ILogger<InvoiceMailService> logger)
{
    public const string RecipientField = "Recipient";
    public const string SubjectField = "Subject";
    public const string BodyField = "Body";

    /// <summary>Vorschlag für Betreff und Text, oder <c>null</c>, solange kein Versand eingerichtet ist.</summary>
    public async Task<MailText?> SuggestAsync(Invoice invoice, CancellationToken cancellationToken = default) =>
        await smtpSettings.LoadAsync(cancellationToken) is { } settings
            ? InvoiceMail.Suggest(invoice.ToDocument(), settings.SubjectTemplate, settings.BodyTemplate)
            : null;

    /// <summary>
    /// Sendet die Rechnung als Anhang. Ein Entwurf wird dabei zuerst gestellt; verschickt wird immer genau die Datei aus dem
    /// Archiv. Kommt die Mail nicht durch, bleibt die Rechnung gestellt und lässt sich noch einmal senden.
    /// </summary>
    /// <param name="invoiceId">Die Rechnung.</param>
    /// <param name="draft">Der Entwurf, wie ihn die Seite zeigt; leer, wenn sie eine gestellte Rechnung zeigt. Hat ihn inzwischen jemand
    /// anderes gestellt, geht keine zweite Mail hinaus.</param>
    /// <param name="format">Format, in dem ein Entwurf gestellt wird; für eine gestellte Rechnung ohne Bedeutung.</param>
    /// <param name="recipient">Empfängeradresse.</param>
    /// <param name="text">Betreff und Text; ohne Angabe gilt der Vorschlag.</param>
    /// <param name="actor">Wer sendet – entscheidet, ob es erlaubt ist, und steht im Protokoll.</param>
    /// <param name="cancellationToken">Bricht den Versand ab.</param>
    public async Task<ServiceResult> SendInvoiceAsync(int invoiceId, InvoiceDocument? draft, EInvoiceFormat format, string? recipient, MailText? text,
        Actor actor, CancellationToken cancellationToken = default)
    {
        // Alles, was am Versand scheitern könnte, vor dem Stellen: Das lässt sich nicht zurücknehmen.
        if (!actor.CanWrite)
        {
            return ServiceResult.Fail(ArchiveService.NotAllowed);
        }

        var to = EmailAddresses.Readable(recipient);
        if (!EmailAddresses.IsValid(to))
        {
            return ServiceResult.FailAt(RecipientField, "Bitte gib eine gültige Empfängeradresse ein.");
        }

        if (text is { Subject: var subject } && string.IsNullOrWhiteSpace(subject))
        {
            return ServiceResult.FailAt(SubjectField, "Bitte gib einen Betreff ein.");
        }

        if (text is { Body: var body } && string.IsNullOrWhiteSpace(body))
        {
            return ServiceResult.FailAt(BodyField, "Bitte gib einen Text ein.");
        }

        var settings = await smtpSettings.LoadAsync(cancellationToken);
        if (settings is null)
        {
            return ServiceResult.Fail("Richte zuerst den Versand ein (Einstellungen → Versand).");
        }

        MailConnection connection;
        try
        {
            connection = smtpSettings.ToConnection(settings);
        }
        catch (MailSendException ex)
        {
            return ServiceResult.Fail(ex.Message);
        }

        var invoice = await invoices.GetAsync(invoiceId, cancellationToken);
        if (invoice is null)
        {
            return ServiceResult.Fail(InvoiceService.Gone);
        }

        var ready = draft is null ? await issuer.ArchiveLaterAsync(invoiceId, actor, cancellationToken)
            : await issuer.IssueAsync(invoiceId, draft, format, actor, cancellationToken);
        if (!ready.Succeeded)
        {
            return ready;
        }

        GeneratedFile? file;
        try
        {
            file = await issuer.FileAsync(invoiceId, cancellationToken);
        }
        catch (ArchiveIntegrityException ex)
        {
            return ServiceResult.Fail(ex.Message);
        }

        if (file is null)
        {
            return ServiceResult.Fail("Die Datei zu dieser Rechnung liegt nicht mehr im Archiv.");
        }

        var message = text ?? InvoiceMail.Suggest(invoice.ToDocument(), settings.SubjectTemplate, settings.BodyTemplate);
        var mail = new OutgoingMail(to, invoice.Buyer.ContactName ?? invoice.CustomerName, message.Subject.ReplaceLineEndings(" ").Trim(), message.Body,
            [new MailAttachment(file.FileName, file.ContentType, file.Content)]);

        string? error = null;
        try
        {
            await sender.SendAsync(connection, mail, cancellationToken);
        }
        catch (MailSendException ex)
        {
            error = ex.Message;
        }

        // Ab hier ohne Abbruch: Die Mail ist raus (oder endgültig gescheitert). Schließt jemand in diesem Augenblick den Tab,
        // muss der Versandvermerk trotzdem entstehen – sonst ginge dieselbe Rechnung ein zweites Mal raus.
        await RecordAttemptAsync(invoiceId, to, error, actor);
        return error is null ? ServiceResult.Ok(invoiceId) with { Notice = ready.Notice }
            : ServiceResult.Fail(draft is null ? error : $"Die Rechnung ist gestellt, die E-Mail ging aber nicht raus. {error}");
    }

    /// <summary>Die Mail ging nicht raus, und die Rechnung kommt jetzt anders zum Kunden: Dann ist der Fehler erledigt.</summary>
    public async Task<ServiceResult> SettleFailureAsync(int invoiceId, Actor actor, CancellationToken cancellationToken = default)
    {
        if (!actor.CanWrite)
        {
            return ServiceResult.Fail(ArchiveService.NotAllowed);
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        await db.Invoices.Where(i => i.Id == invoiceId)
            .ExecuteUpdateAsync(update => update.SetProperty(i => i.LastMailError, (string?)null), cancellationToken);
        return ServiceResult.Ok(invoiceId);
    }

    /// <summary>
    /// Testmail mit den Angaben aus dem Formular. Nur für Administratoren; gespeichertes Passwort und gespeicherter Schlüssel
    /// gelten dabei nur für den Zugang, für den sie gespeichert wurden.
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

        if (SmtpSettingsService.AccessProblem(await smtpSettings.LoadAsync(cancellationToken), form) is { } problem)
        {
            return problem;
        }

        var to = EmailAddresses.Readable(recipient);
        if (!EmailAddresses.IsValid(to))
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

    private async Task RecordAttemptAsync(int invoiceId, string recipient, string? error, Actor actor)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var now = time.GetUtcNow().UtcDateTime;
        var invoice = db.Invoices.Where(i => i.Id == invoiceId);
        if (error is not null)
        {
            await invoice.ExecuteUpdateAsync(update => update.SetProperty(i => i.LastMailAttemptAt, now).SetProperty(i => i.LastMailError, error));
            return;
        }

        await invoice.ExecuteUpdateAsync(update => update.SetProperty(i => i.LastMailAttemptAt, now).SetProperty(i => i.LastMailError, (string?)null)
            .SetProperty(i => i.SentAt, now).SetProperty(i => i.SentTo, recipient));
        await RecordSentAsync(invoiceId, recipient, actor);
    }

    /// <summary>Wer wann an wen gesendet hat, steht beim Beleg im Protokoll. Scheitert das, ist die Mail trotzdem raus.</summary>
    private async Task RecordSentAsync(int invoiceId, string recipient, Actor actor)
    {
        try
        {
            if (await ledger.ClockProblemAsync() is not null)
            {
                ledger.Defer(actor, ArchiveAction.InvoiceSent, new { recipient });
                return;
            }

            await ledger.RunAsync(async (db, journal) =>
            {
                var documentId = await db.Invoices.Where(i => i.Id == invoiceId).Select(i => i.ArchiveDocumentId).FirstOrDefaultAsync();
                var document = await db.ArchiveDocuments.AsNoTracking().FirstAsync(d => d.Id == documentId);
                await journal.AppendAsync(actor, ArchiveAction.InvoiceSent, document, new { recipient }, CancellationToken.None);
                return true;
            });
        }
        catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException or ArchiveClockException or Microsoft.Data.Sqlite.SqliteException)
        {
            logger.LogError(ex, "Der Versand von Rechnung {InvoiceId} ließ sich nicht im Protokoll festhalten", invoiceId);
        }
    }
}
