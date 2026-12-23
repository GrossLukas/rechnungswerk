using RechnungsWerk.Core.Formatting;

namespace RechnungsWerk.Core.EInvoice;

public enum EInvoiceFormat
{
    /// <summary>XRechnung 3.0 in UBL-Syntax – Standard für Behörden.</summary>
    XRechnungUbl,

    /// <summary>XRechnung 3.0 in CII-Syntax.</summary>
    XRechnungCii,

    /// <summary>ZUGFeRD / Factur-X, Profil EN 16931: PDF/A-3 mit eingebettetem CII-XML.</summary>
    ZugferdPdf,
}

public static class EInvoiceFormats
{
    public static string Label(this EInvoiceFormat format) => format switch
    {
        EInvoiceFormat.XRechnungUbl => "XRechnung 3.0 (UBL)",
        EInvoiceFormat.XRechnungCii => "XRechnung 3.0 (CII)",
        EInvoiceFormat.ZugferdPdf => "ZUGFeRD / Factur-X (PDF)",
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    public static string Hint(this EInvoiceFormat format) => format switch
    {
        EInvoiceFormat.XRechnungUbl => "Reines XML – Standard für Behörden und die meisten Rechnungsportale.",
        EInvoiceFormat.XRechnungCii => "Reines XML in der zweiten zulässigen Syntax.",
        EInvoiceFormat.ZugferdPdf => "PDF zum Ansehen mit eingebetteten Rechnungsdaten – beliebt bei Firmenkunden.",
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    public static string ContentType(this EInvoiceFormat format) =>
        format == EInvoiceFormat.ZugferdPdf ? "application/pdf" : "application/xml";

    public static string FileName(this EInvoiceFormat format, string invoiceNumber)
    {
        var stem = PortableFileName.Stem(invoiceNumber, "Rechnung");
        return format switch
        {
            EInvoiceFormat.XRechnungUbl => $"{stem}_xrechnung.xml",
            EInvoiceFormat.XRechnungCii => $"{stem}_xrechnung-cii.xml",
            EInvoiceFormat.ZugferdPdf => $"{stem}.pdf",
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
    }
}
