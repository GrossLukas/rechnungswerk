using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace RechnungsWerk.Core.Archive;

public static class ArchiveHash
{
    /// <summary>SHA-256 als 64 kleine Hex-Zeichen – so, wie es auch <c>sha256sum</c> ausgibt.</summary>
    public static string Sha256Hex(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

    public static async Task<string> Sha256HexAsync(Stream stream, CancellationToken cancellationToken = default) =>
        Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));

    public static bool IsSha256Hex(string? value) =>
        value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}

/// <summary>
/// Verkettung des Protokolls: Jeder Eintrag trägt die Prüfsumme seines Vorgängers. Wer einen Eintrag ändert, entfernt oder
/// dazwischenschiebt, bricht die Kette – das findet die Prüfung. Die Einzelheiten eines Eintrags gehen nur über ihre
/// eigene Prüfsumme ein; so lassen sie sich nach Ablauf der Aufbewahrungsfrist leeren, ohne die Kette zu beschädigen.
/// </summary>
public static class JournalChain
{
    /// <summary>Steht in jedem Eintrag, damit sich die Berechnung später ändern kann, ohne alte Einträge ungültig zu machen.</summary>
    public const int CurrentVersion = 1;

    /// <summary>Vorgänger des ersten Eintrags.</summary>
    public static readonly string Genesis = new('0', 64);

    public static string DataHash(string dataJson) => ArchiveHash.Sha256Hex(Encoding.UTF8.GetBytes(dataJson));

    /// <summary>
    /// SHA-256 über die Felder in fester Reihenfolge, jedes als „Länge in Bytes:Wert“ und Zeilenende. Die Länge davor
    /// verhindert, dass zwei verschiedene Feldfolgen denselben Text ergeben.
    /// </summary>
    public static string Hash(int version, long sequence, DateTime atUtc, string actor, string action, int? documentId, string dataHash,
        string previousHash)
    {
        var text = new StringBuilder(256);
        Append(text, version.ToString(CultureInfo.InvariantCulture));
        Append(text, sequence.ToString(CultureInfo.InvariantCulture));
        // Ticks statt Text: unabhängig davon, wie die Datenbank die Zeit schreibt und ob sie die Zeitzone kennt.
        Append(text, atUtc.Ticks.ToString(CultureInfo.InvariantCulture));
        Append(text, actor);
        Append(text, action);
        Append(text, documentId?.ToString(CultureInfo.InvariantCulture) ?? "");
        Append(text, dataHash);
        Append(text, previousHash);
        return ArchiveHash.Sha256Hex(Encoding.UTF8.GetBytes(text.ToString()));
    }

    private static void Append(StringBuilder text, string value) =>
        text.Append(Encoding.UTF8.GetByteCount(value).ToString(CultureInfo.InvariantCulture)).Append(':').Append(value).Append('\n');
}

/// <summary>
/// Siegel: Stand des Protokolls als „Nummer:Prüfsumme“. Außerhalb des Servers aufbewahrt (Mail, Ausdruck, Sicherung),
/// belegt es später, dass das Protokoll bis zu diesem Eintrag unverändert ist – auch gegen das Abschneiden des Endes.
/// </summary>
public readonly record struct ArchiveSeal(long Sequence, string Hash)
{
    public override string ToString() => $"{Sequence.ToString(CultureInfo.InvariantCulture)}:{Hash}";

    public static bool TryParse(string? text, out ArchiveSeal seal)
    {
        seal = default;
        var compact = new string((text ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray()).ToLowerInvariant();
        var separator = compact.IndexOf(':', StringComparison.Ordinal);
        if (separator <= 0 || !long.TryParse(compact[..separator], NumberStyles.None, CultureInfo.InvariantCulture, out var sequence)
            || sequence < 1 || !ArchiveHash.IsSha256Hex(compact[(separator + 1)..]))
        {
            return false;
        }

        seal = new ArchiveSeal(sequence, compact[(separator + 1)..]);
        return true;
    }
}
