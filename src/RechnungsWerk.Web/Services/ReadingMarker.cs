using System.Text.Json;

namespace RechnungsWerk.Web.Services;

/// <summary>
/// Vermerk im Datenordner, solange eine fremde Datei gelesen wird. Liegt er beim nächsten Start noch da, endete das Lesen
/// nicht: Das Programm ist abgestürzt oder wurde hart beendet. Beim zweiten Mal soll dieselbe Datei es nicht noch einmal
/// zu Fall bringen – einmal ist keinmal, hartes Beenden trifft auch einwandfreie Dateien.
/// </summary>
internal sealed class ReadingMarker(string file, ILogger logger)
{
    public string File => file;

    public ReadingInWork? Load()
    {
        try
        {
            return System.IO.File.Exists(file) ? JsonSerializer.Deserialize<ReadingInWork>(System.IO.File.ReadAllText(file), JournalWriter.Json) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void Write(ReadingInWork entry) => System.IO.File.WriteAllText(file, JsonSerializer.Serialize(entry, JournalWriter.Json));

    public void Clear()
    {
        try
        {
            System.IO.File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Der Vermerk {File} ließ sich nicht entfernen", file);
        }
    }
}

/// <param name="Path">Die Datei, vollständig ausgeschrieben.</param>
/// <param name="Length">Ihre Größe – eine andere Fassung derselben Datei hat nichts verbrochen.</param>
/// <param name="Written">Ihre Änderungszeit.</param>
/// <param name="Attempt">Der wievielte Versuch gerade läuft.</param>
internal sealed record ReadingInWork(string Path, long Length, DateTime Written, int Attempt)
{
    public bool IsSameFile(FileInfo info) =>
        info.Exists && info.Length == Length && info.LastWriteTimeUtc == Written && string.Equals(info.FullName, Path, StringComparison.Ordinal);
}
