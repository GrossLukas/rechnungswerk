using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Core.Invoicing;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Services;
using static RechnungsWerk.Tests.Web.InvoiceScenario;

namespace RechnungsWerk.Tests.Web;

/// <summary>
/// Jede Steuerart durch das ganze Programm: Rechnung, Abschlag und Schlussrechnung, je mit Gutschrift oder Storno. Der echte
/// KoSIT-Validator muss jede Datei annehmen, sonst lässt sie sich nicht stellen. Läuft nur, wenn RECHNUNGSWERK_VALIDATOR_URL
/// gesetzt ist (siehe <see cref="KositValidatorIntegrationTests"/>).
/// </summary>
[Trait("Category", "Validator")]
public sealed class TaxTreatmentTests
{
    private static readonly string? ValidatorUrl = Environment.GetEnvironmentVariable("RECHNUNGSWERK_VALIDATOR_URL");

    public static TheoryData<TaxChoice, EInvoiceFormat> All()
    {
        var data = new TheoryData<TaxChoice, EInvoiceFormat>();
        foreach (var tax in Enum.GetValues<TaxChoice>())
        {
            foreach (var format in Enum.GetValues<EInvoiceFormat>())
            {
                data.Add(tax, format);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(All))]
    public async Task Every_tax_treatment_can_be_invoiced_credited_and_cancelled(TaxChoice tax, EInvoiceFormat format)
    {
        Assert.SkipWhen(string.IsNullOrWhiteSpace(ValidatorUrl), "RECHNUNGSWERK_VALIDATOR_URL ist nicht gesetzt.");
        using var scenario = await CreateAsync();
        scenario.Host.Validator.Url = ValidatorUrl!;
        await scenario.ChangeCustomerAsync(form => (form.CountryCode, form.VatId) = tax switch
        {
            TaxChoice.IntraCommunity => ("AT", "ATU12345678"),
            TaxChoice.Export or TaxChoice.OutOfScope => ("CH", null),
            TaxChoice.ReverseCharge => ("DE", "DE987654321"),
            _ => ("DE", null),
        });

        var credited = await IssueAsync(InvoiceKind.Invoice);
        await CreditAsync(credited);
        await CancelAsync(await IssueAsync(InvoiceKind.Invoice));
        var partial = await IssueAsync(InvoiceKind.Partial);
        await CreditAsync(partial);
        Succeed(await scenario.Invoices.SetPaidAsync(partial, Today, Archive.ArchiveTestHost.Accountant, TestContext.Current.CancellationToken));
        await CancelAsync(await IssueAsync(InvoiceKind.Final, partial));

        // Ein Prüfdienst, der nicht antwortet, hält das Stellen nicht auf – hier zählt aber nur, was wirklich geprüft ist.
        await using var db = scenario.Host.CreateDb();
        Assert.Equal(Enumerable.Repeat(ArchiveValidationState.Valid, 8), db.ArchiveDocuments.Select(d => d.ValidationState).ToList());

        Task<int> IssueAsync(InvoiceKind kind, params List<int> partials) => scenario.IssuedAsync(form =>
        {
            (form.Kind, form.PartialInvoiceIds) = (kind, partials);
            form.Lines[0].Tax = tax;
            form.Lines[0].Quantity = kind == InvoiceKind.Partial ? 3m : 10m;
            form.TaxExemptionReason = tax == TaxChoice.Exempt ? "Steuerfrei nach § 4 Nr. 21 UStG" : null;
            form.DeliveryDate = kind == InvoiceKind.Partial && tax != TaxChoice.IntraCommunity ? null : form.IssueDate;
        }, format);

        async Task CreditAsync(int id) => Succeed(await scenario.IssueAsync(await scenario.CreditDraftAsync(id, 1m), format));

        async Task CancelAsync(int id) => Succeed(await scenario.Issuer.CancelAsync(id, "Falsch", Archive.ArchiveTestHost.Accountant, TestContext.Current.CancellationToken));
    }
}
