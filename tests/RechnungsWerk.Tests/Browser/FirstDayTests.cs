using RechnungsWerk.Core.EInvoice;

namespace RechnungsWerk.Tests.Browser;

/// <summary>
/// Der erste Tag mit RechnungsWerk, im echten Browser gegen das laufende Programm: einrichten, Rechnung stellen, Beleg
/// archivieren, sichern – und danach nachsehen, ob nach Update oder Wiederherstellen alles noch da ist. Die CI startet dazu
/// die Container und das Windows-Programm. Läuft nur, wenn RECHNUNGSWERK_APP_URL gesetzt ist.
/// </summary>
[Trait("Category", "Browser")]
public sealed class FirstDayTests
{
    private const string Email = "kim.muster@example.org";
    private const string FirstPassword = "erster-tag-2026";
    private const string NextPassword = "zweiter-tag-2027";

    /// <summary>Adresse des laufenden Programms, z. B. http://localhost:8080/.</summary>
    private static readonly string? AppUrl = Environment.GetEnvironmentVariable("RECHNUNGSWERK_APP_URL");

    [Fact]
    public async Task Someone_sets_up_issues_an_invoice_and_files_a_receipt()
    {
        Assert.SkipWhen(string.IsNullOrWhiteSpace(AppUrl), "RECHNUNGSWERK_APP_URL ist nicht gesetzt.");
        await using var browser = await InstalledBrowser.StartAsync(AppUrl);

        await SetUpAsync(browser, Setting("RECHNUNGSWERK_SETUP_CODE"));
        await SignInAsync(browser, FirstPassword);

        await browser.OpenAsync("/einstellungen/archiv");
        await browser.FillAsync("Ordner", Setting("RECHNUNGSWERK_BACKUP_FOLDER"));
        await browser.FillAsync("Dein Passwort", FirstPassword);
        await browser.ClickAsync("Speichern");
        await browser.WaitForTextAsync("Gespeichert");

        await browser.OpenAsync("/kunden/neu");
        foreach (var (label, value) in new[] { ("Name", "Holzbau Beispiel OHG"), ("Straße", "Sägewerkstraße 12"), ("PLZ", "79098"), ("Ort", "Freiburg") })
        {
            await browser.FillAsync(label, value);
        }

        await browser.ClickAsync("Speichern");
        await browser.WaitForPathAsync("^\\/kunden$");

        await browser.OpenAsync("/rechnungen/neu");
        await browser.FillAsync("Kunde", "Holzbau Beispiel OHG");
        await browser.FillAsync("Bezeichnung", "Montage");
        await browser.FillAsync("Menge", "10");
        await browser.FillAsync("Preis netto", "100,00");
        await browser.WaitForTextAsync("1.190,00");
        // Mit zwei Ziffern getippt, wie auf Papier: Der Browser macht aus „27“ das Jahr 0027.
        var due = DateOnly.FromDateTime(DateTime.Today).AddYears(1);
        await browser.FillAsync("Fällig am", $"00{due:yy-MM-dd}");
        await browser.WaitForAsync($"probe.field('Fällig am').value === '{due:yyyy-MM-dd}'", "das ganze Jahr");
        await browser.ClickAsync("Entwurf speichern");
        await browser.WaitForPathAsync("^\\/rechnungen\\/\\d+$");
        await browser.ClickAsync("Rechnung stellen");
        await browser.WaitForTextAsync("Danach steht sie fest");
        await browser.ClickAsync("Rechnung stellen");
        await browser.WaitForTextAsync("Gestellt und archiviert.");
        // Sonst wäre der Prüfdienst nicht erreichbar gewesen.
        await browser.WaitForAsync("!document.querySelector('main').innerText.includes('Amtlich geprüft ist die Rechnung nicht')", "die amtliche Prüfung");
        var invoice = await browser.LoadAsync("Herunterladen");
        AssertIsTheInvoice(invoice);
        Assert.Equal(due, new EInvoiceReader().Read(invoice).View.DueDate);

        var file = Path.Combine(Path.GetTempPath(), $"rechnungswerk-{Guid.NewGuid():N}.pdf");
        await File.WriteAllBytesAsync(file, invoice, TestContext.Current.CancellationToken);
        try
        {
            await browser.OpenAsync("/pruefen");
            await browser.ChooseFileAsync("#validate-upload", file);
            await browser.WaitForAsync("document.querySelector('.verdict-ok')", "das Ergebnis „Gültig“");
        }
        finally
        {
            File.Delete(file);
        }

        await browser.OpenAsync("/archiv");
        await browser.ChooseFileAsync("#archive-upload", Path.Combine(AppContext.BaseDirectory, "Beispiele", "xrechnung", "01.10a-INVOICE_ubl.xml"));
        await browser.ClickAsync("1 Datei archivieren");
        await browser.WaitForTextAsync("1 archiviert");

        await browser.OpenAsync("/einstellungen/archiv");
        await browser.ClickAsync("Jetzt sichern");
        await browser.WaitForAsync("document.querySelector('main .notice-success')", "die fertige Sicherung");
        await CheckArchiveAsync(browser);
        Assert.Empty(browser.Problems);
    }

    [Fact]
    public async Task Everything_is_still_there()
    {
        Assert.SkipWhen(string.IsNullOrWhiteSpace(AppUrl), "RECHNUNGSWERK_APP_URL ist nicht gesetzt.");
        await using var browser = await InstalledBrowser.StartAsync(AppUrl);
        var oneTimePassword = Environment.GetEnvironmentVariable("RECHNUNGSWERK_ONE_TIME_PASSWORD");

        await SignInAsync(browser, oneTimePassword ?? FirstPassword);
        if (oneTimePassword is not null)
        {
            Assert.Equal("/einstellungen/konto", await browser.PathAsync());
            await browser.FillAsync("Aktuelles Passwort", oneTimePassword);
            await browser.FillAsync("Neues Passwort", NextPassword);
            await browser.FillAsync("Neues Passwort wiederholen", NextPassword);
            await browser.ClickAsync("Passwort ändern");
            await browser.WaitForPathAsync("^\\/rechnungen$");
        }

        await browser.OpenAsync("/rechnungen");
        await browser.WaitForTextAsync("Holzbau Beispiel OHG");
        await browser.WaitForTextAsync("Offen: 1.190,00");
        await browser.OpenAsync("/rechnungen/1");
        AssertIsTheInvoice(await browser.LoadAsync("Herunterladen"));
        await browser.OpenAsync("/archiv");
        await browser.WaitForTextAsync("Alle (2)");
        await CheckArchiveAsync(browser);
        Assert.Empty(browser.Problems);
    }

    private static string Setting(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : throw new InvalidOperationException($"{name} ist nicht gesetzt.");

    private static async Task SetUpAsync(InstalledBrowser browser, string code)
    {
        await browser.OpenAsync("/einrichtung");
        await browser.WaitForConnectionAsync();
        foreach (var (field, value) in new[]
                 {
                     ("form.SetupCode", code), ("form.Email", Email), ("form.Password", FirstPassword), ("form.ConfirmPassword", FirstPassword),
                     ("Model.Name", "Muster Montage GmbH"), ("Model.Street", "Hafenstraße 1"), ("Model.PostalCode", "20095"), ("Model.City", "Hamburg"),
                     ("Model.VatId", "DE123456789"), ("Model.ContactName", "Kim Muster"), ("Model.Phone", "+49 40 1234567"),
                     ("Model.Email", "rechnung@muster.example"), ("Model.Iban", "DE02 1203 0000 0000 2020 51"),
                 })
        {
            await browser.FillAsync($"[name='{field}']", value);
        }

        await browser.ClickAsync("Einrichten");
        await browser.WaitForPathAsync("^\\/anmelden$");
    }

    private static async Task SignInAsync(InstalledBrowser browser, string password)
    {
        await browser.OpenAsync("/anmelden");
        await browser.FillAsync("E-Mail", Email);
        await browser.FillAsync("Passwort", password);
        await browser.ClickAsync("Anmelden");
        await browser.WaitForPathAsync("^\\/(?!anmelden)");
    }

    private static async Task CheckArchiveAsync(InstalledBrowser browser)
    {
        await browser.OpenAsync("/archiv/kontrolle");
        await browser.ClickAsync("Archiv kontrollieren");
        await browser.WaitForAsync("document.querySelector('.verdict-ok')?.innerText.includes('In Ordnung')", "das Ergebnis „In Ordnung“");
    }

    private static void AssertIsTheInvoice(byte[] file)
    {
        var view = new EInvoiceReader().Read(file).View;
        Assert.EndsWith("0001", view.Number);
        Assert.Equal(1190m, view.Totals.GrandTotal);
    }
}
