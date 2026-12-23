using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.Formatting;

namespace RechnungsWerk.Web.Data;

/// <summary>
/// Suche in der Datenbank nach denselben Regeln wie <see cref="SearchWord"/>. SQLite selbst kennt Groß- und
/// Kleinschreibung nur für A bis Z – „müller“ fände „MÜLLER“ sonst nicht.
/// </summary>
public static class SearchFunctions
{
    private const string Name = "rw_contains";

    /// <summary>Nur in Datenbankabfragen zu verwenden; dort rechnet <see cref="SearchWord.IsIn"/>.</summary>
    public static bool Contains(string? text, string plain, string expanded) => new SearchWord(plain, expanded).IsIn(text);

    internal static void Map(ModelBuilder builder) =>
        builder.HasDbFunction(typeof(SearchFunctions).GetMethod(nameof(Contains), [typeof(string), typeof(string), typeof(string)])!).HasName(Name).IsBuiltIn();

    internal static void Register(SqliteConnection connection) =>
        connection.CreateFunction<string?, string, string, bool>(Name, Contains, isDeterministic: true);
}
