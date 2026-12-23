using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Core.Mail;
using RechnungsWerk.Tests.Archive;
using RechnungsWerk.Web.Infrastructure;
using RechnungsWerk.Web.Services;
using static RechnungsWerk.Tests.Web.InvoiceScenario;

namespace RechnungsWerk.Tests.Web;

/// <summary>
/// Zwei Leute – oder zwei Fenster – arbeiten am selben Datensatz: Wer zuletzt speichert, überschreibt nicht still, was in der
/// Zwischenzeit dazugekommen ist, und gestellt wird nur, was jemand gesehen hat.
/// </summary>
public sealed class EditConflictTests
{
    private const string ReloadHint = "Lade die Seite neu und trage deine Änderung noch einmal ein.";

    private static readonly Actor Staff = ArchiveTestHost.Accountant;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_draft_saved_by_someone_else_meanwhile_is_not_overwritten()
    {
        using var scenario = await CreateAsync();
        var id = await scenario.DraftAsync();
        var mine = (await scenario.Invoices.EditFormAsync(id, Ct))!;
        await ChangeDraftAsync(scenario, id, hours: 12m);

        mine.Note = "Vielen Dank für den Auftrag.";
        Assert.Contains(ReloadHint, Refused(await scenario.Invoices.SaveAsync(mine, Staff, Ct)));

        var stored = await scenario.GetAsync(id);
        Assert.Equal((12m, null), (Assert.Single(stored.Lines).Quantity, stored.Note));

        // Neu geladen steht die Änderung des anderen da, und die eigene kommt dazu.
        var reloaded = (await scenario.Invoices.EditFormAsync(id, Ct))!;
        reloaded.Note = mine.Note;
        Succeed(await scenario.Invoices.SaveAsync(reloaded, Staff, Ct));
        stored = await scenario.GetAsync(id);
        Assert.Equal((12m, mine.Note), (Assert.Single(stored.Lines).Quantity, stored.Note));
    }

    [Fact]
    public async Task New_master_data_do_not_get_in_the_way_of_an_open_draft()
    {
        using var scenario = await CreateAsync();
        var id = await scenario.DraftAsync();
        var form = (await scenario.Invoices.EditFormAsync(id, Ct))!;
        scenario.Host.Clock.Advance(TimeSpan.FromMinutes(1));
        await scenario.ChangeCompanyAsync(company => company.Phone = "+49 40 7654321");
        await scenario.ChangeCustomerAsync(customer => customer.City = "Emmendingen");

        form.Note = "Vielen Dank für den Auftrag.";
        Succeed(await scenario.Invoices.SaveAsync(form, Staff, Ct));

        var stored = await scenario.GetAsync(id);
        Assert.Equal(("+49 40 7654321", "Emmendingen", form.Note), (stored.Seller.Phone, stored.Buyer.City, stored.Note));
    }

    [Fact]
    public async Task Saving_the_company_does_not_turn_back_the_invoice_counter()
    {
        using var scenario = await CreateAsync();
        // Das Fenster mit den Firmendaten steht schon länger offen, als nebenan eine Rechnung entsteht.
        var open = CompanyForm.From((await scenario.Companies.GetAsync(Ct))!);
        await scenario.DraftAsync();

        open.Phone = "+49 40 7654321";
        Succeed(await scenario.Companies.SaveAsync(open, ArchiveTestHost.Admin, Ct));
        Assert.Equal("RE-2026-0002", (await scenario.GetAsync(await scenario.DraftAsync())).Number);

        // Wer die Nummer selbst ändert, setzt sie auch.
        await scenario.ChangeCompanyAsync(company => company.NextInvoiceNumber = 100);
        Assert.Equal("RE-2026-0100", (await scenario.GetAsync(await scenario.DraftAsync())).Number);
    }

    [Fact]
    public async Task Company_details_saved_by_someone_else_meanwhile_are_not_overwritten()
    {
        using var scenario = await CreateAsync();
        var mine = CompanyForm.From((await scenario.Companies.GetAsync(Ct))!);
        scenario.Host.Clock.Advance(TimeSpan.FromMinutes(1));
        await scenario.ChangeCompanyAsync(company => company.Iban = "DE89 3704 0044 0532 0130 00");

        mine.Phone = "+49 40 7654321";
        Assert.Contains(ReloadHint, Refused(await scenario.Companies.SaveAsync(mine, ArchiveTestHost.Admin, Ct)));

        Assert.Equal("DE89370400440532013000", (await scenario.Companies.GetAsync(Ct))!.Iban);
    }

    [Fact]
    public async Task A_customer_saved_by_someone_else_meanwhile_is_not_overwritten()
    {
        using var scenario = await CreateAsync();
        var loaded = CustomerForm.From((await scenario.Customers.GetAsync(scenario.CustomerId, Ct))!);
        await scenario.ChangeCustomerAsync(customer => customer.Email = "neu@holzbau.example");

        var mine = loaded with { City = "Emmendingen" };
        Assert.Contains(ReloadHint, Refused(await scenario.Customers.SaveAsync(scenario.CustomerId, mine, loaded, Staff, Ct)));

        var stored = (await scenario.Customers.GetAsync(scenario.CustomerId, Ct))!;
        Assert.Equal(("neu@holzbau.example", "Freiburg"), (stored.Email, stored.City));
    }

    [Fact]
    public async Task An_article_saved_by_someone_else_meanwhile_is_not_overwritten()
    {
        using var host = new ArchiveTestHost();
        var articles = new ArticleService(host.DbFactory, host.Clock);
        var id = Succeed(await articles.SaveAsync(null, new ArticleForm { Name = "Montage", UnitCode = "HUR", UnitPrice = 95m }, null, Staff, Ct));
        var loaded = ArticleForm.From((await articles.GetAsync(id, Ct))!);
        Succeed(await articles.SaveAsync(id, loaded with { UnitPrice = 98.5m }, loaded, Staff, Ct));

        var mine = loaded with { Description = "Anfahrt inbegriffen" };
        Assert.Contains(ReloadHint, Refused(await articles.SaveAsync(id, mine, loaded, Staff, Ct)));

        var stored = (await articles.GetAsync(id, Ct))!;
        Assert.Equal((98.5m, null), (stored.UnitPrice, stored.Description));
    }

    [Fact]
    public async Task Only_the_draft_someone_has_seen_is_issued()
    {
        using var scenario = await CreateAsync();
        var id = await scenario.DraftAsync();
        var shown = (await scenario.Invoices.DocumentAsync(id, Ct))!;
        await ChangeDraftAsync(scenario, id, hours: 99m);

        var refused = await scenario.Issuer.IssueAsync(id, shown, EInvoiceFormat.ZugferdPdf, Staff, Ct);

        Assert.Contains("Sieh sie dir noch einmal an", Refused(refused));
        Assert.True(refused.Outdated);
        Assert.False((await scenario.GetAsync(id)).IsLocked);
        Succeed(await scenario.IssueAsync(id, EInvoiceFormat.ZugferdPdf));
    }

    [Fact]
    public async Task Two_people_sending_the_same_draft_mail_it_once()
    {
        await using var smtp = new FakeSmtpServer();
        using var scenario = await CreateAsync();
        Succeed(await scenario.Host.Get<SmtpSettingsService>().SaveAsync(new SmtpForm
        {
            Host = "127.0.0.1", Port = smtp.Port, Security = SmtpSecurity.None, SenderName = "Muster Montage GmbH", SenderEmail = "rechnung@muster.example",
        }, ArchiveTestHost.Admin, Ct));
        var mail = scenario.Host.Get<InvoiceMailService>();
        var id = await scenario.DraftAsync();
        var shown = (await scenario.Invoices.DocumentAsync(id, Ct))!;

        Succeed(await mail.SendInvoiceAsync(id, shown, EInvoiceFormat.ZugferdPdf, "buchhaltung@holzbau.example", null, Staff, Ct));
        var second = await mail.SendInvoiceAsync(id, shown, EInvoiceFormat.ZugferdPdf, "buchhaltung@holzbau.example", null, ArchiveTestHost.Admin, Ct);

        Assert.Equal("Diese Rechnung ist schon gestellt.", Refused(second));
        Assert.True(second.Outdated);
        Assert.Single(smtp.Messages);
        // Wer sie danach als gestellte Rechnung vor sich hat, kann sie bewusst noch einmal senden.
        Succeed(await mail.SendInvoiceAsync(id, null, EInvoiceFormat.ZugferdPdf, "buchhaltung@holzbau.example", null, ArchiveTestHost.Admin, Ct));
        Assert.Equal(2, smtp.Messages.Count);
    }

    private static async Task ChangeDraftAsync(InvoiceScenario scenario, int id, decimal hours)
    {
        scenario.Host.Clock.Advance(TimeSpan.FromMinutes(1));
        var form = (await scenario.Invoices.EditFormAsync(id, Ct))!;
        form.Lines[0].Quantity = hours;
        Succeed(await scenario.Invoices.SaveAsync(form, ArchiveTestHost.Admin, Ct));
        scenario.Host.Clock.Advance(TimeSpan.FromMinutes(1));
    }
}
