using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Core.Formatting;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;

namespace RechnungsWerk.Web.Services;

/// <summary>Auswahl für einen Export. Der Zeitraum gilt für das Rechnungsdatum; ohne Datum zählt der Tag des Archivierens.</summary>
public sealed record ExportRequest(DateOnly? From = null, DateOnly? To = null, ArchiveDirection? Direction = null);

/// <summary>Fertige ZIP-Datei im Zwischenordner; wer sie ausliefert, löscht sie danach.</summary>
public sealed record ExportFile(string Path, string DownloadName, int Documents)
{
    /// <summary>Belege, die nur in der Liste stehen, weil ihre Datei fehlt oder verändert ist.</summary>
    public IReadOnlyList<int> Missing { get; init; } = [];
}

/// <summary>
/// Bei diesen Belegen fehlt die Datei oder sie ist verändert, und niemand hat das bisher bestätigt. Einen Export mit
/// Lücken gibt es nur auf ausdrücklichen Wunsch.
/// </summary>
public sealed class ExportIncompleteException(IReadOnlyList<int> documents) : ArchiveIntegrityException(Describe(documents))
{
    public IReadOnlyList<int> Documents { get; } = documents;

    private static string Describe(IReadOnlyList<int> documents) => documents.Count == 1
        ? $"Die Datei von Beleg {documents[0]} fehlt oder wurde verändert."
        : $"Bei {documents.Count} Belegen fehlt die Datei oder sie wurde verändert: {string.Join(", ", documents.Take(20))}{(documents.Count > 20 ? " …" : "")}";
}

/// <summary>
/// Merkt sich fertige Exporte, bis sie abgeholt sind. Die Seite erstellt den Export und bekommt eine Kennung; nur das
/// Konto, das ihn erstellt hat, kann ihn damit genau einmal herunterladen.
/// </summary>
public sealed class ExportTickets
{
    private readonly Lock gate = new();
    private readonly Dictionary<Guid, (ExportFile File, string Owner, DateTime CreatedAt)> tickets = [];

    /// <summary>
    /// Merkt einen fertigen Export vor. Je Konto liegt immer nur einer bereit: Ein älterer, noch nicht abgeholter verfällt,
    /// und seine Datei verschwindet sofort – sonst füllte wiederholtes Exportieren den Datenträger, bis nichts mehr
    /// archiviert werden kann.
    /// </summary>
    public Guid Add(ExportFile file, string owner, DateTime createdAtUtc)
    {
        var id = Guid.NewGuid();
        List<string> replaced;
        lock (gate)
        {
            var earlier = tickets.Where(t => string.Equals(t.Value.Owner, owner, StringComparison.Ordinal)).ToList();
            replaced = earlier.Select(t => t.Value.File.Path).ToList();
            foreach (var old in earlier)
            {
                tickets.Remove(old.Key);
            }

            tickets[id] = (file, owner, createdAtUtc);
        }

        replaced.ForEach(Delete);
        return id;
    }

    /// <summary>Verwirft einen bereitliegenden Export samt Datei – wenn die Auswahl sich ändert oder die Seite geschlossen wird.</summary>
    public void Discard(Guid id, string owner)
    {
        if (Take(id, owner) is { } file)
        {
            Delete(file.Path);
        }
    }

    private static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Die Wartung räumt liegen gebliebene Dateien nach einer Stunde weg.
        }
    }

    /// <summary>Gibt den Export heraus und vergisst ihn – ein zweiter Abruf findet nichts mehr.</summary>
    public ExportFile? Take(Guid id, string owner)
    {
        lock (gate)
        {
            if (tickets.TryGetValue(id, out var ticket) && string.Equals(ticket.Owner, owner, StringComparison.Ordinal))
            {
                tickets.Remove(id);
                return ticket.File;
            }

            return null;
        }
    }

    /// <summary>Vergisst Exporte, die niemand abgeholt hat; ihre Dateien räumt die Wartung weg.</summary>
    public void Forget(DateTime olderThanUtc)
    {
        lock (gate)
        {
            foreach (var id in tickets.Where(t => t.Value.CreatedAt < olderThanUtc).Select(t => t.Key).ToList())
            {
                tickets.Remove(id);
            }
        }
    }
}

/// <summary>Tabellenzeilen, wie sie Export und Sicherung schreiben.</summary>
internal static class ArchiveCsv
{
    public static readonly UTF8Encoding Encoding = new(encoderShouldEmitUTF8Identifier: true);

    /// <summary>Steht statt des Orts der Datei, wenn sie nicht dabei ist.</summary>
    public const string FileMissing = "fehlt";

    public static string DocumentHeader => Csv.Line("Nr.", "Richtung", "Art", "Lieferant/Kunde", "Rechnungsnummer", "Rechnungsdatum", "Betrag", "Währung",
        "Format", "Dateiname", "Datei", "Größe (Byte)", "SHA-256", "Archiviert am", "Archiviert von", "Quelle", "Aufbewahrung bis", "Gebucht am",
        "Irrtümlich archiviert", "Notiz");

    public static string DocumentRow(ArchiveDocument document, string file) => Csv.Line(
        Csv.Number(document.Id),
        document.Direction.Label(),
        document.DocumentType.Label(),
        Csv.Text(document.Partner),
        Csv.Text(document.InvoiceNumber),
        Csv.Date(document.InvoiceDate),
        Csv.Number(document.GrossAmount),
        Csv.Text(document.Currency),
        Csv.Text(document.FormatLabel ?? document.Kind.Label()),
        Csv.Text(document.OriginalFileName),
        Csv.Text(file),
        Csv.Number(document.Size),
        document.Sha256,
        Csv.Timestamp(document.ArchivedAt),
        Csv.Text(document.ArchivedBy),
        SourceLabel(document.Source),
        Csv.Date(document.RetainUntil),
        Csv.Timestamp(document.BookedAt),
        document.IsVoided ? Csv.Text(document.VoidReason ?? "ja") : "",
        Csv.Text(document.Note));

    public static string JournalHeader => Csv.Line("Nr.", "Zeit", "Wer", "Vorgang", "Beleg", "Einzelheiten", "Prüfsumme", "Vorgänger");

    /// <param name="entry">Der Eintrag.</param>
    /// <param name="withAdministrativeDetails">Falsch für Konten, die Ordner, Adressen und Konten der Verwaltung nicht sehen sollen.</param>
    public static string JournalRow(ArchiveJournalEntry entry, bool withAdministrativeDetails = true) => Csv.Line(
        Csv.Number(entry.Sequence),
        Csv.Timestamp(entry.At),
        Csv.Text(entry.Actor),
        JournalText.Title(entry.Action),
        entry.DocumentId is { } id ? Csv.Number(id) : "",
        Csv.Text(withAdministrativeDetails || !JournalText.IsAdministrative(entry.Action) ? JournalText.Details(entry) : ""),
        entry.Hash,
        entry.PreviousHash);

    public static string SourceLabel(ArchiveSource source) => source switch
    {
        ArchiveSource.Folder => "Eingangsordner",
        ArchiveSource.Dispatch => "Versand",
        ArchiveSource.Import => "Bestand",
        _ => "Hochgeladen",
    };
}

/// <summary>
/// Stellt Belege als ZIP zusammen – für die eigene Ablage, die Steuerberatung oder eine Prüfung. Die Dateien stehen im
/// Originalformat darin und lassen sich ohne RechnungsWerk öffnen und nachrechnen.
/// </summary>
public sealed class ArchiveExportService(
    IDbContextFactory<AppDbContext> dbFactory,
    ArchiveLedger ledger,
    ArchiveStorage storage,
    ArchiveIntegrityService integrity,
    DataPaths paths,
    TimeProvider time,
    ILogger<ArchiveExportService> logger)
{
    // Ein Export zur Zeit: Jeder ist eine vollständige Kopie der gewählten Belege auf demselben Datenträger.
    private static readonly SemaphoreSlim Running = new(1, 1);

    /// <param name="request">Welche Belege.</param>
    /// <param name="actor">Wer exportiert.</param>
    /// <param name="cancellationToken">Bricht ab.</param>
    /// <param name="withoutMissingFiles">Auf ausdrücklichen Wunsch auch dann, wenn Dateien fehlen: Die Belege stehen in der Liste,
    /// und die Anleitung nennt jeden. Ist ein Verlust bestätigt, gilt das für diesen Beleg ohnehin.</param>
    /// <exception cref="ExportIncompleteException">wenn Dateien fehlen oder verändert sind – dann entsteht kein Export.</exception>
    /// <exception cref="IOException">wenn der Platz auf dem Datenträger nicht reicht.</exception>
    public async Task<ExportFile> CreateAsync(ExportRequest request, Actor actor, CancellationToken cancellationToken = default,
        bool withoutMissingFiles = false)
    {
        if (!actor.IsSignedIn)
        {
            throw new ArchiveIntegrityException(ArchiveService.NotAllowed);
        }

        await Running.WaitAsync(cancellationToken);
        try
        {
            RemoveStaleFiles();
            return await CreateCoreAsync(request, actor, withoutMissingFiles, cancellationToken);
        }
        finally
        {
            Running.Release();
        }
    }

    private async Task<ExportFile> CreateCoreAsync(ExportRequest request, Actor actor, bool withoutMissingFiles, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(paths.Temp);
        var path = Path.Combine(paths.Temp, $"export-{Guid.NewGuid():N}.zip");
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            var documents = await Select(db.ArchiveDocuments.AsNoTracking(), request).OrderBy(d => d.Id).ToListAsync(cancellationToken);
            if (paths.FreeBytes() is { } free && free < DataPaths.ReserveBytes + documents.Sum(d => d.Size))
            {
                throw new IOException("Für den Export ist auf dem Datenträger zu wenig Platz.");
            }

            // In Blöcken: SQLite nimmt je Abfrage nur eine begrenzte Zahl von Werten an – bei einem Export über alle Jahre
            // kämen sonst zehntausende Belegnummern auf einmal.
            var entries = new List<ArchiveJournalEntry>();
            foreach (var ids in documents.Select(d => (int?)d.Id).Chunk(500))
            {
                entries.AddRange(await db.ArchiveJournal.AsNoTracking().Where(e => ids.Contains(e.DocumentId)).ToListAsync(cancellationToken));
            }

            entries.Sort((a, b) => a.Sequence.CompareTo(b.Sequence));
            var losses = await ArchiveLosses.LoadAsync(db, cancellationToken: cancellationToken);
            var missing = new List<ArchiveDocument>();
            var refused = new List<int>();
            var seal = await integrity.SealAsync(cancellationToken);
            var createdAt = ledger.Now;

            await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
            {
                var list = new StringBuilder().Append(ArchiveCsv.DocumentHeader).Append("\r\n");
                var sums = new StringBuilder();
                foreach (var document in documents)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var tolerated = withoutMissingFiles || losses.ContainsKey(document.Id);
                    if (refused.Count > 0 || tolerated)
                    {
                        // Vorher nachgerechnet: Aus dem Archiv lässt sich eine Datei nicht wieder herausnehmen. Steht schon
                        // fest, dass es keinen Export gibt, geht es nur noch darum, alle betroffenen Belege zu nennen.
                        if (!await IsIntactAsync(document, cancellationToken))
                        {
                            if (tolerated)
                            {
                                missing.Add(document);
                                list.Append(ArchiveCsv.DocumentRow(document, ArchiveCsv.FileMissing)).Append("\r\n");
                            }
                            else
                            {
                                refused.Add(document.Id);
                            }

                            continue;
                        }

                        if (refused.Count > 0)
                        {
                            continue;
                        }
                    }

                    var name = EntryName(document);
                    if (await AddFileAsync(zip, name, document, cancellationToken) != document.Sha256)
                    {
                        logger.LogError("Export: Datei von Beleg {DocumentId} fehlt oder stimmt nicht mit ihrer Prüfsumme überein", document.Id);
                        refused.Add(document.Id);
                        continue;
                    }

                    list.Append(ArchiveCsv.DocumentRow(document, name)).Append("\r\n");
                    sums.Append(document.Sha256).Append(" *").Append(name).Append('\n');
                }

                if (refused.Count > 0)
                {
                    throw new ExportIncompleteException(refused);
                }

                var journal = new StringBuilder().Append(ArchiveCsv.JournalHeader).Append("\r\n");
                foreach (var entry in entries)
                {
                    journal.Append(ArchiveCsv.JournalRow(entry)).Append("\r\n");
                }

                AddText(zip, "Belegliste.csv", list.ToString(), ArchiveCsv.Encoding, createdAt);
                AddText(zip, "Protokoll.csv", journal.ToString(), ArchiveCsv.Encoding, createdAt);
                AddText(zip, "SHA256SUMS", sums.ToString(), new UTF8Encoding(false), createdAt);
                AddText(zip, "LIESMICH.txt", ReadMe(request, documents.Count, actor, createdAt, seal, missing, losses), ArchiveCsv.Encoding, createdAt);
            }

            if (await ledger.ClockProblemAsync(cancellationToken) is null)
            {
                await ledger.AppendAsync(actor, ArchiveAction.Exported,
                    new
                    {
                        from = ArchiveService.Iso(request.From),
                        to = ArchiveService.Iso(request.To),
                        direction = request.Direction?.ToString(),
                        documents = documents.Count,
                        missing = missing.Count > 0 ? missing.Count : (int?)null,
                    },
                    cancellationToken);
            }

            return new ExportFile(path, DownloadName(request, createdAt), documents.Count) { Missing = missing.Select(d => d.Id).ToList() };
        }
        catch
        {
            TryDelete(path);
            throw;
        }
    }

    public async Task<int> CountAsync(ExportRequest request, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await Select(db.ArchiveDocuments.AsNoTracking(), request).CountAsync(cancellationToken);
    }

    /// <summary>Liegen gebliebene Exporte (nicht abgeholt, Download abgebrochen) nach einer Stunde entfernen.</summary>
    public int RemoveStaleFiles()
    {
        if (!Directory.Exists(paths.Temp))
        {
            return 0;
        }

        var removed = 0;
        foreach (var file in Directory.EnumerateFiles(paths.Temp))
        {
            if (time.GetUtcNow().UtcDateTime - File.GetLastWriteTimeUtc(file) > StaleAfter && TryDelete(file))
            {
                removed++;
            }
        }

        return removed;
    }

    public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(1);

    internal static IQueryable<ArchiveDocument> Select(IQueryable<ArchiveDocument> documents, ExportRequest request)
    {
        documents = documents.Where(d => d.DisposedAt == null);
        if (request.Direction is { } direction)
        {
            documents = documents.Where(d => d.Direction == direction);
        }

        return ArchivePeriods.Between(documents, request.From, request.To);
    }

    /// <summary>
    /// „Belege/2026/000123_Rechnung.pdf“ – die Belegnummer macht den Namen eindeutig. Als irrtümlich Markiertes liegt in
    /// einem eigenen Ordner, damit niemand es mit den gültigen Belegen weiterverarbeitet.
    /// </summary>
    internal static string EntryName(ArchiveDocument document)
    {
        var folder = document.IsVoided ? VoidedFolder : "Belege";
        // Der Name kommt aus der Datenbank – noch einmal bereinigt, damit er als Eintrag im ZIP nie aus dem Ordner führt.
        return $"{folder}/{document.FiledUnder.Year:0000}/{document.Id:000000}_{ArchiveFileNames.Clean(document.OriginalFileName, document.Kind)}";
    }

    public const string VoidedFolder = "Irrtümlich archiviert";

    /// <summary>Der Zeitraum steht im Namen – zwei Exporte vom selben Tag heißen sonst gleich.</summary>
    internal static string DownloadName(ExportRequest request, DateTime createdAtUtc)
    {
        static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var period = (request.From, request.To) switch
        {
            (null, null) => "alle",
            ({ } from, null) => $"ab-{Day(from)}",
            (null, { } to) => $"bis-{Day(to)}",
            ({ } from, { } to) when from.Day == 1 && to == new DateOnly(from.Year, 12, 31) && from.Month == 1 => $"{from.Year:0000}",
            ({ } from, { } to) when from.Day == 1 && to == from.AddMonths(1).AddDays(-1) => $"{from.Year:0000}-{from.Month:00}",
            ({ } from, { } to) when from.Day == 1 && from.Month % 3 == 1 && to == from.AddMonths(3).AddDays(-1) => $"{from.Year:0000}-Q{(from.Month + 2) / 3}",
            ({ } from, { } to) => $"{Day(from)}_{Day(to)}",
        };
        var direction = request.Direction switch
        {
            ArchiveDirection.Incoming => "-Eingang",
            ArchiveDirection.Outgoing => "-Ausgang",
            _ => "",
        };
        return $"RechnungsWerk-Belege-{period}{direction}.zip";
    }

    private async Task<bool> IsIntactAsync(ArchiveDocument document, CancellationToken cancellationToken)
    {
        try
        {
            return storage.Exists(document.StoragePath) && await storage.HashAsync(document.StoragePath, cancellationToken) == document.Sha256;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            logger.LogWarning(ex, "Export: Datei von Beleg {DocumentId} lässt sich nicht lesen", document.Id);
            return false;
        }
    }

    /// <summary>Legt die Datei in das ZIP und gibt ihre Prüfsumme zurück – <c>null</c>, wenn sie sich nicht öffnen lässt.</summary>
    private async Task<string?> AddFileAsync(ZipArchive zip, string name, ArchiveDocument document, CancellationToken cancellationToken)
    {
        FileStream source;
        try
        {
            source = storage.OpenRead(document.StoragePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            logger.LogWarning(ex, "Export: Datei von Beleg {DocumentId} lässt sich nicht öffnen", document.Id);
            return null;
        }

        await using (source)
        {
            // PDF und Bilder sind schon gepackt; schnelles Packen spart Zeit und kostet kaum Platz.
            var entry = zip.CreateEntry(name, CompressionLevel.Fastest);
            entry.LastWriteTime = new DateTimeOffset(DateTime.SpecifyKind(document.ArchivedAt, DateTimeKind.Utc));
            await using var target = entry.Open();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            while (true)
            {
                int read;
                try
                {
                    read = await source.ReadAsync(buffer, cancellationToken);
                }
                catch (IOException ex)
                {
                    // Ein Lesefehler liegt an dieser Datei, nicht am Platz für den Export.
                    logger.LogWarning(ex, "Export: Datei von Beleg {DocumentId} lässt sich nicht lesen", document.Id);
                    return null;
                }

                if (read == 0)
                {
                    break;
                }

                hash.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }

            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }
    }

    private static void AddText(ZipArchive zip, string name, string text, Encoding encoding, DateTime createdAt)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        entry.LastWriteTime = new DateTimeOffset(DateTime.SpecifyKind(createdAt, DateTimeKind.Utc));
        using var stream = entry.Open();
        var preamble = encoding.GetPreamble();
        stream.Write(preamble, 0, preamble.Length);
        var bytes = encoding.GetBytes(text);
        stream.Write(bytes, 0, bytes.Length);
    }

    private static string ReadMe(ExportRequest request, int count, Actor actor, DateTime createdAt, ArchiveSeal? seal,
        IReadOnlyList<ArchiveDocument> missing, IReadOnlyDictionary<int, ConfirmedLoss> losses)
    {
        var period = (request.From, request.To) switch
        {
            (null, null) => "alle Belege",
            ({ } from, null) => $"Belege ab {GermanFormat.Date(from)}",
            (null, { } to) => $"Belege bis {GermanFormat.Date(to)}",
            ({ } from, { } to) => $"Belege vom {GermanFormat.Date(from)} bis {GermanFormat.Date(to)}",
        };
        var direction = request.Direction is { } only ? $" (nur {only.Label()})" : "";
        var text = new StringBuilder();
        text.Append("Export aus RechnungsWerk\r\n");
        text.Append("========================\r\n\r\n");
        text.Append($"Erstellt:  {Display.Timestamp(createdAt)} von {actor.Name}\r\n");
        text.Append($"Auswahl:   {period}{direction}\r\n");
        text.Append($"Belege:    {count}\r\n");
        if (seal is { } current)
        {
            text.Append($"Siegel:    {current}\r\n");
        }

        if (missing.Count > 0)
        {
            text.Append("\r\nNicht enthalten\r\n---------------\r\n");
            text.Append("Bei diesen Belegen fehlt die Datei im Archiv, oder sie stimmt nicht mehr mit ihrer Prüfsumme überein.\r\n");
            text.Append($"Sie stehen in der Belegliste.csv mit dem Vermerk „{ArchiveCsv.FileMissing}“.\r\n");
            foreach (var document in missing)
            {
                var facts = string.Join(", ", new[] { document.Partner, document.InvoiceNumber, document.InvoiceDate is { } date ? GermanFormat.Date(date) : null }
                    .Where(f => !string.IsNullOrWhiteSpace(f)));
                var confirmed = losses.TryGetValue(document.Id, out var loss)
                    ? $" – Verlust bestätigt am {Display.Timestamp(loss.At)} von {loss.Actor}{(loss.Reason is null ? "" : $": {loss.Reason}")}" : "";
                text.Append($"Beleg {document.Id}{(facts.Length > 0 ? $" ({facts})" : "")}{confirmed}\r\n");
            }
        }

        text.Append("\r\nInhalt\r\n------\r\n");
        text.Append("Belege/         jede Datei unverändert im Originalformat, nach Jahr sortiert;\r\n");
        text.Append("                vor dem Namen steht die Belegnummer aus dem Archiv\r\n");
        text.Append($"{VoidedFolder}/\r\n");
        text.Append("                was im Archiv als irrtümlich markiert ist (nur wenn es solche Belege gibt)\r\n");
        text.Append("Belegliste.csv  alle Angaben zu den Belegen (öffnet sich in Excel und LibreOffice)\r\n");
        text.Append("Protokoll.csv   was mit diesen Belegen geschehen ist: wer, wann, was\r\n");
        text.Append("SHA256SUMS      Prüfsumme jeder Datei\r\n");
        text.Append("\r\nDateien nachrechnen\r\n-------------------\r\n");
        text.Append("Linux, macOS oder Git Bash, im entpackten Ordner:\r\n");
        text.Append("    sha256sum -c SHA256SUMS\r\n");
        text.Append("Windows (PowerShell), für eine einzelne Datei:\r\n");
        text.Append("    Get-FileHash -Algorithm SHA256 \"Belege\\2026\\000001_rechnung.pdf\"\r\n");
        text.Append("Die Prüfsumme muss mit der Spalte „SHA-256“ der Belegliste übereinstimmen.\r\n");
        text.Append("\r\nDas Siegel ist der Stand des Protokolls beim Export. Im Archiv lässt es sich unter\r\n");
        text.Append("„Archiv → Kontrolle“ gegen das Protokoll prüfen.\r\n");
        return text.ToString();
    }

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
