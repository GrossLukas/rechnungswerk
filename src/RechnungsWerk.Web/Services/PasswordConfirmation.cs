using Microsoft.AspNetCore.Identity;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;

namespace RechnungsWerk.Web.Services;

/// <summary>
/// Bestätigung mit dem eigenen Passwort, bevor sich etwas ändert, das eine gekaperte Sitzung allein nicht können soll:
/// die Ordner des Archivs, Konten und ihre Rechte, die Übernahme eines ganzen Ordners. Fehlversuche zählen wie bei der
/// Anmeldung – nach zu vielen ist das Konto für eine Weile gesperrt, auch hier.
/// </summary>
public sealed class PasswordConfirmation(IServiceScopeFactory scopes)
{
    internal const string Wrong = "Das Passwort stimmt nicht.";
    internal const string LockedOut = "Zu viele Fehlversuche. Das Konto ist für einige Minuten gesperrt.";

    /// <param name="actor">Wer bestätigt.</param>
    /// <param name="password">Das eingegebene Passwort.</param>
    /// <param name="missing">Meldung, wenn das Feld leer ist.</param>
    /// <returns>Nichts, wenn das Passwort stimmt – sonst die Meldung für das Feld.</returns>
    public async Task<string?> CheckAsync(Actor actor, string? password, string missing)
    {
        if (string.IsNullOrEmpty(password))
        {
            return missing;
        }

        await using var scope = scopes.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        if (!actor.IsSignedIn || await users.FindByNameAsync(actor.Name) is not { IsActive: true } user)
        {
            return Wrong;
        }

        if (await users.IsLockedOutAsync(user))
        {
            return LockedOut;
        }

        if (await users.CheckPasswordAsync(user, password))
        {
            await users.ResetAccessFailedCountAsync(user);
            return null;
        }

        await users.AccessFailedAsync(user);
        return await users.IsLockedOutAsync(user) ? LockedOut : Wrong;
    }
}
