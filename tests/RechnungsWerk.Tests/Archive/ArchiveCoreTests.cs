using System.Text;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Core.Invoicing;
using RechnungsWerk.Core.Pdf;

namespace RechnungsWerk.Tests.Archive;

public sealed class ArchiveFileInspectorTests
{
    private readonly ArchiveFileInspector inspector = new(new EInvoiceReader());

    [Theory]
    [InlineData(EInvoiceFormat.XRechnungUbl, ArchiveFileKind.EInvoiceXml)]
    [InlineData(EInvoiceFormat.XRechnungCii, ArchiveFileKind.EInvoiceXml)]
    [InlineData(EInvoiceFormat.ZugferdPdf, ArchiveFileKind.EInvoicePdf)]
    public void E_invoices_are_recognised_and_read(EInvoiceFormat format, ArchiveFileKind expected)
    {
        var file = new EInvoiceWriter().Write(TestInvoices.Sample(), format);

        var inspected = inspector.Inspect(file);

        Assert.Equal(expected, inspected.Kind);
        Assert.Equal("RE-2026-0042", inspected.Invoice!.Number);
    }

    [Fact]
    public void Pdf_without_invoice_data_is_a_plain_pdf()
    {
        var inspected = inspector.Inspect(ArchiveSamples.PlainPdf());

        Assert.Equal(ArchiveFileKind.Pdf, inspected.Kind);
        Assert.Null(inspected.Invoice);
    }

    [Fact]
    public void Xml_that_is_no_invoice_is_kept_as_xml()
    {
        var inspected = inspector.Inspect("<?xml version=\"1.0\"?><Bestellung><Nr>7</Nr></Bestellung>"u8.ToArray());

        Assert.Equal(ArchiveFileKind.Xml, inspected.Kind);
        Assert.Null(inspected.Invoice);
    }

    [Fact]
    public void Images_are_recognised_by_their_first_bytes()
    {
        Assert.Equal(ArchiveFileKind.Jpeg, inspector.Inspect(ArchiveSamples.Jpeg()).Kind);
        Assert.Equal(ArchiveFileKind.Png, inspector.Inspect(ArchiveSamples.Png()).Kind);
        Assert.Equal(ArchiveFileKind.Tiff, inspector.Inspect(ArchiveSamples.Tiff()).Kind);
    }

    [Theory]
    [InlineData("MZ\u0090\0\u0003\0\0\0")]
    [InlineData("PK\u0003\u0004 zip")]
    [InlineData("Sehr geehrte Damen und Herren, anbei die Rechnung.")]
    [InlineData("{\"rechnung\": 1}")]
    [InlineData("GIF89a")]
    public void Other_formats_are_rejected(string content)
    {
        var error = Assert.Throws<ArchiveRejectedException>(() => inspector.Inspect(Encoding.Latin1.GetBytes(content)));

        Assert.Equal(ArchiveFileInspector.UnsupportedFormat, error.Message);
    }

    [Theory]
    [InlineData("Rechnung 2024-07.PDF", "Der Inhalt passt nicht zur Endung .pdf. Die Datei ist vermutlich beschädigt.")]
    [InlineData("scan.tiff", "Der Inhalt passt nicht zur Endung .tiff. Die Datei ist vermutlich beschädigt.")]
    [InlineData("Angebot.docx", ArchiveFileInspector.UnsupportedFormat)]
    [InlineData("ohne Endung", ArchiveFileInspector.UnsupportedFormat)]
    [InlineData(null, ArchiveFileInspector.UnsupportedFormat)]
    public void A_damaged_file_is_not_called_an_unsupported_format(string? fileName, string expected)
    {
        var error = Assert.Throws<ArchiveRejectedException>(() => inspector.Inspect("nur Text"u8.ToArray(), fileName));

        Assert.Equal(expected, error.Message);
    }

    [Fact]
    public void Xml_with_a_doctype_is_rejected()
    {
        const string xml = "<?xml version=\"1.0\"?><!DOCTYPE a [<!ENTITY x \"y\">]><a>&x;</a>";

        var error = Assert.Throws<ArchiveRejectedException>(() => inspector.Inspect(Encoding.UTF8.GetBytes(xml)));

        Assert.Contains("DOCTYPE", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Html_pages_are_rejected()
    {
        const string html = "<!DOCTYPE html><html><body><script>alert(1)</script></body></html>";

        Assert.Throws<ArchiveRejectedException>(() => inspector.Inspect(Encoding.UTF8.GetBytes(html)));
    }

    [Theory]
    [InlineData("<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><script>alert(1)</script></body></html>")]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>")]
    [InlineData("<HTML><body/></HTML>")]
    public void Web_pages_and_graphics_without_a_doctype_are_rejected_too(string xml)
    {
        var error = Assert.Throws<ArchiveRejectedException>(() => inspector.Inspect(Encoding.UTF8.GetBytes(xml)));

        Assert.Equal(ArchiveFileInspector.UnsupportedFormat, error.Message);
    }

    [Fact]
    public void Xml_made_of_millions_of_elements_is_rejected()
    {
        var xml = new StringBuilder("<a>");
        xml.Insert(xml.Length, "<b/>", SecureXml.MaxNodes + 1);
        xml.Append("</a>");

        var error = Assert.Throws<ArchiveRejectedException>(() => inspector.Inspect(Encoding.UTF8.GetBytes(xml.ToString())));

        Assert.Contains("ungewöhnlich viele Elemente", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Broken_xml_is_rejected()
    {
        var error = Assert.Throws<ArchiveRejectedException>(() => inspector.Inspect("<Invoice><ID>1</Invoice>"u8.ToArray()));

        Assert.Contains("kein gültiges XML", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Empty_and_oversized_files_are_rejected()
    {
        Assert.Contains("leer", Assert.Throws<ArchiveRejectedException>(() => inspector.Inspect([])).Message, StringComparison.Ordinal);

        var tooLarge = new byte[ArchiveFileInspector.MaxFileBytes + 1];
        "%PDF-1.7"u8.CopyTo(tooLarge);
        Assert.Contains("25 MB", Assert.Throws<ArchiveRejectedException>(() => inspector.Inspect(tooLarge)).Message, StringComparison.Ordinal);
    }
}

public sealed class ArchiveFileNameTests
{
    [Theory]
    [InlineData(@"..\..\Windows\rechnung.pdf", "rechnung.pdf")]
    [InlineData("/etc/passwd/../rechnung.pdf", "rechnung.pdf")]
    [InlineData(@"C:\Scans\Rechnung Müller 12.PDF", "Rechnung Müller 12.pdf")]
    [InlineData("rechnung.exe", "rechnung.exe.pdf")]
    [InlineData("rechnung.html", "rechnung.html.pdf")]
    [InlineData("", "beleg.pdf")]
    [InlineData(null, "beleg.pdf")]
    [InlineData(".pdf", "beleg.pdf")]
    [InlineData("...", "beleg.pdf")]
    [InlineData("CON.pdf", "_CON.pdf")]
    [InlineData("nul", "_nul.pdf")]
    [InlineData("a<b>c:d\"e|f?g*h.pdf", "a_b_c_d_e_f_g_h.pdf")]
    [InlineData("  viele   leerzeichen  .pdf", "viele leerzeichen.pdf")]
    [InlineData("zeile\r\numbruch\t.pdf", "zeileumbruch.pdf")]
    public void Names_lose_paths_and_dangerous_characters(string? input, string expected) =>
        Assert.Equal(expected, ArchiveFileNames.Clean(input, ArchiveFileKind.Pdf));

    [Fact]
    public void Direction_overrides_cannot_hide_the_real_extension()
    {
        // „Rechnung‮fdp.exe“ sähe mit dem Richtungswechsel wie „Rechnungexe.pdf“ aus.
        var cleaned = ArchiveFileNames.Clean("Rechnung\u202Efdp.exe", ArchiveFileKind.Pdf);

        Assert.Equal("Rechnungfdp.exe.pdf", cleaned);
    }

    [Fact]
    public void Accepted_alternative_extensions_are_kept_in_lower_case()
    {
        Assert.Equal("scan.jpeg", ArchiveFileNames.Clean("scan.JPEG", ArchiveFileKind.Jpeg));
        Assert.Equal("scan.tiff", ArchiveFileNames.Clean("scan.TIFF", ArchiveFileKind.Tiff));
        Assert.Equal("scan.png.jpg", ArchiveFileNames.Clean("scan.png", ArchiveFileKind.Jpeg));
    }

    [Fact]
    public void Long_names_are_shortened_but_keep_their_extension()
    {
        var cleaned = ArchiveFileNames.Clean(new string('x', 400) + ".pdf", ArchiveFileKind.Pdf);

        Assert.Equal(ArchiveFileNames.MaxLength, cleaned.Length);
        Assert.EndsWith(".pdf", cleaned, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Müller & Söhne GmbH", "Müller___Söhne_GmbH")]
    [InlineData("../../x", "x")]
    [InlineData("RE-2026/0042", "RE-2026_0042")]
    [InlineData("", "")]
    public void Slugs_contain_only_safe_characters(string input, string expected) =>
        Assert.Equal(expected, ArchiveFileNames.Slug(input));

    [Fact]
    public void A_name_with_half_a_character_pair_is_repaired_instead_of_failing()
    {
        // Alte Programme schneiden Namen mitten in einem Emoji ab; NTFS nimmt das Ergebnis klaglos an.
        Assert.Equal("Rechnung.pdf", ArchiveFileNames.Clean("Rechnung\uD83D.pdf", ArchiveFileKind.Pdf));
        Assert.Equal("Rechnung Müller.pdf", ArchiveFileNames.ForDisplay("Rechnung \uDCC4Mu\u0308ller.pdf"));
        Assert.Equal("RE_1", ArchiveFileNames.Slug("RE\uD83D1"));
    }
}

public sealed class ArchiveHashTests
{
    [Fact]
    public void Sha256_matches_the_published_test_vector()
    {
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", ArchiveHash.Sha256Hex("abc"u8));
        Assert.True(ArchiveHash.IsSha256Hex(ArchiveHash.Sha256Hex("abc"u8)));
        Assert.False(ArchiveHash.IsSha256Hex("BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD"));
        Assert.False(ArchiveHash.IsSha256Hex("abc"));
    }

    [Fact]
    public void Journal_hash_changes_with_every_field()
    {
        var at = new DateTime(2026, 12, 22, 9, 0, 0, DateTimeKind.Utc);
        var dataHash = JournalChain.DataHash("{}");
        var original = JournalChain.Hash(1, 5, at, "erika@example.org", "DocumentArchived", 7, dataHash, JournalChain.Genesis);

        Assert.True(ArchiveHash.IsSha256Hex(original));
        Assert.Equal(original, JournalChain.Hash(1, 5, at, "erika@example.org", "DocumentArchived", 7, dataHash, JournalChain.Genesis));
        // Dieselbe Zeit ohne Zeitzonenangabe, wie SQLite sie zurückgibt.
        Assert.Equal(original, JournalChain.Hash(1, 5, DateTime.SpecifyKind(at, DateTimeKind.Unspecified), "erika@example.org", "DocumentArchived", 7, dataHash, JournalChain.Genesis));

        string[] changed =
        [
            JournalChain.Hash(2, 5, at, "erika@example.org", "DocumentArchived", 7, dataHash, JournalChain.Genesis),
            JournalChain.Hash(1, 6, at, "erika@example.org", "DocumentArchived", 7, dataHash, JournalChain.Genesis),
            JournalChain.Hash(1, 5, at.AddTicks(1), "erika@example.org", "DocumentArchived", 7, dataHash, JournalChain.Genesis),
            JournalChain.Hash(1, 5, at, "max@example.org", "DocumentArchived", 7, dataHash, JournalChain.Genesis),
            JournalChain.Hash(1, 5, at, "erika@example.org", "DetailsChanged", 7, dataHash, JournalChain.Genesis),
            JournalChain.Hash(1, 5, at, "erika@example.org", "DocumentArchived", 8, dataHash, JournalChain.Genesis),
            JournalChain.Hash(1, 5, at, "erika@example.org", "DocumentArchived", null, dataHash, JournalChain.Genesis),
            JournalChain.Hash(1, 5, at, "erika@example.org", "DocumentArchived", 7, JournalChain.DataHash("{ }"), JournalChain.Genesis),
            JournalChain.Hash(1, 5, at, "erika@example.org", "DocumentArchived", 7, dataHash, original),
        ];

        Assert.DoesNotContain(original, changed);
        Assert.Equal(changed.Length, changed.Distinct().Count());
    }

    [Fact]
    public void Fields_cannot_be_shifted_into_each_other()
    {
        var at = new DateTime(2026, 12, 22, 9, 0, 0, DateTimeKind.Utc);

        var first = JournalChain.Hash(1, 1, at, "a", "b\n1:c", null, "d", "e");
        var second = JournalChain.Hash(1, 1, at, "a\n1:b", "c", null, "d", "e");

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Seal_survives_copying_with_spaces_and_capital_letters()
    {
        var seal = new ArchiveSeal(1234, ArchiveHash.Sha256Hex("abc"u8));

        Assert.True(ArchiveSeal.TryParse(seal.ToString(), out var same));
        Assert.Equal(seal, same);
        Assert.True(ArchiveSeal.TryParse("  1234 : " + seal.Hash.ToUpperInvariant() + " \r\n", out var spaced));
        Assert.Equal(seal, spaced);
        Assert.False(ArchiveSeal.TryParse("1234", out _));
        Assert.False(ArchiveSeal.TryParse("0:" + seal.Hash, out _));
        Assert.False(ArchiveSeal.TryParse("-1:" + seal.Hash, out _));
        Assert.False(ArchiveSeal.TryParse("12:abc", out _));
        Assert.False(ArchiveSeal.TryParse(null, out _));
    }
}

public sealed class RetentionRuleTests
{
    private static readonly DateOnly Archived = new(2026, 12, 22);

    [Fact]
    public void Without_an_invoice_date_the_period_starts_with_the_year_of_archiving() =>
        Assert.Equal(new DateOnly(2036, 12, 31), RetentionRules.RetainUntil(Archived, null, 10));

    [Fact]
    public void An_old_invoice_date_never_shortens_the_period()
    {
        // Ob Tippfehler in der Datei eines Lieferanten oder von Hand eingetragen: Kürzer als ab heute wird es nie.
        Assert.Equal(new DateOnly(2036, 12, 31), RetentionRules.RetainUntil(Archived, new DateOnly(2015, 3, 1), 10));
        Assert.Equal(new DateOnly(2034, 12, 31), RetentionRules.RetainUntil(Archived, new DateOnly(2016, 12, 22), 8));
    }

    [Fact]
    public void An_invoice_dated_next_year_extends_the_period()
    {
        // Rechnung zum Jahreswechsel: ausgestellt im Januar, abgelegt noch im Dezember.
        Assert.Equal(new DateOnly(2037, 12, 31), RetentionRules.RetainUntil(Archived, new DateOnly(2027, 1, 2), 10));
    }

    [Fact]
    public void A_date_far_in_the_future_does_not_keep_a_document_forever()
    {
        Assert.Equal(new DateOnly(2036, 12, 31), RetentionRules.RetainUntil(Archived, new DateOnly(9000, 1, 1), 10));
        Assert.Equal(new DateOnly(2036, 12, 31), RetentionRules.RetainUntil(Archived, new DateOnly(2028, 1, 5), 10));
    }

    [Fact]
    public void Years_outside_the_allowed_range_are_clamped()
    {
        Assert.Equal(new DateOnly(2034, 12, 31), RetentionRules.RetainUntil(Archived, null, 1));
        Assert.Equal(new DateOnly(2056, 12, 31), RetentionRules.RetainUntil(Archived, null, 500));
    }

    [Fact]
    public void The_last_day_of_the_period_still_counts()
    {
        Assert.False(RetentionRules.IsExpired(new DateOnly(2036, 12, 31), new DateOnly(2036, 12, 31)));
        Assert.True(RetentionRules.IsExpired(new DateOnly(2036, 12, 31), new DateOnly(2037, 1, 1)));
    }
}

public sealed class CsvTests
{
    [Theory]
    [InlineData("=SUMME(A1:A9)", "'=SUMME(A1:A9)")]
    [InlineData("+49 30 1234", "'+49 30 1234")]
    [InlineData("-cmd|' /C calc'!A0", "'-cmd|' /C calc'!A0")]
    [InlineData("@SUM(1)", "'@SUM(1)")]
    [InlineData("  =1+1", "'  =1+1")]
    [InlineData("Müller GmbH", "Müller GmbH")]
    [InlineData("Zeile1\r\nZeile2\tEnde", "Zeile1 Zeile2 Ende")]
    [InlineData(null, "")]
    public void Text_from_foreign_files_cannot_become_a_formula(string? input, string expected) =>
        Assert.Equal(expected, Csv.Text(input));

    [Fact]
    public void Fields_with_separators_or_quotes_are_quoted()
    {
        Assert.Equal("a;\"b;c\";\"sagt \"\"hallo\"\"\";;7", Csv.Line("a", "b;c", "sagt \"hallo\"", null, "7"));
    }

    [Fact]
    public void Numbers_and_dates_use_german_notation()
    {
        Assert.Equal("1234,50", Csv.Number(1234.5m));
        Assert.Equal("-12,00", Csv.Number(-12m));
        Assert.Equal("", Csv.Number((decimal?)null));
        Assert.Equal("03.11.2026", Csv.Date(new DateOnly(2026, 11, 3)));
        Assert.Equal("2026-12-22 09:05:00 UTC", Csv.Timestamp(new DateTime(2026, 12, 22, 9, 5, 0)));
    }
}

public sealed class InvoiceFactsTests
{
    [Fact]
    public void Incoming_invoices_are_filed_under_the_seller_and_outgoing_ones_under_the_buyer()
    {
        var document = TestInvoices.Sample();
        var view = new EInvoiceReader().Read(new EInvoiceWriter().Write(document, EInvoiceFormat.XRechnungUbl)).View;

        var incoming = InvoiceFacts.FromView(view, ArchiveDirection.Incoming);
        var outgoing = InvoiceFacts.FromView(view, ArchiveDirection.Outgoing);

        Assert.Equal("Muster Software GmbH", incoming.Partner);
        Assert.Equal("Stadt Musterhausen", outgoing.Partner);
        Assert.Equal("RE-2026-0042", incoming.InvoiceNumber);
        Assert.Equal(new DateOnly(2026, 11, 3), incoming.InvoiceDate);
        Assert.Equal(InvoiceCalculator.Calculate(document).GrandTotal, incoming.GrossAmount);
        Assert.Equal("EUR", incoming.Currency);
        Assert.Equal(ArchiveDocumentType.Invoice, incoming.Type);
    }
}

/// <summary>Kleine Beispieldateien für die Archiv-Tests.</summary>
internal static class ArchiveSamples
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> Pdfs = new();

    /// <summary>
    /// Sichtbares PDF ohne eingebettete Rechnungsdaten – wie eine normale PDF-Rechnung. Je Nummer immer dieselben Bytes:
    /// Das Erzeugen selbst schreibt jedes Mal eine neue Erstellzeit hinein.
    /// </summary>
    public static byte[] PlainPdf(string number = "RE-2026-0042") =>
        (byte[])Pdfs.GetOrAdd(number, static n =>
        {
            var document = TestInvoices.Sample() with { Number = n };
            return new InvoicePdfRenderer().Render(document, InvoiceCalculator.Calculate(document));
        }).Clone();

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string, EInvoiceFormat), byte[]> Invoices = new();

    public static byte[] Jpeg(byte filler = 0x11) => [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, filler, filler, 0xFF, 0xD9];

    public static byte[] Png(byte filler = 0x22) => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, filler, filler, filler];

    public static byte[] Tiff(byte filler = 0x33) => [0x49, 0x49, 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00, filler, filler];

    public static byte[] XRechnung(string number = "RE-2026-0042", EInvoiceFormat format = EInvoiceFormat.XRechnungUbl) =>
        (byte[])Invoices.GetOrAdd((number, format), static key => new EInvoiceWriter().Write(TestInvoices.Sample() with { Number = key.Item1 }, key.Item2)).Clone();
}
