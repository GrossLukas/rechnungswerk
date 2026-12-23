using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;
using RechnungsWerk.Web.Services;

namespace RechnungsWerk.Tests.Web;

/// <summary>SQLite im Arbeitsspeicher mit dem echten Migrationsstand – eine Datenbank je Test.</summary>
internal sealed class TestDatabase : IDisposable
{
    private readonly SqliteConnection connection;

    public TestDatabase()
    {
        connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        Options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).StrictQueries().Options;
        using var db = Create();
        db.Database.Migrate();
        // Wie beim Start der Anwendung: Die Sperren des Archivs gehören zu jeder Datenbank.
        ArchiveGuards.EnsureAsync(db).GetAwaiter().GetResult();
    }

    public DbContextOptions<AppDbContext> Options { get; }

    public IDbContextFactory<AppDbContext> Factory => new ContextFactory(Options);

    /// <summary>Das Protokoll dieser Datenbank. Aufgehobene Einträge gibt es hier nie: Die Uhr stimmt.</summary>
    public ArchiveLedger Ledger(TimeProvider? time = null) => new(Factory, time ?? TimeProvider.System, new ArchiveOptions(),
        new PendingEntries(new DataPaths(Path.Combine(AppContext.BaseDirectory, "testdaten", "ohne-datenordner")), NullLogger<PendingEntries>.Instance));

    public AppDbContext Create() => new(Options);

    public void Dispose() => connection.Dispose();

    private sealed class ContextFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
    }
}

internal static class TestDatabaseOptions
{
    /// <summary>
    /// Wovor EF Core sonst nur im Protokoll warnt, lässt hier den Test scheitern: „die erste“ Zeile ohne Reihenfolge und zwei
    /// Sammlungen in einer Abfrage – die liefert jede Position so oft, wie es Anhänge gibt, samt deren Inhalt.
    /// </summary>
    public static DbContextOptionsBuilder<TContext> StrictQueries<TContext>(this DbContextOptionsBuilder<TContext> options)
        where TContext : DbContext
    {
        ((DbContextOptionsBuilder)options).StrictQueries();
        return options;
    }

    /// <inheritdoc cref="StrictQueries{TContext}(DbContextOptionsBuilder{TContext})"/>
    public static DbContextOptionsBuilder StrictQueries(this DbContextOptionsBuilder options) => options.ConfigureWarnings(warnings => warnings.Throw(
        RelationalEventId.MultipleCollectionIncludeWarning,
        CoreEventId.FirstWithoutOrderByAndFilterWarning,
        CoreEventId.RowLimitingOperationWithoutOrderByWarning));
}

internal sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
