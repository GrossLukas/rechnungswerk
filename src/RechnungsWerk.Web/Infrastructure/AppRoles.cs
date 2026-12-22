using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using RechnungsWerk.Web.Data;

namespace RechnungsWerk.Web.Infrastructure;

/// <summary>Rollennamen für <c>[Authorize(Roles = …)]</c> und die Seitenleiste.</summary>
public static class AppRoles
{
    public const string Admin = nameof(UserRole.Admin);
    public const string Accountant = nameof(UserRole.Accountant);
    public const string Reader = nameof(UserRole.Reader);

    /// <summary>Administrator und Buchhaltung: alle, die Belege ablegen und Rechnungen schreiben.</summary>
    public const string Staff = Admin + "," + Accountant;

    /// <summary>Steht in der Anmeldung, solange das Konto noch das vom Administrator vergebene Passwort hat.</summary>
    public const string MustChangePasswordClaim = "rechnungswerk:passwort-aendern";

    public static string Label(this UserRole role) => role switch
    {
        UserRole.Admin => "Administrator",
        UserRole.Accountant => "Buchhaltung",
        _ => "Nur lesen",
    };

    /// <summary>Wohin es nach der Anmeldung geht: „Nur lesen“ sieht nur das Archiv, alle anderen beginnen bei den Rechnungen.</summary>
    public static string StartPage(UserRole role) => role == UserRole.Reader ? "/archiv" : "/rechnungen";

    public static string StartPage(ClaimsPrincipal principal) => StartPage(RoleOf(principal));

    /// <summary>Rolle aus der Anmeldung; ohne gültige Rolle gilt die mit den wenigsten Rechten.</summary>
    public static UserRole RoleOf(ClaimsPrincipal principal) =>
        Enum.TryParse<UserRole>(principal.FindFirstValue(ClaimTypes.Role), out var role) && Enum.IsDefined(role) ? role : UserRole.Reader;
}

/// <summary>
/// Wer etwas tut: der Name steht im Protokoll, die Rolle entscheidet, ob es erlaubt ist. Dienste prüfen die Rolle selbst –
/// eine Seite, die einen Knopf nicht zeigt, ist kein Schutz.
/// </summary>
public sealed record Actor(string Name, UserRole Role)
{
    /// <summary>Tägliche Wartung, Prüfung und Sicherung.</summary>
    public static readonly Actor System = new("System", UserRole.Admin);

    /// <summary>Übernahme aus dem Eingangsordner.</summary>
    public static readonly Actor WatchFolder = new("Eingangsordner", UserRole.Accountant);

    /// <summary>Ohne gültige Anmeldung: darf nichts, auch nicht lesen oder exportieren.</summary>
    public static readonly Actor Nobody = new("", UserRole.Reader);

    /// <summary>Ein Konto mit Namen – nur das darf überhaupt etwas, und nur das kann im Protokoll stehen.</summary>
    public bool IsSignedIn => Name.Length > 0;

    public bool IsAdmin => IsSignedIn && Role == UserRole.Admin;

    /// <summary>Darf Belege ablegen und ihre Angaben pflegen, Rechnungen schreiben und senden.</summary>
    public bool CanWrite => IsSignedIn && Role is (UserRole.Admin or UserRole.Accountant);

    public static Actor? From(ClaimsPrincipal principal) =>
        principal.Identity is { IsAuthenticated: true, Name: { Length: > 0 } name } ? new Actor(name, AppRoles.RoleOf(principal)) : null;
}

/// <summary>Schreibt die Rolle des Kontos in die Anmeldung.</summary>
internal sealed class AppUserClaimsPrincipalFactory(UserManager<AppUser> userManager, IOptions<IdentityOptions> options)
    : UserClaimsPrincipalFactory<AppUser>(userManager, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(AppUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        identity.AddClaim(new Claim(identity.RoleClaimType, user.Role.ToString()));
        if (user.MustChangePassword)
        {
            identity.AddClaim(new Claim(AppRoles.MustChangePasswordClaim, "1"));
        }

        return identity;
    }
}

public static class PasswordChangeGate
{
    public const string AccountPage = "/einstellungen/konto";

    /// <summary>
    /// Wer noch das vom Administrator vergebene Passwort hat, wird von jeder Seite und jedem Download auf „Konto“ geleitet.
    /// Ausgenommen sind nur die Seite selbst, das Abmelden und die Dateien des Programms.
    /// </summary>
    public static IApplicationBuilder UsePasswordChangeGate(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            if (context.User.HasClaim(AppRoles.MustChangePasswordClaim, "1") && IsGuarded(context.Request))
            {
                context.Response.Redirect(AccountPage);
                return;
            }

            await next(context);
        });

    private static bool IsGuarded(HttpRequest request)
    {
        var path = request.Path.Value ?? "/";
        if (path.StartsWith("/_", StringComparison.Ordinal) || path.Equals(AccountPage, StringComparison.OrdinalIgnoreCase)
            || path.Equals("/abmelden", StringComparison.OrdinalIgnoreCase) || path.Equals("/Error", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Stile, Skripte, Symbol: Dateien mit Endung direkt unter der Wurzel oder in Ordnern der Anwendung.
        return !Path.HasExtension(path) || path.StartsWith("/archiv/", StringComparison.OrdinalIgnoreCase)
               || path.StartsWith("/rechnungen/", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Deaktivierte Konten können sich nicht anmelden – auch nicht mit dem richtigen Passwort.</summary>
internal sealed class AppSignInManager(
    UserManager<AppUser> userManager,
    IHttpContextAccessor contextAccessor,
    IUserClaimsPrincipalFactory<AppUser> claimsFactory,
    IOptions<IdentityOptions> optionsAccessor,
    ILogger<SignInManager<AppUser>> logger,
    IAuthenticationSchemeProvider schemes,
    IUserConfirmation<AppUser> confirmation)
    : SignInManager<AppUser>(userManager, contextAccessor, claimsFactory, optionsAccessor, logger, schemes, confirmation)
{
    public override async Task<bool> CanSignInAsync(AppUser user) => user.IsActive && await base.CanSignInAsync(user);
}
