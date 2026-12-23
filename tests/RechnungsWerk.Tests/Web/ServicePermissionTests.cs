using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Tests.Archive;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;
using RechnungsWerk.Web.Services;

namespace RechnungsWerk.Tests.Web;

/// <summary>
/// Eine Seite, die einen Knopf nicht zeigt, ist kein Schutz: Jeder Dienst, der etwas ändert oder versendet, fragt selbst,
/// ob das Konto es darf – Rechnungen, Kunden und Artikel für Buchhaltung und Administrator, Firma und Versand nur für
/// den Administrator.
/// </summary>
public sealed class ServicePermissionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Actor[] WithoutWriteAccess = [ArchiveTestHost.Reader, Actor.Nobody];

    private static CompanyForm Company() => new()
    {
        Name = "Muster Software GmbH", Street = "Hafenstraße 1", PostalCode = "20095", City = "Hamburg", VatId = "DE123456789",
        ContactName = "Erika Mustermann", Phone = "+49 40 1234567", Email = "rechnung@muster.example",
    };

    [Fact]
    public async Task Invoices_customers_and_articles_are_written_only_by_staff()
    {
        using var host = new ArchiveTestHost();
        var invoices = host.Get<InvoiceService>();
        var customers = new CustomerService(host.DbFactory, host.Clock);
        var articles = new ArticleService(host.DbFactory, host.Clock);
        var customer = new CustomerForm { Name = "Stadt Musterhausen", Street = "Rathausplatz 1", PostalCode = "20095", City = "Hamburg" };
        var article = new ArticleForm { Name = "Beratung", UnitCode = "HUR", UnitPrice = 95m };
        var customerId = (await customers.SaveAsync(null, customer, ArchiveTestHost.Accountant, Ct)).Id!.Value;
        var articleId = (await articles.SaveAsync(null, article, ArchiveTestHost.Accountant, Ct)).Id!.Value;

        foreach (var actor in WithoutWriteAccess)
        {
            Assert.Equal(ArchiveService.NotAllowed, Assert.Single((await invoices.SaveAsync(new InvoiceForm { CustomerId = customerId }, actor, Ct)).Errors));
            Assert.Equal(ArchiveService.NotAllowed, Assert.Single((await invoices.DeleteAsync(1, actor, Ct)).Errors));
            Assert.Equal(ArchiveService.NotAllowed, Assert.Single((await customers.SaveAsync(customerId, customer, actor, Ct)).Errors));
            Assert.Equal(ArchiveService.NotAllowed, Assert.Single((await customers.DeleteAsync(customerId, actor, Ct)).Errors));
            Assert.Equal(ArchiveService.NotAllowed, Assert.Single((await articles.SaveAsync(articleId, article, actor, Ct)).Errors));
            Assert.Equal(ArchiveService.NotAllowed, Assert.Single((await articles.DeleteAsync(articleId, actor, Ct)).Errors));
        }

        await using var db = host.CreateDb();
        Assert.Equal(1, await db.Customers.CountAsync(Ct));
        Assert.Equal(1, await db.Articles.CountAsync(Ct));
        Assert.True((await customers.DeleteAsync(customerId, ArchiveTestHost.Accountant, Ct)).Succeeded);
        Assert.True((await articles.DeleteAsync(articleId, ArchiveTestHost.Admin, Ct)).Succeeded);
    }

    [Fact]
    public async Task Company_and_dispatch_settings_are_changed_only_by_an_administrator_who_still_is_one()
    {
        using var host = new ArchiveTestHost();
        var companies = host.Get<CompanyService>();
        var smtp = host.Get<SmtpSettingsService>();
        var company = Company();
        var server = new SmtpForm { Host = "smtp.example.org", Port = 587, SenderName = "Muster", SenderEmail = "rechnung@muster.example" };

        foreach (var actor in new[] { ArchiveTestHost.Accountant, ArchiveTestHost.Reader, Actor.Nobody })
        {
            Assert.Equal(ArchiveService.NotAllowed, Assert.Single((await companies.SaveAsync(company, actor, Ct)).Errors));
            Assert.Equal(ArchiveService.NotAllowed, Assert.Single((await smtp.SaveAsync(server, actor, Ct)).Errors));
        }

        // Die Anmeldung sagt noch „Administrator“, das Konto ist inzwischen deaktiviert: Maßgeblich ist die Datenbank.
        await using (var db = host.CreateDb())
        {
            await db.Users.Where(u => u.Email == ArchiveTestHost.Admin.Name).ExecuteUpdateAsync(u => u.SetProperty(x => x.IsActive, false), Ct);
        }

        Assert.Equal(ArchiveService.NotAllowed, Assert.Single((await companies.SaveAsync(company, ArchiveTestHost.Admin, Ct)).Errors));
        Assert.Equal(ArchiveService.NotAllowed, Assert.Single((await smtp.SaveAsync(server, ArchiveTestHost.Admin, Ct)).Errors));
        await using (var db = host.CreateDb())
        {
            Assert.Equal(0, await db.CompanyProfiles.CountAsync(Ct));
            Assert.Equal(0, await db.SmtpSettings.CountAsync(Ct));
            await db.Users.Where(u => u.Email == ArchiveTestHost.Admin.Name).ExecuteUpdateAsync(u => u.SetProperty(x => x.IsActive, true), Ct);
        }

        Assert.True((await companies.SaveAsync(company, ArchiveTestHost.Admin, Ct)).Succeeded);
        Assert.True((await smtp.SaveAsync(server, ArchiveTestHost.Admin, Ct)).Succeeded);
    }

    /// <summary>Die Seiten prüfen vor dem Absenden. Was trotzdem ankommt, speichert auch der Dienst nicht ungeprüft.</summary>
    [Fact]
    public async Task What_the_form_would_refuse_is_not_stored_by_the_service_either()
    {
        using var host = new ArchiveTestHost();
        var company = Company();
        company.VatId = null;
        var customer = new CustomerForm { Name = "Stadt Musterhausen", Street = "Rathausplatz 1", PostalCode = "20095", City = "Hamburg", Email = "info@stadt,example" };
        var server = new SmtpForm { Host = "", SenderName = "Muster", SenderEmail = "rechnung@muster.example" };

        var results = new[]
        {
            await host.Get<CompanyService>().SaveAsync(company, ArchiveTestHost.Admin, Ct),
            await new CustomerService(host.DbFactory, host.Clock).SaveAsync(null, customer, ArchiveTestHost.Accountant, Ct),
            await new ArticleService(host.DbFactory, host.Clock).SaveAsync(null, new ArticleForm { Name = "", UnitPrice = 95m }, ArchiveTestHost.Accountant, Ct),
            await host.Get<SmtpSettingsService>().SaveAsync(server, ArchiveTestHost.Admin, Ct),
        };

        Assert.All(results, result => Assert.False(result.Succeeded));
        Assert.NotNull(results[0].ErrorFor(nameof(CompanyForm.VatId)));
        Assert.NotNull(results[1].ErrorFor(nameof(CustomerForm.Email)));
        Assert.NotNull(results[2].ErrorFor(nameof(ArticleForm.Name)));
        Assert.NotNull(results[3].ErrorFor(nameof(SmtpForm.Host)));
        await using var db = host.CreateDb();
        Assert.Equal(0, await db.CompanyProfiles.CountAsync(Ct) + await db.Customers.CountAsync(Ct) + await db.Articles.CountAsync(Ct) + await db.SmtpSettings.CountAsync(Ct));
    }

    [Fact]
    public async Task Without_a_sign_in_nothing_is_exported_or_shown()
    {
        using var host = new ArchiveTestHost();
        await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        Assert.NotNull(await host.Integrity.CheckAsync(ArchiveTestHost.Accountant, Ct));

        await Assert.ThrowsAsync<ArchiveIntegrityException>(() => host.Export.CreateAsync(new ExportRequest(), Actor.Nobody, Ct));
        Assert.Null(await host.Integrity.CheckAsync(Actor.Nobody, Ct));
        // „Nur lesen“ sieht das letzte Ergebnis, löst aber keine Kontrolle aus.
        Assert.NotNull(await host.Integrity.CheckAsync(ArchiveTestHost.Reader, Ct));
        Assert.False(Directory.Exists(host.Paths.Temp) && Directory.EnumerateFiles(host.Paths.Temp).Any());
    }

    [Fact]
    public async Task Only_one_export_per_account_waits_to_be_collected()
    {
        using var host = new ArchiveTestHost();
        await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        var tickets = host.Get<ExportTickets>();
        var first = await host.Export.CreateAsync(new ExportRequest(), ArchiveTestHost.Reader, Ct);
        var firstTicket = tickets.Add(first, ArchiveTestHost.Reader.Name, host.Clock.Now.UtcDateTime);
        var other = await host.Export.CreateAsync(new ExportRequest(), ArchiveTestHost.Accountant, Ct);
        var otherTicket = tickets.Add(other, ArchiveTestHost.Accountant.Name, host.Clock.Now.UtcDateTime);

        // Noch einmal exportieren, ohne abzuholen: Der vorige Export desselben Kontos verfällt samt Datei.
        var second = await host.Export.CreateAsync(new ExportRequest(), ArchiveTestHost.Reader, Ct);
        var secondTicket = tickets.Add(second, ArchiveTestHost.Reader.Name, host.Clock.Now.UtcDateTime);

        Assert.False(File.Exists(first.Path));
        Assert.Null(tickets.Take(firstTicket, ArchiveTestHost.Reader.Name));
        Assert.True(File.Exists(second.Path));
        Assert.True(File.Exists(other.Path));

        // Auswahl geändert oder Seite verlassen: Die Datei geht gleich mit – aber nur die eigene.
        tickets.Discard(otherTicket, ArchiveTestHost.Reader.Name);
        Assert.True(File.Exists(other.Path));
        tickets.Discard(secondTicket, ArchiveTestHost.Reader.Name);
        Assert.False(File.Exists(second.Path));
        Assert.Null(tickets.Take(secondTicket, ArchiveTestHost.Reader.Name));
    }

    [Fact]
    public async Task After_a_restore_the_next_invoice_number_is_pointed_out_until_someone_dealt_with_it()
    {
        using var host = new ArchiveTestHost(new DateTimeOffset(2026, 12, 22, 9, 0, 0, TimeSpan.Zero));
        var invoices = host.Get<InvoiceService>();
        var companies = host.Get<CompanyService>();
        var company = Company();
        Assert.True((await companies.SaveAsync(company, ArchiveTestHost.Admin, Ct)).Succeeded);
        Assert.Null(await invoices.NumberToCheckAsync(Ct));

        // So steht es im Protokoll, wenn der Datenbestand aus einer Sicherung stammt.
        host.Clock.Advance(TimeSpan.FromHours(1));
        await host.Ledger.AppendAsync(Actor.System, ArchiveAction.DataRestored, new { snapshot = "rechnungswerk-20261222-090000.db" }, Ct);

        var profile = (await companies.GetAsync(Ct))!;
        Assert.Equal(new NumberCheck(InvoiceService.FormatNumber(profile.InvoiceNumberPrefix, profile.NextInvoiceNumber, 2026), Highest: null),
            await invoices.NumberToCheckAsync(Ct));

        // Der Administrator hat die Nummer unter „Firma“ geprüft und gespeichert: Der Hinweis ist erledigt.
        host.Clock.Advance(TimeSpan.FromHours(1));
        Assert.True((await companies.SaveAsync(company, ArchiveTestHost.Admin, Ct)).Succeeded);
        Assert.Null(await invoices.NumberToCheckAsync(Ct));
    }

    [Fact]
    public void The_restore_command_takes_an_optional_state()
    {
        var newest = StartCommand.Parse(["--wiederherstellen", "E:\\Sicherung"]);
        var chosen = StartCommand.Parse(["--wiederherstellen", "E:\\Sicherung", "--stand", "rechnungswerk-20261201-090000.db", "--Data:Path", "D:\\Daten"]);
        var joined = StartCommand.Parse(["--stand=alt.db", "--wiederherstellen=/sicherung"]);

        Assert.True(newest.Restore);
        Assert.Null(newest.RestoreSnapshot);
        Assert.Equal("E:\\Sicherung", chosen.RestoreSource);
        Assert.Equal("rechnungswerk-20261201-090000.db", chosen.RestoreSnapshot);
        Assert.Equal(["--Data:Path", "D:\\Daten"], chosen.HostArguments);
        Assert.Equal("alt.db", joined.RestoreSnapshot);
        Assert.Equal("/sicherung", joined.RestoreSource);
    }
}
