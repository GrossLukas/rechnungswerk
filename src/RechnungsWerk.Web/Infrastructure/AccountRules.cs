using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Identity;
using RechnungsWerk.Core.Mail;

namespace RechnungsWerk.Web.Infrastructure;

/// <summary>
/// Was für Konten gilt. Angemeldet wird mit der E-Mail-Adresse; eine Umlaut-Domain kommt dabei je nach Browser als „müller.de“
/// oder als „xn--mller-kva.de“ an – beides ist dasselbe Konto.
/// </summary>
public sealed class AccountRules : ILookupNormalizer
{
    public static void Apply(IdentityOptions options)
    {
        options.User.RequireUniqueEmail = true;
        // Der Anmeldename ist die Adresse, und die prüft schon das Formular. Identity ließe sonst keine Umlaute zu.
        options.User.AllowedUserNameCharacters = "";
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
    }

    /// <summary>Der Schlüssel, unter dem ein Konto in der Datenbank steht.</summary>
    public static string Key(string name) => EmailAddresses.Ascii(name).Normalize().ToUpperInvariant();

    [return: NotNullIfNotNull(nameof(name))]
    public string? NormalizeName(string? name) => name is null ? null : Key(name);

    [return: NotNullIfNotNull(nameof(email))]
    public string? NormalizeEmail(string? email) => email is null ? null : Key(email);
}
