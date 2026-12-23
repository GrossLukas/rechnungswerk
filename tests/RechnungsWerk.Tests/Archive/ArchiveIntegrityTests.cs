using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;
using RechnungsWerk.Web.Services;

namespace RechnungsWerk.Tests.Archive;

/// <summary>
/// Was die Kontrolle findet, wenn jemand an der Anwendung vorbei eingreift. Die Sperren der Datenbank werden dafür
/// entfernt – so wie es jemand mit Zugriff auf die Datenbankdatei könnte.
/// </summary>
public sealed class ArchiveIntegrityTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(ArchiveTestHost Host, int First, int Second)> ArrangeAsync()
    {
        var host = new ArchiveTestHost();
        var first = await host.ArchiveAsync(ArchiveSamples.PlainPdf(), "erste.pdf");
        var second = await host.ArchiveAsync(ArchiveSamples.XRechnung(), "zweite.xml");
        Assert.True((await host.Archive.SetBookedAsync(first, true, ArchiveTestHost.Accountant, Ct)).Succeeded);
        return (host, first, second);
    }

    private static async Task<IntegrityReport> CheckAsync(ArchiveTestHost host) => (await host.Integrity.CheckAsync(Actor.System, Ct))!;

    private static void DropGuards(ArchiveTestHost host)
    {
        foreach (var guard in ArchiveGuards.All)
        {
            host.ExecuteRaw($"DROP TRIGGER {guard.Name}");
        }
    }

    [Fact]
    public async Task An_untouched_archive_passes_and_gets_a_seal()
    {
        var (host, _, _) = await ArrangeAsync();
        using (host)
        {
            var report = await CheckAsync(host);

            Assert.True(report.Ok, string.Join(" | ", report.Problems.Select(p => p.Text)));
            Assert.Equal(2, report.Documents);
            Assert.Equal(3, report.JournalEntries);
            Assert.True(ArchiveSeal.TryParse(report.Seal, out var seal));
            Assert.Equal(3, seal.Sequence);
            Assert.True(await host.Integrity.MatchesAsync(seal, Ct));

            // Die Kontrolle selbst steht im Protokoll, und ihr Ergebnis ist für die Seite gespeichert.
            Assert.Equal(4, (await host.Integrity.SealAsync(Ct))!.Value.Sequence);
            Assert.Equal(report.Seal, (await host.Integrity.LastAsync(Ct))!.Seal);
            Assert.True((await host.Settings.GetAsync(Ct)).LastIntegrityOk);
        }
    }

    [Fact]
    public async Task Changed_missing_and_stray_files_are_reported()
    {
        var (host, first, second) = await ArrangeAsync();
        using (host)
        {
            var changed = host.Storage.FullPath((await host.Archive.GetAsync(first, Ct))!.StoragePath);
            File.SetAttributes(changed, FileAttributes.Normal);
            await File.AppendAllTextAsync(changed, " ", Ct);
            var missing = host.Storage.FullPath((await host.Archive.GetAsync(second, Ct))!.StoragePath);
            File.SetAttributes(missing, FileAttributes.Normal);
            File.Delete(missing);
            var stray = Path.Combine(host.Paths.Archive, "2026", new string('c', 64) + ".pdf");
            await File.WriteAllTextAsync(stray, "untergeschoben", Ct);

            var report = await CheckAsync(host);

            Assert.False(report.Ok);
            Assert.Equal(3, report.ProblemCount);
            Assert.Contains(report.Problems, p => p.DocumentId == first && p.Text.Contains("wurde verändert", StringComparison.Ordinal));
            Assert.Contains(report.Problems, p => p.DocumentId == second && p.Text.Contains("fehlt", StringComparison.Ordinal));
            Assert.Contains(report.Problems, p => p.Text.StartsWith("Datei ohne Beleg: 2026/ccc", StringComparison.Ordinal));
            Assert.False((await host.Settings.GetAsync(Ct)).LastIntegrityOk);
        }
    }

    [Fact]
    public async Task Details_and_retention_changed_behind_the_journal_are_reported()
    {
        var (host, first, _) = await ArrangeAsync();
        using (host)
        {
            // Beides lässt die Datenbank zu – aber nur das Programm schreibt dazu ins Protokoll.
            host.ExecuteRaw($"UPDATE ArchiveDocuments SET Partner = 'Anderer Lieferant', GrossAmount = '1.0' WHERE Id = {first}");

            var report = await CheckAsync(host);

            var problem = Assert.Single(report.Problems);
            Assert.Equal(first, problem.DocumentId);
            Assert.Contains("ohne Protokolleintrag geändert", problem.Text);
        }
    }

    [Fact]
    public async Task A_swapped_document_is_reported_even_if_file_and_row_agree()
    {
        var (host, first, _) = await ArrangeAsync();
        using (host)
        {
            // Jemand ersetzt die Datei und trägt die neue Prüfsumme gleich mit ein.
            var document = (await host.Archive.GetAsync(first, Ct))!;
            var forged = "%PDF-1.4 gefälscht"u8.ToArray();
            var sha256 = ArchiveHash.Sha256Hex(forged);
            var path = $"2026/{sha256}.pdf";
            await File.WriteAllBytesAsync(Path.Combine(host.Paths.Archive, "2026", sha256 + ".pdf"), forged, Ct);
            DropGuards(host);
            host.ExecuteRaw($"UPDATE ArchiveDocuments SET Sha256 = '{sha256}', StoragePath = '{path}', Size = {forged.Length} WHERE Id = {first}");

            var report = await CheckAsync(host);

            Assert.Contains(report.Problems, p => p.DocumentId == first && p.Text.Contains("weicht vom Protokoll ab", StringComparison.Ordinal));
            Assert.Contains(report.Problems, p => p.Text.Contains("Sperre", StringComparison.Ordinal));
            Assert.Contains(report.Problems, p => p.Text == $"Datei ohne Beleg: {document.StoragePath}");
        }
    }

    [Fact]
    public async Task Rewritten_removed_and_reordered_journal_entries_are_reported()
    {
        var (host, first, second) = await ArrangeAsync();
        using (host)
        {
            DropGuards(host);
            host.ExecuteRaw("UPDATE ArchiveJournal SET Actor = 'niemand' WHERE Sequence = 1");
            host.ExecuteRaw("UPDATE ArchiveJournal SET DataJson = replace(DataJson, 'zweite', 'dritte') WHERE Sequence = 2");
            host.ExecuteRaw("DELETE FROM ArchiveJournal WHERE Sequence = 3");
            await using (var db = host.CreateDb())
            {
                await ArchiveGuards.EnsureAsync(db, Ct);
            }

            var report = await CheckAsync(host);

            Assert.Contains(report.Problems, p => p.Text == "Protokolleintrag 1 wurde verändert.");
            Assert.Contains(report.Problems, p => p.Text == "Die Einzelheiten von Protokolleintrag 2 wurden verändert.");
            // Der Eintrag „gebucht“ fehlt: Der Beleg ist gebucht, sein letzter Protokollstand weiß davon nichts.
            Assert.Contains(report.Problems, p => p.DocumentId == first && p.Text.Contains("ohne Protokolleintrag geändert", StringComparison.Ordinal));
            Assert.DoesNotContain(report.Problems, p => p.DocumentId == second && p.Text.Contains("Datei", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task A_gap_and_a_deleted_document_are_reported()
    {
        var (host, first, _) = await ArrangeAsync();
        using (host)
        {
            await host.ArchiveAsync(ArchiveSamples.Png(), "dritte.png");
            DropGuards(host);
            host.ExecuteRaw("DELETE FROM ArchiveJournal WHERE Sequence = 2");
            host.ExecuteRaw($"DELETE FROM ArchiveDocuments WHERE Id = {first}");

            var report = await CheckAsync(host);

            Assert.Contains(report.Problems, p => p.Text == "Im Protokoll fehlen Einträge: Auf Nr. 1 folgt Nr. 3.");
            Assert.Contains(report.Problems, p => p.Text == "Protokolleintrag 3 schließt nicht an seinen Vorgänger an.");
            Assert.Contains(report.Problems, p => p.Text == $"Beleg {first} steht im Protokoll, fehlt aber in der Datenbank.");
        }
    }

    [Fact]
    public async Task A_seal_kept_elsewhere_exposes_a_cut_off_journal()
    {
        var (host, _, _) = await ArrangeAsync();
        using (host)
        {
            var third = await host.ArchiveAsync(ArchiveSamples.Png(), "dritte.png");
            var kept = (await host.Integrity.SealAsync(Ct))!.Value;
            Assert.True(await host.Integrity.MatchesAsync(kept, Ct));

            // Der letzte Beleg verschwindet samt Protokolleintrag und Datei – in sich ist danach alles stimmig.
            var path = (await host.Archive.GetAsync(third, Ct))!.StoragePath;
            DropGuards(host);
            host.ExecuteRaw($"DELETE FROM ArchiveJournal WHERE Sequence = {kept.Sequence}");
            host.ExecuteRaw($"DELETE FROM ArchiveDocuments WHERE Id = {third}");
            File.SetAttributes(host.Storage.FullPath(path), FileAttributes.Normal);
            File.Delete(host.Storage.FullPath(path));
            await using (var db = host.CreateDb())
            {
                await ArchiveGuards.EnsureAsync(db, Ct);
            }

            Assert.True((await CheckAsync(host)).Ok);
            Assert.False(await host.Integrity.MatchesAsync(kept, Ct));
        }
    }

    [Fact]
    public async Task Checks_by_hand_are_limited_and_reading_accounts_only_see_the_last_result()
    {
        var (host, _, _) = await ArrangeAsync();
        using (host)
        {
            Assert.Null(await host.Integrity.CheckAsync(ArchiveTestHost.Reader, Ct));

            var first = (await host.Integrity.CheckAsync(ArchiveTestHost.Accountant, Ct))!;
            host.Clock.Advance(TimeSpan.FromMinutes(3));
            var second = (await host.Integrity.CheckAsync(ArchiveTestHost.Admin, Ct))!;
            Assert.Equal(first.CheckedAt, second.CheckedAt);
            Assert.Equal(first.CheckedAt, (await host.Integrity.CheckAsync(ArchiveTestHost.Reader, Ct))!.CheckedAt);

            // Das wiederverwendete Ergebnis gibt sich als solches zu erkennen und sagt, ab wann es neu geht.
            Assert.False(first.Reused);
            Assert.True(second.Reused);
            Assert.Equal(first.CheckedAt + ArchiveIntegrityService.MinInterval, second.NextPossible);

            host.Clock.Advance(ArchiveIntegrityService.MinInterval);
            var third = (await host.Integrity.CheckAsync(ArchiveTestHost.Admin, Ct))!;
            Assert.True(third.CheckedAt > first.CheckedAt);
            Assert.False(third.Reused);

            await using var db = host.CreateDb();
            Assert.Equal(2, await db.ArchiveJournal.CountAsync(e => e.Action == ArchiveAction.IntegrityChecked, Ct));
        }
    }

    [Fact]
    public async Task A_check_by_hand_runs_at_once_when_something_happened_since_the_last_one()
    {
        var (host, first, _) = await ArrangeAsync();
        using (host)
        {
            // Die Datei fehlt, die Kontrolle findet es.
            var path = host.Storage.FullPath((await host.Archive.GetAsync(first, Ct))!.StoragePath);
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
            Assert.False((await host.Integrity.CheckAsync(ArchiveTestHost.Admin, Ct))!.Ok);

            // Wieder eingesetzt – und eine Minute später neu kontrolliert: Das Ergebnis ist frisch, nicht das alte.
            var healed = await host.Archive.ArchiveAsync(new ArchiveUpload("erste.pdf", ArchiveSamples.PlainPdf()), ArchiveTestHost.Accountant, Ct);
            Assert.Equal(ArchiveOutcome.Restored, healed.Outcome);
            host.Clock.Advance(TimeSpan.FromMinutes(1));
            var again = (await host.Integrity.CheckAsync(ArchiveTestHost.Admin, Ct))!;

            Assert.False(again.Reused);
            Assert.True(again.Ok, string.Join(" | ", again.Problems.Select(p => p.Text)));
        }
    }

    [Fact]
    public async Task The_copy_set_aside_when_a_file_was_replaced_is_a_note_not_a_finding()
    {
        var (host, first, _) = await ArrangeAsync();
        using (host)
        {
            var document = (await host.Archive.GetAsync(first, Ct))!;
            var path = host.Storage.FullPath(document.StoragePath);
            File.SetAttributes(path, FileAttributes.Normal);
            await File.AppendAllTextAsync(path, "beschädigt", Ct);
            Assert.Equal(ArchiveOutcome.Restored,
                (await host.Archive.ArchiveAsync(new ArchiveUpload("erste.pdf", ArchiveSamples.PlainPdf()), ArchiveTestHost.Accountant, Ct)).Outcome);
            Assert.True(File.Exists(path + ArchiveStorage.DamagedSuffix));

            var report = await CheckAsync(host);

            // Nach geglückter Heilung ist das Archiv wieder in Ordnung – die beiseitegelegte Fassung wird nur genannt.
            Assert.True(report.Ok, string.Join(" | ", report.Problems.Select(p => p.Text)));
            Assert.Contains(document.StoragePath + ArchiveStorage.DamagedSuffix, Assert.Single(report.Notes));
            Assert.Single((await host.Integrity.LastAsync(Ct))!.Notes);
        }
    }

    [Fact]
    public async Task A_set_aside_file_nobody_logged_stays_a_finding()
    {
        var (host, first, _) = await ArrangeAsync();
        using (host)
        {
            // Jemand hat die Datei eines Belegs von Hand weggeschoben und eine andere an ihre Stelle gelegt – so sähe es
            // aus, wenn das als „beiseitegelegt“ durchginge.
            var document = (await host.Archive.GetAsync(first, Ct))!;
            var path = host.Storage.FullPath(document.StoragePath);
            File.Copy(path, path + ArchiveStorage.DamagedSuffix);

            var report = await CheckAsync(host);

            Assert.False(report.Ok);
            Assert.Empty(report.Notes);
            Assert.Equal(document.StoragePath + ArchiveStorage.DamagedSuffix, Assert.Single(report.Problems).StrayPath);
            Assert.Equal(document.StoragePath, ArchiveStorage.DamagedOriginal(document.StoragePath + ".2" + ArchiveStorage.DamagedSuffix));
            Assert.Null(ArchiveStorage.DamagedOriginal(document.StoragePath));
            Assert.Null(ArchiveStorage.DamagedOriginal("2026/notiz.txt" + ArchiveStorage.DamagedSuffix));
        }
    }

    [Fact]
    public async Task A_file_that_can_be_no_document_is_taken_out_of_the_archive_folder_and_logged()
    {
        var (host, first, _) = await ArrangeAsync();
        using (host)
        {
            // Liegt im Archivordner, gehört zu keinem Beleg und ist auch keiner: Ohne einen Weg bliebe das für immer rot.
            var stray = "2026/notiz.txt";
            var content = "nicht von RechnungsWerk"u8.ToArray();
            await File.WriteAllBytesAsync(Path.Combine(host.Paths.Archive, "2026", "notiz.txt"), content, Ct);
            Assert.Equal(stray, Assert.Single((await CheckAsync(host)).Problems).StrayPath);
            var document = (await host.Archive.GetAsync(first, Ct))!;

            var notAdmin = await host.Archive.SetAsideStrayAsync(stray, ArchiveTestHost.Accountant, Ct);
            var outside = await host.Archive.SetAsideStrayAsync("../rechnungswerk.db", ArchiveTestHost.Admin, Ct);
            var ofDocument = await host.Archive.SetAsideStrayAsync(document.StoragePath, ArchiveTestHost.Admin, Ct);
            var done = await host.Archive.SetAsideStrayAsync(stray, ArchiveTestHost.Admin, Ct);

            Assert.Equal(ArchiveService.NotAllowed, Assert.Single(notAdmin.Errors));
            Assert.Equal(ArchiveService.StrayGone, Assert.Single(outside.Errors));
            Assert.True(File.Exists(host.Paths.Database));
            Assert.Contains("gehört zu einem Beleg", Assert.Single(ofDocument.Errors));
            Assert.True(host.Storage.Exists(document.StoragePath));
            Assert.True(done.Succeeded, string.Join(", ", done.Errors));

            // Nicht gelöscht, nur herausgenommen – und im Protokoll steht, was es war.
            Assert.False(File.Exists(Path.Combine(host.Paths.Archive, "2026", "notiz.txt")));
            var moved = Assert.Single(Directory.EnumerateFiles(Path.Combine(host.Paths.Root, ArchiveService.SetAsideFolder)));
            Assert.Equal(content, await File.ReadAllBytesAsync(moved, Ct));
            await using var db = host.CreateDb();
            var entry = await db.ArchiveJournal.OrderByDescending(e => e.Sequence).FirstAsync(Ct);
            Assert.Equal(ArchiveAction.StraySetAside, entry.Action);
            Assert.Contains($"{stray} · SHA-256 {ArchiveHash.Sha256Hex(content)}", JournalText.Details(entry));
            Assert.True((await CheckAsync(host)).Ok);
        }
    }

    [Fact]
    public async Task After_a_finding_the_next_check_by_hand_does_not_have_to_wait_ten_minutes()
    {
        var (host, first, _) = await ArrangeAsync();
        using (host)
        {
            var path = host.Storage.FullPath((await host.Archive.GetAsync(first, Ct))!.StoragePath);
            var hidden = path + ".weg";
            File.Move(path, hidden);
            Assert.False((await host.Integrity.CheckAsync(ArchiveTestHost.Admin, Ct))!.Ok);
            // Von Hand zurückgelegt: Davon steht nichts im Protokoll.
            File.Move(hidden, path);

            host.Clock.Advance(TimeSpan.FromSeconds(20));
            var tooSoon = (await host.Integrity.CheckAsync(ArchiveTestHost.Admin, Ct))!;
            host.Clock.Advance(ArchiveIntegrityService.MinIntervalAfterProblems);
            var again = (await host.Integrity.CheckAsync(ArchiveTestHost.Admin, Ct))!;

            Assert.True(tooSoon.Reused);
            Assert.Equal(tooSoon.CheckedAt + ArchiveIntegrityService.MinIntervalAfterProblems, tooSoon.NextPossible);
            Assert.False(again.Reused);
            Assert.True(again.Ok, string.Join(" | ", again.Problems.Select(p => p.Text)));
        }
    }

    [Fact]
    public async Task A_file_without_a_document_can_be_taken_over_by_an_administrator()
    {
        var (host, _, _) = await ArrangeAsync();
        using (host)
        {
            // So liegt eine Datei da, wenn der Rechner zwischen Ablegen und Eintragen abgestürzt ist – hier im Vorjahr.
            var content = ArchiveSamples.PlainPdf("RE-WAISE");
            var stray = $"2025/{ArchiveHash.Sha256Hex(content)}.pdf";
            Directory.CreateDirectory(Path.Combine(host.Paths.Archive, "2025"));
            await File.WriteAllBytesAsync(host.Storage.FullPath(stray), content, Ct);
            var finding = Assert.Single((await CheckAsync(host)).Problems);
            Assert.Equal(stray, finding.StrayPath);

            var refused = await host.Archive.AdoptStrayAsync(stray, ArchiveTestHost.Accountant, Ct);
            var adopted = await host.Archive.AdoptStrayAsync(stray, ArchiveTestHost.Admin, Ct);
            var gone = await host.Archive.AdoptStrayAsync(stray, ArchiveTestHost.Admin, Ct);
            var outside = await host.Archive.AdoptStrayAsync("../rechnungswerk.db", ArchiveTestHost.Admin, Ct);

            Assert.Equal(ArchiveOutcome.Rejected, refused.Outcome);
            Assert.Equal(ArchiveOutcome.Archived, adopted.Outcome);
            Assert.Equal(ArchiveService.StrayGone, gone.Message);
            Assert.Equal(ArchiveOutcome.Rejected, outside.Outcome);
            Assert.False(File.Exists(host.Storage.FullPath(stray)));
            var document = (await host.Archive.GetAsync(adopted.DocumentId!.Value, Ct))!;
            Assert.Equal(ArchiveHash.Sha256Hex(content), document.Sha256);
            Assert.Equal(content, (await host.Archive.ReadAsync(document.Id, Ct))!.Bytes);
            var after = await CheckAsync(host);
            Assert.True(after.Ok, string.Join(" | ", after.Problems.Select(p => p.Text)));
        }
    }

    [Fact]
    public async Task Details_removed_from_the_journal_do_not_hide_a_change()
    {
        var (host, first, _) = await ArrangeAsync();
        using (host)
        {
            // Jemand mit Zugriff auf die Datei dreht „gebucht“ zurück und entfernt die Einzelheiten des Eintrags, der es belegt.
            DropGuards(host);
            host.ExecuteRaw($"UPDATE ArchiveDocuments SET BookedAt = NULL, BookedBy = NULL WHERE Id = {first}");
            host.ExecuteRaw("UPDATE ArchiveJournal SET DataJson = NULL WHERE Sequence = 3");
            await using (var db = host.CreateDb())
            {
                await ArchiveGuards.EnsureAsync(db, Ct);
            }

            var report = await CheckAsync(host);

            Assert.False(report.Ok);
            Assert.Contains(report.Problems, p => p.Text == "Die Einzelheiten von Protokolleintrag 3 wurden entfernt.");
            // Und nach Fristende ließe sich so ein Beleg nicht löschen.
            host.Clock.Advance(TimeSpan.FromDays(365 * 12));
            Assert.True((await host.Ledger.ConfirmClockAsync(ArchiveTestHost.Admin, Ct)).Succeeded);
            Assert.Equal(ArchiveService.ChangedOutside, Assert.Single((await host.Archive.DisposeAsync(first, ArchiveTestHost.Admin, Ct)).Errors));
        }
    }

    [Fact]
    public async Task A_value_no_program_wrote_ends_the_check_with_a_finding_not_with_an_error()
    {
        var (host, first, _) = await ArrangeAsync();
        using (host)
        {
            host.ExecuteRaw($"UPDATE ArchiveDocuments SET BookedAt = 'kein Datum' WHERE Id = {first}");

            var report = await CheckAsync(host);

            Assert.False(report.Ok);
            Assert.Contains(report.Problems, p => p.Text.StartsWith("Die Belege lassen sich nicht lesen", StringComparison.Ordinal));
            Assert.False((await host.Settings.GetAsync(Ct)).LastIntegrityOk);
        }
    }

    [Fact]
    public async Task Comparing_a_seal_recalculates_the_journal_up_to_it()
    {
        var (host, _, _) = await ArrangeAsync();
        using (host)
        {
            var seal = (await host.Integrity.SealAsync(Ct))!.Value;
            await host.ArchiveAsync(ArchiveSamples.Png(), "dritte.png");

            Assert.Equal(SealCheck.Matches, await host.Integrity.VerifySealAsync(seal, Ct));
            Assert.Equal(SealCheck.Unknown, await host.Integrity.VerifySealAsync(seal with { Hash = new string('0', 64) }, Ct));
            Assert.Equal(SealCheck.Unknown, await host.Integrity.VerifySealAsync(new ArchiveSeal(99, seal.Hash), Ct));

            // Ein früherer Eintrag wird verändert, seine gespeicherte Prüfsumme bleibt stehen: Die Zeile des Siegels sieht
            // unberührt aus – nachgerechnet stimmt die Kette davor nicht mehr.
            DropGuards(host);
            host.ExecuteRaw("UPDATE ArchiveJournal SET Actor = 'niemand' WHERE Sequence = 1");

            Assert.True(await host.Integrity.MatchesAsync(seal, Ct));
            Assert.Equal(SealCheck.Tampered, await host.Integrity.VerifySealAsync(seal, Ct));
        }
    }

    [Fact]
    public async Task Guards_removed_while_the_program_was_stopped_are_restored_and_logged_at_the_next_start()
    {
        var (host, _, _) = await ArrangeAsync();
        using (host)
        {
            host.ExecuteRaw("DROP TRIGGER ArchiveDocuments_NoDelete");

            await using var db = host.CreateDb();
            var restored = await ArchiveGuards.EnsureAsync(db, Ct);

            Assert.Equal(["ArchiveDocuments_NoDelete"], restored);
            Assert.Empty(await ArchiveGuards.FindBrokenAsync(db, Ct));
        }
    }
}
