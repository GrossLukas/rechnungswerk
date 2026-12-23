using System.Net;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Core.Invoicing;
using RechnungsWerk.Core.Mail;
using RechnungsWerk.Tests.Archive;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;
using RechnungsWerk.Web.Services;

namespace RechnungsWerk.Tests.Web;

/// <summary>Update von 1.0: Die neue Version startet auf einem Datenordner, wie ihn die alte hinterlassen hat.</summary>
public sealed class UpgradeTests
{
    private const string FirstRelease = "20261103133937_InitialCreate";
    private const string Release11 = "20261222173211_AddArchive";
    private const string Email = "inhaber@example.org";
    private const string Password = "lange-passwort-2026";

    [Fact]
    public async Task Existing_account_becomes_administrator_and_the_old_database_is_kept()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = new RechnungsWerkAppFactory();
        await CreateFirstReleaseDataAsync(factory.DataPath, ct);

        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        // Vorher-Kopie: genau eine, mit dem alten Stand im Namen.
        var copies = Directory.GetFiles(Path.Combine(factory.DataPath, DatabaseInitializer.PreUpdateFolder), "rechnungswerk-*.db");
        Assert.Single(copies);
        Assert.Contains(FirstRelease, Path.GetFileName(copies[0]));

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var user = await db.Users.AsNoTracking().SingleAsync(ct);
            Assert.Equal(UserRole.Admin, user.Role);
            Assert.True(user.IsActive);
            Assert.False(user.MustChangePassword);
            Assert.Empty(await ArchiveGuards.FindBrokenAsync(db, ct));
            Assert.Empty(await db.Database.GetPendingMigrationsAsync(ct));
        }

        // Anmelden wie bisher – und die neuen Bereiche sind da.
        var token = await SignInFlowTests.TokenAsync(client, "/anmelden", ct);
        using var login = await client.PostAsync("/anmelden", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "login",
            ["Input.Email"] = Email,
            ["Input.Password"] = Password,
            ["__RequestVerificationToken"] = token,
        }), ct);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        foreach (var path in new[] { "/rechnungen", "/archiv", "/einstellungen/archiv", "/einstellungen/benutzer" })
        {
            using var page = await client.GetAsync(path, ct);
            Assert.True(page.StatusCode == HttpStatusCode.OK, $"{path}: {(int)page.StatusCode}");
        }
    }

    [Fact]
    public async Task Data_from_a_newer_version_stops_the_start_and_stays_untouched()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new DataPaths(Path.Combine(Path.GetTempPath(), "rechnungswerk-tests-" + Guid.NewGuid().ToString("N")));
        try
        {
            await CreateFirstReleaseDataAsync(paths.Root, ct);
            await ExecuteAsync(paths, "INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES ('20990101000000_Zukunft', '99.0.0')", ct);
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton(paths);
            services.AddDbContextFactory<AppDbContext>(o => o.UseSqlite(paths.ConnectionString).StrictQueries());
            await using var provider = services.BuildServiceProvider();

            var error = await Assert.ThrowsAsync<DatabaseTooNewException>(() => DatabaseInitializer.InitializeAsync(provider, ct));

            Assert.Contains("neueren Version", error.Message);
            Assert.Contains(paths.Root, error.Message);
            // Nichts angefasst: keine Vorher-Kopie, kein neuer Stand.
            Assert.False(Directory.Exists(Path.Combine(paths.Root, DatabaseInitializer.PreUpdateFolder)));
            await using var db = await provider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(ct);
            Assert.Equal([FirstRelease, "20990101000000_Zukunft"], await db.Database.GetAppliedMigrationsAsync(ct));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(paths.Root, recursive: true);
        }
    }

    [Fact]
    public async Task Invoices_written_with_1_1_keep_their_state_and_their_amounts()
    {
        var ct = TestContext.Current.CancellationToken;
        var folder = Path.Combine(AppContext.BaseDirectory, "testdaten", Guid.NewGuid().ToString("N"));
        await CreateRelease11InvoicesAsync(folder, ct);
        using var host = ArchiveTestHost.Open(folder, new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero));

        await DatabaseInitializer.InitializeAsync(host.Services, ct);

        var invoices = host.Get<InvoiceService>();
        var rows = await invoices.ListAsync(ct);
        // Versendet hieß in 1.1: fest. Bezahlt konnte man dort nicht vermerken.
        var sent = rows.Single(r => r.Invoice.Number == "RE-2026-0001");
        Assert.Equal((InvoiceState.Overdue, 369m, 369m), (sent.State, sent.OpenAmount, sent.Amount));
        Assert.Equal((sent.Invoice.SentAt, EInvoiceFormat.ZugferdPdf), (sent.Invoice.IssuedAt, sent.Invoice.IssuedFormat));
        Assert.Equal((InvoiceKind.Invoice, PaymentMethod.Transfer), (sent.Invoice.Kind, sent.Invoice.PaymentMethod));
        Assert.Equal([VatCategory.Standard, VatCategory.Exempt], (await invoices.GetAsync(1, ct))!.Lines.OrderBy(l => l.Position).Select(l => l.VatCategory));
        Assert.Equal([TaxChoice.Exempt, TaxChoice.Full], (await new ArticleService(host.DbFactory, host.Clock).ListAsync(ct)).Select(a => ArticleForm.From(a).Tax));

        // Der eingerichtete Versand läuft weiter über denselben Server.
        await using (var db = host.CreateDb())
        {
            Assert.True(await db.SmtpSettings.AnyAsync(s => s.Transport == MailTransport.Smtp, ct));
        }

        var mail = host.Get<SmtpSettingsService>();
        Assert.Equal("smtp.example.org", Assert.IsType<SmtpConnectionSettings>(mail.ToConnection((await mail.LoadAsync(ct))!)).Host);

        // Sie lag noch in keinem Archiv; nachträglich abgelegt trägt sie dieselben Beträge.
        var issuer = host.Get<InvoiceIssueService>();
        InvoiceScenario.Succeed(await issuer.ArchiveLaterAsync(1, ArchiveTestHost.Accountant, ct));
        var view = new EInvoiceReader().Read((await issuer.FileAsync(1, ct))!.Content).View;
        Assert.Equal((369m, "Steuerfrei nach § 4 Nr. 21 UStG"), (view.Totals.DuePayable!.Value, view.Taxes.Single(t => t.CategoryCode == "E").ExemptionReason));
        InvoiceScenario.Succeed(await issuer.CancelAsync(1, null, ArchiveTestHost.Accountant, ct));

        // Der Entwurf lässt sich weiter bearbeiten; der gespeicherte Vorschlag zu den Zahlungsbedingungen folgt wieder der Fälligkeit.
        var form = (await invoices.EditFormAsync(2, ct))!;
        Assert.Null(form.PaymentTerms);
        Assert.Equal(TaxChoice.Full, Assert.Single(form.Lines).Tax);
        InvoiceScenario.Succeed(await invoices.SaveAsync(form, ArchiveTestHost.Accountant, ct));
        InvoiceScenario.Succeed(await issuer.IssueAsync(2, (await invoices.DocumentAsync(2, ct))!, EInvoiceFormat.XRechnungUbl, ArchiveTestHost.Accountant, ct));
        Assert.Equal((InvoiceState.Open, 119m), (await invoices.ListAsync(ct)).Where(r => r.Invoice.Id == 2).Select(r => (r.State, r.OpenAmount)).Single());
    }

    /// <summary>Datenbank im Stand von 1.1 mit einer versendeten Rechnung und einem Entwurf – so, wie 1.1 sie geschrieben hat.</summary>
    private static async Task CreateRelease11InvoicesAsync(string folder, CancellationToken ct)
    {
        const string seller = """{"Name":"Muster GmbH","Street":"Hafenstraße 1","PostalCode":"20095","City":"Hamburg","CountryCode":"DE","VatId":"DE123456789","ContactName":"Erika Mustermann","Phone":"+49 40 1234567","Email":"rechnung@muster.example","Iban":"DE02120300000000202051","IsSmallBusiness":false}""";
        const string buyer = """{"Name":"Holzbau OHG","Street":"Sägeweg 12","PostalCode":"79098","City":"Freiburg","CountryCode":"DE","Email":"post@holzbau.example"}""";
        var paths = new DataPaths(folder);
        Directory.CreateDirectory(paths.Root);
        await using (var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(paths.ConnectionString).Options))
        {
            await db.GetService<IMigrator>().MigrateAsync(Release11, ct);
        }

        await ExecuteAsync(paths, $$"""
            INSERT INTO "SmtpSettings" ("Id", "Host", "Port", "Security", "UserName", "SenderName", "SenderEmail", "SubjectTemplate", "BodyTemplate", "UpdatedAt")
            VALUES (1, 'smtp.example.org', 587, 'StartTls', 'rechnung@muster.example', 'Muster GmbH', 'rechnung@muster.example', 'Rechnung {Rechnungsnummer}', 'Guten Tag', '2026-12-01 08:00:00');
            INSERT INTO "CompanyProfiles" ("Id", "Name", "Street", "PostalCode", "City", "CountryCode", "VatId", "ContactName", "Phone", "Email", "Iban",
                "IsSmallBusiness", "InvoiceNumberPrefix", "NextInvoiceNumber", "DefaultPaymentDays", "DefaultFormat", "UpdatedAt")
            VALUES (1, 'Muster GmbH', 'Hafenstraße 1', '20095', 'Hamburg', 'DE', 'DE123456789', 'Erika Mustermann', '+49 40 1234567', 'rechnung@muster.example',
                'DE02120300000000202051', 0, 'RE-{Jahr}-', 3, 14, 'XRechnungUbl', '2026-12-01 08:00:00');
            INSERT INTO "Customers" ("Id", "Name", "Street", "PostalCode", "City", "CountryCode", "Email", "CreatedAt")
            VALUES (1, 'Holzbau OHG', 'Sägeweg 12', '79098', 'Freiburg', 'DE', 'post@holzbau.example', '2026-12-01 08:00:00');
            INSERT INTO "Articles" ("Id", "Name", "UnitCode", "UnitPrice", "VatRate", "CreatedAt")
            VALUES (1, 'Montage', 'HUR', '100.0', '19.0', '2026-12-01 08:00:00'), (2, 'Kurs', 'C62', '250.0', '0.0', '2026-12-01 08:00:00');
            INSERT INTO "Invoices" ("Id", "Number", "IssueDate", "DeliveryDate", "DueDate", "PaymentTerms", "TaxExemptionReason", "Currency", "CustomerId", "CustomerName",
                "SellerJson", "BuyerJson", "NetTotal", "GrandTotal", "PreferredFormat", "CreatedAt", "UpdatedAt", "SentAt", "SentTo", "SentFormat")
            VALUES (1, 'RE-2026-0001', '2026-12-01', '2026-12-01', '2026-12-15', 'Zahlbar ohne Abzug bis zum 15.12.2026.', 'Steuerfrei nach § 4 Nr. 21 UStG', 'EUR', 1, 'Holzbau OHG',
                    '{{seller}}', '{{buyer}}', '350.0', '369.0', 'ZugferdPdf', '2026-12-01 08:00:00', '2026-12-01 08:05:00', '2026-12-01 08:05:00', 'post@holzbau.example', 'ZugferdPdf'),
                (2, 'RE-2026-0002', '2026-12-22', '2026-12-22', '2027-01-05', 'Zahlbar ohne Abzug bis zum 05.01.2027.', NULL, 'EUR', 1, 'Holzbau OHG',
                    '{{seller}}', '{{buyer}}', '100.0', '119.0', 'XRechnungUbl', '2026-12-22 08:00:00', '2026-12-22 08:00:00', NULL, NULL, NULL);
            INSERT INTO "InvoiceLines" ("InvoiceId", "Position", "Name", "Quantity", "UnitCode", "UnitPrice", "VatRate")
            VALUES (1, 1, 'Montage', '1.0', 'HUR', '100.0', '19.0'), (1, 2, 'Kurs', '1.0', 'C62', '250.0', '0.0'), (2, 1, 'Montage', '1.0', 'HUR', '100.0', '19.0');
            """, ct);
        SqliteConnection.ClearAllPools();
    }

    private static async Task ExecuteAsync(DataPaths paths, string sql, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(paths.ConnectionString);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Datenbank im Stand der ersten Veröffentlichung mit dem einen Konto, das es dort gab.</summary>
    private static async Task CreateFirstReleaseDataAsync(string dataPath, CancellationToken ct)
    {
        var paths = new DataPaths(dataPath);
        Directory.CreateDirectory(paths.Root);
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(paths.ConnectionString).Options;
        await using (var db = new AppDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync(FirstRelease, ct);
            var hash = new PasswordHasher<AppUser>().HashPassword(new AppUser(), Password);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO "AspNetUsers" ("Id", "UserName", "NormalizedUserName", "Email", "NormalizedEmail", "EmailConfirmed", "PasswordHash",
                    "SecurityStamp", "ConcurrencyStamp", "PhoneNumberConfirmed", "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount")
                VALUES ({Guid.NewGuid().ToString()}, {Email}, {Email.ToUpperInvariant()}, {Email}, {Email.ToUpperInvariant()}, 1, {hash},
                    {Guid.NewGuid().ToString("N")}, {Guid.NewGuid().ToString()}, 0, 0, 1, 0)
                """, ct);
        }

        SqliteConnection.ClearAllPools();
    }
}
