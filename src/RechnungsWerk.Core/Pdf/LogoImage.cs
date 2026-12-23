using System.Buffers.Binary;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace RechnungsWerk.Core.Pdf;

/// <summary>
/// Prüft ein Firmenlogo, bevor es auf Rechnungen kommt. Ein Bild, mit dem sich kein PDF schreiben lässt, würde sonst erst
/// beim Stellen der nächsten Rechnung auffallen.
/// </summary>
public static class LogoImage
{
    public const int MaxBytes = 1024 * 1024;

    /// <summary>Gedruckt wird das Logo höchstens 55 mm breit; mehr Bildpunkte machten nur jede Rechnung langsamer und größer.</summary>
    private const int MaxPixels = 3000;

    /// <summary>Sagt, was am Logo nicht passt, oder <c>null</c>.</summary>
    public static string? Problem(byte[] content)
    {
        if (content.Length > MaxBytes)
        {
            return "Das Logo ist zu groß (höchstens 1 MB).";
        }

        if (Header(content) is not { } header)
        {
            return "Das Logo muss ein PNG- oder JPEG-Bild sein.";
        }

        if (header.Width > MaxPixels || header.Height > MaxPixels)
        {
            return $"Das Logo hat {header.Width} × {header.Height} Bildpunkte. Verkleinere es auf höchstens {MaxPixels} × {MaxPixels}.";
        }

        if (header.IsCmyk)
        {
            return "Das Logo ist für den Druck in CMYK-Farben gespeichert. Speichere es als PNG oder als JPEG in RGB.";
        }

        return CanBeDrawn(content) ? null : "Mit diesem Bild lässt sich kein PDF schreiben. Speichere es neu, am besten als PNG.";
    }

    public static string ContentType(byte[] content) => IsPng(content) ? "image/png" : "image/jpeg";

    private static bool IsPng(ReadOnlySpan<byte> content) => content.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

    private static (int Width, int Height, bool IsCmyk)? Header(ReadOnlySpan<byte> content)
    {
        if (IsPng(content) && content.Length >= 24)
        {
            var width = BinaryPrimitives.ReadInt32BigEndian(content[16..]);
            var height = BinaryPrimitives.ReadInt32BigEndian(content[20..]);
            return width > 0 && height > 0 ? (width, height, false) : null;
        }

        return content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? JpegHeader(content) : null;
    }

    /// <summary>Ein JPEG besteht aus Abschnitten; Größe und Zahl der Farbkanäle stehen im Abschnitt „Start of Frame“.</summary>
    private static (int Width, int Height, bool IsCmyk)? JpegHeader(ReadOnlySpan<byte> content)
    {
        var position = 2;
        while (position + 9 < content.Length && content[position] == 0xFF)
        {
            var marker = content[position + 1];
            if (marker == 0xFF)
            {
                position++;
                continue;
            }

            // SOF0 bis SOF15 ohne die Tabellen DHT (C4), JPG (C8) und DAC (CC).
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                var height = BinaryPrimitives.ReadUInt16BigEndian(content[(position + 5)..]);
                var width = BinaryPrimitives.ReadUInt16BigEndian(content[(position + 7)..]);
                return width > 0 && height > 0 ? (width, height, content[position + 9] == 4) : null;
            }

            position += 2 + BinaryPrimitives.ReadUInt16BigEndian(content[(position + 2)..]);
        }

        return null;
    }

    private static bool CanBeDrawn(byte[] content)
    {
        try
        {
            using var pdf = new PdfDocument();
            using var graphics = XGraphics.FromPdfPage(pdf.AddPage());
            using var image = XImage.FromStream(new MemoryStream(content, writable: false));
            graphics.DrawImage(image, 0, 0, 55, 17);
            pdf.Save(new MemoryStream(), closeStream: true);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Die Bildbibliothek meldet kaputte und ungewöhnliche Bilder mit ganz verschiedenen Fehlern.
            return false;
        }
    }
}
