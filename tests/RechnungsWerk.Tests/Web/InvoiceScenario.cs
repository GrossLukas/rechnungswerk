using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Core.Invoicing;
using RechnungsWerk.Tests.Archive;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;
using RechnungsWerk.Web.Services;

namespace RechnungsWerk.Tests.Web;

/// <summary>Firma, Kunde und Rechnungen für Tests rund ums Stellen – angelegt über die echten Dienste.</summary>
internal sealed class InvoiceScenario : IDisposable
{
    public static readonly DateOnly Today = new(2026, 12, 22);

    private InvoiceScenario()
    {
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ArchiveTestHost Host { get; } = new(new DateTimeOffset(2026, 12, 22, 9, 0, 0, TimeSpan.Zero));

    public InvoiceService Invoices => Host.Get<InvoiceService>();

    public InvoiceIssueService Issuer => Host.Get<InvoiceIssueService>();

    public CompanyService Companies => Host.Get<CompanyService>();

    public CustomerService Customers => new(Host.DbFactory, Host.Clock);

    public int CustomerId { get; private set; }

    public static async Task<InvoiceScenario> CreateAsync()
    {
        var scenario = new InvoiceScenario();
        await scenario.ChangeCompanyAsync(_ => { });
        scenario.CustomerId = await scenario.CustomerAsync();
        return scenario;
    }

    public async Task ChangeCompanyAsync(Action<CompanyForm> change)
    {
        var form = await Companies.GetAsync(Ct) is { } profile ? CompanyForm.From(profile) : new CompanyForm
        {
            Name = "Muster Montage GmbH",
            Street = "Hafenstraße 1",
            PostalCode = "20095",
            City = "Hamburg",
            VatId = "DE123456789",
            TaxNumber = "12/345/67890",
            ContactName = "Erika Mustermann",
            Phone = "+49 40 1234567",
            Email = "rechnung@muster.example",
            Iban = "DE02 1203 0000 0000 2020 51",
        };
        change(form);
        Succeed(await Companies.SaveAsync(form, ArchiveTestHost.Admin, Ct));
    }

    public async Task<int> CustomerAsync(Action<CustomerForm>? change = null)
    {
        var form = new CustomerForm
        {
            Name = "Holzbau Beispiel OHG",
            Street = "Sägewerkstraße 12",
            PostalCode = "79098",
            City = "Freiburg",
            Email = "buchhaltung@holzbau.example",
            VatId = "DE987654321",
        };
        change?.Invoke(form);
        return Succeed(await Customers.SaveAsync(null, form, ArchiveTestHost.Accountant, Ct));
    }

    public async Task ChangeCustomerAsync(Action<CustomerForm> change)
    {
        var form = CustomerForm.From((await Customers.GetAsync(CustomerId, Ct))!);
        change(form);
        Succeed(await Customers.SaveAsync(CustomerId, form, ArchiveTestHost.Accountant, Ct));
    }

    /// <summary>Entwurf über zehn Stunden zu 100 € – 1.000 € netto, 1.190 € brutto.</summary>
    public async Task<int> DraftAsync(Action<InvoiceForm>? change = null)
    {
        var form = Invoices.NewForm((await Companies.GetAsync(Ct))!);
        form.CustomerId = CustomerId;
        form.Lines = [new InvoiceLineForm { Name = "Montage", Quantity = 10m, UnitCode = "HUR", UnitPrice = 100m }];
        change?.Invoke(form);
        return Succeed(await Invoices.SaveAsync(form, ArchiveTestHost.Accountant, Ct));
    }

    public async Task<int> IssuedAsync(Action<InvoiceForm>? change = null, EInvoiceFormat format = EInvoiceFormat.XRechnungUbl) =>
        Succeed(await IssueAsync(await DraftAsync(change), format));

    /// <summary>Gestellte Abschlagsrechnung, die der Kunde heute bezahlt hat; nur eine solche darf eine Schlussrechnung abziehen.</summary>
    public async Task<int> PaidPartialAsync(Action<InvoiceForm>? change = null)
    {
        var id = await IssuedAsync(form =>
        {
            form.Kind = InvoiceKind.Partial;
            change?.Invoke(form);
        });
        Succeed(await Invoices.SetPaidAsync(id, Today, ArchiveTestHost.Accountant, Ct));
        return id;
    }

    /// <summary>Stellt den Entwurf, wie ihn die Seite gerade zeigt.</summary>
    public async Task<ServiceResult> IssueAsync(int id, EInvoiceFormat format, Actor? actor = null) =>
        await Issuer.IssueAsync(id, (await Invoices.DocumentAsync(id, Ct))!, format, actor ?? ArchiveTestHost.Accountant, Ct);

    /// <summary>Gutschrift zu einer Rechnung über so viele Stunden zu 100 €.</summary>
    public async Task<int> CreditDraftAsync(int invoiceId, decimal hours)
    {
        var (form, problem) = await Invoices.CreditNoteFormAsync(invoiceId, Ct);
        Assert.Null(problem);
        form!.Lines[0].Quantity = hours;
        return Succeed(await Invoices.SaveAsync(form, ArchiveTestHost.Accountant, Ct));
    }

    public async Task<Invoice> GetAsync(int id) => (await Invoices.GetAsync(id, Ct))!;

    /// <summary>Wo die Rechnung steht – so, wie Liste und Einzelansicht es zeigen; beide müssen dasselbe sagen.</summary>
    public async Task<InvoiceRow> RowAsync(int id)
    {
        var invoice = await GetAsync(id);
        var single = Invoices.Row(invoice, await Invoices.LinksAsync(invoice, Ct));
        var listed = (await Invoices.ListAsync(Ct)).Single(r => r.Invoice.Id == id);
        Assert.Equal((listed.State, listed.OpenAmount, listed.Amount), (single.State, single.OpenAmount, single.Amount));
        return listed;
    }

    public async Task<InvoiceView> FileViewAsync(int id) => new EInvoiceReader().Read((await Issuer.FileAsync(id, Ct))!.Content).View;

    public static int Succeed(ServiceResult result)
    {
        Assert.True(result.Succeeded, string.Join(" ", result.Errors));
        return result.Id ?? 0;
    }

    /// <summary>Die eine Meldung, mit der etwas abgelehnt wurde.</summary>
    public static string Refused(ServiceResult result)
    {
        Assert.False(result.Succeeded);
        return Assert.Single(result.Errors);
    }

    public void Dispose() => Host.Dispose();
}

/// <summary>Prüfdienst, der jede Datei annimmt oder ablehnt – und nebenher tut, was der Test vorgibt.</summary>
internal sealed class FakeValidator : IAsyncDisposable
{
    private readonly WebApplication app;

    private FakeValidator()
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().UseUrls("http://127.0.0.1:0");
        app = builder.Build();
        app.Run(async context =>
        {
            await context.Request.Body.CopyToAsync(Stream.Null, context.RequestAborted);
            if (WhileChecking is { } work)
            {
                WhileChecking = null;
                await work();
            }

            var outcome = Accepts ? "accept" : "reject";
            context.Response.StatusCode = Accepts ? StatusCodes.Status200OK : StatusCodes.Status406NotAcceptable;
            await context.Response.Body.WriteAsync(Encoding.UTF8.GetBytes($"""
                <rep:report xmlns:rep="http://www.xoev.de/de/validator/varl/1" xmlns:s="http://www.xoev.de/de/validator/framework/1/scenarios">
                  <rep:scenarioMatched>
                    <s:scenario><s:name>EN16931 XRechnung</s:name></s:scenario>
                    <rep:validationStepResult id="val-sch" valid="true"><s:resource><s:name>Regeln</s:name></s:resource></rep:validationStepResult>
                  </rep:scenarioMatched>
                  <rep:assessment><rep:{outcome}/></rep:assessment>
                </rep:report>
                """), context.RequestAborted);
        });
    }

    public bool Accepts { get; set; } = true;

    /// <summary>Läuft einmal, während das Programm auf das Ergebnis wartet.</summary>
    public Func<Task>? WhileChecking { get; set; }

    public static async Task<FakeValidator> StartAsync(ArchiveTestHost host)
    {
        var validator = new FakeValidator();
        await validator.app.StartAsync(TestContext.Current.CancellationToken);
        host.Validator.Url = validator.app.Urls.Single();
        return validator;
    }

    public ValueTask DisposeAsync() => app.DisposeAsync();
}
