using RechnungsWerk.Core.EInvoice;

namespace RechnungsWerk.Core.Archive;

/// <summary>Art einer archivierten Datei – bestimmt aus dem Inhalt, nie aus der Endung.</summary>
public enum ArchiveFileKind
{
    /// <summary>E-Rechnung als XML (XRechnung in UBL oder CII).</summary>
    EInvoiceXml,

    /// <summary>ZUGFeRD/Factur-X: PDF mit eingebettetem Rechnungs-XML.</summary>
    EInvoicePdf,

    /// <summary>Wohlgeformtes XML, das sich nicht als E-Rechnung lesen lässt.</summary>
    Xml,
    Pdf,
    Jpeg,
    Png,
    Tiff,
}

public enum ArchiveDirection
{
    /// <summary>Eingangsrechnung: von einem Lieferanten erhalten.</summary>
    Incoming,

    /// <summary>Ausgangsrechnung: selbst gestellt.</summary>
    Outgoing,
}

public enum ArchiveDocumentType
{
    Invoice,
    CreditNote,
    Other,
}

public static class ArchiveFileKinds
{
    public static bool IsEInvoice(this ArchiveFileKind kind) => kind is ArchiveFileKind.EInvoiceXml or ArchiveFileKind.EInvoicePdf;

    /// <summary>Nur diese Arten zeigt der Browser gefahrlos im Fenster; alles andere gibt es nur als Download.</summary>
    public static bool HasPreview(this ArchiveFileKind kind) =>
        kind is ArchiveFileKind.Pdf or ArchiveFileKind.EInvoicePdf or ArchiveFileKind.Jpeg or ArchiveFileKind.Png;

    public static bool IsImage(this ArchiveFileKind kind) => kind is ArchiveFileKind.Jpeg or ArchiveFileKind.Png or ArchiveFileKind.Tiff;

    public static string ContentType(this ArchiveFileKind kind) => kind switch
    {
        ArchiveFileKind.EInvoiceXml or ArchiveFileKind.Xml => "application/xml",
        ArchiveFileKind.EInvoicePdf or ArchiveFileKind.Pdf => "application/pdf",
        ArchiveFileKind.Jpeg => "image/jpeg",
        ArchiveFileKind.Png => "image/png",
        ArchiveFileKind.Tiff => "image/tiff",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>Endung, unter der die Datei abgelegt und heruntergeladen wird.</summary>
    public static string Extension(this ArchiveFileKind kind) => kind switch
    {
        ArchiveFileKind.EInvoiceXml or ArchiveFileKind.Xml => ".xml",
        ArchiveFileKind.EInvoicePdf or ArchiveFileKind.Pdf => ".pdf",
        ArchiveFileKind.Jpeg => ".jpg",
        ArchiveFileKind.Png => ".png",
        ArchiveFileKind.Tiff => ".tif",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>Endungen, die ein hochgeladener Dateiname für diese Art behalten darf.</summary>
    public static IReadOnlyList<string> AcceptedExtensions(this ArchiveFileKind kind) => kind switch
    {
        ArchiveFileKind.Jpeg => [".jpg", ".jpeg"],
        ArchiveFileKind.Tiff => [".tif", ".tiff"],
        _ => [kind.Extension()],
    };

    public static string Label(this ArchiveFileKind kind) => kind switch
    {
        ArchiveFileKind.EInvoiceXml => "E-Rechnung (XML)",
        ArchiveFileKind.EInvoicePdf => "E-Rechnung (PDF)",
        ArchiveFileKind.Xml => "XML",
        ArchiveFileKind.Pdf => "PDF",
        ArchiveFileKind.Jpeg => "Bild (JPEG)",
        ArchiveFileKind.Png => "Bild (PNG)",
        ArchiveFileKind.Tiff => "Bild (TIFF)",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public static string Label(this ArchiveDirection direction) => direction == ArchiveDirection.Outgoing ? "Ausgang" : "Eingang";

    public static string Label(this ArchiveDocumentType type) => type switch
    {
        ArchiveDocumentType.Invoice => "Rechnung",
        ArchiveDocumentType.CreditNote => "Gutschrift",
        _ => "Sonstiger Beleg",
    };
}

/// <summary>Ergebnis der Inhaltsprüfung: was die Datei ist und – bei E-Rechnungen – was in ihr steht.</summary>
/// <param name="Kind">Art der Datei.</param>
/// <param name="Invoice">Gelesene E-Rechnung, sonst <c>null</c>.</param>
public sealed record InspectedFile(ArchiveFileKind Kind, InvoiceView? Invoice);

/// <summary>Die Datei wird nicht angenommen; <see cref="Exception.Message"/> darf direkt angezeigt werden.</summary>
public sealed class ArchiveRejectedException(string message) : Exception(message)
{
    /// <summary>Liegt nicht an der Datei: Später geht sie durch.</summary>
    public bool Temporary { get; init; }
}

/// <summary>
/// Bestimmt die Art einer Datei aus ihrem Inhalt. Angenommen werden nur Formate, in denen Rechnungen üblich sind und die
/// sich später ohne Risiko ausliefern lassen: PDF, XML ohne DTD, JPEG, PNG und TIFF.
/// </summary>
public sealed class ArchiveFileInspector(EInvoiceReader reader)
{
    /// <summary>Scans mehrseitiger Rechnungen sind größer als E-Rechnungen; mehr als das ist fast immer ein Versehen.</summary>
    public const int MaxFileBytes = 25 * 1024 * 1024;

    public const string UnsupportedFormat = "Dieses Format wird nicht archiviert. Möglich sind PDF, XML, JPG, PNG und TIFF.";

    private static readonly string[] SupportedExtensions = [".pdf", ".xml", ".jpg", ".jpeg", ".png", ".tif", ".tiff"];

    /// <param name="content">Inhalt der Datei; nur er entscheidet über die Art.</param>
    /// <param name="fileName">Name der Datei – nur für die Meldung: Zu „Rechnung.pdf“ passt „dieses Format nicht“ nicht.</param>
    /// <exception cref="ArchiveRejectedException">bei leeren, zu großen oder nicht unterstützten Dateien.</exception>
    public InspectedFile Inspect(byte[] content, string? fileName = null)
    {
        if (content.Length == 0)
        {
            throw new ArchiveRejectedException("Die Datei ist leer.");
        }

        if (content.Length > MaxFileBytes)
        {
            throw new ArchiveRejectedException($"Die Datei ist größer als {MaxFileBytes / (1024 * 1024)} MB.");
        }

        if (PdfXmlExtractor.IsPdf(content))
        {
            var invoice = TryRead(content);
            return new InspectedFile(invoice is null ? ArchiveFileKind.Pdf : ArchiveFileKind.EInvoicePdf, invoice);
        }

        if (StartsWith(content, 0xFF, 0xD8, 0xFF))
        {
            return new InspectedFile(ArchiveFileKind.Jpeg, null);
        }

        if (StartsWith(content, 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A))
        {
            return new InspectedFile(ArchiveFileKind.Png, null);
        }

        if (StartsWith(content, 0x49, 0x49, 0x2A, 0x00) || StartsWith(content, 0x4D, 0x4D, 0x00, 0x2A)
            || StartsWith(content, 0x49, 0x49, 0x2B, 0x00) || StartsWith(content, 0x4D, 0x4D, 0x00, 0x2B))
        {
            return new InspectedFile(ArchiveFileKind.Tiff, null);
        }

        if (!LooksLikeXml(content))
        {
            throw new ArchiveRejectedException(UnreadableMessage(fileName));
        }

        try
        {
            // Ohne DTD, begrenzt in Größe und Tiefe – sonst wird die Datei gar nicht erst abgelegt.
            var root = SecureXml.Load(content).Root?.Name;

            // Webseiten und Grafiken sind auch XML, können aber Skripte tragen und sind keine Belege.
            if (root is null || root.NamespaceName is "http://www.w3.org/1999/xhtml" or "http://www.w3.org/2000/svg"
                || root.LocalName.Equals("html", StringComparison.OrdinalIgnoreCase) || root.LocalName.Equals("svg", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArchiveRejectedException(UnsupportedFormat);
            }
        }
        catch (EInvoiceReadException ex)
        {
            throw new ArchiveRejectedException(ex.Message);
        }

        return TryRead(content) is { } view
            ? new InspectedFile(ArchiveFileKind.EInvoiceXml, view)
            : new InspectedFile(ArchiveFileKind.Xml, null);
    }

    private static string UnreadableMessage(string? fileName)
    {
        var extension = Path.GetExtension(fileName ?? "").ToLowerInvariant();
        return SupportedExtensions.Contains(extension)
            ? $"Der Inhalt passt nicht zur Endung {extension}. Die Datei ist vermutlich beschädigt."
            : UnsupportedFormat;
    }

    private InvoiceView? TryRead(byte[] content)
    {
        try
        {
            return reader.Read(content, MaxFileBytes).View;
        }
        catch (ReadingBusyException ex)
        {
            // Nicht als gewöhnliches PDF ablegen: Es könnte eine E-Rechnung sein, deren Angaben dann für immer fehlten.
            throw new ArchiveRejectedException(ex.Message) { Temporary = true };
        }
        catch (EInvoiceReadException)
        {
            // Normales PDF ohne Rechnungsdaten oder XML, das keine E-Rechnung ist: wird als Datei abgelegt.
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            // Fremde Dateien können die Lesebibliotheken an unerwarteten Stellen stolpern lassen. Archiviert wird trotzdem:
            // Die Datei ist so eingegangen, nur ihre Angaben müssen dann von Hand ergänzt werden.
            return null;
        }
    }

    private static bool StartsWith(byte[] content, params byte[] signature) =>
        content.Length >= signature.Length && content.AsSpan(0, signature.Length).SequenceEqual(signature);

    /// <summary>Erstes Zeichen nach BOM und Leerraum ist „&lt;“ – in UTF-8 wie in UTF-16.</summary>
    private static bool LooksLikeXml(byte[] content)
    {
        var limit = Math.Min(content.Length, 512);
        for (var i = 0; i < limit; i++)
        {
            var b = content[i];
            if (b is 0x00 or 0x09 or 0x0A or 0x0D or 0x20 or 0xEF or 0xBB or 0xBF or 0xFE or 0xFF)
            {
                continue;
            }

            return b == (byte)'<';
        }

        return false;
    }
}
