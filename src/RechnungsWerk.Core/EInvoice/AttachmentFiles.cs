using RechnungsWerk.Core.Archive;

namespace RechnungsWerk.Core.EInvoice;

/// <summary>
/// Anhänge einer E-Rechnung kommen von Fremden. Herausgegeben werden nur Dateiarten, die in E-Rechnungen vorgesehen
/// (EN 16931, XRechnung) oder als Beleg üblich sind – nie Programme, Skripte, Webseiten oder Office-Dateien mit Makros.
/// </summary>
public static class AttachmentFiles
{
    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".csv"] = "text/csv",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".ods"] = "application/vnd.oasis.opendocument.spreadsheet",
        [".xml"] = "application/xml",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".odt"] = "application/vnd.oasis.opendocument.text",
        [".txt"] = "text/plain",
        [".tif"] = "image/tiff",
        [".tiff"] = "image/tiff",
    };

    /// <summary>Name und Dateityp zum Speichern – oder <c>null</c>, wenn die Dateiart nicht herausgegeben wird.</summary>
    public static (string FileName, string ContentType)? Describe(string? fileName, string? mimeType)
    {
        var name = ArchiveFileNames.ForDisplay(fileName);
        var extension = Path.GetExtension(name);
        if (extension.Length <= 1)
        {
            // Ohne Endung entscheidet der Dateityp aus der Rechnung.
            extension = ContentTypes.FirstOrDefault(t => string.Equals(t.Value, mimeType, StringComparison.OrdinalIgnoreCase)).Key;
            if (extension is null)
            {
                return null;
            }

            name += extension;
        }

        return ContentTypes.TryGetValue(extension, out var contentType)
            ? (ArchiveFileNames.CleanAttachment(name, extension), contentType)
            : null;
    }
}
