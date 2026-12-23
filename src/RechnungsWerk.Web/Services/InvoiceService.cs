using System.Globalization;
using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Core.Invoicing;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;

namespace RechnungsWerk.Web.Services;

public sealed record GeneratedFile(string FileName, string ContentType, byte[] Content);

/// <summary>Wo eine Rechnung steht: vom Entwurf bis zur Zahlung.</summary>
public enum InvoiceState
{
    Draft,

    /// <summary>Gestellt, der Kunde hat noch nicht bezahlt.</summary>
    Open,

    Overdue,
    Paid,
    Cancelled,

    /// <summary>Gestellt, aber es ist nichts zu zahlen: Storno, Gutschrift oder eine Rechnung, die Abschläge oder Gutschriften ganz decken.</summary>
    Settled,
}

/// <summary>Eine Rechnung mit dem, was sich erst aus Storno, Gutschriften und Datum ergibt.</summary>
/// <param name="Invoice">Die Rechnung, in der Liste ohne ihre Positionen.</param>
/// <param name="State">Wo sie steht.</param>
/// <param name="OpenAmount">Was der Kunde noch zu zahlen hat; Abschläge und Gutschriften sind abgezogen.</param>
public sealed record InvoiceRow(Invoice Invoice, InvoiceState State, decimal OpenAmount)
{
    /// <summary>Um diesen Betrag geht es hier: bei einer Schlussrechnung ohne die Abschläge, bei einer Gutschrift negativ.</summary>
    public decimal Amount => AmountOf(Invoice);

    /// <summary>Die Mail mit der Rechnung ging nicht raus, und seitdem hat sich das nicht erledigt.</summary>
    public bool MailFailed => State is not InvoiceState.Paid and not InvoiceState.Cancelled && Invoice is { SentAt: null, LastMailError: not null };

    internal static decimal AmountOf(Invoice invoice) =>
        (invoice.GrandTotal - invoice.Prepayments.Sum(p => p.GrossAmount)) * (invoice.Kind == InvoiceKind.CreditNote ? -1 : 1);
}

/// <summary>Eine Rechnung, die mit einer anderen zusammenhängt; der Betrag ist der aus der Liste.</summary>
public sealed record RelatedInvoice(int Id, string Number, InvoiceKind Kind, DateOnly IssueDate, decimal Amount, bool IsIssued, bool IsPaid)
{
    /// <summary>Bei einem Abschlag, der abgezogen wird: Vom Betrag ist schon weg, was davon gutgeschrieben ist.</summary>
    public bool AfterCredit { get; init; }

    internal static RelatedInvoice From(Invoice invoice) => new(invoice.Id, invoice.Number, invoice.Kind, invoice.IssueDate,
        InvoiceRow.AmountOf(invoice), invoice.IsLocked, invoice.IsPaid);
}

/// <summary>Eine gestellte Abschlagsrechnung und was eine Schlussrechnung für sie abzieht.</summary>
internal sealed record OpenPartialInvoice(Invoice Invoice, IReadOnlyList<Prepayment> Deduction)
{
    public decimal Remaining => Deduction.Sum(p => p.GrossAmount);
}

/// <param name="Corrected">Bei Storno und Gutschrift: die Rechnung, um die es geht.</param>
/// <param name="Cancellation">Das Storno zu dieser Rechnung.</param>
/// <param name="CreditNotes">Gutschriften zu dieser Rechnung, auch Entwürfe.</param>
/// <param name="FinalInvoices">Schlussrechnungen, die diese Abschlagsrechnung abziehen, auch Entwürfe.</param>
/// <param name="PartialInvoices">Abschlagsrechnungen, die diese Schlussrechnung abzieht.</param>
public sealed record InvoiceLinks(
    RelatedInvoice? Corrected,
    RelatedInvoice? Cancellation,
    IReadOnlyList<RelatedInvoice> CreditNotes,
    IReadOnlyList<RelatedInvoice> FinalInvoices,
    IReadOnlyList<RelatedInvoice> PartialInvoices)
{
    /// <summary>Wie viel sich zu dieser Rechnung noch gutschreiben lässt; Entwürfe zählen nicht.</summary>
    public decimal Creditable(Invoice invoice) => invoice.GrandTotal + CreditNotes.Where(i => i.IsIssued).Sum(i => i.Amount);
}

public sealed class InvoiceService(IDbContextFactory<AppDbContext> dbFactory, ArchiveLedger ledger, TimeProvider time)
{
    internal const string Gone = "Diese Rechnung gibt es nicht mehr.";
    internal const string Locked = "Diese Rechnung ist gestellt und lässt sich nicht mehr ändern. Storniere sie, oder schreib eine Gutschrift dazu.";
    internal const string ChangedMeanwhile = "Dieser Entwurf wurde inzwischen geändert. Lade die Seite neu und trage deine Änderung noch einmal ein.";

    /// <summary>
    /// Ein Prozess, eine SQLite-Datei: Dieses Tor hält den Nummernkreis ohne Lücken und Doppelvergabe – und sorgt dafür,
    /// dass sich eine Rechnung nicht ändert, während sie gestellt wird.
    /// </summary>
    internal static readonly SemaphoreSlim Gate = new(1, 1);

    public async Task<List<InvoiceRow>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var invoices = await db.Invoices.AsNoTracking()
            .OrderByDescending(i => i.IssueDate)
            .ThenByDescending(i => i.Id)
            .ToListAsync(cancellationToken);
        var cancelled = invoices.Where(i => i is { Kind: InvoiceKind.Cancellation, IsLocked: true }).Select(i => i.CorrectedInvoiceId).ToHashSet();
        var credited = invoices.Where(i => i is { Kind: InvoiceKind.CreditNote, IsLocked: true }).ToLookup(i => i.CorrectedInvoiceId, i => i.GrandTotal);
        var today = Display.Today(time);
        return invoices.Select(i => Row(i, cancelled.Contains(i.Id), credited[i.Id].Sum(), today)).ToList();
    }

    /// <summary>Wo eine einzelne Rechnung steht.</summary>
    public InvoiceRow Row(Invoice invoice, InvoiceLinks links) =>
        Row(invoice, links.Cancellation is not null, -links.CreditNotes.Where(i => i.IsIssued).Sum(i => i.Amount), Display.Today(time));

    private static InvoiceRow Row(Invoice invoice, bool isCancelled, decimal credited, DateOnly today)
    {
        var open = invoice is { ExpectsPayment: true, PaidAt: null } && !isCancelled ? Math.Max(invoice.DuePayable - credited, 0m) : 0m;
        var state = invoice switch
        {
            { IsLocked: false } => InvoiceState.Draft,
            _ when isCancelled => InvoiceState.Cancelled,
            { PaidAt: not null } => InvoiceState.Paid,
            { DueDate: { } due } when open > 0m && due < today => InvoiceState.Overdue,
            _ when open > 0m => InvoiceState.Open,
            _ when invoice.PaymentMethod.IsAlreadyPaid() && !invoice.Kind.IsCorrection() => InvoiceState.Paid,
            _ => InvoiceState.Settled,
        };
        return new InvoiceRow(invoice, state, open);
    }

    public async Task<Invoice?> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.Invoices.AsNoTracking().Include(i => i.Lines).FirstOrDefaultAsync(i => i.Id == id, cancellationToken);
    }

    /// <summary>Alle Rechnungen, die mit dieser zusammenhängen.</summary>
    public async Task<InvoiceLinks> LinksAsync(Invoice invoice, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var corrected = invoice.CorrectedInvoiceId is { } id
            ? await db.Invoices.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, cancellationToken)
            : null;
        var corrections = await db.Invoices.AsNoTracking().Where(i => i.CorrectedInvoiceId == invoice.Id).OrderBy(i => i.Id).ToListAsync(cancellationToken);
        var finals = invoice.Kind == InvoiceKind.Partial ? await FinalInvoicesAsync(db, invoice.Number, cancellationToken) : [];
        // Ein Storno hebt den Abzug auf; es zieht nicht selbst etwas ab.
        var deducted = (invoice.Kind == InvoiceKind.Final ? invoice.Prepayments : []).ToLookup(p => p.CreditTo ?? p.Number, p => p.GrossAmount);
        var numbers = deducted.Select(d => d.Key).ToList();
        var partials = numbers.Count > 0
            ? await db.Invoices.AsNoTracking().Where(i => numbers.Contains(i.Number)).OrderBy(i => i.IssueDate).ThenBy(i => i.Id).ToListAsync(cancellationToken)
            : [];

        return new InvoiceLinks(
            corrected is null ? null : RelatedInvoice.From(corrected),
            corrections.Where(i => i is { Kind: InvoiceKind.Cancellation, IsLocked: true }).Select(RelatedInvoice.From).FirstOrDefault(),
            corrections.Where(i => i.Kind == InvoiceKind.CreditNote).Select(RelatedInvoice.From).ToList(),
            finals.Select(RelatedInvoice.From).ToList(),
            partials.Select(i => RelatedInvoice.From(i) with { Amount = deducted[i.Number].Sum(), AfterCredit = deducted[i.Number].Count() > 1 }).ToList());
    }

    /// <summary>Vorschlag für eine neue Rechnung: heute, Fälligkeit nach dem Zahlungsziel aus dem Firmenprofil.</summary>
    public InvoiceForm NewForm(CompanyProfile profile)
    {
        var today = Display.Today(time);
        return new InvoiceForm
        {
            IssueDate = today,
            DeliveryDate = today,
            DueDate = today.AddDays(profile.DefaultPaymentDays),
            PaidAt = today,
            Lines = [new InvoiceLineForm()],
        };
    }

    /// <summary>Das Formular zu einem Entwurf, mit seinen Beilagen (ohne deren Inhalt).</summary>
    public async Task<InvoiceForm?> EditFormAsync(int id, CancellationToken cancellationToken = default)
    {
        if (await GetAsync(id, cancellationToken) is not { } invoice)
        {
            return null;
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var numbers = invoice.Prepayments.Where(p => p.CreditTo is null).Select(p => p.Number).ToList();
        var form = InvoiceForm.From(invoice);
        form.PartialInvoiceIds = await db.Invoices.AsNoTracking().Where(i => numbers.Contains(i.Number)).Select(i => i.Id).ToListAsync(cancellationToken);
        form.Files = await db.InvoiceFiles.AsNoTracking().Where(f => f.InvoiceId == id).OrderBy(f => f.Position)
            .Select(f => new InvoiceFileForm { Id = f.Id, FileName = f.FileName, Description = f.Description, Size = f.Size })
            .ToListAsync(cancellationToken);
        return form;
    }

    /// <summary>
    /// Eine neue Rechnung mit denselben Angaben – für wiederkehrende Rechnungen und nach einem Storno. Datum und Fälligkeit
    /// sind neu; Beilagen gehören zur alten Rechnung und kommen nicht mit. Die Vorlage eines Stornos oder einer Gutschrift
    /// ist die Rechnung, um die es dort geht.
    /// </summary>
    public async Task<InvoiceForm?> CopyFormAsync(int id, CompanyProfile profile, CancellationToken cancellationToken = default)
    {
        var invoice = await GetAsync(id, cancellationToken);
        if (invoice is { CorrectedInvoiceId: { } original })
        {
            invoice = await GetAsync(original, cancellationToken);
        }

        if (invoice is null)
        {
            return null;
        }

        var form = InvoiceForm.From(invoice);
        var fresh = NewForm(profile);
        form.Id = null;
        form.IssueDate = fresh.IssueDate;
        form.ServiceMode = fresh.ServiceMode;
        // Bei einem Abschlag steht die Leistung meist noch aus; der Vorschlag „heute“ wäre dann falsch.
        form.DeliveryDate = form.Kind == InvoiceKind.Partial ? null : fresh.DeliveryDate;
        form.ServicePeriodStart = null;
        form.ServicePeriodEnd = null;
        form.Lines.ForEach(l => (l.ServicePeriodStart, l.ServicePeriodEnd) = (null, null));
        form.DueDate = fresh.DueDate;
        form.PaidAt = fresh.PaidAt;
        if (form is { Kind: InvoiceKind.Final, CustomerId: { } customerId })
        {
            // Abzuziehen ist, was bezahlt und frei ist: nach einem Storno wieder dieselben Abschläge, sonst wie immer alle.
            var open = (await OpenPartialInvoicesAsync(customerId, null, cancellationToken)).Where(p => p.IsPaid).ToList();
            var again = open.Where(p => invoice.Prepayments.Any(d => d.Number == p.Number)).ToList();
            form.PartialInvoiceIds = (again.Count > 0 ? again : open).Select(p => p.Id).ToList();
        }

        return form;
    }

    /// <summary>Entwurf einer Gutschrift: die Positionen der Rechnung, aus denen man streicht, was bleiben soll.</summary>
    public async Task<(InvoiceForm? Form, string? Problem)> CreditNoteFormAsync(int correctedInvoiceId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var original = await db.Invoices.AsNoTracking().Include(i => i.Lines).FirstOrDefaultAsync(i => i.Id == correctedInvoiceId, cancellationToken);
        if (await CreditProblemAsync(db, original, cancellationToken) is { } problem)
        {
            return (null, problem);
        }

        if (await CreditedAsync(db, original!.Id, cancellationToken) >= original.GrandTotal)
        {
            return (null, "Diese Rechnung ist schon ganz gutgeschrieben.");
        }

        var form = InvoiceForm.From(original);
        form.Id = null;
        form.Kind = InvoiceKind.CreditNote;
        form.CorrectedInvoiceId = original.Id;
        form.IssueDate = Display.Today(time);
        form.DueDate = null;
        form.PaymentTerms = null;
        form.PaymentMethod = PaymentMethod.Transfer;
        form.CashDiscounts = [];
        form.Note = null;
        form.RetentionNotice = false;
        return (form, null);
    }

    /// <summary>Gestellte Abschlagsrechnungen dieses Kunden, die noch keine Schlussrechnung abzieht – mit dem, was davon abzuziehen ist.</summary>
    public async Task<List<RelatedInvoice>> OpenPartialInvoicesAsync(int customerId, int? forInvoiceId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var partials = await OpenPartialInvoicesAsync(db, customerId, forInvoiceId, cancellationToken);
        return partials.Select(p => RelatedInvoice.From(p.Invoice) with { Amount = p.Remaining, AfterCredit = p.Deduction.Count > 1 }).ToList();
    }

    /// <summary>
    /// Abschläge des Kunden, die dieser Entwurf einer Schlussrechnung nicht abzieht. Gehört einer davon zum selben Auftrag,
    /// verlangte sie sein Geld ein zweites Mal, und die Steuer darauf wäre doppelt geschuldet (UStAE 14.8 Abs. 10).
    /// </summary>
    public async Task<List<RelatedInvoice>> LeftOutPartialsAsync(Invoice invoice, CancellationToken cancellationToken = default)
    {
        if (invoice is not { Kind: InvoiceKind.Final, IsLocked: false, CustomerId: { } customerId })
        {
            return [];
        }

        var deducted = invoice.Prepayments.Select(p => p.Number).ToHashSet();
        return (await OpenPartialInvoicesAsync(customerId, invoice.Id, cancellationToken)).Where(p => !deducted.Contains(p.Number)).ToList();
    }

    /// <summary>Sollte jemand die nächste Nummer prüfen, bevor er eine neue Rechnung schreibt? Siehe <see cref="InvoiceNumbers"/>.</summary>
    public async Task<NumberCheck?> NumberToCheckAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var profile = await db.CompanyProfiles.AsNoTracking().FirstOrDefaultAsync(p => p.Id == CompanyProfile.SingletonId, cancellationToken);
        return profile is null ? null : await InvoiceNumbers.CheckAsync(db, profile, Display.Today(time).Year, cancellationToken);
    }

    public static string FormatNumber(string? prefix, int counter, int year) =>
        FormatPrefix(prefix, year) + counter.ToString("0000", CultureInfo.InvariantCulture);

    internal static string FormatPrefix(string? prefix, int year) =>
        (prefix ?? "").Replace("{Jahr}", year.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);

    public async Task<ServiceResult> SaveAsync(InvoiceForm form, Actor actor, CancellationToken cancellationToken = default)
    {
        if (!actor.CanWrite)
        {
            return ServiceResult.Fail(ArchiveService.NotAllowed);
        }

        await Gate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            var profile = await db.CompanyProfiles.FirstOrDefaultAsync(p => p.Id == CompanyProfile.SingletonId, cancellationToken);
            if (profile is null)
            {
                return ServiceResult.Fail("Lege zuerst dein Firmenprofil an.");
            }

            var existing = form.Id is { } id ? await db.Invoices.Include(i => i.Lines).FirstOrDefaultAsync(i => i.Id == id, cancellationToken) : null;
            if (form.Id is not null && existing is null)
            {
                return ServiceResult.Fail(Gone);
            }

            if (existing is { IsLocked: true })
            {
                return ServiceResult.Fail(Locked);
            }

            if (existing is not null && existing.UpdatedAt != form.LoadedVersion)
            {
                return ServiceResult.Fail(ChangedMeanwhile);
            }

            // Ein Storno schreibt das Programm selbst; und aus einer Rechnung wird keine Gutschrift.
            if (form.Kind == InvoiceKind.Cancellation || (existing is not null && existing.Kind.IsCorrection() != form.Kind.IsCorrection()))
            {
                return ServiceResult.Fail("Die Art dieser Rechnung lässt sich nicht ändern.");
            }

            Invoice? original = null;
            if (form.Kind == InvoiceKind.CreditNote)
            {
                original = await db.Invoices.AsNoTracking().FirstOrDefaultAsync(i => i.Id == form.CorrectedInvoiceId, cancellationToken);
                if (await CreditProblemAsync(db, original, cancellationToken) is { } problem)
                {
                    return ServiceResult.Fail(problem);
                }
            }

            var context = new SaveContext(profile, original);
            var errors = form.Validate(context.IsSmallBusiness);
            if (original is null)
            {
                context.Customer = form.CustomerId is { } customerId
                    ? await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == customerId, cancellationToken)
                    : null;
                if (form.CustomerId is not null && context.Customer is null)
                {
                    errors.Add(new FieldError(nameof(InvoiceForm.CustomerId), "Den gewählten Kunden gibt es nicht mehr."));
                }
            }

            if (!FormRules.IsPlausibleIssueDate(form.IssueDate, Display.Today(time)) && errors.All(e => e.Field != nameof(InvoiceForm.IssueDate)))
            {
                errors.Add(new FieldError(nameof(InvoiceForm.IssueDate), FormRules.CheckDate));
            }

            if (form.IsPaid && errors.All(e => e.Field != nameof(InvoiceForm.PaidAt)) && PaymentDateProblem(form.PaidAt) is { } paymentProblem)
            {
                errors.Add(new FieldError(nameof(InvoiceForm.PaidAt), paymentProblem));
            }

            if (form.Kind == InvoiceKind.Final && form.PartialInvoiceIds.Count > 0 && context.Customer is { } buyer)
            {
                context.Partials = (await OpenPartialInvoicesAsync(db, buyer.Id, form.Id, cancellationToken))
                    .Where(p => form.PartialInvoiceIds.Contains(p.Invoice.Id)).ToList();
                if (context.Partials.Count != form.PartialInvoiceIds.Distinct().Count())
                {
                    errors.Add(new FieldError(nameof(InvoiceForm.PartialInvoiceIds),
                        "Eine der Abschlagsrechnungen lässt sich nicht mehr abziehen: Sie ist storniert, ganz gutgeschrieben oder steht schon in einer anderen Schlussrechnung."));
                }

                // Abzusetzen sind nur vereinnahmte Teilentgelte (§ 14 Abs. 5 Satz 2 UStG).
                foreach (var partial in context.Partials.Where(p => !p.Invoice.IsPaid))
                {
                    if (PaymentDateProblem(form.PartialsPaidAt.GetValueOrDefault(partial.Invoice.Id)) is { } problem)
                    {
                        errors.Add(new FieldError($"{nameof(InvoiceForm.PartialsPaidAt)}[{partial.Invoice.Id}]", problem));
                    }
                }
            }

            if (errors.Count > 0)
            {
                return ServiceResult.Fail(errors);
            }

            var now = time.GetUtcNow().UtcDateTime;
            var invoice = existing;
            if (invoice is null)
            {
                if (await InvoiceNumbers.ProblemAsync(db, profile, form.IssueDate.Year, cancellationToken) is { } taken)
                {
                    return ServiceResult.Fail(taken);
                }

                var number = FormatNumber(profile.InvoiceNumberPrefix, profile.NextInvoiceNumber, form.IssueDate.Year);
                invoice = new Invoice { Number = number, CreatedAt = now, Seller = context.Seller, Buyer = context.Buyer };
                db.Invoices.Add(invoice);
                profile.NextInvoiceNumber++;
            }
            else
            {
                db.InvoiceLines.RemoveRange(invoice.Lines);
                await db.Entry(invoice).Collection(i => i.Files).LoadAsync(cancellationToken);
            }

            Apply(form, invoice, context, now);
            if (invoice is { Kind: not InvoiceKind.Cancellation, GrandTotal: < 0m })
            {
                return ServiceResult.FailAt(nameof(InvoiceForm.Lines), "Der Gesamtbetrag ist negativ. Um Geld zurückzugeben, schreib eine Gutschrift zur ursprünglichen Rechnung.");
            }

            foreach (var partial in context.Partials.Where(p => !p.Invoice.IsPaid))
            {
                (await db.Invoices.FirstAsync(i => i.Id == partial.Invoice.Id, cancellationToken)).PaidAt = form.PartialsPaidAt[partial.Invoice.Id];
            }

            await db.SaveChangesAsync(cancellationToken);
            return ServiceResult.Ok(invoice.Id);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Löscht einen Entwurf. Seine Nummer fehlt danach im Nummernkreis – das Protokoll sagt, warum.</summary>
    public async Task<ServiceResult> DeleteAsync(int id, Actor actor, CancellationToken cancellationToken = default)
    {
        if (!actor.CanWrite)
        {
            return ServiceResult.Fail(ArchiveService.NotAllowed);
        }

        await Gate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            var invoice = await db.Invoices.FirstOrDefaultAsync(i => i.Id == id, cancellationToken);
            if (invoice is null)
            {
                return ServiceResult.Ok();
            }

            if (invoice.IsLocked)
            {
                return ServiceResult.Fail("Gestellte Rechnungen kannst du nicht löschen. Storniere sie stattdessen.");
            }

            db.Invoices.Remove(invoice);
            await ledger.SaveAsync(db, actor, ArchiveAction.DraftDeleted,
                new { number = invoice.Number, partner = invoice.CustomerName, grossAmount = invoice.GrandTotal }, cancellationToken);
            return ServiceResult.Ok();
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Merkt vor, wann der Kunde bezahlt hat; ohne Datum ist die Rechnung wieder offen.</summary>
    public async Task<ServiceResult> SetPaidAsync(int id, DateOnly? paidAt, Actor actor, CancellationToken cancellationToken = default)
    {
        if (!actor.CanWrite)
        {
            return ServiceResult.Fail(ArchiveService.NotAllowed);
        }

        if (paidAt is not null && PaymentDateProblem(paidAt) is { } problem)
        {
            return ServiceResult.FailAt(nameof(Invoice.PaidAt), problem);
        }

        await Gate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            var invoice = await db.Invoices.FirstOrDefaultAsync(i => i.Id == id, cancellationToken);
            if (invoice is null)
            {
                return ServiceResult.Fail(Gone);
            }

            if (!invoice.ExpectsPayment)
            {
                return ServiceResult.Fail("Zu dieser Rechnung ist keine Zahlung zu erwarten.");
            }

            invoice.PaidAt = paidAt;
            await db.SaveChangesAsync(cancellationToken);
            return ServiceResult.Ok(id);
        }
        finally
        {
            Gate.Release();
        }
    }

    private string? PaymentDateProblem(DateOnly? paidAt) => paidAt switch
    {
        null => "Bitte gib ein Datum ein.",
        { } day when day > Display.Today(time) => "Das Zahlungsdatum liegt in der Zukunft.",
        { } day when !FormRules.IsPlausible(day) => FormRules.CheckDate,
        _ => null,
    };

    /// <summary>Alles, woraus die Datei entsteht – auch Logo und Beilagen, die nicht bei der Rechnung selbst stehen.</summary>
    public async Task<InvoiceDocument?> DocumentAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var invoice = await db.Invoices.AsNoTracking().Include(i => i.Lines).FirstOrDefaultAsync(i => i.Id == id, cancellationToken);
        return invoice is null ? null : await DocumentAsync(db, invoice, cancellationToken);
    }

    internal static async Task<InvoiceDocument> DocumentAsync(AppDbContext db, Invoice invoice, CancellationToken cancellationToken)
    {
        var logo = await db.CompanyLogos.AsNoTracking().Where(l => l.Id == CompanyProfile.SingletonId).Select(l => l.Content).FirstOrDefaultAsync(cancellationToken);
        var files = await db.InvoiceFiles.AsNoTracking().Where(f => f.InvoiceId == invoice.Id).OrderBy(f => f.Position).ToListAsync(cancellationToken);
        return invoice.ToDocument() with
        {
            Logo = logo,
            Attachments = files.Select(f => new InvoiceAttachment(f.FileName, f.MimeType, f.Content, f.Description)).ToList(),
        };
    }

    // ------------------------------------------------------------------ Regeln, die auch beim Stellen gelten

    /// <summary>Sagt, warum es zu dieser Rechnung kein Storno und keine Gutschrift geben kann, oder <c>null</c>.</summary>
    internal static async Task<string?> CorrectionProblemAsync(AppDbContext db, Invoice? original, CancellationToken cancellationToken)
    {
        if (original is null)
        {
            return Gone;
        }

        if (!original.IsLocked)
        {
            return "Diese Rechnung ist noch ein Entwurf. Du kannst sie einfach ändern oder löschen.";
        }

        if (original.Kind.IsCorrection())
        {
            return "Ein Storno oder eine Gutschrift lässt sich nicht noch einmal korrigieren. Schreib stattdessen eine neue Rechnung.";
        }

        return await CancellationNumberAsync(db, original.Id, cancellationToken) is { } number ? $"Diese Rechnung ist schon storniert, mit {number}." : null;
    }

    /// <summary>
    /// Sagt, warum es zu dieser Rechnung keine Gutschrift geben kann, oder <c>null</c>. Eine gestellte Schlussrechnung nennt
    /// ihre Abschläge mit deren Betrag; an dem darf sich danach nichts mehr ändern.
    /// </summary>
    internal static async Task<string?> CreditProblemAsync(AppDbContext db, Invoice? original, CancellationToken cancellationToken)
    {
        if (await CorrectionProblemAsync(db, original, cancellationToken) is { } problem)
        {
            return problem;
        }

        return await IssuedFinalInvoiceAsync(db, original!, cancellationToken) is { } final
            ? $"Die Schlussrechnung {final.Number} zieht diese Abschlagsrechnung ab. Schreib die Gutschrift zur Schlussrechnung."
            : null;
    }

    /// <summary>Was zu dieser Rechnung schon gutgeschrieben ist; Entwürfe zählen nicht.</summary>
    internal static async Task<decimal> CreditedAsync(AppDbContext db, int invoiceId, CancellationToken cancellationToken)
    {
        // Beträge stehen als Text in SQLite; summieren muss sie das Programm.
        var totals = await db.Invoices.AsNoTracking()
            .Where(i => i.CorrectedInvoiceId == invoiceId && i.Kind == InvoiceKind.CreditNote && i.IssuedAt != null)
            .Select(i => i.GrandTotal).ToListAsync(cancellationToken);
        return totals.Sum();
    }

    /// <summary>Nummer des Stornos zu dieser Rechnung.</summary>
    internal static Task<string?> CancellationNumberAsync(AppDbContext db, int invoiceId, CancellationToken cancellationToken) =>
        db.Invoices.AsNoTracking().Where(i => i.CorrectedInvoiceId == invoiceId && i.Kind == InvoiceKind.Cancellation && i.IssuedAt != null)
            .Select(i => i.Number).FirstOrDefaultAsync(cancellationToken);

    /// <summary>
    /// Storno und Gutschrift rechnen mit demselben Steuerstatus wie die Rechnung, um die es geht – auch wenn die Firma
    /// inzwischen Kleinunternehmer geworden ist oder es nicht mehr ist.
    /// </summary>
    internal static SellerInfo SellerFor(CompanyProfile profile, SellerInfo original) =>
        profile.ToSellerInfo() with { IsSmallBusiness = original.IsSmallBusiness, UsesCashAccounting = original.UsesCashAccounting };

    /// <summary>Schlussrechnungen, die diese Abschlagsrechnung abziehen und nicht storniert sind.</summary>
    internal static async Task<List<Invoice>> FinalInvoicesAsync(AppDbContext db, string partialNumber, CancellationToken cancellationToken)
    {
        var finals = await db.Invoices.AsNoTracking()
            .Where(i => i.Kind == InvoiceKind.Final && !db.Invoices.Any(c => c.CorrectedInvoiceId == i.Id && c.Kind == InvoiceKind.Cancellation && c.IssuedAt != null))
            .OrderBy(i => i.Id).ToListAsync(cancellationToken);
        return finals.Where(i => i.Prepayments.Any(p => p.Number == partialNumber)).ToList();
    }

    /// <summary>Die gestellte Schlussrechnung, die diese Abschlagsrechnung abzieht.</summary>
    internal static async Task<Invoice?> IssuedFinalInvoiceAsync(AppDbContext db, Invoice invoice, CancellationToken cancellationToken) =>
        invoice.Kind == InvoiceKind.Partial ? (await FinalInvoicesAsync(db, invoice.Number, cancellationToken)).FirstOrDefault(i => i.IsLocked) : null;

    /// <summary>Was eine Schlussrechnung für diesen Abschlag abzieht: ihn selbst und, mit negativen Beträgen, die gestellten Gutschriften dazu.</summary>
    internal static async Task<IReadOnlyList<Prepayment>> DeductionAsync(AppDbContext db, Invoice partial, CancellationToken cancellationToken)
    {
        var creditNotes = await db.Invoices.AsNoTracking()
            .Where(i => i.CorrectedInvoiceId == partial.Id && i.Kind == InvoiceKind.CreditNote && i.IssuedAt != null)
            .OrderBy(i => i.Id).ToListAsync(cancellationToken);
        return
        [
            new Prepayment(partial.Number, partial.IssueDate, partial.NetTotal, partial.GrandTotal - partial.NetTotal),
            .. creditNotes.Select(c => new Prepayment(c.Number, c.IssueDate, -c.NetTotal, c.NetTotal - c.GrandTotal) { CreditTo = partial.Number }),
        ];
    }

    internal static async Task<List<OpenPartialInvoice>> OpenPartialInvoicesAsync(AppDbContext db, int customerId, int? forInvoiceId, CancellationToken cancellationToken)
    {
        var invoices = await db.Invoices.AsNoTracking()
            .Where(i => i.CustomerId == customerId && (i.Kind == InvoiceKind.Partial || i.Kind == InvoiceKind.Final)
                && !db.Invoices.Any(c => c.CorrectedInvoiceId == i.Id && c.Kind == InvoiceKind.Cancellation && c.IssuedAt != null))
            .OrderBy(i => i.IssueDate).ThenBy(i => i.Id).ToListAsync(cancellationToken);
        var deducted = invoices.Where(i => i.Kind == InvoiceKind.Final && i.Id != forInvoiceId).SelectMany(i => i.Prepayments).Select(p => p.Number).ToHashSet();
        var open = new List<OpenPartialInvoice>();
        foreach (var partial in invoices.Where(i => i is { Kind: InvoiceKind.Partial, IsLocked: true } && !deducted.Contains(i.Number)))
        {
            open.Add(new OpenPartialInvoice(partial, await DeductionAsync(db, partial, cancellationToken)));
        }

        // Von einem Abschlag, der ganz gutgeschrieben ist, bleibt nichts abzuziehen.
        return open.Where(p => p.Remaining > 0m).ToList();
    }

    /// <summary>Was beim Speichern feststeht, bevor die Angaben aus dem Formular dazukommen.</summary>
    private sealed class SaveContext(CompanyProfile profile, Invoice? original)
    {
        public Customer? Customer { get; set; }

        public List<OpenPartialInvoice> Partials { get; set; } = [];

        public Invoice? Original => original;

        public bool IsSmallBusiness => original?.Seller.IsSmallBusiness ?? profile.IsSmallBusiness;

        public SellerInfo Seller => original is null ? profile.ToSellerInfo() : SellerFor(profile, original.Seller);

        /// <summary>Eine Gutschrift geht an genau den Empfänger der Rechnung, auch wenn sein Datensatz inzwischen geändert ist.</summary>
        public BuyerInfo Buyer => original?.Buyer ?? Customer!.ToBuyerInfo();

        /// <summary>Vorschlag fürs Stellen. Wer die Rechnung in ihrem Format lesen konnte, kann es auch bei der Gutschrift.</summary>
        public EInvoiceFormat Format => original is null ? Customer!.FormatFor(profile.DefaultFormat) : original.IssuedFormat ?? original.PreferredFormat;
    }

    private static void Apply(InvoiceForm form, Invoice invoice, SaveContext context, DateTime now)
    {
        var items = form.ToItems(context.IsSmallBusiness).ToList();
        invoice.Kind = form.Kind;
        invoice.CorrectedInvoiceId = context.Original?.Id;
        invoice.CorrectedInvoice = context.Original is { } original ? new InvoiceReference(original.Number, original.IssueDate) : null;
        invoice.Prepayments = context.Partials.SelectMany(p => p.Deduction).ToList();
        invoice.IssueDate = form.IssueDate;
        (invoice.DeliveryDate, invoice.ServicePeriodStart, invoice.ServicePeriodEnd) = form.ServiceMode switch
        {
            ServiceDateMode.Date => (form.DeliveryDate, (DateOnly?)null, (DateOnly?)null),
            ServiceDateMode.Period => (null, form.ServicePeriodStart, form.ServicePeriodEnd),
            // Der Zeitraum der Rechnung umfasst die der Positionen: Manche Programme lesen nur ihn, und bei Lieferungen in ein
            // anderes EU-Land verlangt ihn die Norm (BR-IC-11).
            _ => (null, items.Min(i => i.ServicePeriodStart), items.Max(i => i.ServicePeriodEnd)),
        };
        invoice.DueDate = form.AsksForPayment ? form.DueDate : null;
        invoice.PaymentMethod = form.Kind.IsCorrection() ? PaymentMethod.Transfer : form.PaymentMethod;
        invoice.PaidAt = form.IsPaid ? form.PaidAt : null;
        invoice.PaymentTerms = FormRules.Clean(form.PaymentTerms);
        invoice.CashDiscounts = form.AsksForPayment ? form.CashDiscounts.OrderBy(d => d.Days).Select(d => new CashDiscount(d.Days, d.Percent)).ToList() : [];
        invoice.BuyerReference = FormRules.Clean(form.BuyerReference);
        invoice.OrderReference = FormRules.Clean(form.OrderReference);
        invoice.ContractReference = FormRules.Clean(form.ContractReference);
        invoice.ProjectReference = FormRules.Clean(form.ProjectReference);
        invoice.Note = FormRules.Clean(form.Note);
        invoice.TaxExemptionReason = !context.IsSmallBusiness && form.Lines.Any(l => l.Tax == TaxChoice.Exempt) ? FormRules.Clean(form.TaxExemptionReason) : null;
        invoice.RetentionNotice = form.RetentionNotice;
        invoice.DiscountPercent = form.DiscountPercent;
        invoice.DeliverTo = form.DeliverTo;
        invoice.PreferredFormat = context.Format;
        invoice.CustomerId = context.Original is null ? context.Customer!.Id : context.Original.CustomerId;
        invoice.CustomerName = context.Original?.CustomerName ?? context.Customer!.Name;
        invoice.Seller = context.Seller;
        invoice.Buyer = context.Buyer;
        invoice.UpdatedAt = now;
        invoice.Lines = items
            .Select((item, index) => new InvoiceLine
            {
                Position = index + 1,
                Name = item.Name,
                Description = item.Description,
                Quantity = item.Quantity,
                UnitCode = item.UnitCode,
                UnitPrice = item.UnitPrice,
                DiscountPercent = item.DiscountPercent,
                VatCategory = item.VatCategory,
                VatRate = item.VatRate,
                ServicePeriodStart = item.ServicePeriodStart,
                ServicePeriodEnd = item.ServicePeriodEnd,
            })
            .ToList();
        ApplyFiles(form.Files, invoice);
        invoice.UpdateTotals();
    }

    private static void ApplyFiles(List<InvoiceFileForm> files, Invoice invoice)
    {
        invoice.Files.RemoveAll(stored => files.All(f => f.Id != stored.Id));
        for (var i = 0; i < files.Count; i++)
        {
            var file = files[i];
            var stored = file.Id is { } id ? invoice.Files.FirstOrDefault(f => f.Id == id) : null;
            if (stored is null)
            {
                // Eine Beilage ohne Inhalt gibt es nur, wenn sie inzwischen in einem anderen Fenster entfernt wurde.
                if (file.Content is not { } content)
                {
                    continue;
                }

                stored = new InvoiceFile { FileName = file.FileName, MimeType = file.MimeType, Content = content, Size = content.LongLength };
                invoice.Files.Add(stored);
            }

            stored.Position = i + 1;
            stored.Description = FormRules.Clean(file.Description);
        }
    }
}
