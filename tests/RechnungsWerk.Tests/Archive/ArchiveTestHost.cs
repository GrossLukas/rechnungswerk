using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Core.Mail;
using RechnungsWerk.Core.Validation;
using RechnungsWerk.Tests.Web;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;
using RechnungsWerk.Web.Services;

namespace RechnungsWerk.Tests.Archive;

/// <summary>Uhr, die sich im Test stellen lässt.</summary>
internal sealed class TestClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan by) => Now += by;
}

/// <summary>Start und Ende der Anwendung, im Test von Hand auszulösen.</summary>
internal sealed class TestLifetime : Microsoft.Extensions.Hosting.IHostApplicationLifetime, IDisposable
{
    private readonly CancellationTokenSource stopping = new();

    public CancellationToken ApplicationStarted => CancellationToken.None;

    public CancellationToken ApplicationStopping => stopping.Token;

    public CancellationToken ApplicationStopped => CancellationToken.None;

    public void StopApplication() => stopping.Cancel();

    public void Dispose() => stopping.Dispose();
}

/// <summary>
/// Das Archiv wie im Betrieb: eigene SQLite-Datei mit den Einstellungen der Anwendung, eigener Datenordner, alle Dienste
/// aus einem Container – aber mit stellbarer Uhr. Jeder Test bekommt seinen eigenen Ordner.
/// </summary>
internal sealed class ArchiveTestHost : IDisposable
{
    public static readonly Actor Admin = new("admin@example.org", UserRole.Admin);
    public static readonly Actor Accountant = new("buchhaltung@example.org", UserRole.Accountant);
    public static readonly Actor Reader = new("pruefer@example.org", UserRole.Reader);
    public const string Password = "sehr-langes-passwort-2026";

    private readonly ServiceProvider provider;
    private readonly IServiceScope scope;

    public ArchiveTestHost(DateTimeOffset? now = null, ArchiveOptions? options = null, bool seedUsers = true)
        // Neben den Testprogrammen statt im Temp-Ordner: Dort lehnt die Anwendung Sicherungsordner zu Recht ab.
        : this(Path.Combine(AppContext.BaseDirectory, "testdaten", Guid.NewGuid().ToString("N")), "daten", now, options)
    {
        using (var db = CreateDb())
        {
            db.Database.Migrate();
            ArchiveGuards.EnsureAsync(db).GetAwaiter().GetResult();
        }

        if (seedUsers)
        {
            AddUser(Admin);
            AddUser(Accountant);
            AddUser(Reader);
        }
    }

    /// <summary>Ein vorhandener Datenordner – etwa einer, in den gerade eine Sicherung zurückgespielt wurde.</summary>
    public static ArchiveTestHost Open(string dataFolder, DateTimeOffset now) => new(dataFolder, "", now, null);

    private ArchiveTestHost(string folder, string data, DateTimeOffset? now, ArchiveOptions? options)
    {
        Folder = folder;
        Paths = new DataPaths(Path.Combine(Folder, data));
        Clock = new TestClock(now ?? new DateTimeOffset(2026, 12, 22, 9, 0, 0, TimeSpan.Zero));

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Paths);
        services.AddSingleton<TimeProvider>(Clock);
        services.AddSingleton(options ?? new ArchiveOptions());
        services.AddDbContextFactory<AppDbContext>(o => o.UseSqlite(Paths.ConnectionString).StrictQueries());
        services.AddScoped(sp => sp.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContext());
        services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
        services.AddIdentityCore<AppUser>(o =>
            {
                o.User.RequireUniqueEmail = true;
                o.Password.RequiredLength = 12;
                o.Password.RequiredUniqueChars = 5;
                o.Password.RequireDigit = true;
                o.Password.RequireLowercase = true;
                o.Password.RequireUppercase = false;
                o.Password.RequireNonAlphanumeric = false;
            })
            .AddEntityFrameworkStores<AppDbContext>()
            .AddDefaultTokenProviders()
            .AddErrorDescriber<GermanIdentityErrorDescriber>();
        services.AddSingleton<SetupCodeStore>();
        services.AddSingleton<SignOutBroadcast>();
        services.AddSingleton<EInvoiceReader>();
        services.AddSingleton<EInvoiceWriter>();
        services.AddSingleton<SmtpMailSender>();
        services.AddSingleton(Microsoft365.Sender());
        services.AddSingleton<MailSender>();
        services.AddSingleton(Validator);
        services.AddSingleton(sp => new KositValidatorClient(new HttpClient(), sp.GetRequiredService<ValidatorOptions>(), NullLogger<KositValidatorClient>.Instance));
        services.AddSingleton<PendingEntries>();
        services.AddSingleton<ArchiveLedger>();
        services.AddSingleton<ArchiveFileInspector>();
        services.AddSingleton<ArchiveStorage>();
        services.AddSingleton<WatchFolderStatus>();
        services.AddSingleton<MaintenanceStatus>();
        services.AddSingleton<ExportTickets>();
        services.AddScoped<CompanyService>();
        services.AddScoped<InvoiceService>();
        services.AddScoped<InvoiceIssueService>();
        services.AddScoped<SmtpSettingsService>();
        services.AddScoped<InvoiceMailService>();
        services.AddScoped<UserService>();
        services.AddSingleton<PasswordConfirmation>();
        services.AddScoped<ArchiveService>();
        services.AddScoped<ArchiveSettingsService>();
        services.AddScoped<ArchiveIntegrityService>();
        services.AddScoped<ArchiveExportService>();
        services.AddScoped<ArchiveBackupService>();
        services.AddScoped<ArchiveSealMailer>();
        services.AddScoped<ArchiveHealth>();
        services.AddSingleton<WatchFolderService>();
        services.AddSingleton<ArchiveMaintenanceService>();
        services.AddSingleton<Microsoft.Extensions.Hosting.IHostApplicationLifetime>(Lifetime);
        services.AddSingleton<ArchiveImportService>();
        provider = services.BuildServiceProvider();
        scope = provider.CreateScope();
    }

    public string Folder { get; }
    public DataPaths Paths { get; }
    public TestClock Clock { get; }
    public ValidatorOptions Validator { get; } = new();

    /// <summary>Nachgestellte Gegenstelle für den Versand über Microsoft 365.</summary>
    public FakeMicrosoft Microsoft365 { get; } = new();

    public IServiceProvider Services => scope.ServiceProvider;
    public IDbContextFactory<AppDbContext> DbFactory => Get<IDbContextFactory<AppDbContext>>();
    public ArchiveLedger Ledger => Get<ArchiveLedger>();
    public ArchiveStorage Storage => Get<ArchiveStorage>();
    public ArchiveService Archive => Get<ArchiveService>();
    public ArchiveSettingsService Settings => Get<ArchiveSettingsService>();
    public ArchiveIntegrityService Integrity => Get<ArchiveIntegrityService>();
    public ArchiveExportService Export => Get<ArchiveExportService>();
    public ArchiveBackupService Backup => Get<ArchiveBackupService>();
    public UserService Users => Get<UserService>();
    public WatchFolderService WatchFolder => Get<WatchFolderService>();
    public ArchiveImportService Import => Get<ArchiveImportService>();

    /// <summary>Lebenszeit der Anwendung im Test: läuft, bis der Test sie „beendet“.</summary>
    public TestLifetime Lifetime { get; } = new();
    public ArchiveMaintenanceService Maintenance => Get<ArchiveMaintenanceService>();

    public T Get<T>()
        where T : notnull => scope.ServiceProvider.GetRequiredService<T>();

    public AppDbContext CreateDb() => provider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContext();

    /// <summary>Legt ein Konto an, wie es die Anwendung täte – mit Rolle und Passwort.</summary>
    public AppUser AddUser(Actor actor, bool active = true)
    {
        using var userScope = provider.CreateScope();
        var users = userScope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = new AppUser { UserName = actor.Name, Email = actor.Name, EmailConfirmed = true, DisplayName = actor.Name, Role = actor.Role, IsActive = active };
        var created = users.CreateAsync(user, Password).GetAwaiter().GetResult();
        Assert.True(created.Succeeded, string.Join(", ", created.Errors.Select(e => e.Description)));
        return user;
    }

    /// <summary>Archiviert eine Datei als Buchhaltung und gibt die Belegnummer zurück.</summary>
    public async Task<int> ArchiveAsync(byte[] content, string fileName = "rechnung.pdf", Actor? actor = null)
    {
        var result = await Archive.ArchiveAsync(new ArchiveUpload(fileName, content), actor ?? Accountant, TestContext.Current.CancellationToken);
        Assert.True(result.Outcome == ArchiveOutcome.Archived, $"{result.Outcome}: {result.Message}");
        return result.DocumentId!.Value;
    }

    /// <summary>Führt SQL an der Anwendung vorbei aus – so, wie jemand mit Zugriff auf die Datenbankdatei es könnte.</summary>
    public int ExecuteRaw(string sql)
    {
        using var connection = new SqliteConnection(Paths.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteNonQuery();
    }

    public void Dispose()
    {
        // Eine noch laufende Übernahme hält an, bevor ihr die Dienste entzogen werden.
        Lifetime.StopApplication();
        Import.Completion.Wait(TimeSpan.FromSeconds(10));
        scope.Dispose();
        provider.Dispose();
        Lifetime.Dispose();
        SqliteConnection.ClearAllPools();
        try
        {
            foreach (var file in Directory.EnumerateFiles(Folder, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(Folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Aufräumen ist nur nett – ein Rest im Temp-Ordner bricht keinen Test.
        }
    }
}
