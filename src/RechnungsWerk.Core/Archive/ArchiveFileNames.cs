using System.Text;

namespace RechnungsWerk.Core.Archive;

/// <summary>
/// Dateinamen aus dem Browser oder einem Ordner sind fremde Eingaben: Sie dürfen keinen Pfad, keine Steuerzeichen und keine
/// Endung tragen, die beim Herunterladen etwas anderes verspricht als den geprüften Inhalt.
/// </summary>
public static class ArchiveFileNames
{
    public const int MaxLength = 120;

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>Bereinigter Name mit einer Endung, die zur Art der Datei passt.</summary>
    public static string Clean(string? fileName, ArchiveFileKind kind)
    {
        var name = Sanitize(fileName);

        var extension = kind.Extension();
        var stem = name;
        foreach (var accepted in kind.AcceptedExtensions())
        {
            if (name.EndsWith(accepted, StringComparison.OrdinalIgnoreCase))
            {
                stem = name[..^accepted.Length];
                extension = name[^accepted.Length..].ToLowerInvariant();
                break;
            }
        }

        return Compose(stem, extension, "beleg");
    }

    /// <summary>Bereinigter Name eines Anhangs, dessen Endung schon geprüft ist.</summary>
    public static string CleanAttachment(string fileName, string extension)
    {
        var name = Sanitize(fileName);
        return Compose(name.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? name[..^extension.Length] : name, extension.ToLowerInvariant(), "anhang");
    }

    private static string Compose(string stem, string extension, string fallback)
    {
        stem = stem.Trim('.', ' ');
        if (stem.Length == 0)
        {
            stem = fallback;
        }

        if (ReservedNames.Contains(stem) || ReservedNames.Contains(stem.Split('.')[0]))
        {
            stem = "_" + stem;
        }

        var room = MaxLength - extension.Length;
        if (stem.Length > room)
        {
            stem = stem[..room].TrimEnd('.', ' ');
        }

        return stem + extension;
    }

    /// <summary>Bereinigter Name nur zum Anzeigen – etwa für eine Datei, die abgelehnt wurde.</summary>
    public static string ForDisplay(string? fileName)
    {
        var name = Sanitize(fileName);
        return name.Length == 0 ? "Datei" : name.Length <= MaxLength ? name : name[..MaxLength];
    }

    private static string Sanitize(string? fileName)
    {
        var name = fileName ?? "";

        // Nur der letzte Pfadteil – egal, ob der Name von Windows oder von einem anderen System kommt.
        var cut = name.LastIndexOfAny(['/', '\\']);
        if (cut >= 0)
        {
            name = name[(cut + 1)..];
        }

        // Halbe Zeichenpaare (kaputte Namen aus alten Programmen) lehnt schon das Vereinheitlichen mit einem Fehler ab –
        // deshalb vorher weg damit. Ganze Paare (Emojis) braucht in einem Dateinamen auch niemand.
        var builder = new StringBuilder(name.Length);
        foreach (var c in string.Concat(name.Where(c => !char.IsSurrogate(c))).Normalize(NormalizationForm.FormC))
        {
            if (char.IsControl(c) || c is '\u200E' or '\u200F' or '\u202A' or '\u202B' or '\u202C' or '\u202D' or '\u202E'
                or '\u2066' or '\u2067' or '\u2068' or '\u2069' or '\uFEFF')
            {
                // Steuerzeichen und Richtungswechsel: Damit ließe sich eine Endung optisch verstecken („gpj.exe“).
                continue;
            }

            builder.Append(c is '<' or '>' or ':' or '"' or '|' or '?' or '*' ? '_' : char.IsWhiteSpace(c) ? ' ' : c);
        }

        return string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)).TrimEnd('.', ' ');
    }

    /// <summary>Kurzer, überall gültiger Namensteil für Exportdateien: nur Buchstaben, Ziffern, Punkt, Binde- und Unterstrich.</summary>
    public static string Slug(string? value, int maxLength = 40)
    {
        var builder = new StringBuilder();
        var text = string.Concat((value ?? "").Select(c => char.IsSurrogate(c) ? '_' : c));
        foreach (var c in text.Normalize(NormalizationForm.FormC).Trim())
        {
            if (builder.Length >= maxLength)
            {
                break;
            }

            builder.Append(char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_');
        }

        return builder.ToString().Trim('.', '_');
    }
}
