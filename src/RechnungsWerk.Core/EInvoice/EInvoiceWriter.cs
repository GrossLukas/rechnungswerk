using RechnungsWerk.Core.Invoicing;
using RechnungsWerk.Core.Pdf;

namespace RechnungsWerk.Core.EInvoice;

/// <summary>
/// Schreibt eine <see cref="InvoiceDocument"/> als XRechnung (UBL oder CII) oder als ZUGFeRD-PDF. Die Beträge kommen
/// ausschließlich aus dem <see cref="InvoiceCalculator"/>, damit Ansicht, PDF und XML übereinstimmen.
/// </summary>
public sealed class EInvoiceWriter(InvoicePdfRenderer pdfRenderer)
{
    public const string BusinessProcessBilling = "urn:fdc:peppol.eu:2017:poacc:billing:01:1.0";

    private const string En16931 = "urn:cen.eu:en16931:2017";
    private const string XRechnung = En16931 + "#compliant#urn:xeinkauf.de:kosit:xrechnung_3.0";

    public EInvoiceWriter() : this(new InvoicePdfRenderer())
    {
    }

    /// <exception cref="EInvoiceWriteException">wenn Angaben fehlen, die Gesetz oder Norm verlangen.</exception>
    public byte[] Write(InvoiceDocument document, EInvoiceFormat format)
    {
        var problems = InvoiceRules.Check(document, format);
        if (problems.Count > 0)
        {
            throw new EInvoiceWriteException(string.Join(' ', problems.Select(p => p.Message)));
        }

        var calculation = InvoiceCalculator.Calculate(document);
        return format switch
        {
            EInvoiceFormat.XRechnungUbl => UblInvoiceWriter.Write(document, calculation, XRechnung),
            EInvoiceFormat.XRechnungCii => CiiInvoiceWriter.Write(document, calculation, XRechnung, document.RequiredBuyerReference, attachmentsInPdf: false),
            // Das Profil „EN 16931“ (früher Comfort) enthält alles, was die Norm kennt; Beilagen liegen offen im PDF.
            EInvoiceFormat.ZugferdPdf => pdfRenderer.RenderZugferd(document, calculation,
                CiiInvoiceWriter.Write(document, calculation, En16931, document.GivenBuyerReference, attachmentsInPdf: true)),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
    }

    /// <summary>PDF nur zum Ansehen und Drucken, ohne Rechnungsdaten. Ein Entwurf ist auf jeder Seite als solcher gekennzeichnet.</summary>
    public byte[] WriteView(InvoiceDocument document, bool isDraft) =>
        pdfRenderer.Render(document, InvoiceCalculator.Calculate(document), isDraft);

    /// <summary>Rechnungsdaten für die Vorschau eines Entwurfs, auch wenn noch etwas fehlt. Nicht zum Versenden.</summary>
    public static byte[] WritePreview(InvoiceDocument document) =>
        CiiInvoiceWriter.Write(document, InvoiceCalculator.Calculate(document), En16931, document.GivenBuyerReference, attachmentsInPdf: false);
}

/// <summary>Die Rechnungsdaten lassen sich nicht als E-Rechnung schreiben; die deutsche Meldung darf direkt angezeigt werden.</summary>
public sealed class EInvoiceWriteException(string message) : Exception(message);
