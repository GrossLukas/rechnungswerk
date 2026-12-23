using System.Net;
using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;
using RechnungsWerk.Web.Services;

namespace RechnungsWerk.Tests.Web;

/// <summary>Wer was öffnen darf – über die echte Anwendung, mit echten Anmeldungen je Rolle.</summary>
public sealed class RoleAccessTests(RechnungsWerkAppFactory factory) : IClassFixture<RechnungsWerkAppFactory>, IAsyncLifetime
{
    private const string Password = "sehr-langes-passwort-2026";
    private const string Admin = "admin@example.org";
    private const string Accountant = "buchhaltung@example.org";
    private const string Reader = "lesen@example.org";
    private const string Fresh = "neu@example.org";
    private const string Inactive = "aus@example.org";

    private static readonly string[] ForEveryone = ["/archiv", "/archiv/protokoll", "/archiv/kontrolle", "/archiv/export", "/einstellungen/konto"];
    private static readonly string[] ForStaff = ["/rechnungen", "/rechnungen/neu", "/kunden", "/kunden/neu", "/artikel", "/artikel/neu"];
    private static readonly string[] ForAdmins =
        ["/einstellungen/firma", "/einstellungen/versand", "/einstellungen/archiv", "/einstellungen/benutzer", "/einstellungen/benutzer/neu"];

    public async ValueTask InitializeAsync()
    {
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        await EnsureAsync(users, Admin, UserRole.Admin);
        await EnsureAsync(users, Accountant, UserRole.Accountant);
        await EnsureAsync(users, Reader, UserRole.Reader);
        await EnsureAsync(users, Fresh, UserRole.Accountant, mustChangePassword: true);
        await EnsureAsync(users, Inactive, UserRole.Admin, isActive: false);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public void Every_page_asks_for_the_role_of_its_area()
    {
        var pages = typeof(Program).Assembly.GetTypes()
            .Where(type => typeof(IComponent).IsAssignableFrom(type))
            .SelectMany(type => type.GetCustomAttributes<RouteAttribute>().Select(route => (Type: type, route.Template)))
            .ToList();

        foreach (var (type, template) in pages)
        {
            var roles = type.GetCustomAttributes<AuthorizeAttribute>(inherit: true).Select(a => a.Roles).Where(r => r is not null).ToList();
            var expected = template switch
            {
                _ when template.StartsWith("/rechnungen", StringComparison.Ordinal) || template.StartsWith("/kunden", StringComparison.Ordinal)
                       || template.StartsWith("/artikel", StringComparison.Ordinal) => AppRoles.Staff,
                "/einstellungen" or "/einstellungen/konto" => null,
                _ when template.StartsWith("/einstellungen/", StringComparison.Ordinal) => AppRoles.Admin,
                _ => null,
            };

            if (expected is null)
            {
                Assert.True(roles.Count == 0, $"{template} ({type.Name}) soll keiner Rolle vorbehalten sein.");
            }
            else
            {
                Assert.True(roles.Count == 1 && roles[0] == expected, $"{template} ({type.Name}) braucht die Rollen „{expected}“.");
            }
        }
    }

    [Theory]
    [InlineData(Admin, true, true)]
    [InlineData(Accountant, true, false)]
    [InlineData(Reader, false, false)]
    public async Task Each_role_reaches_exactly_its_pages(string email, bool isStaff, bool isAdmin)
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = await SignedInClientAsync(email, ct);

        foreach (var path in ForEveryone)
        {
            await AssertOpensAsync(client, path, ct);
        }

        foreach (var path in ForStaff)
        {
            await (isStaff ? AssertOpensAsync(client, path, ct) : AssertSentHomeAsync(client, path, ct));
        }

        foreach (var path in ForAdmins)
        {
            await (isAdmin ? AssertOpensAsync(client, path, ct) : AssertSentHomeAsync(client, path, ct));
        }
    }

    [Theory]
    [InlineData(Admin, "/rechnungen")]
    [InlineData(Accountant, "/rechnungen")]
    [InlineData(Reader, "/archiv")]
    public async Task Start_page_follows_the_role(string email, string expected)
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = await SignedInClientAsync(email, ct);

        using var response = await client.GetAsync("/", ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(expected, PathOf(response));
    }

    [Fact]
    public async Task Invoice_files_are_not_for_readers()
    {
        var ct = TestContext.Current.CancellationToken;
        using var reader = await SignedInClientAsync(Reader, ct);
        using var accountant = await SignedInClientAsync(Accountant, ct);

        foreach (var path in new[] { "/rechnungen/999/datei", "/rechnungen/999/ansicht.pdf" })
        {
            using var denied = await reader.GetAsync(path, ct);
            using var missing = await accountant.GetAsync(path, ct);

            Assert.Equal(HttpStatusCode.Redirect, denied.StatusCode);
            Assert.Equal("/", PathOf(denied));
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }
    }

    [Fact]
    public async Task Issued_invoices_are_downloaded_and_viewed_as_filed()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = await SignedInClientAsync(Accountant, ct);
        using var admin = await SignedInClientAsync(Admin, ct);
        var actor = new Actor(Accountant, UserRole.Accountant);
        using var scope = factory.Services.CreateScope();
        var invoices = scope.ServiceProvider.GetRequiredService<InvoiceService>();
        var issuer = scope.ServiceProvider.GetRequiredService<InvoiceIssueService>();
        var companies = scope.ServiceProvider.GetRequiredService<CompanyService>();
        InvoiceScenario.Succeed(await companies.SaveAsync(new CompanyForm
        {
            Name = "Müller & Söhne", Street = "Hafenstraße 1", PostalCode = "20095", City = "Hamburg", TaxNumber = "12/345/67890", ContactName = "Erika Müller",
            Phone = "+49 40 1234567", Email = "post@mueller.example", Iban = "DE02120300000000202051", InvoiceNumberPrefix = "Müller {Jahr}/",
        }, new Actor(Admin, UserRole.Admin), ct));
        var customer = InvoiceScenario.Succeed(await scope.ServiceProvider.GetRequiredService<CustomerService>().SaveAsync(null,
            new CustomerForm { Name = "Holzbau OHG", Street = "Sägeweg 12", PostalCode = "79098", City = "Freiburg", Email = "post@holzbau.example" }, null, actor, ct));
        var form = invoices.NewForm((await companies.GetAsync(ct))!);
        (form.CustomerId, form.Lines) = (customer, [new InvoiceLineForm { Name = "Montage", UnitPrice = 100m }]);
        var id = InvoiceScenario.Succeed(await invoices.SaveAsync(form, actor, ct));

        // Einen Entwurf gibt es nicht als Datei zum Weitergeben, nur als gekennzeichnete Ansicht.
        using (var none = await client.GetAsync($"/rechnungen/{id}/datei", ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        }

        InvoiceScenario.Succeed(await issuer.IssueAsync(id, (await invoices.DocumentAsync(id, ct))!, RechnungsWerk.Core.EInvoice.EInvoiceFormat.XRechnungUbl, actor, ct));
        using var file = await client.GetAsync($"/rechnungen/{id}/datei", ct);
        using var view = await client.GetAsync($"/rechnungen/{id}/ansicht.pdf", ct);

        Assert.Equal(("application/xml", "attachment"), (file.Content.Headers.ContentType!.MediaType, file.Content.Headers.ContentDisposition!.DispositionType));
        // Umlaute, Leerzeichen und Schrägstriche aus dem Nummernkreis stehen nicht im Dateinamen.
        Assert.Matches(@"^Mueller_2\d{3}_0001_xrechnung\.xml$", file.Content.Headers.ContentDisposition.FileNameStar);
        Assert.Equal((await issuer.FileAsync(id, ct))!.Content, await file.Content.ReadAsByteArrayAsync(ct));
        Assert.True(file.Headers.CacheControl!.NoStore);
        Assert.Equal(("application/pdf", "inline"), (view.Content.Headers.ContentType!.MediaType, view.Content.Headers.ContentDisposition!.DispositionType));
        Assert.True((await view.Content.ReadAsByteArrayAsync(ct)).AsSpan().StartsWith("%PDF-"u8));

        // Fehlt die Datei im Archiv, sagt die Antwort das – statt still eine neue zu erzeugen.
        var storage = Path.Combine(factory.DataPath, "archive");
        foreach (var stored in Directory.EnumerateFiles(storage, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(stored, FileAttributes.Normal);
            File.Delete(stored);
        }

        using var broken = await client.GetAsync($"/rechnungen/{id}/datei", ct);
        Assert.Equal(HttpStatusCode.Conflict, broken.StatusCode);
        Assert.Contains("Archiv", await broken.Content.ReadAsStringAsync(ct));

        // Das Logo sieht nur, wer es auch ändern darf.
        using var noLogo = await admin.GetAsync("/firma/logo", ct);
        InvoiceScenario.Succeed(await companies.SaveLogoAsync(TestInvoices.Pixel, new Actor(Admin, UserRole.Admin), ct));
        using var logo = await admin.GetAsync("/firma/logo", ct);
        using var denied = await client.GetAsync("/firma/logo", ct);
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.OK, HttpStatusCode.Redirect), (noLogo.StatusCode, logo.StatusCode, denied.StatusCode));
        Assert.Equal("image/png", logo.Content.Headers.ContentType!.MediaType);
        Assert.Equal(TestInvoices.Pixel, await logo.Content.ReadAsByteArrayAsync(ct));
    }

    [Theory]
    [InlineData("/archiv")]
    [InlineData("/archiv/1")]
    [InlineData("/archiv/1/datei")]
    [InlineData("/archiv/1/vorschau")]
    [InlineData("/archiv/1/anhang/0")]
    [InlineData("/archiv/protokoll")]
    [InlineData("/archiv/protokoll/protokoll.csv")]
    [InlineData("/archiv/kontrolle")]
    [InlineData("/archiv/export")]
    [InlineData("/archiv/export/3f2504e0-4f89-11d3-9a0c-0305e82c3301/belege.zip")]
    [InlineData("/einstellungen/archiv")]
    [InlineData("/einstellungen/benutzer")]
    public async Task Archive_sends_anonymous_visitors_to_the_login(string path)
    {
        using var client = Client();

        using var response = await client.GetAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/anmelden", PathOf(response));
    }

    [Fact]
    public async Task Missing_documents_and_foreign_export_tickets_are_not_found()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = await SignedInClientAsync(Reader, ct);

        foreach (var path in new[] { "/archiv/999/datei", "/archiv/999/vorschau", "/archiv/999/anhang/0", "/archiv/export/3f2504e0-4f89-11d3-9a0c-0305e82c3301/belege.zip" })
        {
            using var response = await client.GetAsync(path, ct);
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{path}: {(int)response.StatusCode}");
        }
    }

    [Fact]
    public async Task Attachments_of_an_archived_invoice_are_handed_out_as_download_only()
    {
        var ct = TestContext.Current.CancellationToken;
        int id;
        using (var scope = factory.Services.CreateScope())
        {
            var archive = scope.ServiceProvider.GetRequiredService<ArchiveService>();
            var result = await archive.ArchiveAsync(new ArchiveUpload("rechnung.xml", OfficialInvoiceTests.Sample("03.07a-INVOICE_ubl.xml")),
                new Actor(Accountant, UserRole.Accountant), ct);
            id = result.DocumentId!.Value;
        }

        using var client = await SignedInClientAsync(Reader, ct);
        using var saved = await client.GetAsync($"/archiv/{id}/anhang/1", ct);
        using var missing = await client.GetAsync($"/archiv/{id}/anhang/7", ct);

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal("application/pdf", saved.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", saved.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("01_15_Anhang_02.pdf", saved.Content.Headers.ContentDisposition?.FileName);
        Assert.True(saved.Headers.CacheControl?.NoStore);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missing.StatusCode);
        Assert.Equal("Diesen Anhang gibt es in der Datei nicht.", await missing.Content.ReadAsStringAsync(ct));
    }

    [Fact]
    public async Task One_time_password_leads_to_the_account_page_until_it_is_changed()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = await SignedInClientAsync(Fresh, ct);

        foreach (var path in new[] { "/", "/archiv", "/archiv/1/datei", "/archiv/1/anhang/0", "/archiv/protokoll/protokoll.csv", "/rechnungen", "/rechnungen/1/datei", "/einstellungen/firma" })
        {
            using var response = await client.GetAsync(path, ct);
            Assert.True(response.StatusCode == HttpStatusCode.Redirect, $"{path}: {(int)response.StatusCode}");
            Assert.Equal(PasswordChangeGate.AccountPage, PathOf(response));
        }

        using var account = await client.GetAsync(PasswordChangeGate.AccountPage, ct);
        using var styles = await client.GetAsync("/app.css", ct);
        Assert.Equal(HttpStatusCode.OK, account.StatusCode);
        Assert.Equal(HttpStatusCode.OK, styles.StatusCode);

        // Eigenes Passwort vergeben: Danach geht es von selbst zur Startseite, und die Schranke ist offen.
        var token = await SignInFlowTests.TokenAsync(client, PasswordChangeGate.AccountPage, ct);
        using var changed = await client.PostAsync(PasswordChangeGate.AccountPage, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "change-password",
            ["Input.CurrentPassword"] = Password,
            ["Input.NewPassword"] = "mein-eigenes-passwort-77",
            ["Input.ConfirmPassword"] = "mein-eigenes-passwort-77",
            ["__RequestVerificationToken"] = token,
        }), ct);
        Assert.Equal(HttpStatusCode.Redirect, changed.StatusCode);
        Assert.Equal("/", PathOf(changed));
        await AssertOpensAsync(client, "/archiv", ct);
        await AssertOpensAsync(client, "/rechnungen", ct);
    }

    [Fact]
    public async Task Deactivated_accounts_cannot_sign_in_and_learn_nothing_about_it()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = Client();
        var token = await SignInFlowTests.TokenAsync(client, "/anmelden", ct);

        using var response = await client.PostAsync("/anmelden", LoginForm(Inactive, Password, token), ct);
        var html = await response.Content.ReadAsStringAsync(ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("E-Mail oder Passwort stimmen nicht", html);
        Assert.DoesNotContain("deaktiviert", html, StringComparison.OrdinalIgnoreCase);
        using var page = await client.GetAsync("/archiv", ct);
        Assert.Equal("/anmelden", PathOf(page));
    }

    [Fact]
    public async Task Changing_the_role_ends_the_open_session()
    {
        var ct = TestContext.Current.CancellationToken;
        const string email = "wechsel@example.org";
        using (var scope = factory.Services.CreateScope())
        {
            await EnsureAsync(scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>(), email, UserRole.Accountant);
        }

        using var client = await SignedInClientAsync(email, ct);
        await AssertOpensAsync(client, "/rechnungen", ct);

        using (var scope = factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserService>();
            var user = (await users.ListAsync(ct)).Single(u => u.Email == email);
            var form = UserForm.From(user);
            form.Role = UserRole.Reader;
            form.CurrentPassword = Password;
            var result = await users.UpdateAsync(user.Id, form, new Actor(Admin, UserRole.Admin), ct);
            Assert.True(result.Succeeded, string.Join(" ", result.Errors));
        }

        // Die alte Anmeldung trägt noch die alte Rolle – sie gilt ab sofort nicht mehr.
        using var response = await client.GetAsync("/rechnungen", ct);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/anmelden", PathOf(response));
    }

    [Fact]
    public async Task Journal_download_hides_administrative_details_from_other_roles()
    {
        var ct = TestContext.Current.CancellationToken;
        const string created = "protokoll-probe@example.org";
        using (var scope = factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserService>();
            if ((await users.ListAsync(ct)).All(u => u.Email != created))
            {
                var result = await users.CreateAsync(
                    new UserForm { DisplayName = "Probe", Email = created, Role = UserRole.Reader, NewPassword = Password, CurrentPassword = Password },
                    new Actor(Admin, UserRole.Admin), ct);
                Assert.True(result.Succeeded, string.Join(" ", result.Errors));
            }
        }

        using var admin = await SignedInClientAsync(Admin, ct);
        using var reader = await SignedInClientAsync(Reader, ct);

        using var adminResponse = await admin.GetAsync("/archiv/protokoll/protokoll.csv", ct);
        var forAdmin = await adminResponse.Content.ReadAsStringAsync(ct);
        var forReader = await reader.GetStringAsync("/archiv/protokoll/protokoll.csv", ct);

        Assert.True(adminResponse.Headers.CacheControl?.NoStore);
        Assert.Equal("attachment", adminResponse.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Contains(created, forAdmin);
        Assert.Contains("Benutzer angelegt", forReader);
        Assert.DoesNotContain(created, forReader);
        // Gleich viele Zeilen, dieselben Prüfsummen: Der Eintrag selbst bleibt für alle sichtbar.
        Assert.Equal(forAdmin.Split('\n').Length, forReader.Split('\n').Length);
    }

    private static async Task EnsureAsync(UserManager<AppUser> users, string email, UserRole role, bool mustChangePassword = false, bool isActive = true)
    {
        if (await users.FindByEmailAsync(email) is not null)
        {
            return;
        }

        var user = new AppUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            DisplayName = email.Split('@')[0],
            Role = role,
            IsActive = isActive,
            MustChangePassword = mustChangePassword,
        };
        var created = await users.CreateAsync(user, Password);
        Assert.True(created.Succeeded, string.Join(", ", created.Errors.Select(e => e.Description)));
    }

    private HttpClient Client() => factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private async Task<HttpClient> SignedInClientAsync(string email, CancellationToken ct)
    {
        var client = Client();
        var token = await SignInFlowTests.TokenAsync(client, "/anmelden", ct);
        using var response = await client.PostAsync("/anmelden", LoginForm(email, Password, token), ct);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return client;
    }

    private static FormUrlEncodedContent LoginForm(string email, string password, string token) => new(new Dictionary<string, string>
    {
        ["_handler"] = "login",
        ["Input.Email"] = email,
        ["Input.Password"] = password,
        ["__RequestVerificationToken"] = token,
    });

    private static async Task AssertOpensAsync(HttpClient client, string path, CancellationToken ct)
    {
        using var response = await client.GetAsync(path, ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path}: erwartet 200, bekommen {(int)response.StatusCode} → {response.Headers.Location}");
    }

    private static async Task AssertSentHomeAsync(HttpClient client, string path, CancellationToken ct)
    {
        using var response = await client.GetAsync(path, ct);
        Assert.True(response.StatusCode == HttpStatusCode.Redirect, $"{path}: erwartet Umleitung, bekommen {(int)response.StatusCode}");
        Assert.Equal("/", PathOf(response));
    }

    private static string PathOf(HttpResponseMessage response)
    {
        var location = response.Headers.Location!;
        return location.IsAbsoluteUri ? location.AbsolutePath : location.OriginalString.Split('?')[0];
    }
}
