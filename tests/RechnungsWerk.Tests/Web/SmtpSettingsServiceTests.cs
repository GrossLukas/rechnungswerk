using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.Mail;
using RechnungsWerk.Web.Data;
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

    private const string Tenant = "0f6d3f2e-8a7b-4c1d-9e55-3a2b1c0d9e8f";
    private const string Client = "5b1c2d3e-4f50-4a6b-8c7d-9e0f1a2b3c4d";
    private const string Secret = "geheim~abc.DEF-123_xyz";

    private static SmtpForm Microsoft365(string? secret = null) => new()
    {
        Transport = MailTransport.Microsoft365,
        TenantId = Tenant,
        ClientId = Client,
        NewClientSecret = secret,
        Mailbox = "rechnung@muster.onmicrosoft.com",
        SenderName = "Muster Software GmbH",
        SenderEmail = "rechnung@muster.example",
    };

    private static async Task<string?> StoredPasswordAsync(SmtpSettingsService service, CancellationToken ct) =>
        Assert.IsType<SmtpConnectionSettings>(service.ToConnection((await service.LoadAsync(ct))!)).Password;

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

        var (form, hasStoredPassword, _, configured) = await service.LoadFormAsync(ct);
        Assert.True(configured);
        Assert.True(hasStoredPassword);
        Assert.Null(form.NewPassword);

        Assert.Equal(Password, await StoredPasswordAsync(service, ct));
    }

    [Fact]
    public async Task Empty_password_field_keeps_the_stored_password_and_remove_clears_it()
    {
        using var database = new TestDatabase();
        var service = new SmtpSettingsService(database.Factory, database.Ledger(), new EphemeralDataProtectionProvider(), TimeProvider.System);
        var ct = TestContext.Current.CancellationToken;

        await service.SaveAsync(Form(Password), Actor.System, ct);
        await service.SaveAsync(Form(), Actor.System, ct);
        Assert.Equal(Password, await StoredPasswordAsync(service, ct));
        Assert.Equal(Password, Assert.IsType<SmtpConnectionSettings>(await service.ToConnectionAsync(Form(), ct)).Password);

        var remove = Form();
        remove.RemovePassword = true;
        await service.SaveAsync(remove, Actor.System, ct);
        Assert.Null(await StoredPasswordAsync(service, ct));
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
    public async Task The_client_secret_is_stored_encrypted_and_neither_the_form_nor_the_journal_shows_it()
    {
        using var database = new TestDatabase();
        var service = new SmtpSettingsService(database.Factory, database.Ledger(), new EphemeralDataProtectionProvider(), TimeProvider.System);
        var ct = TestContext.Current.CancellationToken;

        Assert.True((await service.SaveAsync(Microsoft365(Secret), Actor.System, ct)).Succeeded);

        var (form, _, hasStoredSecret, configured) = await service.LoadFormAsync(ct);
        Assert.True(hasStoredSecret && configured);
        Assert.Null(form.NewClientSecret);
        Assert.Equal((MailTransport.Microsoft365, Tenant, Client, "rechnung@muster.onmicrosoft.com"), (form.Transport, form.TenantId, form.ClientId, form.Mailbox));
        var connection = Assert.IsType<Microsoft365ConnectionSettings>(service.ToConnection((await service.LoadAsync(ct))!));
        Assert.Equal((Tenant, Client, Secret, "rechnung@muster.onmicrosoft.com"), (connection.TenantId, connection.ClientId, connection.ClientSecret, connection.Mailbox));

        await using var db = database.Create();
        Assert.DoesNotContain("geheim", (await db.SmtpSettings.SingleAsync(ct)).ProtectedClientSecret);
        var entry = await db.ArchiveJournal.SingleAsync(e => e.Action == ArchiveAction.MailSettingsChanged, ct);
        Assert.DoesNotContain("geheim~", entry.DataJson);
        var text = JournalText.Details(entry);
        Assert.Contains("Versand über: – → Microsoft 365", text);
        Assert.Contains("Geheimer Schlüssel: – → neu gesetzt", text);
        // Über den Weg, der gar nicht eingerichtet wurde, steht nichts da.
        Assert.DoesNotContain("Port", text);
    }

    [Fact]
    public async Task A_stored_client_secret_counts_only_for_the_app_it_belongs_to()
    {
        using var database = new TestDatabase();
        var service = new SmtpSettingsService(database.Factory, database.Ledger(), new EphemeralDataProtectionProvider(), TimeProvider.System);
        var ct = TestContext.Current.CancellationToken;
        Assert.Contains("geheimen Schlüssel", (await service.SaveAsync(Microsoft365(), Actor.System, ct)).ErrorFor(nameof(SmtpForm.NewClientSecret)));
        Assert.Null(await service.LoadAsync(ct));
        Assert.True((await service.SaveAsync(Microsoft365(Secret), Actor.System, ct)).Succeeded);

        foreach (var change in new Action<SmtpForm>[] { f => f.TenantId = Client, f => f.ClientId = Tenant })
        {
            var form = Microsoft365();
            change(form);
            Assert.Equal(SmtpSettingsService.SecretAgain, (await service.SaveAsync(form, Actor.System, ct)).ErrorFor(nameof(SmtpForm.NewClientSecret)));
        }

        var sender = Microsoft365();
        sender.SenderName = "Muster GmbH";
        sender.ClientId = $" {Client.ToUpperInvariant()} ";
        sender.Mailbox = null;
        Assert.True((await service.SaveAsync(sender, Actor.System, ct)).Succeeded);
        var connection = Assert.IsType<Microsoft365ConnectionSettings>(service.ToConnection((await service.LoadAsync(ct))!));
        Assert.Equal((Secret, null), (connection.ClientSecret, connection.Mailbox));
    }

    [Fact]
    public async Task Trying_the_other_way_does_not_lose_the_access_of_the_first()
    {
        using var database = new TestDatabase();
        var service = new SmtpSettingsService(database.Factory, database.Ledger(), new EphemeralDataProtectionProvider(), TimeProvider.System);
        var ct = TestContext.Current.CancellationToken;
        await service.SaveAsync(Form(Password), Actor.System, ct);
        await service.SaveAsync(Microsoft365(Secret), Actor.System, ct);

        var back = (await service.LoadFormAsync(ct)).Form;
        Assert.Equal(("smtp.example.org", "rechnung@muster.example"), (back.Host, back.UserName));
        back.Transport = MailTransport.Smtp;
        Assert.True((await service.SaveAsync(back, Actor.System, ct)).Succeeded);

        Assert.Equal(Password, await StoredPasswordAsync(service, ct));
        Assert.True((await service.LoadFormAsync(ct)).HasStoredSecret);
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

        await new SmtpSettingsService(database.Factory, database.Ledger(), new EphemeralDataProtectionProvider(), TimeProvider.System).SaveAsync(Microsoft365(Secret), Actor.System, ct);
        var microsoft = await service.LoadAsync(ct);
        Assert.Contains("geheime Schlüssel", Assert.Throws<MailSendException>(() => service.ToConnection(microsoft!)).Message);
    }
}
