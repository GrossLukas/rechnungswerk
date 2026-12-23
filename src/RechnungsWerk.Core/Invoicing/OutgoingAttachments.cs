using RechnungsWerk.Core.Formatting;

namespace RechnungsWerk.Core.Invoicing;

/// <summary>
/// Dateien, die einer eigenen Rechnung beiliegen. Die Norm erlaubt nur wenige Arten; eine andere ließe den Empfänger die
/// ganze Rechnung abweisen.
/// </summary>
public static class OutgoingAttachments
{
    public const int MaxCount = 20;

    /// <summary>In der Mail wird daraus ein Drittel mehr – viele Postfächer nehmen höchstens 20 bis 25 MB an.</summary>
    public const long MaxTotalBytes = 10L * 1024 * 1024;

    private const int MaxNameLength = 80;

    /// <summary>Sagt, warum die Datei nicht beiliegen kann, oder <c>null</c>, wenn alles passt.</summary>
    public static string? Problem(string fileName, byte[] content)
    {
        var extension = Path.GetExtension(fileName);
        if (!InvoiceRules.AttachmentTypes.ContainsKey(extension))
        {
            return $"„{fileName}“ kann nicht beiliegen. Erlaubt sind PDF, PNG, JPEG, CSV, XLSX und ODS.";
        }

        if (content.Length == 0)
        {
            return $"„{fileName}“ ist leer.";
        }

        return MatchesExtension(extension.ToLowerInvariant(), content) ? null
            : $"Der Inhalt von „{fileName}“ passt nicht zur Endung {extension}.";
    }

    /// <summary>
    /// Name, den jedes System versteht: Im ZUGFeRD-PDF verweist die Rechnung über ihn auf die Datei. Gibt es ihn schon, bekommt
    /// er eine Nummer.
    /// </summary>
    public static string PortableName(string fileName, IReadOnlyCollection<string> taken)
    {
        // Der Server kann Linux sein und der Browser unter Windows laufen: „Path“ kennt nur den Trenner des eigenen Systems.
        var bare = fileName[(fileName.LastIndexOfAny(['/', '\\']) + 1)..];
        var extension = Path.GetExtension(bare).ToLowerInvariant();
        var stem = PortableFileName.Stem(Path.GetFileNameWithoutExtension(bare), "Anhang");
        if (stem.Length > MaxNameLength)
        {
            stem = stem[..MaxNameLength].TrimEnd('_', '-', '.');
        }

        var name = stem + extension;
        for (var number = 2; taken.Contains(name, StringComparer.OrdinalIgnoreCase); number++)
        {
            name = $"{stem}-{number}{extension}";
        }

        return name;
    }

    private static bool MatchesExtension(string extension, byte[] content)
    {
        bool StartsWith(params ReadOnlySpan<byte> signature) => content.AsSpan().StartsWith(signature);
        return extension switch
        {
            ".pdf" => StartsWith("%PDF-"u8),
            ".png" => StartsWith(0x89, 0x50, 0x4E, 0x47),
            ".jpg" or ".jpeg" => StartsWith(0xFF, 0xD8, 0xFF),
            // Beide sind ZIP-Archive.
            ".xlsx" or ".ods" => StartsWith(0x50, 0x4B, 0x03, 0x04),
            // Text hat keine Kennung, aber auch keine Nullbytes – außer in UTF-16, das kaum ein Portal liest.
            _ => !content.AsSpan().Contains((byte)0),
        };
    }
}
