using System.ComponentModel.DataAnnotations;
using RechnungsWerk.Core.Mail;
using RechnungsWerk.Web.Components.Shared;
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
