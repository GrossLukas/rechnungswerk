using System.Runtime.InteropServices;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Core.Mail;
using RechnungsWerk.Core.Pdf;
using RechnungsWerk.Core.Validation;
using RechnungsWerk.Web.Components;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Endpoints;
using RechnungsWerk.Web.Infrastructure;
using RechnungsWerk.Web.Services;

// Drei Befehle gelten nicht der Web-Anwendung selbst: eine Sicherung zurückspielen, einem Administrator wieder Zugang
// geben und die laufende Instanz beenden.
var command = StartCommand.Parse(args);

WebApplicationBuilder builder;
DesktopSettings desktop;
DataPaths dataPaths;
try
{
    builder = WebApplication.CreateBuilder(new WebApplicationOptions
    {
        Args = command.HostArguments,
        // Das Windows-Programm startet über eine Verknüpfung; sein Arbeitsordner ist dann nicht der Programmordner.
        ContentRootPath = DesktopSettings.IsDesktopBuild ? AppContext.BaseDirectory : null,
    });

    desktop = DesktopSettings.From(builder.Configuration);
    if (desktop.Enabled)
    {
        DesktopShell.PrepareConsole();
    }

    // Fürs Beenden nur nachsehen: Lief RechnungsWerk hier noch nie, soll durch die Frage kein Datenordner entstehen.
    dataPaths = DataPaths.FromConfiguration(builder.Configuration, builder.Environment, desktop.Enabled, create: !command.Stop);
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or InvalidDataException or System.Text.Json.JsonException)
{
    // Kaputte Einstellungsdatei oder ein Datenordner, der sich nicht anlegen lässt: Auch das braucht eine Meldung. Nur
    // „--beenden“ zeigt nie ein Fenster – der Installer ruft es auf und wartet darauf.
    var settings = new DesktopSettings(DesktopSettings.IsDesktopBuild && !command.Stop, DesktopSettings.DefaultPort, OpenBrowser: false);
    DesktopShell.Tell(settings, "RechnungsWerk konnte nicht starten", ex.Message, failed: true);

    // Für „--beenden“ heißt 1 „läuft noch“ – das ist hier nicht gemeint.
    return command.Stop ? 2 : 1;
}

DataLock? dataLock = null;
IDisposable? stopRequests = null;
IDisposable? statusWindow = null;
// Gesetzt, wenn am Ende alles aufgeräumt ist – darauf wartet, wer das Fenster des Windows-Programms schließt.
// Lebt bis zum Ende des Prozesses; dort wartet womöglich noch jemand darauf.
var cleanedUp = new ManualResetEventSlim();
try
{
    if (command.Stop)
    {
        if (!desktop.Enabled)
        {
            // Im Container beendet Docker die Anwendung; hier gibt es nichts zu tun.
            return 0;
        }

        try
        {
            // 0: beendet oder lief nicht. 1: läuft nach der Wartezeit noch – nur das hält den Installer auf.
            return StopRequest.Send(dataPaths, TimeSpan.FromSeconds(30)) ? 0 : 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
    }

    // Ein Prozess je Datenordner – auch für die Befehle: Nichts wird neben einer laufenden Anwendung zurückgespielt.
    dataLock = DataLock.TryAcquire(dataPaths, out var lockProblem);
    if (dataLock is null)
    {
        if (lockProblem is not null)
        {
            Problem("Der Datenordner lässt sich nicht benutzen", lockProblem);
            return 1;
        }

        if (command.Restore || command.AdminEmail is not null)
        {
            Problem("RechnungsWerk läuft noch", "RechnungsWerk läuft noch. Bitte zuerst beenden und den Befehl dann noch einmal geben.");
            return 1;
        }

        if (!desktop.Enabled)
        {
            Problem("RechnungsWerk läuft bereits", $"Mit dem Datenordner {dataPaths.Root} arbeitet bereits ein anderes RechnungsWerk. Beende es zuerst.");
            return 1;
        }

        // Läuft schon: Der zweite Start zeigt nur die Seite – aber nur, wenn dort wirklich die eigene Instanz läuft.
        if (DesktopPort.ReadRunning(dataPaths) is not { } runningPort)
        {
            Problem("RechnungsWerk läuft bereits", "Es antwortet aber noch nicht. Bitte einen Moment warten und noch einmal starten.");
            return 1;
        }

        if (desktop.OpenBrowser)
        {
            var pendingCode = new SetupCodeStore(dataPaths, Microsoft.Extensions.Logging.Abstractions.NullLogger<SetupCodeStore>.Instance).ReadForDisplay();
            DesktopShell.OpenBrowser(DesktopShell.StartUrl(desktop with { Port = runningPort }, pendingCode));
        }

        return 0;
    }

    if (desktop.Enabled && !DesktopSettings.HasExplicitUrls(builder.Configuration))
    {
        // Ist der gewohnte Port von einem anderen Programm belegt, nimmt RechnungsWerk einen freien.
        desktop = desktop with { Port = DesktopPort.Choose(desktop.Port) };
    }

    if (command.Restore)
    {
        bool restored;
        string message;
        using (DesktopShell.OpenBusyWindow(desktop, "Sicherung wird zurückgespielt",
                   "Je nach Größe des Archivs dauert das ein paar Minuten. Das Ergebnis erscheint danach in einem eigenen Fenster."))
        {
            (restored, message) = ArchiveRestore.Run(command.RestoreSource, dataPaths, command.RestoreSnapshot);
        }

        ReleaseDataFolder();
        DesktopShell.Tell(desktop, restored ? "Sicherung zurückgespielt"
            : message.StartsWith(ArchiveRestore.Applied, StringComparison.Ordinal) ? "Zurückgespielt, aber nicht alles ist da" : "Nichts zurückgespielt", message);
        return restored ? 0 : 1;
    }

    if (ArchiveRestore.IsUnfinished(dataPaths))
    {
        // Halb zurückgespielt ist kein Stand, mit dem sich arbeiten lässt – und der Vermerk dürfte nie liegen bleiben,
        // während hier neue Daten entstehen.
        throw new RestoreUnfinishedException(ArchiveRestore.UnfinishedMessage(dataPaths));
    }

    builder.Services.AddSingleton(dataPaths);
    builder.Services.AddSingleton(desktop);

    if (desktop.Enabled)
    {
        // Das Fenster zeigt nur, dass RechnungsWerk läuft; das Protokoll steht in Dateien im Datenordner.
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new FileLoggerProvider(dataPaths.Logs, TimeProvider.System));
        if (!DesktopSettings.HasExplicitUrls(builder.Configuration))
        {
            // Nur von diesem Rechner aus erreichbar – und nur unter seinem eigenen Namen: Eine fremde Webseite, die ihren
            // Namen auf 127.0.0.1 zeigen lässt, bekommt keine Antwort.
            builder.WebHost.UseUrls(desktop.Url);
            builder.Configuration["AllowedHosts"] = "localhost;127.0.0.1;[::1]";
        }
    }

    builder.WebHost.ConfigureKestrel(options =>
    {
        options.AddServerHeader = false;
        // Formulare sind klein; Dateien kommen über die Blazor-Verbindung und sind dort begrenzt (10 MB, im Archiv 25 MB).
        options.Limits.MaxRequestBodySize = 2 * 1024 * 1024;
    });

    builder.Services.AddRazorComponents()
        .AddInteractiveServerComponents(options => options.DetailedErrors = builder.Environment.IsDevelopment())
        // Ein geänderter Feldwert reist in einer Nachricht. Mit den erlaubten 10.000 Zeichen (Mailtext) und Mehrbyte-Zeichen
        // reichten die standardmäßigen 32 KB nicht: Die Verbindung brach ab, und der Wert ging still verloren.
        .AddHubOptions(options => options.MaximumReceiveMessageSize = 128 * 1024);

    builder.Services.AddDbContextFactory<AppDbContext>(options => options.UseSqlite(dataPaths.ConnectionString));
    builder.Services.TryAddScoped(sp => sp.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContext());

    builder.Services.AddDataProtection()
        .SetApplicationName("RechnungsWerk")
        .PersistKeysToFileSystem(new DirectoryInfo(dataPaths.Keys));

    builder.Services.AddCascadingAuthenticationState();
    builder.Services.AddScoped<AuthenticationStateProvider, IdentityRevalidatingAuthenticationStateProvider>();
    builder.Services.AddAuthentication(options =>
        {
            options.DefaultScheme = IdentityConstants.ApplicationScheme;
            options.DefaultSignInScheme = IdentityConstants.ExternalScheme;
        })
        .AddIdentityCookies();
    builder.Services.AddAuthorization();
    builder.Services.AddIdentityCore<AppUser>(options =>
        {
            options.User.RequireUniqueEmail = true;
            options.SignIn.RequireConfirmedAccount = false;
            options.Password.RequiredLength = 12;
            options.Password.RequiredUniqueChars = 5;
            options.Password.RequireDigit = true;
            options.Password.RequireLowercase = true;
            options.Password.RequireUppercase = false;
            options.Password.RequireNonAlphanumeric = false;
            options.Lockout.AllowedForNewUsers = true;
            options.Lockout.MaxFailedAccessAttempts = 5;
            options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        })
        .AddEntityFrameworkStores<AppDbContext>()
        .AddSignInManager<AppSignInManager>()
        .AddClaimsPrincipalFactory<AppUserClaimsPrincipalFactory>()
        .AddDefaultTokenProviders()
        .AddErrorDescriber<GermanIdentityErrorDescriber>();
    builder.Services.ConfigureApplicationCookie(options =>
    {
        options.Cookie.Name = "rechnungswerk.auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.LoginPath = "/anmelden";
        // Angemeldet, aber ohne Recht für diese Seite: zur Startseite, die zur Rolle passt – nicht zurück zur Anmeldung.
        options.AccessDeniedPath = "/";
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
    });
    // Sicherheitsstempel bei jeder Anfrage prüfen: Nach Abmelden, Passwort- oder Rollenwechsel gilt ein altes Cookie sofort nicht mehr.
    builder.Services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.Zero);
    builder.Services.AddSingleton<SignOutBroadcast>();
    builder.Services.AddScoped<CircuitHandler, SignOutCircuitHandler>();
    builder.Services.AddAntiforgery(options =>
    {
        options.Cookie.Name = "rechnungswerk.antiforgery";
        // Hinter einem Proxy mit HTTPS nur verschlüsselt, wie das Cookie der Anmeldung; http://localhost geht weiter ohne.
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    });

    builder.Services.AddSingleton(TimeProvider.System);
    builder.Services.AddSingleton<EInvoiceReader>();
    builder.Services.AddSingleton<HeldFiles>();
    builder.Services.AddSingleton<InvoicePdfRenderer>();
    builder.Services.AddSingleton<EInvoiceWriter>();
    builder.Services.AddSingleton<SmtpMailSender>();
    // Ohne Umleitungen und ohne die üblichen Protokollzeilen: Dort stünde die Adresse des Postfachs, und der Schlüssel der
    // Anwendung soll nur dorthin gehen, wohin er gehört.
    builder.Services.AddHttpClient<Microsoft365MailSender>(client => client.Timeout = TimeSpan.FromSeconds(60))
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(20) })
        .RemoveAllLoggers();
    builder.Services.AddTransient<MailSender>();

    var validatorOptions = builder.Configuration.GetSection(ValidatorOptions.SectionName).Get<ValidatorOptions>() ?? new ValidatorOptions();
    builder.Services.AddSingleton(validatorOptions);
    builder.Services.AddHttpClient<KositValidatorClient>(client =>
        client.Timeout = TimeSpan.FromSeconds(Math.Max(5, validatorOptions.TimeoutSeconds) + 10));

    builder.Services.AddSingleton<SetupCodeStore>();
    builder.Services.AddScoped<SetupService>();
    builder.Services.AddScoped<CompanyService>();
    builder.Services.AddScoped<CustomerService>();
    builder.Services.AddScoped<ArticleService>();
    builder.Services.AddScoped<InvoiceService>();
    builder.Services.AddScoped<InvoiceIssueService>();
    builder.Services.AddScoped<SmtpSettingsService>();
    builder.Services.AddScoped<InvoiceMailService>();
    builder.Services.AddScoped<UserService>();
    builder.Services.AddSingleton<PasswordConfirmation>();

    builder.Services.AddSingleton<ArchiveOptions>();
    builder.Services.AddSingleton<PendingEntries>();
    builder.Services.AddSingleton<ArchiveLedger>();
    builder.Services.AddSingleton<ArchiveFileInspector>();
    builder.Services.AddSingleton<ArchiveStorage>();
    builder.Services.AddSingleton<WatchFolderStatus>();
    builder.Services.AddSingleton<MaintenanceStatus>();
    builder.Services.AddSingleton<ExportTickets>();
    builder.Services.AddSingleton<ArchiveImportService>();
    builder.Services.AddScoped<ArchiveService>();
    builder.Services.AddScoped<ArchiveSettingsService>();
    builder.Services.AddScoped<ArchiveIntegrityService>();
    builder.Services.AddScoped<ArchiveExportService>();
    builder.Services.AddScoped<ArchiveBackupService>();
    builder.Services.AddScoped<ArchiveSealMailer>();
    builder.Services.AddScoped<ArchiveHealth>();
    builder.Services.AddHostedService<ArchiveMaintenanceService>();
    builder.Services.AddHostedService<WatchFolderService>();
    builder.Services.Configure<HostOptions>(options =>
    {
        // Ein Fehler in Wartung oder Eingangsordner (Netzlaufwerk weg) darf nicht die ganze Anwendung beenden.
        options.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.Ignore;
        // Offene Browser-Tabs halten ihre Verbindung. Ohne kurze Frist wartete das Beenden 30 Sekunden auf sie: Windows
        // gibt einem Fenster, das geschlossen wird, nur fünf, Docker einem Container zehn – und ein Update scheiterte
        // an einem offenen Tab.
        options.ShutdownTimeout = ShutdownTimeout;
    });

    var app = builder.Build();

    await DatabaseInitializer.InitializeAsync(app.Services);
    await app.Services.GetRequiredService<ArchiveImportService>().CloseInterruptedAsync();

    if (command.AdminEmail is not null)
    {
        // Notweg, wenn sich kein Administrator mehr anmelden kann. Wer den Datenordner hat, hat diese Macht ohnehin.
        (bool Ok, string Message, string? Password) reset;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            reset = await scope.ServiceProvider.GetRequiredService<UserService>().ResetAdminAsync(command.AdminEmail);
        }

        ReleaseDataFolder();
        DesktopShell.Tell(desktop, reset.Ok ? "Neues Einmal-Passwort" : "Das Passwort wurde nicht geändert", reset.Message, copy: reset.Password);
        return reset.Ok ? 0 : 1;
    }

    // Windows-Programm ohne eingestellten Prüfdienst: den mitgelieferten Validator bei Bedarf selbst starten.
    if (desktop.Enabled && !Uri.TryCreate(validatorOptions.Url, UriKind.Absolute, out _)
        && LocalValidator.Find(AppContext.BaseDirectory, app.Configuration, TimeProvider.System, app.Services.GetRequiredService<ILogger<LocalValidator>>()) is { } localValidator)
    {
        validatorOptions.LocalService = localValidator.EnsureStartedAsync;
        app.Lifetime.ApplicationStopping.Register(localValidator.Dispose);
    }

    if (!app.Environment.IsDevelopment())
    {
        app.UseExceptionHandler("/Error", createScopeForErrors: true);
        if (!desktop.Enabled)
        {
            // Das Windows-Programm spricht nur http://localhost; HSTS würde den Browser dauerhaft auf https umlenken.
            app.UseHsts();
        }
    }

    app.UseSecurityHeaders();
    // Fehlerseiten nur für Seitenaufrufe: Ein erneuter Durchlauf eines abgelehnten POST (z. B. ohne Antiforgery-Token)
    // würde das Formular ein zweites Mal prüfen und mit einem Serverfehler statt 400 enden.
    app.UseWhen(
        context => HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method),
        branch => branch.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true));

    // Routing ausdrücklich nach den Fehlerseiten, damit ein erneuter Durchlauf (/Error, /not-found) wieder geroutet wird.
    app.UseRouting();

    app.UseAuthentication();
    // Vor der Rechteprüfung: Mit dem Einmal-Passwort führt jeder Weg zuerst zum eigenen Konto – auch der zu einer Seite,
    // die der Rolle ohnehin verwehrt wäre.
    app.UsePasswordChangeGate();
    app.UseAuthorization();
    app.UseAntiforgery();

    // Abgelaufenes oder fremdes Antiforgery-Token (zweiter Tab, Sitzung abgelaufen): zurück auf eine frische Seite statt in
    // eine leere 400-Seite. Ausgeführt wird dabei nichts – Angemeldete bleiben angemeldet und gehen zur Startseite.
    app.Use(async (context, next) =>
    {
        if (context.Features.Get<IAntiforgeryValidationFeature>() is { IsValid: false })
        {
            context.Response.StatusCode = StatusCodes.Status303SeeOther;
            context.Response.Headers.Location = context.User.Identity?.IsAuthenticated == true ? "/"
                : context.Request.Path.StartsWithSegments("/anmelden") ? $"{context.Request.Path}{context.Request.QueryString}"
                : "/anmelden";
            return;
        }

        await next(context);
    });

    app.MapStaticAssets();
    app.MapRazorComponents<App>()
        .AddInteractiveServerRenderMode();
    app.MapAppEndpoints();
    app.MapArchiveEndpoints();

    PosixSignalRegistration? windowClosed = null;
    if (desktop.Enabled)
    {
        app.Lifetime.ApplicationStarted.Register(() =>
        {
            DesktopPort.Write(dataPaths, desktop.Port);
            var setup = app.Services.GetRequiredService<SetupCodeStore>();
            if (DesktopShell.HasWindow(desktop) && OperatingSystem.IsWindows())
            {
                statusWindow = DesktopShell.OpenStatusWindow(desktop, dataPaths, setup.ReadForDisplay,
                    // Nicht im Fenster selbst: Es soll sofort zugehen, auch wenn das Aufräumen einen Moment dauert.
                    stop: () => _ = Task.Run(app.Lifetime.StopApplication), stopAndWait: StopAndWait);
            }
            else
            {
                DesktopShell.WriteBanner(desktop, dataPaths, setup.ReadForDisplay());
            }

            if (desktop.OpenBrowser)
            {
                DesktopShell.OpenBrowser(DesktopShell.StartUrl(desktop, setup.ReadForDisplay()));
            }
        });
        app.Lifetime.ApplicationStopping.Register(() => statusWindow?.Dispose());
        app.Lifetime.ApplicationStopped.Register(() => DesktopPort.Delete(dataPaths));
        stopRequests = StopRequest.Watch(dataPaths, app.Lifetime.StopApplication);

        // In einer Konsole gestartet und deren Fenster geschlossen: ebenso geordnet beenden.
        windowClosed = PosixSignalRegistration.Create(PosixSignal.SIGHUP, context =>
        {
            context.Cancel = true;
            StopAndWait();
        });

        // Windows beendet den Prozess, sobald der Aufrufer zurückkehrt, spätestens nach fünf Sekunden – also erst
        // zurückkehren, wenn alles aufgeräumt ist, statt mitten in Sicherung oder Kontrolle abzubrechen.
        void StopAndWait()
        {
            app.Lifetime.StopApplication();
            cleanedUp.Wait(ShutdownTimeout + TimeSpan.FromSeconds(1));
        }
    }

    await app.RunAsync();
    // Bis hierher muss die Anmeldung für das Schließen des Fensters bestehen bleiben.
    GC.KeepAlive(windowClosed);
    return 0;
}
catch (IOException ex) when (desktop.Enabled && ex.InnerException is AddressInUseException)
{
    Problem("Der Port ist belegt", $"Den Port {desktop.Port} benutzt schon ein anderes Programm. Starte RechnungsWerk mit einem anderen, "
            + $"z. B.: RechnungsWerk.exe --Desktop:Port {desktop.Port + 1}");
    return 1;
}
catch (DatabaseTooNewException ex)
{
    Problem("Die Daten sind neuer als das Programm", ex.Message);
    return 1;
}
catch (RestoreUnfinishedException ex)
{
    Problem("Die Wiederherstellung ist nicht zu Ende", ex.Message);
    return 1;
}
catch (Exception ex) when (desktop.Enabled && ex is not OperationCanceledException)
{
    // Ohne diese Meldung endete das Programm kommentarlos – das Protokoll steht ja nur in der Datei.
    FileLoggerProvider.WriteCrash(dataPaths.Logs, ex);
    Problem("RechnungsWerk konnte nicht starten", $"{ex.Message}{Environment.NewLine}{Environment.NewLine}Einzelheiten stehen im Protokoll unter {dataPaths.Logs}");
    return 1;
}
finally
{
    statusWindow?.Dispose();
    ReleaseDataFolder();
    cleanedUp.Set();
}

void Problem(string heading, string message)
{
    // Erst loslassen, dann zeigen: Solange die Meldung offen ist, soll der Datenordner niemanden aufhalten – weder den
    // Befehl, den sie womöglich nennt, noch ein Update.
    statusWindow?.Dispose();
    ReleaseDataFolder();
    DesktopShell.Tell(desktop with { Enabled = desktop.Enabled && !command.Stop }, heading, message, failed: true);
}

void ReleaseDataFolder()
{
    stopRequests?.Dispose();
    // Letzte Verbindung schließen: SQLite schreibt dabei alles in die Datenbankdatei zurück und räumt -wal und -shm weg.
    SqliteConnection.ClearAllPools();
    dataLock?.Dispose();
}

/// <summary>Befehle der Befehlszeile, die vor dem Start der Web-Anwendung gelten.</summary>
internal sealed record StartCommand(bool Stop, bool Restore, string? RestoreSource, string? RestoreSnapshot, string? AdminEmail, string[] HostArguments)
{
    public const string StopSwitch = StartCommandNames.Stop;
    public const string RestoreSwitch = StartCommandNames.Restore;
    public const string SnapshotSwitch = StartCommandNames.Snapshot;
    public const string AdminSwitch = StartCommandNames.AdminPassword;

    public static StartCommand Parse(string[] args)
    {
        var stop = false;
        var restore = false;
        string? source = null;
        string? snapshot = null;
        string? adminEmail = null;
        var rest = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (string.Equals(arg, StopSwitch, StringComparison.OrdinalIgnoreCase))
            {
                stop = true;
            }
            else if (string.Equals(arg, RestoreSwitch, StringComparison.OrdinalIgnoreCase))
            {
                restore = true;
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    source = args[++i];
                }
            }
            else if (arg.StartsWith(RestoreSwitch + "=", StringComparison.OrdinalIgnoreCase))
            {
                restore = true;
                source = arg[(RestoreSwitch.Length + 1)..];
            }
            else if (string.Equals(arg, SnapshotSwitch, StringComparison.OrdinalIgnoreCase))
            {
                snapshot = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[++i] : "";
            }
            else if (arg.StartsWith(SnapshotSwitch + "=", StringComparison.OrdinalIgnoreCase))
            {
                snapshot = arg[(SnapshotSwitch.Length + 1)..];
            }
            else if (string.Equals(arg, AdminSwitch, StringComparison.OrdinalIgnoreCase))
            {
                adminEmail = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[++i] : "";
            }
            else if (arg.StartsWith(AdminSwitch + "=", StringComparison.OrdinalIgnoreCase))
            {
                adminEmail = arg[(AdminSwitch.Length + 1)..];
            }
            else
            {
                rest.Add(arg);
            }
        }

        return new StartCommand(stop, restore, source, snapshot, adminEmail, rest.ToArray());
    }
}

public partial class Program
{
    /// <summary>So lange darf das geordnete Beenden dauern, bevor offene Verbindungen getrennt werden.</summary>
    internal static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(3);
}
