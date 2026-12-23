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
        var mine = CustomerForm.From((await scenario.Customers.GetAsync(scenario.CustomerId, Ct))!);
        await scenario.ChangeCustomerAsync(customer => customer.Email = "neu@holzbau.example");

        mine.City = "Emmendingen";
        Assert.Contains(ReloadHint, Refused(await scenario.Customers.SaveAsync(scenario.CustomerId, mine, Staff, Ct)));

        var stored = (await scenario.Customers.GetAsync(scenario.CustomerId, Ct))!;
        Assert.Equal(("neu@holzbau.example", "Freiburg"), (stored.Email, stored.City));
    }

    [Fact]
    public async Task An_article_saved_by_someone_else_meanwhile_is_not_overwritten()
    {
        using var host = new ArchiveTestHost();
        var articles = new ArticleService(host.DbFactory, host.Clock);
        var id = Succeed(await articles.SaveAsync(null, new ArticleForm { Name = "Montage", UnitCode = "HUR", UnitPrice = 95m }, Staff, Ct));
        var mine = ArticleForm.From((await articles.GetAsync(id, Ct))!);
        var theirs = ArticleForm.From((await articles.GetAsync(id, Ct))!);
        theirs.UnitPrice = 98.5m;
        Succeed(await articles.SaveAsync(id, theirs, Staff, Ct));

        mine.Description = "Anfahrt inbegriffen";
        Assert.Contains(ReloadHint, Refused(await articles.SaveAsync(id, mine, Staff, Ct)));

        var stored = (await articles.GetAsync(id, Ct))!;
        Assert.Equal((98.5m, null), (stored.UnitPrice, stored.Description));
    }

    [Fact]
    public async Task Archive_settings_saved_by_someone_else_meanwhile_are_not_overwritten()
    {
        using var host = new ArchiveTestHost();
        var mine = ArchiveSettingsForm.From(await host.Settings.GetAsync(Ct));
        var theirs = ArchiveSettingsForm.From(await host.Settings.GetAsync(Ct));
        theirs.RetentionYears = 12;
        Succeed(await host.Settings.SaveAsync(theirs, ArchiveTestHost.Admin, Ct));

        mine.SealRecipient = "steuerbuero@example.org";
        Assert.Contains(ReloadHint, Refused(await host.Settings.SaveAsync(mine, ArchiveTestHost.Admin, Ct)));

        var stored = await host.Settings.GetAsync(Ct);
        Assert.Equal((12, null), (stored.RetentionYears, stored.SealRecipient));
    }

    [Fact]
    public async Task Mail_settings_saved_by_someone_else_meanwhile_are_not_overwritten()
    {
        using var host = new ArchiveTestHost();
        var settings = host.Get<SmtpSettingsService>();
        Succeed(await settings.SaveAsync(MailServer(587), ArchiveTestHost.Admin, Ct));
        var mine = (await settings.LoadFormAsync(Ct)).Form;
        var theirs = (await settings.LoadFormAsync(Ct)).Form;
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        theirs.Port = 2525;
        Succeed(await settings.SaveAsync(theirs, ArchiveTestHost.Admin, Ct));

        mine.SenderName = "Muster Service";
        Assert.Contains(ReloadHint, Refused(await settings.SaveAsync(mine, ArchiveTestHost.Admin, Ct)));

        var stored = (await settings.LoadFormAsync(Ct)).Form;
        Assert.Equal((2525, "Muster Montage GmbH"), (stored.Port, stored.SenderName));
    }

    [Fact]
    public async Task An_account_deactivated_meanwhile_does_not_come_back_by_saving_an_older_page()
    {
        using var host = new ArchiveTestHost();
        var id = (await host.Users.ListAsync(Ct)).Single(u => u.Email == ArchiveTestHost.Accountant.Name).Id;
        var mine = UserForm.From((await host.Users.GetAsync(id, Ct))!);
        var theirs = UserForm.From((await host.Users.GetAsync(id, Ct))!);
        theirs.IsActive = false;
        theirs.CurrentPassword = ArchiveTestHost.Password;
        Succeed(await host.Users.UpdateAsync(id, theirs, ArchiveTestHost.Admin, Ct));

        // Nur ein neuer Name: Die Seite fragt dafür nach keinem Passwort – also darf die Absage auch nicht dort stehen.
        mine.DisplayName = "Erika Musterfrau";
        Assert.Contains(ReloadHint, Refused(await host.Users.UpdateAsync(id, mine, ArchiveTestHost.Admin, Ct)));

        // Ein neues Einmal-Passwort samt Bestätigung schaltet das Konto nicht nebenbei wieder frei.
        mine.NewPassword = "ein-ganz-neues-passwort-9";
        mine.CurrentPassword = ArchiveTestHost.Password;
        Assert.Contains(ReloadHint, Refused(await host.Users.UpdateAsync(id, mine, ArchiveTestHost.Admin, Ct)));

        Assert.False((await host.Users.GetAsync(id, Ct))!.IsActive);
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
        Succeed(await scenario.Host.Get<SmtpSettingsService>().SaveAsync(MailServer(smtp.Port), ArchiveTestHost.Admin, Ct));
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

    private static SmtpForm MailServer(int port) => new()
    {
        Host = "127.0.0.1", Port = port, Security = SmtpSecurity.None, SenderName = "Muster Montage GmbH", SenderEmail = "rechnung@muster.example",
    };

    private static async Task ChangeDraftAsync(InvoiceScenario scenario, int id, decimal hours)
    {
        scenario.Host.Clock.Advance(TimeSpan.FromMinutes(1));
        var form = (await scenario.Invoices.EditFormAsync(id, Ct))!;
        form.Lines[0].Quantity = hours;
        Succeed(await scenario.Invoices.SaveAsync(form, ArchiveTestHost.Admin, Ct));
        scenario.Host.Clock.Advance(TimeSpan.FromMinutes(1));
    }
}
