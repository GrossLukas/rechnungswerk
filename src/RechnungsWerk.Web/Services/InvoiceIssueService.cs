using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Core.Formatting;
using RechnungsWerk.Core.Invoicing;
using RechnungsWerk.Core.Validation;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;

namespace RechnungsWerk.Web.Services;

/// <summary>
/// Stellt Rechnungen: prüfen, schreiben, ins Archiv legen, sperren – in dieser Reihenfolge. Danach gibt es genau eine Datei,
/// und nur sie geht an den Kunden, ob per E-Mail, über ein Portal oder ausgedruckt.
/// </summary>
public sealed class InvoiceIssueService(
    IDbContextFactory<AppDbContext> dbFactory,
    EInvoiceWriter writer,
    EInvoiceReader reader,
    KositValidatorClient validator,
    ArchiveService archive,
    TimeProvider time,
    ILogger<InvoiceIssueService> logger)
{
    private const string ChangedMeanwhile = "Die Rechnung wurde inzwischen geändert. Sieh sie dir noch einmal an, bevor du sie stellst.";
    private const string AlreadyIssued = "Diese Rechnung ist schon gestellt.";
    private const string NotStored = "Die Datei ließ sich nicht archivieren. Es ist nichts gestellt; bitte versuche es noch einmal.";

    /// <summary>Macht aus dem Entwurf eine gestellte Rechnung. Scheitert ein Schritt, bleibt sie ein Entwurf.</summary>
    /// <param name="invoiceId">Die Rechnung.</param>
    /// <param name="shown">Der Entwurf, wie ihn die Seite zeigt. Weicht der gespeicherte davon ab, wird nichts gestellt: Zurücknehmen
    /// ließe es sich nicht, und niemand hätte gesehen, was hinausgeht.</param>
    /// <param name="format">Das Format der Datei.</param>
    /// <param name="actor">Wer stellt.</param>
    /// <param name="cancellationToken">Bricht ab, solange noch nichts abgelegt ist.</param>
    public async Task<ServiceResult> IssueAsync(int invoiceId, InvoiceDocument shown, EInvoiceFormat format, Actor actor,
        CancellationToken cancellationToken = default)
    {
        if (!actor.CanWrite)
        {
            return ServiceResult.Fail(ArchiveService.NotAllowed);
        }

        await using (var db = await dbFactory.CreateDbContextAsync(cancellationToken))
        {
            var draft = await db.Invoices.AsNoTracking().Include(i => i.Lines).FirstOrDefaultAsync(i => i.Id == invoiceId, cancellationToken);
            if (await RefusalAsync(db, draft, shown, cancellationToken) is { } refusal)
            {
                return refusal;
            }
        }

        // Die amtliche Prüfung kann Sekunden dauern; so lange soll niemand anderes aufs Speichern warten.
        var prepared = await PrepareAsync(shown, format, cancellationToken);
        if (prepared.Problem is { } refused)
        {
            return refused;
        }

        await InvoiceService.Gate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            // Getrennte Abfragen: In einer gemeinsamen käme der Inhalt jedes Anhangs einmal je Position mit.
            var invoice = await db.Invoices.Include(i => i.Lines).Include(i => i.Files).AsSplitQuery()
                .FirstOrDefaultAsync(i => i.Id == invoiceId, cancellationToken);
            return await RefusalAsync(db, invoice, shown, cancellationToken) ?? await ArchiveAndLockAsync(db, invoice!, format, prepared, actor);
        }
        finally
        {
            InvoiceService.Gate.Release();
        }
    }

    /// <summary>Prüft einen Entwurf, ohne ihn zu stellen; der Prüfbericht kommt auch dann mit, wenn alles in Ordnung ist.</summary>
    public async Task<ServiceResult> CheckAsync(int invoiceId, EInvoiceFormat format, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var draft = await db.Invoices.AsNoTracking().Include(i => i.Lines).FirstOrDefaultAsync(i => i.Id == invoiceId, cancellationToken);
        if (await ProblemAsync(db, draft, cancellationToken) is { } problem)
        {
            return ServiceResult.Fail(problem);
        }

        var prepared = await PrepareAsync(await InvoiceService.DocumentAsync(db, draft!, cancellationToken), format, cancellationToken);
        return prepared switch
        {
            { Problem: { Report: null } refused } => refused,
            { Report: { } report } => ServiceResult.Ok(invoiceId) with { Report = report },
            _ => ServiceResult.Fail(prepared.Notice ?? "Die amtliche Prüfung ist nicht eingerichtet."),
        };
    }

    /// <summary>
    /// Hebt eine gestellte Rechnung vollständig auf: Ein Storno mit eigener Nummer und umgekehrten Mengen, sofort gestellt.
    /// Es entsteht als Ganzes oder gar nicht – einen Entwurf davon gibt es nie.
    /// </summary>
    public async Task<ServiceResult> CancelAsync(int invoiceId, string? reason, Actor actor, CancellationToken cancellationToken = default)
    {
        if (!actor.CanWrite)
        {
            return ServiceResult.Fail(ArchiveService.NotAllowed);
        }

        if (reason?.Trim().Length > 500)
        {
            return ServiceResult.FailAt(nameof(Invoice.Note), "Höchstens 500 Zeichen.");
        }

        InvoiceDocument document;
        EInvoiceFormat format;
        await using (var db = await dbFactory.CreateDbContextAsync(cancellationToken))
        {
            var (cancellation, problem) = await BuildCancellationAsync(db, invoiceId, reason, cancellationToken);
            if (cancellation is null)
            {
                return ServiceResult.Fail(problem!);
            }

            format = cancellation.PreferredFormat;
            document = await InvoiceService.DocumentAsync(db, cancellation, cancellationToken);
        }

        var prepared = await PrepareAsync(document, format, cancellationToken);
        if (prepared.Problem is { } refused)
        {
            return refused;
        }

        await InvoiceService.Gate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            var (cancellation, problem) = await BuildCancellationAsync(db, invoiceId, reason, cancellationToken);
            if (cancellation is null)
            {
                return ServiceResult.Fail(problem!);
            }

            var current = await InvoiceService.DocumentAsync(db, cancellation, cancellationToken);
            if (Fingerprint(current) != Fingerprint(document))
            {
                // Inzwischen hat eine andere Rechnung die vorgesehene Nummer bekommen; sonst ändert sich an einem Storno nichts.
                prepared = prepared with { Content = writer.Write(current, format) };
            }

            var profile = await db.CompanyProfiles.FirstAsync(p => p.Id == CompanyProfile.SingletonId, cancellationToken);
            profile.NextInvoiceNumber++;
            db.Invoices.Add(cancellation);
            return await ArchiveAndLockAsync(db, cancellation, format, prepared, actor);
        }
        finally
        {
            InvoiceService.Gate.Release();
        }
    }

    /// <summary>
    /// Für Rechnungen, die versendet wurden, bevor es das Archiv gab, oder deren Ablage damals gescheitert ist: die Datei aus
    /// den festgeschriebenen Rechnungsdaten erzeugen und ablegen.
    /// </summary>
    public async Task<ServiceResult> ArchiveLaterAsync(int invoiceId, Actor actor, CancellationToken cancellationToken = default)
    {
        if (!actor.CanWrite)
        {
            return ServiceResult.Fail(ArchiveService.NotAllowed);
        }

        await InvoiceService.Gate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            var invoice = await db.Invoices.Include(i => i.Lines).FirstOrDefaultAsync(i => i.Id == invoiceId, cancellationToken);
            if (invoice is not { IsLocked: true })
            {
                return ServiceResult.Fail("Diese Rechnung ist nicht gestellt.");
            }

            if (invoice.ArchiveDocumentId is not null)
            {
                return ServiceResult.Ok(invoiceId);
            }

            var format = invoice.IssuedFormat ?? invoice.PreferredFormat;
            // Ohne Logo: Damals gab es keines, und die Datei soll so nah wie möglich an der versendeten liegen.
            var content = writer.Write(invoice.ToDocument(), format);
            var (documentId, problem) = await ArchiveAsync(invoice, format, content, report: null, "nachträglich aus den Rechnungsdaten erzeugt", actor);
            if (problem is not null)
            {
                return ServiceResult.Fail(problem);
            }

            invoice.ArchiveDocumentId = documentId;
            await db.SaveChangesAsync(CancellationToken.None);
            return ServiceResult.Ok(invoiceId);
        }
        catch (EInvoiceWriteException ex)
        {
            return ServiceResult.Fail(ex.Message);
        }
        finally
        {
            InvoiceService.Gate.Release();
        }
    }

    /// <summary>Die gestellte Datei aus dem Archiv – genau die Bytes, die der Kunde bekommt.</summary>
    /// <exception cref="ArchiveIntegrityException">wenn die Datei im Archiv fehlt oder verändert ist.</exception>
    public async Task<GeneratedFile?> FileAsync(int invoiceId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var invoice = await db.Invoices.AsNoTracking().FirstOrDefaultAsync(i => i.Id == invoiceId, cancellationToken);
        return invoice is { IsLocked: true, ArchiveDocumentId: { } documentId } && await archive.ReadAsync(documentId, cancellationToken) is { } archived
            ? new GeneratedFile(FileName(invoice), (invoice.IssuedFormat ?? invoice.PreferredFormat).ContentType(), archived.Bytes)
            : null;
    }

    /// <summary>
    /// PDF zum Ansehen und Drucken. Ein gestelltes ZUGFeRD-PDF ist schon eines; sonst entsteht eine Ansicht aus den
    /// Rechnungsdaten. Ein Entwurf trägt auf jeder Seite einen Vermerk: Ohne ihn wäre auch er eine Rechnung, und die Steuer
    /// darauf würde geschuldet (§ 14c UStG).
    /// </summary>
    /// <exception cref="ArchiveIntegrityException">wenn die Datei im Archiv fehlt oder verändert ist.</exception>
    public async Task<GeneratedFile?> ViewAsync(int invoiceId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var invoice = await db.Invoices.AsNoTracking().Include(i => i.Lines).FirstOrDefaultAsync(i => i.Id == invoiceId, cancellationToken);
        if (invoice is null)
        {
            return null;
        }

        if (invoice is { IssuedFormat: EInvoiceFormat.ZugferdPdf, ArchiveDocumentId: not null })
        {
            return await FileAsync(invoiceId, cancellationToken);
        }

        var name = EInvoiceFormat.ZugferdPdf.FileName(invoice.Number + (invoice.IsLocked ? "_Ansicht" : "_Entwurf"));
        return new GeneratedFile(name, EInvoiceFormat.ZugferdPdf.ContentType(),
            writer.WriteView(await InvoiceService.DocumentAsync(db, invoice, cancellationToken), isDraft: !invoice.IsLocked));
    }

    private static string FileName(Invoice invoice) => (invoice.IssuedFormat ?? invoice.PreferredFormat).FileName(invoice.Number);

    // ------------------------------------------------------------------ Schritte

    /// <param name="Content">Die fertige Datei.</param>
    /// <param name="Report">Ergebnis der amtlichen Prüfung, wenn sie möglich war.</param>
    /// <param name="Notice">Hinweis, wenn sie nicht möglich war.</param>
    /// <param name="Problem">Warum die Rechnung so nicht gestellt werden kann.</param>
    private sealed record Prepared(byte[] Content, ValidationReport? Report = null, string? Notice = null, ServiceResult? Problem = null);

    /// <summary>
    /// Schreibt die Datei und lässt sie amtlich prüfen. Ist der Prüfdienst nicht erreichbar, hält das niemanden auf: Die
    /// eigenen Regeln sind dann schon durchlaufen, und das Archiv zeigt den Beleg als „nicht geprüft“.
    /// </summary>
    private async Task<Prepared> PrepareAsync(InvoiceDocument document, EInvoiceFormat format, CancellationToken cancellationToken)
    {
        byte[] content;
        try
        {
            content = writer.Write(document, format);
        }
        catch (EInvoiceWriteException ex)
        {
            return new Prepared([], Problem: ServiceResult.Fail(ex.Message));
        }

        if (!validator.IsConfigured)
        {
            return new Prepared(content);
        }

        try
        {
            var report = await validator.ValidateAsync(reader.ExtractXml(content, ArchiveFileInspector.MaxFileBytes), cancellationToken);
            return report.IsAcceptable
                ? new Prepared(content, report)
                : new Prepared(content, report, Problem: ServiceResult.Fail("Die amtliche Prüfung hat Fehler gefunden. Die Rechnung ist nicht gestellt.") with { Report = report });
        }
        catch (ValidatorUnavailableException ex)
        {
            logger.LogWarning(ex, "Eine Rechnung wird ohne amtliche Prüfung gestellt");
            return new Prepared(content, Notice: $"Amtlich geprüft ist die Rechnung nicht: {ex.Message}");
        }
    }

    /// <summary>
    /// Ab hier ohne Abbruch: Schließt jemand in diesem Augenblick den Tab, soll keine Datei im Archiv liegen, von der die
    /// Rechnung nichts weiß.
    /// </summary>
    private async Task<ServiceResult> ArchiveAndLockAsync(AppDbContext db, Invoice invoice, EInvoiceFormat format, Prepared prepared, Actor actor)
    {
        var (documentId, problem) = await ArchiveAsync(invoice, format, prepared.Content, prepared.Report, detail: null, actor);
        if (problem is not null)
        {
            return ServiceResult.Fail(problem);
        }

        var now = time.GetUtcNow().UtcDateTime;
        invoice.IssuedAt = now;
        invoice.IssuedFormat = format;
        invoice.PreferredFormat = format;
        invoice.UpdatedAt = now;
        invoice.ArchiveDocumentId = documentId;
        // Version 1.0 schickte auch Entwürfe; ein Fehler von damals sagt über die gestellte Rechnung nichts.
        invoice.LastMailError = null;
        foreach (var file in invoice.Files)
        {
            // Die Beilage steckt jetzt in der archivierten Datei; hier bleibt nur ihr Name.
            file.Content = [];
        }

        try
        {
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is DbUpdateException or Microsoft.Data.Sqlite.SqliteException)
        {
            logger.LogError(ex, "Rechnung {Number} liegt als Beleg {DocumentId} im Archiv, ließ sich aber nicht sperren", invoice.Number, documentId);
            return ServiceResult.Fail($"Die Rechnung ließ sich nicht speichern. Im Archiv liegt sie schon, als Beleg {documentId}. Bitte versuche es noch einmal.");
        }

        return ServiceResult.Ok(invoice.Id) with { Notice = prepared.Notice };
    }

    private async Task<(int? DocumentId, string? Problem)> ArchiveAsync(Invoice invoice, EInvoiceFormat format, byte[] content, ValidationReport? report,
        string? detail, Actor actor)
    {
        try
        {
            var about = $"{invoice.Kind.Title()} {invoice.Number}" + (detail is null ? "" : $", {detail}");
            var result = await archive.ArchiveAsync(
                new ArchiveUpload(format.FileName(invoice.Number), content, ArchiveSource.Dispatch, about, ArchiveDirection.Outgoing) { Validation = report },
                actor, CancellationToken.None);
            return result.Outcome == ArchiveOutcome.Rejected || result.DocumentId is not { } documentId ? (null, result.Message ?? NotStored) : (documentId, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DbUpdateException or InvalidOperationException or ArchiveClockException
                                       or Microsoft.Data.Sqlite.SqliteException)
        {
            logger.LogError(ex, "Rechnung {Number} ließ sich nicht archivieren", invoice.Number);
            return (null, NotStored);
        }
    }

    /// <summary>Warum sich dieser Entwurf nicht stellen lässt – auch, weil er nicht mehr der ist, den die Seite zeigt.</summary>
    private static async Task<ServiceResult?> RefusalAsync(AppDbContext db, Invoice? draft, InvoiceDocument shown, CancellationToken cancellationToken)
    {
        if (draft is { IsLocked: true })
        {
            return ServiceResult.Fail(AlreadyIssued) with { Outdated = true };
        }

        if (await ProblemAsync(db, draft, cancellationToken) is { } problem)
        {
            return ServiceResult.Fail(problem);
        }

        return Fingerprint(await InvoiceService.DocumentAsync(db, draft!, cancellationToken)) == Fingerprint(shown) ? null
            : ServiceResult.Fail(ChangedMeanwhile) with { Outdated = true };
    }

    /// <summary>Was das Formular beim Speichern nicht wissen konnte: Passt die Rechnung noch zu denen, auf die sie sich bezieht?</summary>
    private static async Task<string?> ProblemAsync(AppDbContext db, Invoice? invoice, CancellationToken cancellationToken)
    {
        if (invoice is null)
        {
            return InvoiceService.Gone;
        }

        if (invoice.IsLocked)
        {
            return AlreadyIssued;
        }

        // Entwürfe aus Version 1.1: Dort ging „23.12.26“ noch als Jahr 0026 durch.
        if (!FormRules.IsPlausible(invoice.IssueDate))
        {
            return $"Das Datum {GermanFormat.Date(invoice.IssueDate)} kann nicht stimmen. Bearbeite den Entwurf und prüfe es.";
        }

        return invoice.Kind switch
        {
            InvoiceKind.CreditNote => await CreditNoteProblemAsync(db, invoice, cancellationToken),
            InvoiceKind.Final => await FinalInvoiceProblemAsync(db, invoice, cancellationToken),
            _ => null,
        };
    }

    private static async Task<string?> CreditNoteProblemAsync(AppDbContext db, Invoice creditNote, CancellationToken cancellationToken)
    {
        var original = await db.Invoices.AsNoTracking().FirstOrDefaultAsync(i => i.Id == creditNote.CorrectedInvoiceId, cancellationToken);
        if (await InvoiceService.CreditProblemAsync(db, original, cancellationToken) is { } problem)
        {
            return problem;
        }

        var remaining = original!.GrandTotal - await InvoiceService.CreditedAsync(db, original.Id, cancellationToken);
        return creditNote.GrandTotal <= remaining ? null
            : $"Die Gutschrift ist höher als das, was von Rechnung {original.Number} noch übrig ist ({GermanFormat.Money(remaining, original.Currency)}).";
    }

    private static async Task<string?> FinalInvoiceProblemAsync(AppDbContext db, Invoice final, CancellationToken cancellationToken)
    {
        foreach (var number in final.Prepayments.Where(p => p.CreditTo is null).Select(p => p.Number))
        {
            var partial = await db.Invoices.AsNoTracking().FirstOrDefaultAsync(i => i.Number == number, cancellationToken);
            if (partial is null || await InvoiceService.CancellationNumberAsync(db, partial.Id, cancellationToken) is not null)
            {
                return $"Die Abschlagsrechnung {number} ist inzwischen storniert. Bearbeite die Schlussrechnung, und nimm den Abzug heraus.";
            }

            if (!partial.IsPaid)
            {
                return $"Die Abschlagsrechnung {number} ist nicht mehr als bezahlt markiert. Bearbeite die Schlussrechnung: Abziehen darf sie nur, was bezahlt ist.";
            }

            var others = await InvoiceService.FinalInvoicesAsync(db, number, cancellationToken);
            if (others.FirstOrDefault(i => i.Id != final.Id && i.IsLocked) is { } other)
            {
                return $"Die Abschlagsrechnung {number} zieht schon die Schlussrechnung {other.Number} ab.";
            }

            var deduction = await InvoiceService.DeductionAsync(db, partial, cancellationToken);
            if (!deduction.SequenceEqual(final.Prepayments.Where(p => (p.CreditTo ?? p.Number) == number)))
            {
                return $"Zur Abschlagsrechnung {number} gibt es inzwischen eine Gutschrift. Bearbeite die Schlussrechnung und speichere sie neu, dann stimmt der Abzug.";
            }
        }

        return null;
    }

    private async Task<(Invoice? Cancellation, string? Problem)> BuildCancellationAsync(AppDbContext db, int invoiceId, string? reason, CancellationToken cancellationToken)
    {
        var original = await db.Invoices.AsNoTracking().Include(i => i.Lines).FirstOrDefaultAsync(i => i.Id == invoiceId, cancellationToken);
        if (await InvoiceService.CorrectionProblemAsync(db, original, cancellationToken) is { } problem)
        {
            return (null, problem);
        }

        if (await InvoiceService.CreditedAsync(db, original!.Id, cancellationToken) > 0m)
        {
            return (null, "Zu dieser Rechnung gibt es schon eine Gutschrift; ein Storno gäbe den Betrag doppelt zurück. Schreib über den Rest eine weitere Gutschrift.");
        }

        if (await InvoiceService.IssuedFinalInvoiceAsync(db, original, cancellationToken) is { } final)
        {
            return (null, $"Die Schlussrechnung {final.Number} zieht diese Abschlagsrechnung ab. Storniere zuerst die Schlussrechnung.");
        }

        var profile = await db.CompanyProfiles.AsNoTracking().FirstOrDefaultAsync(p => p.Id == CompanyProfile.SingletonId, cancellationToken);
        if (profile is null)
        {
            return (null, "Lege zuerst dein Firmenprofil an.");
        }

        var today = Display.Today(time);
        if (await InvoiceNumbers.ProblemAsync(db, profile, today.Year, cancellationToken) is { } taken)
        {
            return (null, taken);
        }

        var now = time.GetUtcNow().UtcDateTime;
        var cancellation = new Invoice
        {
            Kind = InvoiceKind.Cancellation,
            Number = InvoiceService.FormatNumber(profile.InvoiceNumberPrefix, profile.NextInvoiceNumber, today.Year),
            IssueDate = today,
            DeliveryDate = original.DeliveryDate,
            ServicePeriodStart = original.ServicePeriodStart,
            ServicePeriodEnd = original.ServicePeriodEnd,
            BuyerReference = original.BuyerReference,
            OrderReference = original.OrderReference,
            ContractReference = original.ContractReference,
            ProjectReference = original.ProjectReference,
            Note = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(),
            TaxExemptionReason = original.TaxExemptionReason,
            DiscountPercent = original.DiscountPercent,
            Currency = original.Currency,
            CorrectedInvoiceId = original.Id,
            CorrectedInvoice = new InvoiceReference(original.Number, original.IssueDate),
            Prepayments = original.Prepayments.Select(p => p with { NetAmount = -p.NetAmount, TaxAmount = -p.TaxAmount }).ToList(),
            DeliverTo = original.DeliverTo,
            CustomerId = original.CustomerId,
            CustomerName = original.CustomerName,
            Seller = InvoiceService.SellerFor(profile, original.Seller),
            Buyer = original.Buyer,
            // Wer die Rechnung in diesem Format lesen konnte, kann es auch beim Storno.
            PreferredFormat = original.IssuedFormat ?? original.PreferredFormat,
            CreatedAt = now,
            UpdatedAt = now,
            Lines = original.Lines.OrderBy(l => l.Position).Select(l => new InvoiceLine
            {
                Position = l.Position,
                Name = l.Name,
                Description = l.Description,
                Quantity = -l.Quantity,
                UnitCode = l.UnitCode,
                UnitPrice = l.UnitPrice,
                DiscountPercent = l.DiscountPercent,
                VatCategory = l.VatCategory,
                VatRate = l.VatRate,
                ServicePeriodStart = l.ServicePeriodStart,
                ServicePeriodEnd = l.ServicePeriodEnd,
            }).ToList(),
        };
        cancellation.UpdateTotals();
        return (cancellation, null);
    }

    /// <summary>Prüfsumme über alles, was in die Datei eingeht – daran zeigt sich, ob sich seit der Prüfung etwas geändert hat.</summary>
    private static string Fingerprint(InvoiceDocument document) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(document)));
}
