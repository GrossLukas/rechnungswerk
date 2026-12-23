using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Core.Invoicing;
using RechnungsWerk.Core.Pdf;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;

namespace RechnungsWerk.Web.Services;

public sealed class CompanyService(IDbContextFactory<AppDbContext> dbFactory, ArchiveLedger ledger, TimeProvider time)
{
    public async Task<CompanyProfile?> GetAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.CompanyProfiles.AsNoTracking().FirstOrDefaultAsync(p => p.Id == CompanyProfile.SingletonId, cancellationToken);
    }

    public async Task<byte[]?> GetLogoAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.CompanyLogos.AsNoTracking().Where(l => l.Id == CompanyProfile.SingletonId).Select(l => l.Content).FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>Setzt das Logo für neue Rechnungen; ohne Bild wird es entfernt. Gestellte Rechnungen behalten ihres.</summary>
    public async Task<ServiceResult> SaveLogoAsync(byte[]? content, Actor actor, CancellationToken cancellationToken = default)
    {
        if (content is not null && LogoImage.Problem(content) is { } problem)
        {
            return ServiceResult.FailAt(LogoField, problem);
        }

        await InvoiceService.Gate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            if (!await ArchiveService.IsStillAdminAsync(db, actor, cancellationToken))
            {
                return ServiceResult.Fail(ArchiveService.NotAllowed);
            }

            var logo = await db.CompanyLogos.FirstOrDefaultAsync(l => l.Id == CompanyProfile.SingletonId, cancellationToken);
            if (content is null && logo is null || content is not null && logo is not null && content.AsSpan().SequenceEqual(logo.Content))
            {
                return ServiceResult.Ok();
            }

            if (content is null)
            {
                db.CompanyLogos.Remove(logo!);
            }
            else if (logo is null)
            {
                db.CompanyLogos.Add(new CompanyLogo { Content = content });
            }
            else
            {
                logo.Content = content;
            }

            var changes = new ChangeLog();
            changes.Add("logo", null, content is null ? "entfernt" : "neu gesetzt");
            await ledger.SaveAsync(db, actor, ArchiveAction.CompanyChanged, changes.Data, cancellationToken);
            return ServiceResult.Ok();
        }
        finally
        {
            InvoiceService.Gate.Release();
        }
    }

    public const string LogoField = "Logo";

    /// <summary>Firmendaten ändert nur ein Administrator – sie stehen auf jeder Rechnung. Jede Änderung kommt ins Protokoll.</summary>
    public async Task<ServiceResult> SaveAsync(CompanyForm form, Actor actor, CancellationToken cancellationToken = default)
    {
        // Die Entwürfe ändern sich mit – nicht gerade dann, wenn einer von ihnen gestellt wird.
        await InvoiceService.Gate.WaitAsync(cancellationToken);
        try
        {
            return await SaveCoreAsync(form, actor, cancellationToken);
        }
        finally
        {
            InvoiceService.Gate.Release();
        }
    }

    private async Task<ServiceResult> SaveCoreAsync(CompanyForm form, Actor actor, CancellationToken cancellationToken)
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

        var profile = await db.CompanyProfiles.FirstOrDefaultAsync(p => p.Id == CompanyProfile.SingletonId, cancellationToken);
        if (form.LoadedVersion is { } loaded && loaded != profile?.UpdatedAt)
        {
            return ServiceResult.Fail("Die Firmendaten wurden inzwischen geändert. Lade die Seite neu und trage deine Änderung noch einmal ein.");
        }

        var before = profile is null ? null : Facts(profile);
        var numbering = (profile?.InvoiceNumberPrefix, profile?.NextInvoiceNumber);
        if (profile is null)
        {
            profile = new CompanyProfile();
            db.CompanyProfiles.Add(profile);
        }

        form.ApplyTo(profile);
        // Nur, wer den Nummernkreis ändert, muss ihn auch richtig einstellen; alles andere lässt sich immer berichtigen.
        if (numbering != (profile.InvoiceNumberPrefix, profile.NextInvoiceNumber)
            && await InvoiceNumbers.FreeInsteadAsync(db, profile, Display.Today(time).Year, cancellationToken) is { } free)
        {
            // Welche Nummer gemeint ist, zeigt die Vorschau neben dem Feld.
            return ServiceResult.FailAt(nameof(CompanyForm.NextInvoiceNumber), $"Diese Nummer gibt es schon. Die nächste freie ist {free}.");
        }

        profile.UpdatedAt = time.GetUtcNow().UtcDateTime;
        var changes = ChangeLog.Between(before, Facts(profile));

        // Entwürfe sind noch keine gestellten Rechnungen: Sie tragen den aktuellen Firmenstand (Anschrift, Bank, Steuerstatus).
        foreach (var draft in await db.Invoices.Include(i => i.Lines).Include(i => i.Customer).Where(i => i.IssuedAt == null).ToListAsync(cancellationToken))
        {
            draft.Seller = draft.Kind.IsCorrection() ? InvoiceService.SellerFor(profile, draft.Seller) : profile.ToSellerInfo();
            if (draft is { Customer: { } customer, Kind: not InvoiceKind.CreditNote })
            {
                draft.PreferredFormat = customer.FormatFor(profile.DefaultFormat);
            }

            draft.UpdateTotals();
        }

        if (changes.Any)
        {
            await ledger.SaveAsync(db, actor, ArchiveAction.CompanyChanged, changes.Data, cancellationToken);
        }
        else
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return ServiceResult.Ok();
    }

    /// <summary>Alle Angaben unter den Namen, unter denen sie im Protokoll stehen – die Namen ändern sich nie mehr.</summary>
    private static Dictionary<string, object?> Facts(CompanyProfile profile) => new(StringComparer.Ordinal)
    {
        ["companyName"] = profile.Name,
        ["street"] = profile.Street,
        ["postalCode"] = profile.PostalCode,
        ["city"] = profile.City,
        ["countryCode"] = profile.CountryCode,
        ["vatId"] = profile.VatId,
        ["taxNumber"] = profile.TaxNumber,
        ["contactName"] = profile.ContactName,
        ["phone"] = profile.Phone,
        ["email"] = profile.Email,
        ["iban"] = profile.Iban,
        ["bic"] = profile.Bic,
        ["bankName"] = profile.BankName,
        ["accountHolder"] = profile.AccountHolder,
        ["isSmallBusiness"] = profile.IsSmallBusiness,
        ["legalSeat"] = profile.LegalSeat,
        ["registerCourt"] = profile.RegisterCourt,
        ["registerNumber"] = profile.RegisterNumber,
        ["management"] = profile.Management,
        ["creditorId"] = profile.CreditorId,
        ["usesCashAccounting"] = profile.UsesCashAccounting,
        ["invoiceNumberPrefix"] = profile.InvoiceNumberPrefix,
        ["nextInvoiceNumber"] = profile.NextInvoiceNumber,
        ["defaultPaymentDays"] = profile.DefaultPaymentDays,
        ["defaultFormat"] = profile.DefaultFormat,
    };
}

public sealed class CustomerService(IDbContextFactory<AppDbContext> dbFactory, TimeProvider time)
{
    public async Task<List<Customer>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var customers = await db.Customers.AsNoTracking().ToListAsync(cancellationToken);
        return customers.OrderBy(c => c.Name, GermanOrder.Comparer).ToList();
    }

    public async Task<Customer?> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
    }

    public async Task<ServiceResult> SaveAsync(int? id, CustomerForm form, Actor actor, CancellationToken cancellationToken = default)
    {
        if (!actor.CanWrite)
        {
            return ServiceResult.Fail(ArchiveService.NotAllowed);
        }

        if (ModelCheck.Validate(form) is { Count: > 0 } problems)
        {
            return ServiceResult.Fail(problems);
        }

        await InvoiceService.Gate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            if (id is null)
            {
                var added = new Customer { CreatedAt = time.GetUtcNow().UtcDateTime };
                form.ApplyTo(added);
                db.Customers.Add(added);
                await db.SaveChangesAsync(cancellationToken);
                return ServiceResult.Ok(added.Id);
            }

            var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
            if (customer is null)
            {
                return ServiceResult.Fail("Diesen Kunden gibt es nicht mehr.");
            }

            if (form.Loaded != CustomerForm.From(customer).Loaded)
            {
                return ServiceResult.Fail("Dieser Kunde wurde inzwischen geändert. Lade die Seite neu und trage deine Änderung noch einmal ein.");
            }

            form.ApplyTo(customer);

            // Entwürfe folgen dem Kunden wie dem Firmenprofil. Eine Gutschrift nicht: Sie geht an den Empfänger ihrer Rechnung.
            var companyDefault = await db.CompanyProfiles.Where(p => p.Id == CompanyProfile.SingletonId)
                .Select(p => (EInvoiceFormat?)p.DefaultFormat).FirstOrDefaultAsync(cancellationToken);
            foreach (var draft in await db.Invoices.Where(i => i.CustomerId == id && i.IssuedAt == null && i.Kind != InvoiceKind.CreditNote).ToListAsync(cancellationToken))
            {
                draft.Buyer = customer.ToBuyerInfo();
                draft.CustomerName = customer.Name;
                draft.PreferredFormat = customer.FormatFor(companyDefault ?? EInvoiceFormat.ZugferdPdf);
            }

            await db.SaveChangesAsync(cancellationToken);
            return ServiceResult.Ok(customer.Id);
        }
        finally
        {
            InvoiceService.Gate.Release();
        }
    }

    /// <summary>
    /// Bestehende Rechnungen behalten ihre Kundendaten. Eine Abschlagsrechnung hängt aber am Kunden, bis sie abgezogen ist:
    /// Ohne ihn ließe sie sich in keiner Schlussrechnung mehr auswählen.
    /// </summary>
    public async Task<ServiceResult> DeleteAsync(int id, Actor actor, CancellationToken cancellationToken = default)
    {
        if (!actor.CanWrite)
        {
            return ServiceResult.Fail(ArchiveService.NotAllowed);
        }

        await InvoiceService.Gate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
            if (customer is null)
            {
                return ServiceResult.Ok();
            }

            var partials = await InvoiceService.OpenPartialInvoicesAsync(db, id, null, cancellationToken);
            if (partials.Count > 0)
            {
                var numbers = string.Join(", ", partials.Take(3).Select(p => p.Invoice.Number)) + (partials.Count > 3 ? " …" : null);
                return ServiceResult.Fail(partials.Count == 1
                    ? $"Von diesem Kunden ist noch eine Abschlagsrechnung offen ({numbers}), die in keiner Schlussrechnung steht. Schreib zuerst die Schlussrechnung oder storniere den Abschlag."
                    : $"Von diesem Kunden sind noch {partials.Count} Abschlagsrechnungen offen ({numbers}), die in keiner Schlussrechnung stehen. Schreib zuerst die Schlussrechnung oder storniere die Abschläge.");
            }

            db.Customers.Remove(customer);
            await db.SaveChangesAsync(cancellationToken);
            return ServiceResult.Ok();
        }
        finally
        {
            InvoiceService.Gate.Release();
        }
    }
}

public sealed class ArticleService(IDbContextFactory<AppDbContext> dbFactory, TimeProvider time)
{
    public async Task<List<Article>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var articles = await db.Articles.AsNoTracking().ToListAsync(cancellationToken);
        return articles.OrderBy(a => a.Name, GermanOrder.Comparer).ToList();
    }

    public async Task<Article?> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.Articles.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, cancellationToken);
    }

    public async Task<ServiceResult> SaveAsync(int? id, ArticleForm form, Actor actor, CancellationToken cancellationToken = default)
    {
        if (!actor.CanWrite)
        {
            return ServiceResult.Fail(ArchiveService.NotAllowed);
        }

        if (ModelCheck.Validate(form) is { Count: > 0 } problems)
        {
            return ServiceResult.Fail(problems);
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        Article? article;
        if (id is null)
        {
            article = new Article { CreatedAt = time.GetUtcNow().UtcDateTime };
            db.Articles.Add(article);
        }
        else
        {
            article = await db.Articles.FirstOrDefaultAsync(a => a.Id == id, cancellationToken);
            if (article is null)
            {
                return ServiceResult.Fail("Diesen Artikel gibt es nicht mehr.");
            }

            if (form.Loaded != ArticleForm.From(article).Loaded)
            {
                return ServiceResult.Fail("Dieser Artikel wurde inzwischen geändert. Lade die Seite neu und trage deine Änderung noch einmal ein.");
            }
        }

        form.ApplyTo(article);
        await db.SaveChangesAsync(cancellationToken);
        return ServiceResult.Ok(article.Id);
    }

    /// <summary>Rechnungspositionen sind Kopien – gelöschte Artikel ändern keine Rechnung.</summary>
    public async Task<ServiceResult> DeleteAsync(int id, Actor actor, CancellationToken cancellationToken = default)
    {
        if (!actor.CanWrite)
        {
            return ServiceResult.Fail(ArchiveService.NotAllowed);
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var article = await db.Articles.FirstOrDefaultAsync(a => a.Id == id, cancellationToken);
        if (article is not null)
        {
            db.Articles.Remove(article);
            await db.SaveChangesAsync(cancellationToken);
        }

        return ServiceResult.Ok();
    }
}

/// <summary>Sortiert Namen wie ein deutsches Telefonbuch (Umlaute an der richtigen Stelle, ohne Groß-/Kleinschreibung).</summary>
internal static class GermanOrder
{
    public static readonly StringComparer Comparer = StringComparer.Create(Core.Formatting.GermanFormat.Culture, ignoreCase: true);
}
