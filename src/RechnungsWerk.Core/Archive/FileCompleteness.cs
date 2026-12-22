using System.Buffers.Binary;
using RechnungsWerk.Core.EInvoice;

namespace RechnungsWerk.Core.Archive;

/// <summary>
/// Erkennt Dateien, deren Ende fehlt: abgebrochene Übertragungen und Scans, an denen noch geschrieben wird. Im Archiv
/// ließe sich so ein Torso nicht mehr löschen. Geprüft wird nur, was sich am Format sicher ablesen lässt – im Zweifel
/// gilt eine Datei als vollständig. XML braucht keine eigene Prüfung: Ohne sein schließendes Element ist es nicht
/// wohlgeformt und wird ohnehin abgelehnt.
/// </summary>
public static class FileCompleteness
{
    public static bool LooksComplete(byte[] content)
    {
        if (PdfXmlExtractor.IsPdf(content))
        {
            return PdfHasEnd(content);
        }

        if (StartsWith(content, 0xFF, 0xD8, 0xFF))
        {
            return JpegHasEnd(content);
        }

        if (StartsWith(content, 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A))
        {
            return PngHasEnd(content);
        }

        if (StartsWith(content, 0x49, 0x49, 0x2A, 0x00) || StartsWith(content, 0x4D, 0x4D, 0x00, 0x2A))
        {
            return TiffFits(content);
        }

        return true;
    }

    /// <summary>Jedes PDF endet mit der Marke <c>%%EOF</c>; dahinter stehen höchstens ein paar Füllzeichen.</summary>
    private static bool PdfHasEnd(byte[] content) =>
        content.AsSpan(Math.Max(0, content.Length - 2048)).LastIndexOf("%%EOF"u8) >= 0;

    /// <summary>
    /// Geht die Abschnitte eines JPEG durch bis zur Endmarke. Vorschaubilder stecken in Abschnitten mit Längenangabe und
    /// werden übersprungen – ihre eigene Endmarke zählt nicht.
    /// </summary>
    private static bool JpegHasEnd(byte[] content)
    {
        var i = 2;
        while (i + 1 < content.Length)
        {
            if (content[i] != 0xFF)
            {
                // Bilddaten zwischen den Marken.
                i++;
                continue;
            }

            var marker = content[i + 1];
            if (marker == 0xD9)
            {
                return true;
            }

            if (marker == 0xFF)
            {
                // Füllbyte vor einer Marke.
                i++;
                continue;
            }

            // In den Bilddaten: maskiertes FF, Neustartmarken – und Marken ohne Längenangabe.
            if (marker is 0x00 or 0x01 or 0xD8 or (>= 0xD0 and <= 0xD7))
            {
                i += 2;
                continue;
            }

            if (i + 3 >= content.Length)
            {
                return false;
            }

            var length = (content[i + 2] << 8) | content[i + 3];
            if (length < 2)
            {
                return false;
            }

            i += 2 + length;
        }

        return false;
    }

    /// <summary>Ein PNG besteht aus Blöcken mit Längenangabe; der letzte heißt IEND.</summary>
    private static bool PngHasEnd(byte[] content)
    {
        long i = 8;
        while (i + 12 <= content.Length)
        {
            var block = content.AsSpan((int)i);
            if (block.Slice(4, 4).SequenceEqual("IEND"u8))
            {
                return true;
            }

            i += 12 + (long)BinaryPrimitives.ReadUInt32BigEndian(block);
        }

        return false;
    }

    /// <summary>
    /// Ein TIFF verweist vom Anfang auf seine Verzeichnisse und von dort auf die Bilddaten. Zeigt ein Verweis hinter das
    /// Dateiende oder ist das erste Verzeichnis leer, fehlt ein Stück.
    /// </summary>
    private static bool TiffFits(byte[] content)
    {
        var little = content[0] == 0x49;
        ushort U16(long offset) => little
            ? BinaryPrimitives.ReadUInt16LittleEndian(content.AsSpan((int)offset))
            : BinaryPrimitives.ReadUInt16BigEndian(content.AsSpan((int)offset));
        uint U32(long offset) => little
            ? BinaryPrimitives.ReadUInt32LittleEndian(content.AsSpan((int)offset))
            : BinaryPrimitives.ReadUInt32BigEndian(content.AsSpan((int)offset));

        if (content.Length < 8)
        {
            return false;
        }

        // Jedes Verzeichnis nur einmal und insgesamt nur eine begrenzte Zahl von Streifen: Eine eigens gebaute Datei, deren
        // Verzeichnisse im Kreis verweisen, hielte die Prüfung sonst minutenlang auf.
        const int maxStrips = 1_000_000;
        var strips = 0L;
        var directories = new HashSet<long>();
        long directory = U32(4);
        while (directory != 0 && directories.Count < 1000 && directories.Add(directory))
        {
            if (directory + 2 > content.Length)
            {
                return false;
            }

            int entries = U16(directory);
            var next = directory + 2 + (entries * 12L);
            if (next + 4 > content.Length || (directories.Count == 1 && entries == 0))
            {
                return false;
            }

            (long Offset, int Type, long Count)? offsets = null;
            (long Offset, int Type, long Count)? lengths = null;
            for (var entry = 0; entry < entries; entry++)
            {
                var at = directory + 2 + (entry * 12L);
                int tag = U16(at);
                int type = U16(at + 2);
                long count = U32(at + 4);
                var size = type switch
                {
                    1 or 2 or 6 or 7 => 1,
                    3 or 8 => 2,
                    4 or 9 or 11 => 4,
                    5 or 10 or 12 => 8,
                    _ => 0,
                };
                if (size == 0)
                {
                    continue;
                }

                // Bis vier Byte stehen die Werte im Eintrag selbst, sonst an der genannten Stelle.
                var bytes = count * size;
                var values = bytes <= 4 ? at + 8 : U32(at + 8);
                if (values + bytes > content.Length)
                {
                    return false;
                }

                if (tag is 273 or 324)
                {
                    offsets = (values, type, count);
                }
                else if (tag is 279 or 325)
                {
                    lengths = (values, type, count);
                }
            }

            // Streifen oder Kacheln: Jeder muss ganz in der Datei liegen.
            if (offsets is { Type: 3 or 4 } o && lengths is { Type: 3 or 4 } l && o.Count == l.Count && (strips += o.Count) <= maxStrips)
            {
                for (long k = 0; k < o.Count; k++)
                {
                    long start = o.Type == 3 ? U16(o.Offset + (k * 2)) : U32(o.Offset + (k * 4));
                    long length = l.Type == 3 ? U16(l.Offset + (k * 2)) : U32(l.Offset + (k * 4));
                    if (start + length > content.Length)
                    {
                        return false;
                    }
                }
            }

            directory = U32(next);
        }

        return true;
    }

    private static bool StartsWith(byte[] content, params byte[] signature) =>
        content.Length >= signature.Length && content.AsSpan(0, signature.Length).SequenceEqual(signature);
}
