using System.Net;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;

namespace RechnungsWerk.Tests.Web;

/// <summary>Update von 1.0: Die neue Version startet auf einem Datenordner, wie ihn die alte hinterlassen hat.</summary>
public sealed class UpgradeTests
{
    private const string FirstRelease = "20261103133937_InitialCreate";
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
            services.AddDbContextFactory<AppDbContext>(o => o.UseSqlite(paths.ConnectionString));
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
