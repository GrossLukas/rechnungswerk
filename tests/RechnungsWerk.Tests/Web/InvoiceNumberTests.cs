using RechnungsWerk.Core.Archive;
using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Core.Invoicing;
using RechnungsWerk.Tests.Archive;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Services;
using static RechnungsWerk.Tests.Web.InvoiceScenario;

namespace RechnungsWerk.Tests.Web;

/// <summary>Wer schon Rechnungen mit einem anderen Programm geschrieben hat, darf keine ihrer Nummern noch einmal vergeben.</summary>
public sealed class InvoiceNumberTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Numbers_of_own_invoices_in_the_archive_are_never_assigned_again()
    {
        using var scenario = await CreateAsync();
        await ArchiveOwnAsync(scenario, "RE-2026-0001");
        await ArchiveOwnAsync(scenario, "RE-2026-0147");

        Assert.Equal(new NumberCheck("RE-2026-0001", "RE-2026-0147"), await scenario.Invoices.NumberToCheckAsync(Ct));
        const string Problem = "Die Rechnungsnummer RE-2026-0001 gibt es schon. Stell unter Einstellungen → Firma die nächste Nummer auf 148.";
        Assert.Equal(Problem, Refused(await SaveDraftAsync(scenario)));

        // Andere Firmendaten lassen sich trotzdem ändern; davon ist die Nummer aber nicht geklärt.
        scenario.Host.Clock.Advance(TimeSpan.FromMinutes(5));
        await scenario.ChangeCompanyAsync(form => form.Phone = "+49 40 7654321");
        Assert.NotNull(await scenario.Invoices.NumberToCheckAsync(Ct));

        var form = CompanyForm.From((await scenario.Companies.GetAsync(Ct))!);
        form.NextInvoiceNumber = 147;
        var refused = await scenario.Companies.SaveAsync(form, ArchiveTestHost.Admin, Ct);
        Assert.False(refused.Succeeded);
        Assert.Equal("Diese Nummer gibt es schon. Die nächste freie ist 148.", refused.ErrorFor(nameof(CompanyForm.NextInvoiceNumber)));
        await scenario.ChangeCompanyAsync(changed => changed.NextInvoiceNumber = 148);

        Assert.Null(await scenario.Invoices.NumberToCheckAsync(Ct));
        Assert.Equal("RE-2026-0148", (await scenario.GetAsync(await scenario.DraftAsync())).Number);
    }

    [Fact]
    public async Task Higher_numbers_in_the_archive_are_pointed_out_until_someone_dealt_with_them()
    {
        using var scenario = await CreateAsync();
        Assert.Null(await scenario.Invoices.NumberToCheckAsync(Ct));

        // Die alten Rechnungen liegen nicht alle im Archiv; auch die fehlenden Nummern sind vergeben.
        scenario.Host.Clock.Advance(TimeSpan.FromMinutes(5));
        await ArchiveOwnAsync(scenario, "RE-2026-0147");
        Assert.Equal(new NumberCheck("RE-2026-0001", "RE-2026-0147"), await scenario.Invoices.NumberToCheckAsync(Ct));

        scenario.Host.Clock.Advance(TimeSpan.FromMinutes(5));
        await scenario.DraftAsync();
        Assert.Null(await scenario.Invoices.NumberToCheckAsync(Ct));
    }

    /// <summary>Alte Rechnungen sind meist einfache PDFs; ihre Nummer steht dann oft nur im Dateinamen. Darauf hinweisen, aber nichts verbieten.</summary>
    [Theory]
    [InlineData("RE-2026-0147.pdf", "RE-2026-0147")]
    [InlineData("Rechnung RE-2026-147 Müller GmbH.pdf", "RE-2026-147")]
    [InlineData("RE-2026-12-05 Müller.pdf", null)]
    [InlineData("Rechnung 147.pdf", null)]
    public async Task File_names_of_own_plain_receipts_count_as_a_hint(string fileName, string? highest)
    {
        using var scenario = await CreateAsync();
        await ArchivePlainAsync(scenario, "Lieferant RE-2026-0999.pdf", ArchiveDirection.Incoming);
        await ArchivePlainAsync(scenario, fileName, ArchiveDirection.Outgoing);

        Assert.Equal(highest is null ? null : new NumberCheck("RE-2026-0001", highest), await scenario.Invoices.NumberToCheckAsync(Ct));
        Assert.Equal("RE-2026-0001", (await scenario.GetAsync(await scenario.DraftAsync())).Number);
    }

    [Fact]
    public async Task A_cancellation_takes_no_number_from_the_archive_either()
    {
        using var scenario = await CreateAsync();
        var id = await scenario.IssuedAsync();
        await ArchiveOwnAsync(scenario, "RE-2026-0002");

        Assert.Equal("Die Rechnungsnummer RE-2026-0002 gibt es schon. Stell unter Einstellungen → Firma die nächste Nummer auf 3.",
            Refused(await scenario.Issuer.CancelAsync(id, null, ArchiveTestHost.Accountant, Ct)));
    }

    [Fact]
    public async Task Foreign_invoices_and_other_number_ranges_do_not_matter()
    {
        using var scenario = await CreateAsync();
        var foreign = Own("RE-2026-0001");
        await ArchiveAsync(scenario, foreign with { Seller = foreign.Seller with { Name = "Lieferant AG", VatId = "DE136695976", TaxNumber = null } });
        await ArchiveOwnAsync(scenario, "2026-0815");
        await ArchiveOwnAsync(scenario, "RE-2026-0001-A");
        await ArchiveOwnAsync(scenario, "RE-2025-0400");

        Assert.Null(await scenario.Invoices.NumberToCheckAsync(Ct));
        // Was RechnungsWerk selbst gestellt und archiviert hat, gehört zum eigenen Nummernkreis.
        await scenario.IssuedAsync();
        Assert.Null(await scenario.Invoices.NumberToCheckAsync(Ct));
        Assert.Equal("RE-2026-0002", (await scenario.GetAsync(await scenario.DraftAsync())).Number);
    }

    /// <summary>Eine irrtümlich abgelegte Rechnung ist als solche vermerkt; ihre Nummer ist nie vergeben worden.</summary>
    [Fact]
    public async Task Voided_documents_do_not_block_a_number()
    {
        using var scenario = await CreateAsync();
        var document = await ArchiveOwnAsync(scenario, "RE-2026-0001");
        Assert.True((await scenario.Host.Archive.SetVoidedAsync(document, true, "Testrechnung", ArchiveTestHost.Accountant, Ct)).Succeeded);

        Assert.Equal("RE-2026-0001", (await scenario.GetAsync(await scenario.DraftAsync())).Number);
    }

    private static InvoiceDocument Own(string number) => TestInvoices.Sample() with { Number = number };

    private static Task<int> ArchiveOwnAsync(InvoiceScenario scenario, string number) => ArchiveAsync(scenario, Own(number));

    private static Task<int> ArchiveAsync(InvoiceScenario scenario, InvoiceDocument document) =>
        scenario.Host.ArchiveAsync(new EInvoiceWriter().Write(document, EInvoiceFormat.XRechnungUbl), document.Number + ".xml");

    private static async Task ArchivePlainAsync(InvoiceScenario scenario, string fileName, ArchiveDirection direction)
    {
        var upload = new ArchiveUpload(fileName, ArchiveSamples.PlainPdf(fileName), ArchiveSource.Import, fileName) { PlainDirection = direction };
        Assert.Equal(ArchiveOutcome.Archived, (await scenario.Host.Archive.ArchiveAsync(upload, ArchiveTestHost.Admin, Ct)).Outcome);
    }

    private static async Task<ServiceResult> SaveDraftAsync(InvoiceScenario scenario)
    {
        var form = scenario.Invoices.NewForm((await scenario.Companies.GetAsync(Ct))!);
        form.CustomerId = scenario.CustomerId;
        form.Lines = [new InvoiceLineForm { Name = "Montage", UnitPrice = 100m }];
        return await scenario.Invoices.SaveAsync(form, ArchiveTestHost.Accountant, Ct);
    }
}
