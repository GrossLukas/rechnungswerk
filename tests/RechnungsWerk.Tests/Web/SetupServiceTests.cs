using Microsoft.AspNetCore.Identity;
using RechnungsWerk.Tests.Archive;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;
using RechnungsWerk.Web.Services;

namespace RechnungsWerk.Tests.Web;

/// <summary>Ersteinrichtung: Firma und erstes Konto entstehen zusammen – oder gar nicht.</summary>
public sealed class SetupServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SetupService Setup(ArchiveTestHost host) =>
        new(host.DbFactory, host.Get<UserManager<AppUser>>(), host.Get<CompanyService>(), host.Get<SetupCodeStore>());

    private static SetupForm Form(ArchiveTestHost host)
    {
        var code = host.Get<SetupCodeStore>();
        code.EnsureCreated();
        return new SetupForm
        {
            SetupCode = code.ReadForDisplay()!,
            Email = "erika@müller-bau.example",
            Password = ArchiveTestHost.Password,
            ConfirmPassword = ArchiveTestHost.Password,
            Company = new CompanyForm
            {
                Name = "Müller Bau GmbH", Street = "Musterstraße 1", PostalCode = "10115", City = "Berlin", TaxNumber = "12/345/67890",
                ContactName = "Erika Müller", Phone = "+49 30 1234567", Email = "info@müller-bau.example", Iban = "DE02 1203 0000 0000 2020 51",
            },
        };
    }

    [Fact]
    public async Task The_first_administrator_is_set_up_once_together_with_the_company()
    {
        using var host = new ArchiveTestHost(seedUsers: false);
        var setup = Setup(host);

        var result = await setup.CompleteAsync(Form(host), Ct);

        Assert.True(result.Succeeded, string.Join(", ", result.Errors));
        var user = Assert.Single(await host.Users.ListAsync(Ct));
        Assert.Equal(("erika@müller-bau.example", "Erika Müller", UserRole.Admin), (user.Email, user.DisplayName, user.Role));
        Assert.Equal("Müller Bau GmbH", (await host.Get<CompanyService>().GetAsync(Ct))?.Name);
        Assert.Contains("bereits abgeschlossen", Assert.Single((await setup.CompleteAsync(Form(host), Ct)).Errors));
    }

    [Fact]
    public async Task Without_a_usable_company_there_is_no_account_either()
    {
        using var host = new ArchiveTestHost(seedUsers: false);
        var form = Form(host);
        form.Company.Iban = "DE00 1203 0000 0000 2020 51";

        var result = await Setup(host).CompleteAsync(form, Ct);

        Assert.False(result.Succeeded);
        // Ohne Feldbezug, sonst zeigte die Seite nichts: Die Firmenangaben stehen dort in einem eigenen Formularteil.
        Assert.Contains("IBAN", Assert.Single(result.GeneralErrors));
        Assert.Empty(await host.Users.ListAsync(Ct));
        Assert.True(await Setup(host).IsSetupRequiredAsync(Ct));
    }

    [Fact]
    public async Task A_wrong_code_creates_nothing()
    {
        using var host = new ArchiveTestHost(seedUsers: false);
        var form = Form(host);
        form.SetupCode = "AAAA-AAAA-AAAA-AAAA-AAAA";

        var result = await Setup(host).CompleteAsync(form, Ct);

        Assert.NotNull(result.ErrorFor(nameof(SetupForm.SetupCode)));
        Assert.Empty(await host.Users.ListAsync(Ct));
        Assert.Null(await host.Get<CompanyService>().GetAsync(Ct));
    }
}
