using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Web.Data;

namespace RechnungsWerk.Tests.Archive;

/// <summary>
/// Die Sperren in der Datenbank selbst – geprüft mit SQL an der Anwendung vorbei, so wie ein Programmfehler oder jemand
/// mit einem Datenbankwerkzeug es versuchen würde.
/// </summary>
public sealed class ArchiveGuardTests
{
    [Fact]
    public async Task Archived_documents_cannot_be_deleted()
    {
        using var host = new ArchiveTestHost();
        await host.ArchiveAsync(ArchiveSamples.PlainPdf());

        var error = Assert.Throws<SqliteException>(() => host.ExecuteRaw("DELETE FROM ArchiveDocuments"));

        Assert.Contains("nicht löschen", error.Message, StringComparison.Ordinal);
        await using var db = host.CreateDb();
        Assert.Equal(1, await db.ArchiveDocuments.CountAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("Sha256 = 'ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff'")]
    [InlineData("Size = 1")]
    [InlineData("Kind = 'Xml'")]
    [InlineData("StoragePath = '2026/ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff.pdf'")]
    [InlineData("ArchivedAt = '2010-01-01 00:00:00'")]
    [InlineData("ArchivedBy = 'jemand anderes'")]
    [InlineData("Source = 'Folder'")]
    [InlineData("FactsFromFile = 1")]
    [InlineData("FormatLabel = 'gefälscht'")]
    [InlineData("OriginalFileName = 'anders.pdf'")]
    [InlineData("SourceDetail = 'anders'")]
    [InlineData("RetainUntil = '2030-12-31'")]
    [InlineData("RetainUntil = '2099-12-31'")]
    [InlineData("DisposedAt = '2026-12-22 10:00:00', DisposedBy = 'admin@example.org'")]
    [InlineData("DisposedBy = 'admin@example.org'")]
    public async Task What_was_archived_cannot_be_rewritten(string change)
    {
        using var host = new ArchiveTestHost();
        var id = await host.ArchiveAsync(ArchiveSamples.PlainPdf());

        Assert.Throws<SqliteException>(() => host.ExecuteRaw($"UPDATE ArchiveDocuments SET {change} WHERE Id = {id}"));
    }

    [Fact]
    public async Task The_retention_period_can_grow_but_never_shrink()
    {
        using var host = new ArchiveTestHost();
        var id = await host.ArchiveAsync(ArchiveSamples.PlainPdf());

        Assert.Equal(1, host.ExecuteRaw($"UPDATE ArchiveDocuments SET RetainUntil = '2040-12-31' WHERE Id = {id}"));
        Assert.Throws<SqliteException>(() => host.ExecuteRaw($"UPDATE ArchiveDocuments SET RetainUntil = '2039-12-31' WHERE Id = {id}"));
    }

    [Fact]
    public async Task Details_read_from_an_e_invoice_are_fixed_but_notes_are_not()
    {
        using var host = new ArchiveTestHost();
        var id = await host.ArchiveAsync(ArchiveSamples.XRechnung(), "rechnung.xml");

        foreach (var change in new[] { "Partner = 'Anderer'", "InvoiceNumber = 'X'", "InvoiceDate = '2020-01-01'", "GrossAmount = '1.0'", "Currency = 'USD'",
                     "DocumentType = 'Other'", "Direction = 'Outgoing', InvoiceNumber = 'X'" })
        {
            Assert.Throws<SqliteException>(() => host.ExecuteRaw($"UPDATE ArchiveDocuments SET {change} WHERE Id = {id}"));
        }

        // Eingang oder Ausgang steht nicht in der Rechnung. Wird das berichtigt, ist auch das Gegenüber ein anderes.
        Assert.Equal(1, host.ExecuteRaw($"UPDATE ArchiveDocuments SET Direction = 'Outgoing', Partner = 'Stadt Musterhausen' WHERE Id = {id}"));
        Assert.Equal(1, host.ExecuteRaw($"UPDATE ArchiveDocuments SET Note = 'geprüft' WHERE Id = {id}"));
    }

    [Fact]
    public async Task Insert_or_replace_cannot_swap_a_document()
    {
        using var host = new ArchiveTestHost();
        var id = await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        const string columns = "Kind, Size, StoragePath, ArchivedAt, ArchivedBy, Source, FactsFromFile, OriginalFileName, RetainUntil, Direction, DocumentType, ValidationState";

        // Ersetzen über die Nummer …
        Assert.Throws<SqliteException>(() => host.ExecuteRaw(
            $"INSERT OR REPLACE INTO ArchiveDocuments (Id, Sha256, {columns}) SELECT Id, '{new string('f', 64)}', {columns} FROM ArchiveDocuments WHERE Id = {id}"));

        // … und über die Prüfsumme.
        Assert.Throws<SqliteException>(() => host.ExecuteRaw(
            $"INSERT OR REPLACE INTO ArchiveDocuments (Sha256, {columns}) SELECT Sha256, {columns} FROM ArchiveDocuments WHERE Id = {id}"));

        await using var db = host.CreateDb();
        var document = await db.ArchiveDocuments.SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ArchiveHash.Sha256Hex(ArchiveSamples.PlainPdf()), document.Sha256);
    }

    [Theory]
    [InlineData("'2027-12-31'", "NULL", "NULL")]
    [InlineData("'0001-01-01'", "NULL", "NULL")]
    [InlineData("'2040-12-31'", "'2026-12-22 10:00:00'", "'admin@example.org'")]
    public void A_new_document_is_never_short_lived_or_already_deleted(string retainUntil, string disposedAt, string disposedBy)
    {
        using var host = new ArchiveTestHost();

        var error = Assert.Throws<SqliteException>(() => host.ExecuteRaw(
            "INSERT INTO ArchiveDocuments (Kind, Size, Sha256, StoragePath, ArchivedAt, ArchivedBy, Source, FactsFromFile, OriginalFileName, RetainUntil, "
            + "Direction, DocumentType, ValidationState, DisposedAt, DisposedBy) "
            + $"VALUES ('Pdf', 1, '{new string('a', 64)}', '2026/{new string('a', 64)}.pdf', '2026-12-22 09:00:00', 'x', 'Upload', 0, 'x.pdf', {retainUntil}, "
            + $"'Incoming', 'Invoice', 'NotChecked', {disposedAt}, {disposedBy})"));

        Assert.Contains("Aufbewahrungsfrist", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_journal_can_only_be_continued()
    {
        using var host = new ArchiveTestHost();
        var id = await host.ArchiveAsync(ArchiveSamples.PlainPdf());

        Assert.Throws<SqliteException>(() => host.ExecuteRaw("DELETE FROM ArchiveJournal"));
        Assert.Throws<SqliteException>(() => host.ExecuteRaw("UPDATE ArchiveJournal SET Actor = 'niemand'"));
        Assert.Throws<SqliteException>(() => host.ExecuteRaw("UPDATE ArchiveJournal SET DataJson = '{}'"));
        // Einzelheiten leeren geht nur für Belege, die nach Fristende gelöscht sind.
        Assert.Throws<SqliteException>(() => host.ExecuteRaw($"UPDATE ArchiveJournal SET DataJson = NULL WHERE DocumentId = {id}"));

        const string insert = "INSERT INTO ArchiveJournal (Sequence, Version, At, Actor, Action, DataJson, DataHash, PreviousHash, Hash) "
                              + "VALUES ({0}, 1, '2026-12-22 09:00:00', 'x', 'Booked', '{{}}', 'x', {1}, 'x')";
        // Lücke, vorhandene Nummer, falscher Vorgänger.
        Assert.Throws<SqliteException>(() => host.ExecuteRaw(string.Format(System.Globalization.CultureInfo.InvariantCulture, insert, 5, "(SELECT Hash FROM ArchiveJournal ORDER BY Sequence DESC LIMIT 1)")));
        Assert.Throws<SqliteException>(() => host.ExecuteRaw(string.Format(System.Globalization.CultureInfo.InvariantCulture, insert.Replace("INSERT INTO", "INSERT OR REPLACE INTO", StringComparison.Ordinal), 1, "'x'")));
        Assert.Throws<SqliteException>(() => host.ExecuteRaw(string.Format(System.Globalization.CultureInfo.InvariantCulture, insert, 2, "'falsch'")));
    }

    [Fact]
    public async Task Missing_or_altered_guards_are_found_and_restored()
    {
        using var host = new ArchiveTestHost();
        var ct = TestContext.Current.CancellationToken;
        await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        await using var db = host.CreateDb();
        Assert.Empty(await ArchiveGuards.FindBrokenAsync(db, ct));

        host.ExecuteRaw("DROP TRIGGER ArchiveDocuments_NoDelete");
        host.ExecuteRaw("DROP TRIGGER ArchiveJournal_NoUpdate");
        host.ExecuteRaw("CREATE TRIGGER ArchiveJournal_NoUpdate BEFORE UPDATE ON ArchiveJournal BEGIN SELECT 1; END");

        Assert.Equal(["ArchiveDocuments_NoDelete", "ArchiveJournal_NoUpdate"], (await ArchiveGuards.FindBrokenAsync(db, ct)).Order());
        Assert.Equal(2, (await ArchiveGuards.EnsureAsync(db, ct)).Count);
        Assert.Empty(await ArchiveGuards.FindBrokenAsync(db, ct));
        Assert.Throws<SqliteException>(() => host.ExecuteRaw("UPDATE ArchiveJournal SET Actor = 'niemand'"));
    }

    [Fact]
    public async Task A_later_migration_can_rebuild_the_tables_once_the_guards_are_dropped()
    {
        using var host = new ArchiveTestHost();
        var ct = TestContext.Current.CancellationToken;
        await host.ArchiveAsync(ArchiveSamples.PlainPdf());
        await using var db = host.CreateDb();

        // So baut EF Core bei SQLite eine Tabelle neu auf. Mit Sperren scheitert das Umbenennen: Der Protokoll-Trigger
        // zeigt in dem Augenblick auf eine Tabelle, die es nicht gibt.
        const string rebuild = """
            CREATE TABLE ef_temp_ArchiveDocuments AS SELECT * FROM ArchiveDocuments;
            DROP TABLE ArchiveDocuments;
            ALTER TABLE ef_temp_ArchiveDocuments RENAME TO ArchiveDocuments;
            """;
        await ArchiveGuards.DropAllAsync(db, ct);
        host.ExecuteRaw(rebuild);

        Assert.Equal(ArchiveGuards.All.Count, (await ArchiveGuards.EnsureAsync(db, ct)).Count);
        Assert.Empty(await ArchiveGuards.FindBrokenAsync(db, ct));
        Assert.Throws<SqliteException>(() => host.ExecuteRaw("DELETE FROM ArchiveDocuments"));
    }
}
