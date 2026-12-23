using System.Text;

namespace RechnungsWerk.Core.Formatting;

/// <summary>
/// Dateinamen, die jedes System versteht: ohne Umlaute, Leer- und Sonderzeichen. Manche Rechnungsportale und Mailprogramme
/// kommen mit anderen nicht zurecht.
/// </summary>
public static class PortableFileName
{
    /// <summary>Wandelt einen Text in einen Dateinamen ohne Endung um; bleibt nichts übrig, gilt der Ersatz.</summary>
    public static string Stem(string text, string fallback)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormC))
        {
            builder.Append(c switch
            {
                'ä' => "ae",
                'ö' => "oe",
                'ü' => "ue",
                'Ä' => "Ae",
                'Ö' => "Oe",
                'Ü' => "Ue",
                'ß' => "ss",
                _ when char.IsAsciiLetterOrDigit(c) || c is '-' or '.' => c.ToString(),
                // Akzente fallen weg, der Buchstabe bleibt: „é“ wird zu „e“.
                _ when char.IsLetter(c) && c.ToString().Normalize(NormalizationForm.FormD)[0] is var letter && char.IsAsciiLetter(letter) => letter.ToString(),
                _ => "_",
            });
        }

        var name = string.Join('_', builder.ToString().Split('_', StringSplitOptions.RemoveEmptyEntries)).Trim('.', '-');
        return name.Length == 0 ? fallback : name;
    }
}
