using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.Content;
using PdfSharp.Pdf.Content.Objects;
using PdfSharp.Pdf.IO;

namespace RechnungsWerk.Tests;

/// <summary>Liest, was auf einem erzeugten PDF steht – jede Zeichenanweisung für sich, in der Reihenfolge des Schreibens.</summary>
internal static partial class PdfText
{
    public static List<string> Of(byte[] pdf)
    {
        using var document = PdfReader.Open(new MemoryStream(pdf), PdfDocumentOpenMode.Import);
        var texts = new List<string>();
        foreach (var page in document.Pages)
        {
            var fonts = (PdfDictionary)Resolve(page.Resources!.Elements["/Font"])!;
            var glyphs = new Dictionary<int, char>();
            foreach (var step in ContentReader.ReadContent(page).OfType<COperator>())
            {
                if (step.OpCode.OpCodeName == OpCodeName.Tf)
                {
                    glyphs = Glyphs((PdfDictionary)Resolve(fonts.Elements[((CName)step.Operands[0]).Name])!);
                }
                else if (step.OpCode.OpCodeName == OpCodeName.Tj)
                {
                    texts.Add(Text(((CString)step.Operands[0]).Value, glyphs));
                }
            }
        }

        return texts;
    }

    // Die Schriften sind als Unicode eingebettet: Je zwei Bytes sind die Nummer eines Zeichens in der Schrift.
    private static string Text(string bytes, Dictionary<int, char> glyphs)
    {
        var text = new StringBuilder();
        for (var i = 0; i + 1 < bytes.Length; i += 2)
        {
            text.Append(glyphs.GetValueOrDefault((bytes[i] << 8) | bytes[i + 1], '\ufffd'));
        }

        return text.ToString();
    }

    private static Dictionary<int, char> Glyphs(PdfDictionary font)
    {
        var map = Encoding.ASCII.GetString(((PdfDictionary)Resolve(font.Elements["/ToUnicode"])!).Stream.UnfilteredValue);
        var glyphs = new Dictionary<int, char>();
        foreach (Match range in Range().Matches(map))
        {
            var (low, high, target) = (Hex(range.Groups[1]), Hex(range.Groups[2]), Hex(range.Groups[3]));
            for (var glyph = low; glyph <= high; glyph++)
            {
                glyphs[glyph] = (char)(target + glyph - low);
            }
        }

        return glyphs;
    }

    private static int Hex(Group group) => int.Parse(group.Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    private static PdfItem? Resolve(PdfItem? item) => item is PdfReference reference ? reference.Value : item;

    [GeneratedRegex("<([0-9A-Fa-f]{4})>\\s*<([0-9A-Fa-f]{4})>\\s*<([0-9A-Fa-f]{4})>")]
    private static partial Regex Range();
}
