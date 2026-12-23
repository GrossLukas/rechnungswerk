using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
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
        Options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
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

internal sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
