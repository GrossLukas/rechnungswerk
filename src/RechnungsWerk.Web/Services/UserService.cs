using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.Mail;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;

namespace RechnungsWerk.Web.Services;

public sealed class UserForm
{
    // Das gespeicherte Konto, auf dem dieses Formular beruht.
    private (string Name, string? Email, UserRole Role, bool IsActive)? loaded;

    [Display(Name = "Name"), Required(ErrorMessage = FormRules.Required), StringLength(200, ErrorMessage = FormRules.TooLong)]
    public string DisplayName { get; set; } = "";

    [Display(Name = "E-Mail"), Required(ErrorMessage = FormRules.Required), MailAddress, StringLength(254, ErrorMessage = FormRules.TooLong)]
    public string Email { get; set => field = EmailAddresses.Readable(value); } = "";

    public UserRole Role { get; set; } = UserRole.Accountant;

    public bool IsActive { get; set; } = true;

    /// <summary>Beim Anlegen Pflicht; beim Bearbeiten nur ausgefüllt, wenn das Passwort neu gesetzt werden soll.</summary>
    [Display(Name = "Passwort"), StringLength(200, ErrorMessage = FormRules.TooLong)]
    public string? NewPassword { get; set; }

    /// <summary>
    /// Das Passwort dessen, der ändert. Nötig für alles, was Zugang gibt oder nimmt (neues Konto, Rolle, E-Mail, aktiv,
    /// Passwort): Mit einer gekaperten Sitzung allein soll sich niemand ein eigenes Administrator-Konto anlegen können.
    /// </summary>
    [Display(Name = "Dein Passwort"), StringLength(200, ErrorMessage = FormRules.TooLong)]
    public string? CurrentPassword { get; set; }

    /// <summary>Ändert das Formular, wer sich womit anmelden kann und was das Konto darf?</summary>
    public bool ChangesAccess(AppUser user) =>
        !HasSameEmail(user) || user.Role != Role || user.IsActive != IsActive
        || !string.IsNullOrEmpty(NewPassword);

    /// <summary>Groß oder klein, „müller“ oder „xn--…“: Eine andere Schreibweise ist keine andere Adresse.</summary>
    internal bool HasSameEmail(AppUser user) => string.Equals(EmailAddresses.Readable(user.Email), Email, StringComparison.OrdinalIgnoreCase);

    /// <summary>Hat jemand das Konto geändert, seit dieses Formular geladen wurde?</summary>
    public bool IsOutdated(AppUser user) => loaded is { } before && before != StateOf(user);

    public static UserForm From(AppUser user) => new()
    {
        loaded = StateOf(user),
        DisplayName = user.DisplayName,
        Email = user.Email ?? user.UserName ?? "",
        Role = user.Role,
        IsActive = user.IsActive,
    };

    private static (string Name, string? Email, UserRole Role, bool IsActive) StateOf(AppUser user) =>
        (user.DisplayName, user.Email, user.Role, user.IsActive);
}

/// <summary>
/// Konten verwalten. Wer etwas im Archiv tut, steht mit seinem Konto im Protokoll – deshalb bekommt jede Person ein
/// eigenes, und Konten werden deaktiviert statt gelöscht.
/// </summary>
public sealed class UserService(
    IServiceScopeFactory scopes,
    IDbContextFactory<AppDbContext> dbFactory,
    ArchiveLedger ledger,
    PasswordConfirmation confirmation,
    SignOutBroadcast signOuts)
{
    internal const string LastAdmin = "Es muss mindestens einen aktiven Administrator geben.";
    internal const string PasswordNeeded = "Zum Ändern von Konten gib dein Passwort ein.";
    internal const string ChangedMeanwhile = "Dieses Konto wurde inzwischen geändert. Lade die Seite neu und trage deine Änderung noch einmal ein.";

    public async Task<List<AppUser>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var all = await db.Users.AsNoTracking().ToListAsync(cancellationToken);
        return all.OrderByDescending(u => u.IsActive).ThenBy(u => Name(u), GermanOrder.Comparer).ToList();
    }

    public async Task<AppUser?> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, cancellationToken);
    }

    public async Task<ServiceResult> CreateAsync(UserForm form, Actor actor, CancellationToken cancellationToken = default)
    {
        if (!actor.IsAdmin)
        {
            return ServiceResult.Fail(ArchiveService.NotAllowed);
        }

        var problems = ModelCheck.Validate(form);
        if (string.IsNullOrEmpty(form.NewPassword))
        {
            problems.Add(new FieldError(nameof(UserForm.NewPassword), "Bitte vergib ein Passwort."));
        }

        if (problems.Count > 0)
        {
            return ServiceResult.Fail(problems);
        }

        if (await ledger.ClockProblemAsync(cancellationToken) is { } clock)
        {
            return ServiceResult.Fail(clock);
        }

        if (await confirmation.CheckAsync(actor, form.CurrentPassword, PasswordNeeded) is { } refused)
        {
            return ServiceResult.FailAt(nameof(UserForm.CurrentPassword), refused);
        }

        // Eigener Bereich je Vorgang: Die Kontenverwaltung soll nie mit veralteten Daten einer lange offenen Seite arbeiten.
        // Konto und Protokolleintrag entstehen in derselben Transaktion – wer wann welche Rechte bekam, ist damit belegt.
        await using var scope = scopes.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await ledger.RunAsync(db, async journal =>
        {
            if (!await ArchiveService.IsStillAdminAsync(db, actor, cancellationToken))
            {
                return ServiceResult.Fail(ArchiveService.NotAllowed);
            }

            var email = form.Email.Trim();
            var user = new AppUser
            {
                UserName = email,
                Email = email,
                EmailConfirmed = true,
                DisplayName = form.DisplayName.Trim(),
                Role = form.Role,
                IsActive = true,
                // Das erste Passwort kennt auch der Administrator – es gilt nur bis zur ersten Anmeldung.
                MustChangePassword = true,
            };
            var created = await users.CreateAsync(user, form.NewPassword!);
            if (!created.Succeeded)
            {
                return ServiceResult.Fail(created.Errors.Select(ToFieldError));
            }

            await journal.AppendAsync(actor, ArchiveAction.UserCreated, new { email, role = form.Role.ToString() }, cancellationToken);
            return ServiceResult.Ok();
        }, cancellationToken);
    }

    public async Task<ServiceResult> UpdateAsync(string id, UserForm form, Actor actor, CancellationToken cancellationToken = default)
    {
        if (!actor.IsAdmin)
        {
            return ServiceResult.Fail(ArchiveService.NotAllowed);
        }

        var problems = ModelCheck.Validate(form);
        if (problems.Count > 0)
        {
            return ServiceResult.Fail(problems);
        }

        if (await ledger.ClockProblemAsync(cancellationToken) is { } clock)
        {
            return ServiceResult.Fail(clock);
        }

        var before = await GetAsync(id, cancellationToken);
        if (before is not null && form.IsOutdated(before))
        {
            return ServiceResult.Fail(ChangedMeanwhile);
        }

        // Vor dem Tor: Die Passwortprüfung zählt Fehlversuche und schreibt dafür selbst in die Datenbank.
        var confirmed = false;
        if (before is not null && form.ChangesAccess(before))
        {
            if (await confirmation.CheckAsync(actor, form.CurrentPassword, PasswordNeeded) is { } refused)
            {
                return ServiceResult.FailAt(nameof(UserForm.CurrentPassword), refused);
            }

            confirmed = true;
        }

        await using var scope = scopes.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var sessionsEnd = false;

        // Durch das Tor des Archivs: eine Änderung nach der anderen. Zwei Administratoren, die sich gleichzeitig
        // gegenseitig herabstufen, bestünden sonst beide die Prüfung „es bleibt noch einer“.
        var result = await ledger.RunAsync(db, async journal =>
        {
            if (!await ArchiveService.IsStillAdminAsync(db, actor, cancellationToken))
            {
                return ServiceResult.Fail(ArchiveService.NotAllowed);
            }

            var user = await users.FindByIdAsync(id);
            if (user is null)
            {
                return ServiceResult.Fail("Dieses Konto gibt es nicht mehr.");
            }

            // Ein altes Fenster schaltet ein gerade deaktiviertes Konto nicht nebenbei wieder frei. Und hat sich das Konto
            // seit der Prüfung oben so geändert, dass dieses Speichern jetzt doch Zugang gäbe oder nähme, fehlt dafür die
            // Bestätigung.
            if (form.IsOutdated(user) || (!confirmed && form.ChangesAccess(user)))
            {
                return ServiceResult.Fail(ChangedMeanwhile);
            }

            var losesAdmin = user is { Role: UserRole.Admin, IsActive: true } && (form.Role != UserRole.Admin || !form.IsActive);
            if (losesAdmin && !await db.Users.AnyAsync(u => u.Id != user.Id && u.IsActive && u.Role == UserRole.Admin, cancellationToken))
            {
                return ServiceResult.FailAt(nameof(UserForm.Role), LastAdmin);
            }

            // Das neue Passwort prüfen, bevor irgendetwas gespeichert wird.
            var passwordReset = !string.IsNullOrEmpty(form.NewPassword);
            if (passwordReset)
            {
                foreach (var validator in users.PasswordValidators)
                {
                    var check = await validator.ValidateAsync(users, user, form.NewPassword);
                    if (!check.Succeeded)
                    {
                        return ServiceResult.Fail(check.Errors.Select(ToFieldError));
                    }
                }
            }

            var changes = new Dictionary<string, object?[]>();
            var email = form.Email.Trim();
            var name = form.DisplayName.Trim();
            if (!form.HasSameEmail(user))
            {
                if (await users.FindByEmailAsync(email) is not null)
                {
                    return ServiceResult.FailAt(nameof(UserForm.Email), "Es gibt bereits ein Konto mit dieser E-Mail-Adresse.");
                }

                changes["email"] = [user.Email, email];
                user.Email = email;
                user.UserName = email;
                sessionsEnd = true;
            }

            if (user.DisplayName != name)
            {
                changes["displayName"] = [user.DisplayName, name];
                user.DisplayName = name;
            }

            if (user.Role != form.Role)
            {
                changes["role"] = [user.Role.ToString(), form.Role.ToString()];
                user.Role = form.Role;
                sessionsEnd = true;
            }

            if (user.IsActive != form.IsActive)
            {
                changes["isActive"] = [user.IsActive, form.IsActive];
                user.IsActive = form.IsActive;
                sessionsEnd = true;
            }

            if (passwordReset)
            {
                // Gilt nur, bis die Person ein eigenes vergeben hat – und gibt dem Konto auch nach zu vielen Fehlversuchen
                // sofort wieder Zugang.
                user.PasswordHash = users.PasswordHasher.HashPassword(user, form.NewPassword!);
                user.MustChangePassword = true;
                user.LockoutEnd = null;
                user.AccessFailedCount = 0;
                sessionsEnd = true;
            }

            if (changes.Count == 0 && !passwordReset)
            {
                return ServiceResult.Ok();
            }

            if (sessionsEnd)
            {
                // Neuer Sicherheitsstempel: Laufende Sitzungen des Kontos enden – in allen Browsern, auch in offenen Tabs.
                user.SecurityStamp = Guid.NewGuid().ToString("N");
            }

            var updated = await users.UpdateAsync(user);
            if (!updated.Succeeded)
            {
                sessionsEnd = false;
                return ServiceResult.Fail(updated.Errors.Select(ToFieldError));
            }

            if (changes.Count > 0)
            {
                await journal.AppendAsync(actor, ArchiveAction.UserChanged, new { email, changes }, cancellationToken);
            }

            if (passwordReset)
            {
                await journal.AppendAsync(actor, ArchiveAction.PasswordReset, new { email }, cancellationToken);
            }

            return ServiceResult.Ok();
        }, cancellationToken);

        if (result.Succeeded && sessionsEnd)
        {
            signOuts.Announce();
        }

        return result;
    }

    /// <summary>
    /// Befehlszeile <c>--admin-passwort &lt;E-Mail&gt;</c>: macht das Konto wieder zu einem aktiven Administrator und gibt ihm ein
    /// Einmal-Passwort. Für den Fall, dass sich kein Administrator mehr anmelden kann.
    /// </summary>
    /// <returns>Ob es geklappt hat, die Meldung dazu und das neue Einmal-Passwort.</returns>
    public async Task<(bool Ok, string Message, string? Password)> ResetAdminAsync(string email, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = string.IsNullOrWhiteSpace(email) ? null : await users.FindByEmailAsync(email.Trim());
        if (user is null)
        {
            var known = await db.Users.AsNoTracking().Select(u => u.Email).ToListAsync(cancellationToken);
            return (false, known.Count == 0
                ? "Es gibt noch kein Konto. Richte RechnungsWerk im Browser ein."
                : $"Dieses Konto gibt es nicht. Vorhandene Konten: {string.Join(", ", known)}", null);
        }

        // Ohne leicht verwechselbare Zeichen; erfüllt die Passwortregeln (Länge, Ziffer, Kleinbuchstabe).
        var password = "rw-" + System.Security.Cryptography.RandomNumberGenerator.GetString("abcdefghjkmnpqrstuvwxyz23456789", 16) + "7k";
        var actor = new Actor("Befehlszeile", UserRole.Admin);
        var entry = new { email = user.Email, role = nameof(UserRole.Admin) };
        var clock = await ledger.ClockProblemAsync(cancellationToken);
        string? result;
        if (clock is null)
        {
            result = await ledger.RunAsync<string?>(db, async journal =>
            {
                if (await ApplyAsync() is { } failed)
                {
                    return failed;
                }

                await journal.AppendAsync(actor, ArchiveAction.PasswordReset, entry, cancellationToken);
                return null;
            }, cancellationToken);
        }
        else
        {
            // Bestätigen kann das Datum nur ein Administrator – und dem fehlt gerade das Passwort. Der Eintrag wird
            // aufgehoben und nachgetragen, sobald die Uhr wieder stimmt.
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            result = await ApplyAsync();
            if (result is null)
            {
                ledger.Defer(actor, ArchiveAction.PasswordReset, entry);
                await transaction.CommitAsync(cancellationToken);
            }
        }

        async Task<string?> ApplyAsync()
        {
            user.PasswordHash = users.PasswordHasher.HashPassword(user, password);
            user.Role = UserRole.Admin;
            user.IsActive = true;
            user.MustChangePassword = true;
            user.LockoutEnd = null;
            user.AccessFailedCount = 0;
            user.SecurityStamp = Guid.NewGuid().ToString("N");
            var updated = await users.UpdateAsync(user);
            return updated.Succeeded ? null : string.Join(" ", updated.Errors.Select(e => e.Description));
        }

        return result is not null
            ? (false, result, null)
            : (true, $"Konto {user.Email} ist Administrator und aktiv.{Environment.NewLine}Einmal-Passwort: {password}{Environment.NewLine}"
                     + "Nach der Anmeldung muss ein eigenes Passwort vergeben werden."
                     + (clock is null ? "" : $"{Environment.NewLine}{Environment.NewLine}{clock}"), password);
    }

    public static string Name(AppUser user) => string.IsNullOrWhiteSpace(user.DisplayName) ? user.Email ?? user.UserName ?? "" : user.DisplayName;

    /// <summary>Passwortregeln am Passwortfeld zeigen, alles andere (z. B. doppelte Adresse) an der E-Mail.</summary>
    private static FieldError ToFieldError(IdentityError error) => new(
        error.Code.StartsWith("Password", StringComparison.Ordinal) ? nameof(UserForm.NewPassword) : nameof(UserForm.Email), error.Description);
}
