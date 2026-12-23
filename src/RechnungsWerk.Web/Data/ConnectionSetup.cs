using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace RechnungsWerk.Web.Data;

/// <summary>Richtet jede geöffnete Verbindung ein – beides gilt in SQLite nur, solange sie offen ist.</summary>
internal sealed class ConnectionSetup : DbConnectionInterceptor
{
    /// <summary>
    /// Zwischenspeicher je Verbindung in KiB. Ab Werk sind es 2 MB: Dann liest jede Abfrage über das Archiv den ganzen
    /// Bestand neu von der Platte. Belegt wird nur, was gelesen wurde – bei kleinen Beständen also wenig.
    /// </summary>
    private const int CacheKibibytes = 64 * 1024;

    public static readonly ConnectionSetup Instance = new();

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) => Prepare(connection);

    public override Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Prepare(connection);
        return Task.CompletedTask;
    }

    private static void Prepare(DbConnection connection)
    {
        if (connection is not SqliteConnection sqlite)
        {
            return;
        }

        SearchFunctions.Register(sqlite);
        using var command = sqlite.CreateCommand();
        command.CommandText = $"PRAGMA cache_size=-{CacheKibibytes}";
        command.ExecuteNonQuery();
    }
}
