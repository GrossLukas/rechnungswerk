using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;

namespace RechnungsWerk.Web.Services;

/// <summary>
/// Einträge, die das Protokoll gerade nicht annimmt, weil es der Uhr nicht traut. Was schon geschehen ist – eine Sicherung
/// zurückgespielt, ein Einmal-Passwort über die Befehlszeile vergeben –, bleibt deshalb nicht ohne Spur: Es steht solange
/// in einer Datei im Datenordner und kommt ins Protokoll, sobald das Datum wieder stimmt oder bestätigt ist.
/// </summary>
public sealed class PendingEntries(DataPaths paths, ILogger<PendingEntries> logger)
{
    public const string FileName = "nachzutragen.jsonl";

    /// <summary>Felder, die ein nachgetragener Eintrag zusätzlich trägt.</summary>
    internal const string ClockProperty = "deferredClock";
    internal const string IdProperty = "deferredId";

    /// <param name="Id">Erkennungszeichen, damit derselbe Eintrag nie zweimal ins Protokoll kommt.</param>
    /// <param name="Action">Was geschehen ist.</param>
    /// <param name="Actor">Wer es war.</param>
    /// <param name="Clock">Was die Uhr dabei anzeigte (UTC) – ob das stimmte, weiß niemand.</param>
    /// <param name="Data">Einzelheiten wie in jedem anderen Eintrag.</param>
    internal sealed record Entry(string Id, ArchiveAction Action, string Actor, DateTime Clock, JsonObject Data);

    private readonly Lock gate = new();

    private string FilePath => Path.Combine(paths.Root, FileName);

    public bool Any => File.Exists(FilePath);

    /// <summary>Hebt den Eintrag auf. Kehrt erst zurück, wenn er wirklich auf der Platte steht.</summary>
    internal void Add(Actor actor, ArchiveAction action, object data, DateTime clock)
    {
        var node = JsonSerializer.SerializeToNode(data, JournalWriter.Json) as JsonObject ?? [];
        var line = JsonSerializer.Serialize(new Entry(Guid.NewGuid().ToString("N"), action, actor.Name, clock, node), JournalWriter.Json);
        lock (gate)
        {
            using var stream = new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.Read);
            stream.Write(Encoding.UTF8.GetBytes(line + "\n"));
            stream.Flush(flushToDisk: true);
        }

        logger.LogWarning("Das Protokoll traut der Uhr gerade nicht; „{Action}“ wird nachgetragen", action);
    }

    internal IReadOnlyList<Entry> Read()
    {
        lock (gate)
        {
            return File.Exists(FilePath) ? File.ReadAllLines(FilePath).Select(Parse).OfType<Entry>().ToList() : [];
        }
    }

    /// <summary>Entfernt, was jetzt im Protokoll steht. Was währenddessen dazukam, bleibt.</summary>
    internal void Remove(IReadOnlyCollection<string> ids)
    {
        lock (gate)
        {
            // Eine Zeile, die sich nicht lesen lässt, bliebe sonst für immer der Grund, es wieder zu versuchen.
            var left = File.ReadAllLines(FilePath).Where(line => Parse(line) is { } entry && !ids.Contains(entry.Id)).ToList();
            if (left.Count == 0)
            {
                File.Delete(FilePath);
                return;
            }

            var temp = FilePath + ".tmp";
            File.WriteAllLines(temp, left);
            File.Move(temp, FilePath, overwrite: true);
        }
    }

    private Entry? Parse(string line)
    {
        try
        {
            return JsonSerializer.Deserialize<Entry>(line, JournalWriter.Json);
        }
        catch (JsonException ex)
        {
            logger.LogError(ex, "Ein aufgehobener Protokolleintrag lässt sich nicht lesen: {Line}", line);
            return null;
        }
    }
}
