using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.Mail;
using RechnungsWerk.Web.Infrastructure;
using RechnungsWerk.Web.Services;

namespace RechnungsWerk.Tests.Web;

public sealed class SmtpSettingsServiceTests
{
    private const string Password = "geheimes-App-Passwort-42";

    private static SmtpForm Form(string? password = null) => new()
    {
        Host = "smtp.example.org",
        Port = 587,
        UserName = "rechnung@muster.example",
        NewPassword = password,
        SenderName = "Muster Software GmbH",
        SenderEmail = "rechnung@muster.example",
    };

    [Fact]
    public async Task Password_is_stored_encrypted_and_never_returned_to_the_form()
    {
        using var database = new TestDatabase();
        var service = new SmtpSettingsService(database.Factory, database.Ledger(), new EphemeralDataProtectionProvider(), TimeProvider.System);
        var ct = TestContext.Current.CancellationToken;

        await service.SaveAsync(Form(Password), Actor.System, ct);

        await using (var db = database.Create())
        {
            var stored = await db.SmtpSettings.SingleAsync(ct);
            Assert.NotNull(stored.ProtectedPassword);
            Assert.DoesNotContain(Password, stored.ProtectedPassword);
            Assert.DoesNotContain("geheim", stored.ProtectedPassword);
        }

        var (form, hasStoredPassword, configured) = await service.LoadFormAsync(ct);
        Assert.True(configured);
        Assert.True(hasStoredPassword);
        Assert.Null(form.NewPassword);

        var settings = await service.LoadAsync(ct);
        Assert.Equal(Password, service.ToConnection(settings!).Password);
    }

    [Fact]
    public async Task Empty_password_field_keeps_the_stored_password_and_remove_clears_it()
    {
        using var database = new TestDatabase();
        var service = new SmtpSettingsService(database.Factory, database.Ledger(), new EphemeralDataProtectionProvider(), TimeProvider.System);
        var ct = TestContext.Current.CancellationToken;

        await service.SaveAsync(Form(Password), Actor.System, ct);
        await service.SaveAsync(Form(), Actor.System, ct);
        Assert.Equal(Password, service.ToConnection((await service.LoadAsync(ct))!).Password);
        Assert.Equal(Password, (await service.ToConnectionAsync(Form(), ct)).Password);

        var remove = Form();
        remove.RemovePassword = true;
        await service.SaveAsync(remove, Actor.System, ct);
        Assert.Null(service.ToConnection((await service.LoadAsync(ct))!).Password);
    }

    [Fact]
    public async Task The_stored_password_only_ever_goes_to_the_access_it_was_entered_for()
    {
        using var database = new TestDatabase();
        var service = new SmtpSettingsService(database.Factory, database.Ledger(), new EphemeralDataProtectionProvider(), TimeProvider.System);
        var ct = TestContext.Current.CancellationToken;
        Assert.True((await service.SaveAsync(Form(Password), Actor.System, ct)).Succeeded);

        // Ein fremder Server, ein anderer Benutzer oder eine Verbindung ohne Verschlüsselung: Dafür gilt es nicht.
        var changes = new Action<SmtpForm>[]
        {
            f => f.Host = "smtp.example.net",
            f => f.Port = 2525,
            f => f.UserName = "jemand@example.net",
            f => f.Security = SmtpSecurity.None,
        };
        foreach (var change in changes)
        {
            var form = Form();
            change(form);
            Assert.Equal(SmtpSettingsService.PasswordAgain, (await service.SaveAsync(form, Actor.System, ct)).ErrorFor(nameof(SmtpForm.NewPassword)));
        }

        Assert.Equal("smtp.example.org", (await service.LoadAsync(ct))!.Host);

        // Absender und Texte ändern geht ohne; mit neuem Passwort (oder ohne jedes) auch ein neuer Server.
        var sender = Form();
        sender.SenderName = "Muster GmbH";
        sender.Host = " SMTP.example.org ";
        Assert.True((await service.SaveAsync(sender, Actor.System, ct)).Succeeded);
        var moved = Form("neues-Passwort-7");
        moved.Host = "smtp.example.net";
        Assert.True((await service.SaveAsync(moved, Actor.System, ct)).Succeeded);
        var open = Form();
        open.Host = "smtp.example.com";
        open.RemovePassword = true;
        Assert.True((await service.SaveAsync(open, Actor.System, ct)).Succeeded);
        Assert.Null((await service.LoadAsync(ct))!.ProtectedPassword);
    }

    [Fact]
    public async Task Password_encrypted_with_lost_keys_gives_an_understandable_error()
    {
        using var database = new TestDatabase();
        var ct = TestContext.Current.CancellationToken;
        await new SmtpSettingsService(database.Factory, database.Ledger(), new EphemeralDataProtectionProvider(), TimeProvider.System).SaveAsync(Form(Password), Actor.System, ct);

        // Neue Schlüssel, z. B. weil der Datenordner ohne „keys“ wiederhergestellt wurde.
        var service = new SmtpSettingsService(database.Factory, database.Ledger(), new EphemeralDataProtectionProvider(), TimeProvider.System);
        var settings = await service.LoadAsync(ct);

        var error = Assert.Throws<MailSendException>(() => service.ToConnection(settings!));
        Assert.Contains("neu ein", error.Message);
    }
}
