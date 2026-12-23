using System.Globalization;
using System.Text;

namespace RechnungsWerk.Core.Formatting;

/// <summary>
/// Ein Suchwort, das auch anders geschrieben gefunden wird: ohne Rücksicht auf Groß- und Kleinschreibung, Umlaute und
/// Akzente. „mueller“, „Müller“ und „MÜLLER“ finden einander, egal ob der Umlaut als ein Zeichen gespeichert ist oder –
/// wie in Dateinamen von macOS – als „u“ mit angehängtem Umlautpunkt.
/// </summary>
/// <param name="Plain">Das Wort mit ü → u.</param>
/// <param name="Expanded">Das Wort mit ü → ue.</param>
public readonly record struct SearchWord(string Plain, string Expanded)
{
    // Zwei Schreibweisen nebeneinander statt einer gemeinsamen („ue“ → „u“): Die zöge auch „Bauer“ zu „Baur“ zusammen,
    // und „er“ stünde dann nicht mehr darin.
    public SearchWord(string word)
        : this(Fold(word, expand: false), Fold(word, expand: true))
    {
    }

    /// <summary>Zerlegt eine Eingabe in ihre Wörter; jedes muss sich finden, die Reihenfolge ist egal.</summary>
    public static IReadOnlyList<SearchWord> Split(string? input, int max = 6) =>
        (input ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Take(max).Select(w => new SearchWord(w)).ToList();

    /// <summary>Kommt jedes Wort in mindestens einem der Texte vor? Ohne Wörter passt alles.</summary>
    public static bool AllIn(IReadOnlyList<SearchWord> words, params ReadOnlySpan<string?> texts)
    {
        foreach (var word in words)
        {
            var found = false;
            foreach (var text in texts)
            {
                if (word.IsIn(text))
                {
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                return false;
            }
        }

        return true;
    }

    public bool IsIn(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        if (Ascii.IsValid(text))
        {
            // Der häufigste Fall, ohne neuen Text anzulegen: Hier gibt es nichts umzuschreiben.
            return text.Contains(Plain, StringComparison.OrdinalIgnoreCase) || text.Contains(Expanded, StringComparison.OrdinalIgnoreCase);
        }

        return Fold(text, expand: false).Contains(Plain, StringComparison.Ordinal) || Fold(text, expand: true).Contains(Expanded, StringComparison.Ordinal);
    }

    private static string Fold(string text, bool expand)
    {
        string composed;
        try
        {
            composed = text.Normalize(NormalizationForm.FormKC);
        }
        catch (ArgumentException)
        {
            // Ein halbes Zeichenpaar, wie es in fremden Dateinamen vorkommt: Dann wird eben so gesucht, wie es dasteht.
            return text.ToLowerInvariant();
        }

        var folded = new StringBuilder(composed.Length + 4);
        foreach (var letter in composed.ToLowerInvariant())
        {
            var replacement = letter switch
            {
                'ä' => expand ? "ae" : "a",
                'ö' or 'ø' => expand ? "oe" : "o",
                'ü' => expand ? "ue" : "u",
                'å' => expand ? "aa" : "a",
                'ß' => "ss",
                'æ' => "ae",
                'œ' => "oe",
                'ł' => "l",
                'đ' or 'ð' => "d",
                'ı' => "i",
                _ => null,
            };
            if (replacement is not null)
            {
                folded.Append(replacement);
            }
            else if (letter < 0x80)
            {
                folded.Append(letter);
            }
            else
            {
                // Übrige Akzente ablegen: é → e, č → c.
                foreach (var part in letter.ToString().Normalize(NormalizationForm.FormD))
                {
                    if (CharUnicodeInfo.GetUnicodeCategory(part) != UnicodeCategory.NonSpacingMark)
                    {
                        folded.Append(part);
                    }
                }
            }
        }

        return folded.ToString();
    }
}
