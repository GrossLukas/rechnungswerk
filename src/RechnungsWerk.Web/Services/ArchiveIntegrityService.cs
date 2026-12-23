using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;

namespace RechnungsWerk.Web.Services;

/// <param name="Text">Was nicht stimmt.</param>
/// <param name="DocumentId">Der Beleg, um den es geht.</param>
/// <param name="StrayPath">Bei einer Datei ohne Beleg ihr Ort im Archivordner – sie lässt sich von dort übernehmen.</param>
public sealed record IntegrityProblem(string Text, int? DocumentId = null, string? StrayPath = null);

/// <summary>Was ein früheres Siegel über das Protokoll von heute sagt.</summary>
public enum SealCheck
{
    /// <summary>Bis zu diesem Eintrag ist das Protokoll nachgerechnet unverändert.</summary>
    Matches,

    /// <summary>Diesen Stand gibt es im Protokoll nicht: Der Datenbestand ist älter oder ein anderer.</summary>
    Unknown,

    /// <summary>Der Eintrag steht da, aber die Kette davor lässt sich nicht mehr nachrechnen.</summary>
    Tampered,
}

/// <summary>Ergebnis einer Kontrolle des Archivs.</summary>
/// <param name="CheckedAt">Zeitpunkt in UTC.</param>
/// <param name="Documents">Zahl der geprüften Belege.</param>
/// <param name="JournalEntries">Zahl der geprüften Protokolleinträge.</param>
/// <param name="Seal">Siegel: Stand des Protokolls zum Zeitpunkt der Kontrolle.</param>
/// <param name="Problems">Die ersten Auffälligkeiten (höchstens <see cref="ArchiveIntegrityService.MaxListedProblems"/>).</param>
/// <param name="ProblemCount">Zahl aller Auffälligkeiten.</param>
public sealed record IntegrityReport(DateTime CheckedAt, int Documents, long JournalEntries, string? Seal, IReadOnlyList<IntegrityProblem> Problems,
    int ProblemCount)
{
    public bool Ok => ProblemCount == 0;

    /// <summary>Was auffällt, aber in Ordnung ist – etwa die beiseitegelegte Kopie einer Datei, die ersetzt wurde.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>Es wurde nicht neu kontrolliert: Das ist das Ergebnis der Kontrolle von eben.</summary>
    [JsonIgnore]
    public bool Reused { get; init; }

    /// <summary>Ab wann sich von Hand wieder kontrollieren lässt, wenn <see cref="Reused"/> gilt.</summary>
    [JsonIgnore]
    public DateTime? NextPossible { get; init; }
}

/// <summary>
/// Kontrolliert das Archiv: Jede Datei wird nachgerechnet, das Protokoll auf Lücken und Änderungen geprüft und beides
/// gegeneinander abgeglichen – Datei, Angaben und Frist jedes Belegs müssen zu seinem letzten Protokolleintrag passen.
/// So fällt auf, wenn jemand an der Anwendung vorbei Dateien oder die Datenbank verändert hat.
/// </summary>
public sealed class ArchiveIntegrityService(
    IDbContextFactory<AppDbContext> dbFactory,
    ArchiveLedger ledger,
    ArchiveStorage storage,
    ArchiveSettingsService settings,
    ArchiveOptions options,
    ILogger<ArchiveIntegrityService> logger)
{
    public const int MaxListedProblems = 50;

    /// <summary>Zwischen zwei Kontrollen von Hand: Jede liest das ganze Archiv und schreibt einen Eintrag ins Protokoll.</summary>
    public static readonly TimeSpan MinInterval = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Nach einer Kontrolle mit Auffälligkeiten geht die nächste schon so bald: Wer eine Datei von Hand zurückgelegt
    /// hat, will sehen, ob es geholfen hat – und das steht in keinem Protokolleintrag.
    /// </summary>
    public static readonly TimeSpan MinIntervalAfterProblems = TimeSpan.FromMinutes(1);

    // Eine Kontrolle liest alle Dateien – zwei gleichzeitig bremsen nur.
    private static readonly SemaphoreSlim Running = new(1, 1);

    /// <summary>
    /// Kontrolliert das Archiv. Von Hand geht das für Administrator und Buchhaltung. Ist seit der letzten Kontrolle im
    /// Protokoll nichts dazugekommen, kommt innerhalb von zehn Minuten deren Ergebnis zurück – als solches gekennzeichnet;
    /// hatte sie Auffälligkeiten, schon nach einer Minute nicht mehr. Die tägliche Wartung läuft immer.
    /// </summary>
    public async Task<IntegrityReport?> CheckAsync(Actor actor, CancellationToken cancellationToken = default)
    {
        var scheduled = ReferenceEquals(actor, Actor.System);
        if (!scheduled && !actor.CanWrite)
        {
            return actor.IsSignedIn ? await LastAsync(cancellationToken) : null;
        }

        await Running.WaitAsync(cancellationToken);
        try
        {
            if (!scheduled && await LastAsync(cancellationToken) is { } last && ledger.Now >= last.CheckedAt)
            {
                var wait = last.Ok ? MinInterval : MinIntervalAfterProblems;
                if (ledger.Now - last.CheckedAt < wait && !await ChangedSinceAsync(last, cancellationToken))
                {
                    return last with { Reused = true, NextPossible = last.CheckedAt + wait };
                }
            }

            var report = await RunAsync(cancellationToken);
            try
            {
                await RecordAsync(report, actor, cancellationToken);
            }
            catch (Exception ex) when (!scheduled && (IsUnreadable(ex) || ex is DbUpdateException))
            {
                // Ist die Datenbank beschädigt, nimmt sie auch das Ergebnis nicht mehr an. Gerade dann muss es auf der Seite
                // stehen. Die tägliche Wartung lässt den Fehler durch: Sie meldet selbst, dass ihre Kontrolle abbrach.
                logger.LogError(ex, "Das Ergebnis der Kontrolle ließ sich nicht festhalten");
                report = report with
                {
                    Problems = [.. report.Problems, new IntegrityProblem($"Das Ergebnis dieser Kontrolle ließ sich nicht festhalten{Cause(ex)}.")],
                    ProblemCount = report.ProblemCount + 1,
                };
            }

            return report;
        }
        finally
        {
            Running.Release();
        }
    }

    /// <summary>Letztes gespeichertes Ergebnis – für die Seite, ohne neu zu rechnen.</summary>
    public async Task<IntegrityReport?> LastAsync(CancellationToken cancellationToken = default)
    {
        var state = await settings.GetAsync(cancellationToken);
        if (state.LastIntegrityAt is null || state.LastIntegritySummary is null)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<IntegrityReport>(state.LastIntegritySummary, JournalWriter.Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Aktueller Stand des Protokolls als Siegel.</summary>
    public async Task<ArchiveSeal?> SealAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var last = await db.ArchiveJournal.AsNoTracking().OrderByDescending(e => e.Sequence).Select(e => new { e.Sequence, e.Hash })
            .FirstOrDefaultAsync(cancellationToken);
        return last is null ? null : new ArchiveSeal(last.Sequence, last.Hash);
    }

    /// <summary>Steht dieses Siegel genau so im Protokoll? Schnell – ohne die Kette davor nachzurechnen.</summary>
    public async Task<bool> MatchesAsync(ArchiveSeal seal, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var hash = await db.ArchiveJournal.AsNoTracking().Where(e => e.Sequence == seal.Sequence).Select(e => e.Hash).FirstOrDefaultAsync(cancellationToken);
        return hash is not null && string.Equals(hash, seal.Hash, StringComparison.Ordinal);
    }

    /// <summary>
    /// Rechnet das Protokoll vom ersten Eintrag bis zu dem des Siegels nach. Nur wenn jeder Eintrag an seinen Vorgänger
    /// anschließt, zu seiner Prüfsumme passt und am Ende die Prüfsumme des Siegels steht, ist es bis dorthin unverändert.
    /// </summary>
    public async Task<SealCheck> VerifySealAsync(ArchiveSeal seal, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        long expected = 1;
        var previous = JournalChain.Genesis;
        string? hashAtSeal = null;
        try
        {
            await foreach (var entry in db.ArchiveJournal.AsNoTracking().Where(e => e.Sequence <= seal.Sequence).OrderBy(e => e.Sequence)
                               .AsAsyncEnumerable().WithCancellation(cancellationToken))
            {
                var hash = JournalChain.Hash(entry.Version, entry.Sequence, entry.At, entry.Actor, entry.Action.ToString(), entry.DocumentId,
                    entry.DataHash, entry.PreviousHash);
                if (entry.Sequence != expected || entry.PreviousHash != previous || hash != entry.Hash
                    || (entry.DataJson is not null && JournalChain.DataHash(entry.DataJson) != entry.DataHash))
                {
                    return SealCheck.Tampered;
                }

                previous = entry.Hash;
                expected = entry.Sequence + 1;
                hashAtSeal = entry.Sequence == seal.Sequence ? entry.Hash : null;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or InvalidCastException)
        {
            return SealCheck.Tampered;
        }

        return string.Equals(hashAtSeal, seal.Hash, StringComparison.Ordinal) ? SealCheck.Matches : SealCheck.Unknown;
    }

    /// <summary>
    /// Ist seit dieser Kontrolle etwas ins Protokoll gekommen? Ihr eigener Eintrag zählt nicht. Dann lohnt eine neue
    /// Kontrolle sofort – etwa nachdem eine fehlende Datei wieder eingesetzt wurde.
    /// </summary>
    private async Task<bool> ChangedSinceAsync(IntegrityReport last, CancellationToken cancellationToken)
    {
        var checkedUpTo = last.Seal is not null && ArchiveSeal.TryParse(last.Seal, out var seal) ? seal.Sequence : 0;
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var newest = await db.ArchiveJournal.AsNoTracking().MaxAsync(e => (long?)e.Sequence, cancellationToken) ?? 0;
        return newest > checkedUpTo + 1;
    }

    /// <summary>
    /// Was beim Lesen schiefgehen kann, ohne dass es ein Fehler dieses Programms wäre: ein Wert, den es nie geschrieben hat,
    /// eine beschädigte Datenbank, eine Platte, die nicht mehr liest. Die Kontrolle endet dann nicht stumm, sondern meldet
    /// es – dafür gibt es sie.
    /// </summary>
    private static bool IsUnreadable(Exception ex) =>
        ex is InvalidOperationException or FormatException or InvalidCastException or OverflowException or SqliteException or IOException or UnauthorizedAccessException;

    private static string Cause(Exception ex) => (ex as SqliteException ?? ex.InnerException as SqliteException) switch
    {
        // SQLITE_CORRUPT und SQLITE_NOTADB
        { SqliteErrorCode: 11 or 26 } => " – die Datenbank ist beschädigt",
        { } error => $" – die Datenbank meldet: {error.Message}",
        _ => ex is IOException or UnauthorizedAccessException ? $" – {ex.Message.TrimEnd('.')}" : "",
    };

    private async Task<IntegrityReport> RunAsync(CancellationToken cancellationToken)
    {
        var problems = new List<IntegrityProblem>();
        var notes = new List<string>();
        var problemCount = 0;
        void Add(string text, int? documentId = null, string? strayPath = null)
        {
            problemCount++;
            if (problems.Count < MaxListedProblems)
            {
                problems.Add(new IntegrityProblem(text, documentId, strayPath));
            }
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);

        Limits limits;
        try
        {
            foreach (var guard in await ArchiveGuards.FindBrokenAsync(db, cancellationToken))
            {
                Add($"Die Sperre „{guard}“ der Datenbank fehlt oder wurde verändert.");
            }

            // Stand zu Beginn: Was während der Kontrolle dazukommt, prüft die nächste. Beleg und Protokolleintrag entstehen
            // in derselben Transaktion – bis zu diesen beiden Nummern gehören sie also zusammen.
            limits = await db.Database.SqlQuery<Limits>(
                    $"SELECT (SELECT COALESCE(MAX(Id), 0) FROM ArchiveDocuments) AS MaxDocumentId, (SELECT COALESCE(MAX(Sequence), 0) FROM ArchiveJournal) AS MaxSequence")
                .SingleAsync(cancellationToken);
        }
        catch (Exception ex) when (IsUnreadable(ex))
        {
            // Ohne diese beiden Zahlen gibt es nichts zu vergleichen.
            logger.LogError(ex, "Die Datenbank des Archivs lässt sich nicht lesen");
            Add($"Das Archiv ließ sich nicht kontrollieren{Cause(ex)}.");
            return new IntegrityReport(ledger.Now, 0, 0, null, problems, problemCount);
        }

        // ----- Protokoll: lückenlos, verkettet, unverändert, Zeiten vorwärts -----
        var archivedInJournal = new Dictionary<int, string?>();
        var stateInJournal = new Dictionary<int, string?>();
        var disposedInJournal = new HashSet<int>();
        var restoredInJournal = new HashSet<int>();
        var lossesInJournal = new Dictionary<int, (DateTime At, string Actor)>();
        var withoutDetails = new List<(long Sequence, int? DocumentId, ArchiveAction Action)>();
        long expected = 1;
        long entries = 0;
        var previous = JournalChain.Genesis;
        DateTime? previousAt = null;
        string? lastHash = null;
        long lastSequence = 0;
        try
        {
            await foreach (var entry in db.ArchiveJournal.AsNoTracking().Where(e => e.Sequence <= limits.MaxSequence).OrderBy(e => e.Sequence)
                               .AsAsyncEnumerable().WithCancellation(cancellationToken))
            {
                entries++;
                if (entry.Sequence != expected)
                {
                    Add($"Im Protokoll fehlen Einträge: Auf Nr. {expected - 1} folgt Nr. {entry.Sequence}.");
                }

                if (entry.PreviousHash != previous)
                {
                    Add($"Protokolleintrag {entry.Sequence} schließt nicht an seinen Vorgänger an.");
                }

                var hash = JournalChain.Hash(entry.Version, entry.Sequence, entry.At, entry.Actor, entry.Action.ToString(), entry.DocumentId,
                    entry.DataHash, entry.PreviousHash);
                if (hash != entry.Hash)
                {
                    Add($"Protokolleintrag {entry.Sequence} wurde verändert.");
                }
                else if (entry.DataJson is not null && JournalChain.DataHash(entry.DataJson) != entry.DataHash)
                {
                    Add($"Die Einzelheiten von Protokolleintrag {entry.Sequence} wurden verändert.");
                }

                if (entry.DataJson is null)
                {
                    // Erlaubt nur bei den früheren Einträgen eines gelöschten Belegs – das zeigt sich erst an den Belegen.
                    withoutDetails.Add((entry.Sequence, entry.DocumentId, entry.Action));
                }

                // Rückwärts laufende Zeiten gibt es nur nach einer ausdrücklichen Bestätigung des Datums.
                if (previousAt is { } before && entry.At < before - options.BackwardTolerance && entry.Action != ArchiveAction.ClockConfirmed)
                {
                    Add($"Protokolleintrag {entry.Sequence} liegt zeitlich vor seinem Vorgänger – die Uhr des Rechners wurde zurückgestellt.");
                }

                if (entry.DocumentId is { } documentId)
                {
                    if (entry.Action == ArchiveAction.DocumentArchived)
                    {
                        archivedInJournal[documentId] = ArchiveService.ReadText(entry.DataJson, "sha256");
                    }
                    else if (entry.Action == ArchiveAction.Disposed)
                    {
                        disposedInJournal.Add(documentId);
                    }
                    else if (entry.Action == ArchiveAction.FileRestored)
                    {
                        restoredInJournal.Add(documentId);
                        lossesInJournal.Remove(documentId);
                    }
                    else if (entry.Action == ArchiveAction.LossConfirmed)
                    {
                        lossesInJournal[documentId] = (entry.At, entry.Actor);
                    }

                    // Der jüngste Eintrag mit Einzelheiten trägt den Stand, den die Zeile heute haben muss.
                    if (ArchiveService.ReadState(entry.DataJson) is { } state)
                    {
                        stateInJournal[documentId] = state;
                    }
                }

                previous = entry.Hash;
                previousAt = entry.At;
                expected = entry.Sequence + 1;
                lastHash = entry.Hash;
                lastSequence = entry.Sequence;
            }
        }
        catch (Exception ex) when (IsUnreadable(ex))
        {
            // Z. B. ein Aktionsname, den dieses Programm nie geschrieben hat, oder eine beschädigte Seite der Datenbank.
            logger.LogError(ex, "Das Protokoll des Archivs lässt sich nicht vollständig lesen");
            Add($"Das Protokoll lässt sich ab Eintrag {expected} nicht lesen{Cause(ex)}.");
        }

        // ----- Belege: Datei da und unverändert; Zeile so, wie das Protokoll sie zuletzt gesehen hat -----
        var documents = 0;
        var seen = new HashSet<int>();
        var disposedRows = new HashSet<int>();
        var referenced = new Dictionary<string, int>(StringComparer.Ordinal);
        var leftovers = new HashSet<string>(StringComparer.Ordinal);
        var suspects = new List<(ArchiveDocument Document, string Text)>();
        var documentsReadable = true;
        try
        {
            await foreach (var document in db.ArchiveDocuments.AsNoTracking().Where(d => d.Id <= limits.MaxDocumentId).OrderBy(d => d.Id)
                               .AsAsyncEnumerable().WithCancellation(cancellationToken))
            {
                seen.Add(document.Id);
                var hasState = stateInJournal.TryGetValue(document.Id, out var journalState);
                if (document.IsDisposed)
                {
                    disposedRows.Add(document.Id);
                    leftovers.Add(document.StoragePath);
                    // Als Verdacht: Wurde der Beleg gerade eben ordnungsgemäß gelöscht, steht sein Eintrag hinter dem Stand
                    // vom Beginn dieser Kontrolle.
                    if (!disposedInJournal.Contains(document.Id))
                    {
                        suspects.Add((document, $"Beleg {document.Id} gilt als gelöscht, im Protokoll steht davon nichts."));
                    }
                    else if (hasState && journalState != ArchiveDocumentState.Hash(document))
                    {
                        suspects.Add((document, $"Der Löschvermerk von Beleg {document.Id} wurde ohne Protokolleintrag geändert."));
                    }

                    continue;
                }

                documents++;
                referenced[document.StoragePath] = document.Id;
                if (!archivedInJournal.TryGetValue(document.Id, out var journalSha))
                {
                    Add($"Zu Beleg {document.Id} fehlt der Protokolleintrag über das Archivieren.", document.Id);
                }
                else if (journalSha != document.Sha256)
                {
                    Add($"Die Prüfsumme von Beleg {document.Id} weicht vom Protokoll ab.", document.Id);
                }
                else if (!hasState || journalState != ArchiveDocumentState.Hash(document))
                {
                    // Angaben, Frist, „gebucht“, „irrtümlich“: alles, was an diesem Programm vorbei geändert wurde.
                    suspects.Add((document, $"Die Angaben von Beleg {document.Id} wurden ohne Protokolleintrag geändert."));
                }

                string? fileProblem = null;
                try
                {
                    if (!storage.Exists(document.StoragePath))
                    {
                        fileProblem = "fehlt";
                    }
                    else if (storage.Length(document.StoragePath) != document.Size
                             || await storage.HashAsync(document.StoragePath, cancellationToken) != document.Sha256)
                    {
                        fileProblem = "wurde verändert";
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    fileProblem = "lässt sich nicht lesen";
                }

                if (fileProblem is not null && lossesInJournal.TryGetValue(document.Id, out var loss))
                {
                    // Bekannt und bestätigt: Es bleibt stehen, ist aber kein Fund mehr, der jeden Tag Alarm schlägt.
                    notes.Add($"Beleg {document.Id}: Die Datei ist verloren – bestätigt am {Display.Timestamp(loss.At)} von {loss.Actor}.");
                }
                else if (fileProblem is not null)
                {
                    suspects.Add((document, $"Die Datei von Beleg {document.Id} {fileProblem}."));
                }
            }
        }
        catch (Exception ex) when (IsUnreadable(ex))
        {
            // Etwa ein Datum, das keines ist, oder eine beschädigte Seite der Datenbank: Bräche die Kontrolle ab, liefe sie
            // alle paar Minuten wieder in denselben Fehler, und niemand erführe davon.
            logger.LogError(ex, "Die Belege des Archivs lassen sich nicht vollständig lesen");
            documentsReadable = false;
            var where = seen.Count == 0 ? "" : $" nach Beleg {seen.Max()}";
            var cause = Cause(ex);
            Add($"Die Belege lassen sich{where} nicht lesen{(cause.Length > 0 ? cause : " – ein Eintrag der Datenbank wurde an RechnungsWerk vorbei verändert")}.");
        }

        if (documentsReadable)
        {
            foreach (var missing in archivedInJournal.Keys.Where(id => !seen.Contains(id)).Order())
            {
                Add($"Beleg {missing} steht im Protokoll, fehlt aber in der Datenbank.", missing);
            }
        }

        // Einzelheiten dürfen nur bei den früheren Einträgen eines gelöschten Belegs fehlen. Überall sonst hat sie
        // jemand entfernt – etwa um eine spätere Änderung zu verbergen.
        foreach (var (sequence, documentId, action) in withoutDetails)
        {
            if (documentId is not { } id || action == ArchiveAction.Disposed || (documentsReadable && !disposedRows.Contains(id)))
            {
                Add($"Die Einzelheiten von Protokolleintrag {sequence} wurden entfernt.", documentId);
            }
        }

        // Ein Beleg kann sich während der Kontrolle ordnungsgemäß geändert haben (Angaben gespeichert, nach Fristende
        // gelöscht). Dann ist sein Protokoll inzwischen weiter als der Stand vom Beginn – kein Fund.
        foreach (var (document, text) in suspects)
        {
            bool movedOn;
            try
            {
                movedOn = await db.ArchiveJournal.AsNoTracking().AnyAsync(e => e.DocumentId == document.Id && e.Sequence > limits.MaxSequence, cancellationToken);
            }
            catch (Exception ex) when (IsUnreadable(ex))
            {
                // Dass sich das Protokoll nicht lesen lässt, steht schon da – der Verdacht bleibt dann ein Fund.
                movedOn = false;
            }

            if (!movedOn)
            {
                Add(text, document.Id);
            }
        }

        try
        {
            await CheckStraysAsync();
            if (await ledger.ClockProblemAsync(cancellationToken) is { } clock)
            {
                Add(clock);
            }
        }
        catch (Exception ex) when (IsUnreadable(ex))
        {
            logger.LogError(ex, "Der Archivordner lässt sich nicht vollständig mit den Belegen vergleichen");
            Add($"Der Archivordner lässt sich nicht vollständig mit den Belegen vergleichen{Cause(ex)}.");
        }

        var seal = lastHash is null ? null : new ArchiveSeal(lastSequence, lastHash).ToString();
        return new IntegrityReport(ledger.Now, documents, entries, seal, problems, problemCount) { Notes = notes.Take(MaxListedProblems).ToList() };

        // Dateien im Archivordner, die zu keinem Beleg gehören.
        async Task CheckStraysAsync()
        {
            var strays = storage.EnumerateFiles().Where(file => !referenced.ContainsKey(file) && !leftovers.Contains(file)).ToList();
            if (strays.Count == 0)
            {
                return;
            }

            // Durch das Tor des Archivs: Dann ist kein Ablegen unterwegs, dessen Datei schon liegt, aber noch nicht eingetragen ist.
            var known = await ledger.RunAsync(async (inner, _) =>
            {
                // In Blöcken, weil SQLite je Abfrage nur eine begrenzte Zahl von Werten annimmt.
                var found = new HashSet<string>(StringComparer.Ordinal);
                foreach (var block in strays.Chunk(500))
                {
                    found.UnionWith(await inner.ArchiveDocuments.AsNoTracking().Where(d => block.Contains(d.StoragePath)).Select(d => d.StoragePath)
                        .ToListAsync(cancellationToken));
                }

                return found;
            }, cancellationToken);
            foreach (var stray in strays.Where(file => !known.Contains(file)).Order(StringComparer.Ordinal))
            {
                if (ArchiveStorage.DamagedOriginal(stray) is { } original && referenced.TryGetValue(original, out var owner) && restoredInJournal.Contains(owner))
                {
                    // Die beschädigte Fassung einer Datei, die inzwischen ersetzt ist – der Vorgang steht bei ihrem Beleg im
                    // Protokoll. Sie bleibt als Beleg dessen liegen, was war, und ist keine Auffälligkeit mehr. Eine
                    // beiseitegelegte Datei ohne solchen Eintrag bleibt eine.
                    notes.Add($"Beiseitegelegte beschädigte Datei von Beleg {owner}: {stray}");
                }
                else
                {
                    Add($"Datei ohne Beleg: {stray}", strayPath: stray);
                }
            }
        }
    }

    private async Task RecordAsync(IntegrityReport report, Actor actor, CancellationToken cancellationToken)
    {
        if (!report.Ok)
        {
            logger.LogError("Kontrolle des Archivs: {Count} Auffälligkeiten, zuerst: {First}", report.ProblemCount, report.Problems.FirstOrDefault()?.Text);
        }

        // Steht die Uhr falsch, nimmt das Protokoll keinen Eintrag an – das Ergebnis gilt trotzdem und wird gezeigt.
        if (await ledger.ClockProblemAsync(cancellationToken) is null)
        {
            await ledger.AppendAsync(actor, ArchiveAction.IntegrityChecked, new
            {
                ok = report.Ok,
                documents = report.Documents,
                entries = report.JournalEntries,
                problems = report.ProblemCount,
                first = report.Problems.Take(5).Select(p => p.Text).ToArray(),
            }, cancellationToken);
        }

        await settings.UpdateStateAsync(state =>
        {
            state.LastIntegrityAt = report.CheckedAt;
            state.LastIntegrityOk = report.Ok;
            // Für die Seite reichen die ersten Auffälligkeiten; das Feld ist begrenzt.
            var stored = JsonSerializer.Serialize(report with { Problems = report.Problems.Take(8).ToList(), Notes = report.Notes.Take(4).ToList() }, JournalWriter.Json);
            state.LastIntegritySummary = stored.Length <= 2000
                ? stored
                : JsonSerializer.Serialize(report with { Problems = [], Notes = [] }, JournalWriter.Json);
        }, cancellationToken);
    }

    private sealed class Limits
    {
        public int MaxDocumentId { get; set; }
        public long MaxSequence { get; set; }
    }
}
