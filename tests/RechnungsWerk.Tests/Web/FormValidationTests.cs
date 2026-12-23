using System.ComponentModel.DataAnnotations;
using System.Reflection;
using RechnungsWerk.Core.Mail;
using RechnungsWerk.Web.Components.Shared;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Services;

namespace RechnungsWerk.Tests.Web;

public sealed class FormValidationTests
{
    private static CustomerForm Customer(string country) => new()
    {
        Name = "Muster Ltd",
        Street = "1 High Street",
        PostalCode = "SW1A 1AA",
        City = "London",
        CountryCode = country,
        Email = "rechnung@example.org",
    };

    private static CompanyForm Company(string country) => new()
    {
        Name = "Muster Software GmbH",
        Street = "Musterstraße 1",
        PostalCode = "10115",
        City = "Berlin",
        CountryCode = country,
        TaxNumber = "12/345/67890",
        ContactName = "Erika Mustermann",
        Phone = "+49 30 1234567",
        Email = "rechnung@muster.example",
    };

    private static List<ValidationResult> Validate(object model)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(model, new ValidationContext(model), results, validateAllProperties: true);
        return results;
    }

    [Fact]
    public void Each_way_of_sending_asks_only_for_its_own_entries()
    {
        SmtpForm Form(Action<SmtpForm> change)
        {
            var form = new SmtpForm { SenderName = "Muster", SenderEmail = "rechnung@muster.example" };
            change(form);
            return form;
        }

        string[] Wrong(Action<SmtpForm> change) => ModelValidator.Validate(Form(change)).SelectMany(r => r.MemberNames).ToArray();

        Assert.Equal([nameof(SmtpForm.Host)], Wrong(_ => { }));
        Assert.Empty(Wrong(f => f.Host = "smtp.example.org"));
        Assert.Equal([nameof(SmtpForm.TenantId), nameof(SmtpForm.ClientId)], Wrong(f => f.Transport = MailTransport.Microsoft365));
        Assert.Empty(Wrong(f => (f.Transport, f.TenantId, f.ClientId) = (MailTransport.Microsoft365, "muster.onmicrosoft.com", " 5b1c2d3e-4f50-4a6b-8c7d-9e0f1a2b3c4d ")));
        Assert.Empty(Wrong(f => (f.Transport, f.TenantId, f.ClientId) =
            (MailTransport.Microsoft365, "0f6d3f2e-8a7b-4c1d-9e55-3a2b1c0d9e8f", "5b1c2d3e-4f50-4a6b-8c7d-9e0f1a2b3c4d")));
        // Häufigste Verwechslung im Microsoft-Portal: die ID des Schlüssels statt seines Werts.
        Assert.Equal([nameof(SmtpForm.NewClientSecret)], Wrong(f => (f.Transport, f.TenantId, f.ClientId, f.NewClientSecret) =
            (MailTransport.Microsoft365, "muster.onmicrosoft.com", "5b1c2d3e-4f50-4a6b-8c7d-9e0f1a2b3c4d", "11111111-2222-4333-8444-555555555555")));
        Assert.Equal([nameof(SmtpForm.TenantId)], Wrong(f => (f.Transport, f.TenantId, f.ClientId) =
            (MailTransport.Microsoft365, "Muster GmbH", "5b1c2d3e-4f50-4a6b-8c7d-9e0f1a2b3c4d")));
    }

    private static bool HasCountryError(IEnumerable<ValidationResult> results) =>
        results.Any(r => r.MemberNames.Contains(nameof(CustomerForm.CountryCode)));

    [Theory]
    [InlineData("UK")]
    [InlineData("D1")]
    [InlineData("12")]
    [InlineData("DEU")]
    public void Country_codes_that_cannot_go_into_an_e_invoice_are_rejected(string country)
    {
        Assert.True(HasCountryError(Validate(Customer(country))), $"Kunde mit „{country}“");
        Assert.True(HasCountryError(Validate(Company(country))), $"Firma mit „{country}“");
    }

    [Theory]
    [InlineData("DE")]
    [InlineData("gb")]
    [InlineData("AT")]
    public void Known_country_codes_are_accepted(string country)
    {
        Assert.False(HasCountryError(Validate(Customer(country))));
        Assert.False(HasCountryError(Validate(Company(country))));
    }

    /// <summary>
    /// Ein geleertes Textfeld kommt aus dem Browser als "" an, nicht als <c>null</c>. Was man eintragen kann, muss sich auch
    /// wieder herausnehmen lassen – die E-Mail-Adresse eines Kunden genauso wie der Empfänger des täglichen Siegels.
    /// </summary>
    [Fact]
    public void An_optional_field_can_be_emptied_again()
    {
        object[] forms =
        [
            Customer("DE"),
            Company("DE"),
            new ArticleForm { Name = "Montage", UnitPrice = 95m },
            new ArchiveSettingsForm(),
            new ArchiveDetailsForm(),
            new UserForm { DisplayName = "Erika Mustermann", Email = "erika@example.org" },
            new SmtpForm { Host = "smtp.example.org", SenderName = "Muster", SenderEmail = "rechnung@muster.example" },
            new SmtpForm
            {
                Transport = MailTransport.Microsoft365, TenantId = "muster.onmicrosoft.com", ClientId = "5b1c2d3e-4f50-4a6b-8c7d-9e0f1a2b3c4d",
                SenderName = "Muster", SenderEmail = "rechnung@muster.example",
            },
        ];
        var nullability = new NullabilityInfoContext();
        var stuck = new List<string>();
        foreach (var form in forms)
        {
            var optional = form.GetType().GetProperties()
                .Where(p => p.PropertyType == typeof(string) && p.CanWrite && nullability.Create(p).WriteState == NullabilityState.Nullable).ToList();
            Assert.NotEmpty(optional);
            foreach (var property in optional)
            {
                var filled = property.GetValue(form);
                property.SetValue(form, null);
                var never = Messages(form);
                foreach (var blank in new[] { "", "  " })
                {
                    property.SetValue(form, blank);
                    stuck.AddRange(Messages(form).Except(never).Select(message => $"{form.GetType().Name}.{property.Name} („{blank}“): {message}"));
                }

                property.SetValue(form, filled);
            }
        }

        Assert.Empty(stuck);

        static List<string?> Messages(object form) => ModelValidator.Validate(form).Select(r => r.ErrorMessage).ToList();
    }

    /// <summary>Sonst steht der Tippfehler auf jeder Rechnung – und auffallen würde er erst, wenn die erste Mail nicht ankommt.</summary>
    [Fact]
    public void A_mistyped_address_is_noticed_where_it_is_entered()
    {
        var customer = Customer("DE");
        var company = Company("DE");
        var settings = new ArchiveSettingsForm { SealRecipient = "steuerbuero@example,org" };
        (customer.Email, company.Email) = ("rechnung@example.org,", "frau muster@muster.example");

        Assert.Equal([nameof(CustomerForm.Email)], ModelValidator.Validate(customer).SelectMany(r => r.MemberNames));
        Assert.Equal([nameof(CompanyForm.Email)], ModelValidator.Validate(company).SelectMany(r => r.MemberNames));
        Assert.Equal([nameof(ArchiveSettingsForm.SealRecipient)], ModelValidator.Validate(settings).SelectMany(r => r.MemberNames));
    }

    /// <summary>Chrome und Edge liefern „info@müller.de“ als „info@xn--mller-kva.de“ ab. Auf der Rechnung soll stehen, was eingegeben wurde.</summary>
    [Fact]
    public void An_umlaut_domain_stays_readable_on_the_invoice()
    {
        var company = Company("DE");
        var customer = Customer("DE");
        (company.Email, customer.Email) = ("info@xn--mller-bau-q9a.example", " einkauf@xn--mller-bau-q9a.example ");
        var (profile, stored) = (new CompanyProfile(), new Customer());
        company.ApplyTo(profile);
        customer.ApplyTo(stored);

        Assert.Equal(("info@müller-bau.example", "einkauf@müller-bau.example"), (profile.Email, stored.Email));
        // Auch was ältere Versionen so gespeichert haben, kommt lesbar auf die nächste Rechnung.
        Assert.Equal("info@müller-bau.example", new CompanyProfile { Email = "info@xn--mller-bau-q9a.example" }.ToSellerInfo().Email);
        Assert.Equal("einkauf@müller-bau.example", new Customer { Email = "einkauf@xn--mller-bau-q9a.example" }.ToBuyerInfo().Email);
    }

    [Fact]
    public void Form_shows_all_errors_at_once_not_round_by_round()
    {
        var customer = Customer("D1");
        customer.Email = "abc@";
        customer.LeitwegId = "123";

        var fields = ModelValidator.Validate(customer).SelectMany(r => r.MemberNames).ToList();

        Assert.Contains(nameof(CustomerForm.Email), fields);
        Assert.Contains(nameof(CustomerForm.LeitwegId), fields);
        Assert.Contains(nameof(CustomerForm.CountryCode), fields);
    }

    [Fact]
    public void Checks_of_the_form_itself_are_not_reported_twice()
    {
        var company = Company("UK");

        var results = ModelValidator.Validate(company);

        Assert.Single(results);
    }
}
