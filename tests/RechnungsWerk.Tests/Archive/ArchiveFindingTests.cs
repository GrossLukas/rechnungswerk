using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Core.Formatting;
using RechnungsWerk.Core.Invoicing;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;
using RechnungsWerk.Web.Services;

namespace RechnungsWerk.Tests.Archive;

/// <summary>Belege wiederfinden: Suche, Jahre und Zeiträume.</summary>
public sealed class ArchiveFindingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<int> ArchiveAsync(ArchiveTestHost host, string number, string? partner, DateOnly? date)
    {
        var id = await host.ArchiveAsync(ArchiveSamples.PlainPdf(number), $"{number}.pdf");
        var form = ArchiveDetailsForm.From((await host.Archive.GetAsync(id, Ct))!);
        (form.Partner, form.InvoiceNumber, form.InvoiceDate) = (partner, number, date);
        var saved = await host.Archive.UpdateDetailsAsync(id, form, null, ArchiveTestHost.Accountant, Ct);
        Assert.True(saved.Succeeded, string.Join(", ", saved.Errors));
        return id;
    }

    private static async Task<List<int>> FindAsync(ArchiveTestHost host, string search) =>
        (await host.Archive.ListAsync(new ArchiveQuery(search), Ct)).Items.Select(d => d.Id).Order().ToList();

    [Fact]
    public async Task Umlauts_accents_and_capital_letters_do_not_hide_a_document()
    {
        using var host = new ArchiveTestHost();
        var mueller = await ArchiveAsync(host, "RE-1", "MÜLLER & Söhne", null);
        // So liefert macOS denselben Namen: „u“ und der Umlautpunkt als zwei Zeichen.
        var decomposed = await ArchiveAsync(host, "RE-2", "Mu\u0308ller Metallbau", null);
        var written = await ArchiveAsync(host, "RE-3", "Mueller Druck", null);
        var other = await ArchiveAsync(host, "RE-4", "Café Weiß, Straße 7", null);

        foreach (var search in new[] { "müller", "MÜLLER", "mueller", "Mu\u0308ller", "Mülle" })
        {
            Assert.Equal([mueller, decomposed, written], await FindAsync(host, search));
        }

        Assert.Equal([mueller, decomposed], await FindAsync(host, "muller"));
        Assert.Equal([mueller], await FindAsync(host, "soehne müller"));
        Assert.Equal([other], await FindAsync(host, "cafe"));
        Assert.Equal([other], await FindAsync(host, "strasse"));
        Assert.Equal([other], await FindAsync(host, "WEISS"));
        Assert.Equal([], await FindAsync(host, "meier"));
        // Platzhalter der Datenbank sind gewöhnliche Zeichen.
        Assert.Equal([], await FindAsync(host, "%"));
        Assert.Equal([], await FindAsync(host, "M_ller"));
    }

    [Theory]
    [InlineData("Müller", "mueller", true)]
    [InlineData("Mueller", "Müller", true)]
    [InlineData("Muller", "müller", true)]
    [InlineData("Bauer", "er", true)]
    [InlineData("Bauer", "baur", false)]
    [InlineData("Søren Ødegård", "soren", true)]
    [InlineData("Søren Ødegård", "odegard", true)]
    [InlineData("Œuvre", "oeuvre", true)]
    [InlineData("STRASSE", "straße", true)]
    [InlineData("", "a", false)]
    [InlineData(null, "a", false)]
    public void A_word_is_found_however_it_is_written(string? text, string word, bool expected) =>
        Assert.Equal(expected, new SearchWord(word).IsIn(text));

    [Fact]
    public void Broken_characters_in_a_foreign_file_name_do_not_stop_the_search()
    {
        Assert.True(new SearchWord("KAPUTT").IsIn("kaputt \ud800.pdf"));
        Assert.True(new SearchWord("\ud800").IsIn("kaputt \ud800.pdf"));
    }

    [Fact]
    public async Task Only_years_with_documents_are_offered_and_an_impossible_date_does_not_count()
    {
        using var host = new ArchiveTestHost();
        await ArchiveAsync(host, "RE-1", "A", new DateOnly(2019, 3, 1));
        await ArchiveAsync(host, "RE-2", "B", new DateOnly(2027, 1, 5));
        var future = await ArchiveAsync(host, "RE-3", "C", null);
        var ancient = await ArchiveAsync(host, "RE-4", "D", null);
        // Aus einer fremden E-Rechnung kommt jedes Datum herein, auch ein unmögliches.
        SetDate(host, future, "9999-12-31");
        SetDate(host, ancient, "0001-01-01");

        // 2026: Die beiden unmöglichen zählen mit dem Tag, an dem sie archiviert wurden.
        Assert.Equal([2027, 2026, 2019], await host.Archive.YearsAsync(Ct));
        Assert.Equal([future, ancient], (await host.Archive.ListAsync(new ArchiveQuery(Year: 2026), Ct)).Items.Select(d => d.Id).Order());
        Assert.Equal(2, await host.Export.CountAsync(new ExportRequest(new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31)), Ct));
        Assert.Equal(0, await host.Export.CountAsync(new ExportRequest(new DateOnly(9999, 1, 1), new DateOnly(9999, 12, 31)), Ct));
        var name = ArchiveExportService.EntryName((await host.Archive.GetAsync(future, Ct))!);
        Assert.StartsWith("Belege/2026/", name, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_year_ends_at_midnight_in_germany_not_in_greenwich()
    {
        // 23:30 Uhr UTC am 31. Dezember ist in Deutschland schon Neujahr.
        using var host = new ArchiveTestHost(new DateTimeOffset(2026, 12, 31, 23, 30, 0, TimeSpan.Zero));
        var newYear = await host.ArchiveAsync(ArchiveSamples.PlainPdf("RE-2"), "zwei.pdf");

        Assert.Equal([2027], await host.Archive.YearsAsync(Ct));
        Assert.Equal([newYear], (await host.Archive.ListAsync(new ArchiveQuery(Year: 2027), Ct)).Items.Select(d => d.Id));
        Assert.Empty((await host.Archive.ListAsync(new ArchiveQuery(Year: 2026), Ct)).Items);
        Assert.Equal(1, await host.Export.CountAsync(new ExportRequest(new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31)), Ct));
        Assert.Equal(0, await host.Export.CountAsync(new ExportRequest(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31)), Ct));
    }

    [Theory]
    [InlineData("2026-07-01", "2026-06-30T22:00:00")]
    [InlineData("2027-01-01", "2026-12-31T23:00:00")]
    public void A_german_day_starts_at_german_midnight(string day, string utc) =>
        Assert.Equal(DateTime.Parse(utc, System.Globalization.CultureInfo.InvariantCulture),
            Display.StartOfGermanDay(DateOnly.Parse(day, System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>Wie es beim Lesen einer fremden E-Rechnung hereinkäme – die Eingabe von Hand lehnt solche Daten ab.</summary>
    private static void SetDate(ArchiveTestHost host, int id, string date) =>
        host.ExecuteRaw($"UPDATE ArchiveDocuments SET InvoiceDate = '{date}' WHERE Id = {id}");

    // ------------------------------------------------------------------ Belegseite: ungespeicherte Eingaben

    [Fact]
    public async Task Typed_details_that_are_not_saved_yet_never_overwrite_what_somebody_else_saved_meanwhile()
    {
        using var host = new ArchiveTestHost();
        var id = await ArchiveAsync(host, "RE-1", "Müller", null);
        var before = ArchiveDetailsForm.From((await host.Archive.GetAsync(id, Ct))!);
        var typed = before.Copy();
        typed.Note = "noch nicht gespeichert";

        // Jemand anderes speichert – danach hakt die erste Person „Gebucht“ ab, und ihre Seite lädt den Beleg neu.
        var others = before.Copy();
        others.Partner = "Müller GmbH";
        Assert.True((await host.Archive.UpdateDetailsAsync(id, others, before, ArchiveTestHost.Admin, Ct)).Succeeded);
        Assert.True((await host.Archive.SetBookedAsync(id, true, ArchiveTestHost.Accountant, Ct)).Succeeded);
        var fresh = ArchiveDetailsForm.From((await host.Archive.GetAsync(id, Ct))!);
        var (form, loaded) = ArchiveDetailsForm.AfterReload(typed, before, fresh);

        Assert.Equal("noch nicht gespeichert", form.Note);
        var saved = await host.Archive.UpdateDetailsAsync(id, form, loaded, ArchiveTestHost.Accountant, Ct);
        Assert.Equal(ArchiveService.ChangedMeanwhile, Assert.Single(saved.Errors));
        Assert.Equal("Müller GmbH", (await host.Archive.GetAsync(id, Ct))!.Partner);

        // Ohne eigene Eingaben zeigt das Formular den neuen Stand.
        var (untouched, basis) = ArchiveDetailsForm.AfterReload(before.Copy(), before, fresh);
        Assert.Equal("Müller GmbH", untouched.Partner);
        Assert.Same(fresh, basis);
    }
}

/// <summary>Was die Verwaltung an Firma und Versand ändert, steht im Protokoll: Beides entscheidet über jede Rechnung.</summary>
public sealed class SettingsJournalTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CompanyForm Company() => new()
    {
        Name = "Muster Software GmbH",
        Street = "Hafenstraße 1",
        PostalCode = "20095",
        City = "Hamburg",
        TaxNumber = "12/345/67890",
        ContactName = "Erika Muster",
        Phone = "040 123",
        Email = "info@muster.example",
        Iban = "DE89 3704 0044 0532 0130 00",
        NextInvoiceNumber = 7,
    };

    private static async Task<List<string>> EntriesAsync(ArchiveTestHost host, ArchiveAction action)
    {
        await using var db = host.CreateDb();
        return (await db.ArchiveJournal.AsNoTracking().Where(e => e.Action == action).OrderBy(e => e.Sequence).ToListAsync(Ct)).Select(JournalText.Details).ToList();
    }

    [Fact]
    public async Task Changes_to_the_company_are_logged_field_by_field()
    {
        using var host = new ArchiveTestHost();
        var companies = host.Get<CompanyService>();
        Assert.True((await companies.SaveAsync(Company(), ArchiveTestHost.Admin, Ct)).Succeeded);
        var changed = Company();
        changed.Iban = "DE02 1203 0000 0000 2020 51";
        changed.NextInvoiceNumber = 3;
        Assert.True((await companies.SaveAsync(changed, ArchiveTestHost.Admin, Ct)).Succeeded);
        // Ohne Änderung kein Eintrag.
        Assert.True((await companies.SaveAsync(changed, ArchiveTestHost.Admin, Ct)).Succeeded);

        var entries = await EntriesAsync(host, ArchiveAction.CompanyChanged);

        Assert.Equal(2, entries.Count);
        Assert.Contains("Firmenname: – → „Muster Software GmbH“", entries[0]);
        Assert.Equal("IBAN: „DE89370400440532013000“ → „DE02120300000000202051“ · Nächste Rechnungsnummer: „7“ → „3“", entries[1]);
        await using var db = host.CreateDb();
        Assert.All(await db.ArchiveJournal.Where(e => e.Action == ArchiveAction.CompanyChanged).ToListAsync(Ct), e => Assert.Equal(ArchiveTestHost.Admin.Name, e.Actor));
        Assert.True((await host.Integrity.CheckAsync(Actor.System, Ct))!.Ok);
    }

    /// <summary>Ein Feld der Firma hat viele Stellen: Formular, Datenbank, Rechnung, Protokoll. Hier fällt auf, wenn eine fehlt.</summary>
    [Fact]
    public async Task Every_company_detail_is_stored_put_on_the_invoice_and_logged_by_name()
    {
        using var host = new ArchiveTestHost();
        var companies = host.Get<CompanyService>();
        var filled = new CompanyForm
        {
            Name = "Beispiel e. K.", Street = "Hafenstraße 1", PostalCode = "5020", City = "Salzburg", CountryCode = "AT", VatId = "ATU12345675",
            TaxNumber = "12/345/67890", ContactName = "Erika Muster", Phone = "0662 123", Email = "info@muster.example",
            Iban = "DE89370400440532013000", Bic = "COBADEFFXXX", BankName = "Commerzbank", AccountHolder = "Erika Muster", IsSmallBusiness = true,
            LegalSeat = "Wien", RegisterCourt = "Handelsgericht Wien", RegisterNumber = "FN 123456a", Management = "Erika Muster",
            CreditorId = "DE98ZZZ09999999999", UsesCashAccounting = true, InvoiceNumberPrefix = "R-", NextInvoiceNumber = 7, DefaultPaymentDays = 30,
            DefaultFormat = EInvoiceFormat.XRechnungCii,
        };
        var fields = typeof(CompanyForm).GetProperties().Where(p => p.Name != nameof(CompanyForm.LoadedVersion)).ToList();
        Assert.All(fields, field => Assert.NotEqual(field.GetValue(new CompanyForm()), field.GetValue(filled)));

        Assert.True((await companies.SaveAsync(filled, ArchiveTestHost.Admin, Ct)).Succeeded);

        var profile = (await companies.GetAsync(Ct))!;
        var stored = CompanyForm.From(profile);
        Assert.All(fields, field => Assert.Equal(field.GetValue(filled), field.GetValue(stored)));
        Assert.All(typeof(SellerInfo).GetProperties(), detail =>
            Assert.Equal(typeof(CompanyForm).GetProperty(detail.Name)!.GetValue(filled), detail.GetValue(profile.ToSellerInfo())));

        // Fehlt der Name eines Felds, stünde im Protokoll sein Kürzel aus dem Programmtext.
        var logged = Assert.Single(await EntriesAsync(host, ArchiveAction.CompanyChanged)).Split(" · ");
        Assert.Equal(fields.Count, logged.Length);
        Assert.All(logged, change => Assert.Matches("^[A-ZÄÖÜ]", change));
    }

    [Fact]
    public async Task Changes_to_the_mail_access_are_logged_without_the_password()
    {
        using var host = new ArchiveTestHost();
        var smtp = host.Get<SmtpSettingsService>();
        var form = new SmtpForm
        {
            Host = "smtp.example.org", Port = 587, UserName = "rechnung@muster.example", NewPassword = "streng-geheim-42", SenderName = "Muster",
            SenderEmail = "rechnung@muster.example",
        };
        Assert.True((await smtp.SaveAsync(form, ArchiveTestHost.Admin, Ct)).Succeeded);
        form.Host = "smtp.example.net";
        form.NewPassword = "anderes-geheimnis-43";
        form.BodyTemplate = "Guten Tag";
        Assert.True((await smtp.SaveAsync(form, ArchiveTestHost.Admin, Ct)).Succeeded);

        var entries = await EntriesAsync(host, ArchiveAction.MailSettingsChanged);

        Assert.Equal(2, entries.Count);
        Assert.Equal("Server: „smtp.example.org“ → „smtp.example.net“ · Passwort: neu gesetzt · Text der Mail: geändert", entries[1]);
        await using var db = host.CreateDb();
        var raw = string.Join("\n", await db.ArchiveJournal.Select(e => e.DataJson).ToListAsync(Ct));
        Assert.DoesNotContain("streng-geheim-42", raw);
        Assert.DoesNotContain("anderes-geheimnis-43", raw);
    }

    [Fact]
    public async Task With_a_clock_in_doubt_the_change_is_saved_and_logged_later()
    {
        using var host = new ArchiveTestHost();
        await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        var right = host.Clock.Now;
        host.Clock.Now = right.AddDays(-30);

        Assert.True((await host.Get<CompanyService>().SaveAsync(Company(), ArchiveTestHost.Admin, Ct)).Succeeded);

        Assert.Empty(await EntriesAsync(host, ArchiveAction.CompanyChanged));
        host.Clock.Now = right;
        await host.Ledger.WritePendingAsync(Ct);
        Assert.Contains("nachgetragen", Assert.Single(await EntriesAsync(host, ArchiveAction.CompanyChanged)));
    }
}
