namespace RechnungsWerk.Web.Services;

/// <summary>Sammelt, was sich geändert hat, so wie es im Protokoll steht: Feld → [vorher, nachher].</summary>
internal sealed class ChangeLog
{
    private readonly Dictionary<string, object?[]> changes = new(StringComparer.Ordinal);

    public bool Any => changes.Count > 0;

    /// <summary>Für den Protokolleintrag.</summary>
    public object Data => new { changes };

    public void Add(string field, object? before, object? after)
    {
        if (!Equals(Shown(before), Shown(after)))
        {
            changes[field] = [Shown(before), Shown(after)];
        }
    }

    /// <summary>Vergleicht zwei Stände Feld für Feld.</summary>
    public static ChangeLog Between(IReadOnlyDictionary<string, object?>? before, IReadOnlyDictionary<string, object?> after)
    {
        var log = new ChangeLog();
        foreach (var (field, value) in after)
        {
            log.Add(field, before?.GetValueOrDefault(field), value);
        }

        return log;
    }

    // Ein leeres Feld ist dasselbe wie keins, und Aufzählungen stehen mit ihrem Namen da.
    private static object? Shown(object? value) => value switch
    {
        string text => string.IsNullOrWhiteSpace(text) ? null : text,
        Enum name => name.ToString(),
        _ => value,
    };
}
