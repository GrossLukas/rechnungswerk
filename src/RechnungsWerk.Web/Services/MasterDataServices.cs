using Microsoft.EntityFrameworkCore;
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

    /// <summary>Firmendaten ändert nur ein Administrator – sie stehen auf jeder Rechnung. Jede Änderung kommt ins Protokoll.</summary>
    public async Task<ServiceResult> SaveAsync(CompanyForm form, Actor actor, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        if (!await ArchiveService.IsStillAdminAsync(db, actor, cancellationToken))
        {
            return ServiceResult.Fail(ArchiveService.NotAllowed);
        }

        var profile = await db.CompanyProfiles.FirstOrDefaultAsync(p => p.Id == CompanyProfile.SingletonId, cancellationToken);
        var before = profile is null ? null : Facts(profile);
        if (profile is null)
        {
            profile = new CompanyProfile();
            db.CompanyProfiles.Add(profile);
        }

        form.ApplyTo(profile);
        profile.UpdatedAt = time.GetUtcNow().UtcDateTime;
        var changes = ChangeLog.Between(before, Facts(profile));

        // Entwürfe sind noch keine gestellten Rechnungen: Sie tragen den aktuellen Firmenstand (Anschrift, Bank, Steuerstatus).
        var seller = profile.ToSellerInfo();
        foreach (var draft in await db.Invoices.Include(i => i.Lines).Where(i => i.SentAt == null).ToListAsync(cancellationToken))
        {
            draft.Seller = seller;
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
        ["isSmallBusiness"] = profile.IsSmallBusiness,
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

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        Customer? customer;
        if (id is null)
        {
            customer = new Customer { CreatedAt = time.GetUtcNow().UtcDateTime };
            db.Customers.Add(customer);
        }
        else
        {
            customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
            if (customer is null)
            {
                return ServiceResult.Fail("Diesen Kunden gibt es nicht mehr.");
            }
        }

        form.ApplyTo(customer);
        await db.SaveChangesAsync(cancellationToken);
        return ServiceResult.Ok(customer.Id);
    }

    /// <summary>Bestehende Rechnungen behalten ihre eingefrorenen Kundendaten.</summary>
    public async Task<ServiceResult> DeleteAsync(int id, Actor actor, CancellationToken cancellationToken = default)
    {
        if (!actor.CanWrite)
        {
            return ServiceResult.Fail(ArchiveService.NotAllowed);
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
        if (customer is not null)
        {
            db.Customers.Remove(customer);
            await db.SaveChangesAsync(cancellationToken);
        }

        return ServiceResult.Ok();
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
