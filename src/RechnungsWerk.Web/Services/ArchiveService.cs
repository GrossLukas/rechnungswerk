using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Core.Formatting;
using RechnungsWerk.Core.Validation;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;

namespace RechnungsWerk.Web.Services;

/// <summary>Eine Datei auf dem Weg ins Archiv.</summary>
/// <param name="FileName">Name aus dem Browser oder dem Ordner – wird bereinigt.</param>
/// <param name="Content">Der vollständige Inhalt.</param>
/// <param name="Source">Woher die Datei kommt.</param>
/// <param name="SourceDetail">Einzelheiten zur Herkunft für die Belegseite.</param>
/// <param name="Direction">Fest vorgegebene Richtung; sonst entscheidet der Inhalt.</param>
public sealed record ArchiveUpload(string? FileName, byte[] Content, ArchiveSource Source = ArchiveSource.Upload, string? SourceDetail = null,
    ArchiveDirection? Direction = null)
{
    /// <summary>Ergebnis der amtlichen Prüfung, wenn sie schon vor dem Ablegen stattfand.</summary>
    public ValidationReport? Validation { get; init; }

    /// <summary>Die Richtung eines Belegs, der selbst nichts darüber sagt – ein PDF ohne E-Rechnung, ein Bild.</summary>
    public ArchiveDirection PlainDirection { get; init; }
}

public enum ArchiveOutcome
{
    Archived,

    /// <summary>Genau diese Datei liegt schon im Archiv.</summary>
    Duplicate,

    /// <summary>Der Beleg war schon da, seine Datei fehlte aber oder war beschädigt – sie ist jetzt wieder eingesetzt.</summary>
    Restored,

    Rejected,
}

public sealed record ArchiveResult(ArchiveOutcome Outcome, string FileName, int? DocumentId = null, string? Message = null, bool LacksDetails = false,
    bool IsVoided = false, bool ReadAsInvoice = true)
{
    /// <summary>
    /// Abgelehnt aus einem Grund, der vorübergeht (Datenträger voll, Uhr nicht bestätigt, Datei gerade gesperrt): Dieselbe
    /// Datei geht später durch – wer von selbst arbeitet, versucht es wieder.
    /// </summary>
    public bool Temporary { get; init; }

    /// <summary>Der Datei fehlt offenbar das Ende (abgebrochene Übertragung). Archiviert ist sie trotzdem – so liegt sie vor.</summary>
    public bool LooksIncomplete { get; init; }

    /// <summary>Schon vorhanden, jetzt aber in der anderen Richtung einsortiert.</summary>
    public bool Redirected { get; init; }
}

public enum ArchiveFilter
{
    All,
    LacksDetails,

    /// <summary>Noch nicht gebucht.</summary>
    Open,
    Booked,
    Voided,

    /// <summary>Frist abgelaufen – kann gelöscht werden.</summary>
    Expired,
}

public sealed record ArchiveQuery(string? Search = null, ArchiveFilter Filter = ArchiveFilter.All, int? Year = null, int Take = ArchiveService.PageSize);

public sealed record ArchivePage(IReadOnlyList<ArchiveDocument> Items, int Total);

/// <summary>Zahlen für die Auswahl: nur was zu tun ist.</summary>
public sealed record ArchiveCounts(int Total, int LacksDetails, int Open, int Expired);

/// <summary>Inhalt eines Belegs, nachgerechnet gegen seine Prüfsumme.</summary>
public sealed record ArchiveContent(ArchiveDocument Document, byte[] Bytes);

/// <summary>Die Datei eines Belegs fehlt oder stimmt nicht mehr mit ihrer Prüfsumme überein.</summary>
public class ArchiveIntegrityException(string message) : Exception(message);

/// <summary>Angaben zu einem Beleg, wie sie die Belegseite bearbeitet.</summary>
public sealed class ArchiveDetailsForm : IValidatableObject
{
    /// <summary>Angaben aus der E-Rechnung selbst. Bearbeiten lassen sich dann nur Richtung und Notiz – nur die zählen.</summary>
    public bool FactsFromFile { get; private init; }

    public ArchiveDirection Direction { get; set; }

    public ArchiveDocumentType DocumentType { get; set; }

    [Display(Name = "Lieferant"), StringLength(InvoiceFacts.PartnerLength, ErrorMessage = FormRules.TooLong)]
    public string? Partner { get; set; }

    [Display(Name = "Rechnungsnummer"), StringLength(InvoiceFacts.InvoiceNumberLength, ErrorMessage = FormRules.TooLong)]
    public string? InvoiceNumber { get; set; }

    public DateOnly? InvoiceDate { get; set; }

    public decimal? GrossAmount { get; set; }

    [Display(Name = "Währung"), StringLength(3, ErrorMessage = FormRules.TooLong)]
    public string? Currency { get; set; } = "EUR";

    [Display(Name = "Notiz"), StringLength(2000, ErrorMessage = FormRules.TooLong)]
    public string? Note { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (FactsFromFile)
        {
            // Was in der Rechnung steht, lässt sich hier nicht ändern – dann darf es das Speichern auch nicht verhindern.
            yield break;
        }

        if (InvoiceDate is { } date && (date.Year < ArchiveDocument.EarliestInvoiceYear || date.Year > DateTime.UtcNow.Year + 1))
        {
            yield return new ValidationResult("Bitte prüfe das Datum.", [nameof(InvoiceDate)]);
        }

        if (GrossAmount is { } amount && (Math.Abs(amount) > 999_999_999.99m || decimal.Round(amount, 2) != amount))
        {
            yield return new ValidationResult("Der Betrag darf höchstens zwei Nachkommastellen haben.", [nameof(GrossAmount)]);
        }

        if (FormRules.Clean(Currency) is { } currency && (currency.Length != 3 || !currency.All(char.IsAsciiLetter)))
        {
            yield return new ValidationResult("Gib die Währung als dreistelligen Code an, z. B. EUR.", [nameof(Currency)]);
        }
    }

    public static ArchiveDetailsForm From(ArchiveDocument document) => new()
    {
        FactsFromFile = document.FactsFromFile,
        Direction = document.Direction,
        DocumentType = document.DocumentType,
        Partner = document.Partner,
        InvoiceNumber = document.InvoiceNumber,
        InvoiceDate = document.InvoiceDate,
        GrossAmount = document.GrossAmount is { } amount ? Decimals.Normalize(amount) : null,
        Currency = document.Currency ?? "EUR",
        Note = document.Note,
    };

    public ArchiveDetailsForm Copy() => (ArchiveDetailsForm)MemberwiseClone();

    /// <summary>Stehen dieselben Angaben darin?</summary>
    public bool SameAs(ArchiveDetailsForm other) =>
        Direction == other.Direction && DocumentType == other.DocumentType
        && FormRules.Clean(Partner) == FormRules.Clean(other.Partner) && FormRules.Clean(InvoiceNumber) == FormRules.Clean(other.InvoiceNumber)
        && InvoiceDate == other.InvoiceDate && GrossAmount == other.GrossAmount
        && string.Equals(FormRules.Clean(Currency), FormRules.Clean(other.Currency), StringComparison.OrdinalIgnoreCase)
        && FormRules.Clean(Note) == FormRules.Clean(other.Note);

    /// <summary>
    /// Was das Formular zeigt, nachdem eine andere Aktion der Seite (etwa „Gebucht“) den Beleg neu geladen hat: ungespeicherte
    /// Eingaben – zusammen mit dem Stand, auf dem sie beruhen. Hielte das Speichern sie danach gegen den frischen Stand,
    /// überschriebe es still, was jemand anderes inzwischen geändert hat.
    /// </summary>
    /// <param name="typed">Was gerade im Formular steht.</param>
    /// <param name="before">Der Stand, mit dem das Formular geladen wurde.</param>
    /// <param name="fresh">Der eben neu geladene Stand.</param>
    public static (ArchiveDetailsForm Form, ArchiveDetailsForm Loaded) AfterReload(ArchiveDetailsForm typed, ArchiveDetailsForm before, ArchiveDetailsForm fresh) =>
        typed.SameAs(before) ? (fresh.Copy(), fresh) : (typed, before);
}

/// <summary>
/// Das Archiv: Belege ablegen, finden, ihre Angaben pflegen. Abgelegte Dateien ändert oder löscht hier nichts – erst nach
/// Ablauf der Aufbewahrungsfrist kann ein Administrator einen Beleg löschen, und auch das steht im Protokoll.
/// </summary>
public sealed class ArchiveService(
    IDbContextFactory<AppDbContext> dbFactory,
    ArchiveLedger ledger,
    ArchiveStorage storage,
    ArchiveFileInspector inspector,
    EInvoiceReader reader,
    KositValidatorClient validator,
    DataPaths paths,
    TimeProvider time,
    ILogger<ArchiveService> logger)
{
    public const int PageSize = 50;
    public const int MaxBatch = 50;

    internal const string NotAllowed = "Dafür fehlt deinem Konto die Berechtigung.";
    internal const string Gone = "Diesen Beleg gibt es nicht.";
    internal const string DiskFull = "Auf dem Datenträger ist zu wenig Platz. Es wird nichts mehr archiviert, bis wieder Platz frei ist.";
    internal const string ChangedMeanwhile = "Dieser Beleg wurde inzwischen von jemand anderem geändert. Lade die Seite neu und trage deine Änderung noch einmal ein.";
    internal const string ChangedOutside = "Die Angaben dieses Belegs wurden außerhalb von RechnungsWerk geändert. Kontrolliere zuerst das Archiv (Archiv → Kontrolle).";

    // Fremde Dateien zu lesen kostet Arbeitsspeicher (PDF- und XML-Bibliotheken bauen sie mehrfach auf). Deshalb eine
    // nach der anderen – egal ob sie aus dem Browser, dem Eingangsordner oder dem Versand kommt.
    private static readonly SemaphoreSlim InspectGate = new(1, 1);

    // ------------------------------------------------------------------ Ablegen

    public async Task<ArchiveResult> ArchiveAsync(ArchiveUpload upload, Actor actor, CancellationToken cancellationToken = default)
    {
        var shownName = ArchiveFileNames.ForDisplay(upload.FileName);
        if (!actor.CanWrite)
        {
            return new ArchiveResult(ArchiveOutcome.Rejected, shownName, Message: NotAllowed);
        }

        if (await ledger.ClockProblemAsync(cancellationToken) is { } clock)
        {
            return new ArchiveResult(ArchiveOutcome.Rejected, shownName, Message: clock) { Temporary = true };
        }

        if (paths.FreeBytes() is { } free && free < DataPaths.ReserveBytes + upload.Content.LongLength)
        {
            logger.LogError("Archivieren abgelehnt: nur noch {FreeMegabytes} MB frei", free / (1024 * 1024));
            return new ArchiveResult(ArchiveOutcome.Rejected, shownName, Message: DiskFull) { Temporary = true };
        }

        // Liegt genau dieser Inhalt schon da, ist er bereits gelesen – dann entscheidet allein die Prüfsumme. So geht eine
        // zweite Übernahme schneller, und eine verlorene Datei findet auch dann zu ihrem Beleg zurück, wenn diese
        // Programmversion sie neu nicht mehr annähme.
        var sha256 = ArchiveHash.Sha256Hex(upload.Content);
        if (await KnownAsync(upload, sha256, actor, cancellationToken) is { } known)
        {
            return known;
        }

        InspectedFile inspected;
        await InspectGate.WaitAsync(cancellationToken);
        try
        {
            inspected = inspector.Inspect(upload.Content, upload.FileName);
        }
        catch (ArchiveRejectedException ex)
        {
            return new ArchiveResult(ArchiveOutcome.Rejected, shownName, Message: ex.Message) { Temporary = ex.Temporary };
        }
        finally
        {
            InspectGate.Release();
        }

        // Eine eigene Rechnung hat das Programm gerade selbst geschrieben; der Eingangsordner nimmt Torsos gar nicht erst an.
        var incomplete = upload.Source is ArchiveSource.Upload or ArchiveSource.Import && !FileCompleteness.LooksComplete(upload.Content);
        var fileName = ArchiveFileNames.Clean(upload.FileName, inspected.Kind);

        return await ledger.RunAsync(async (db, journal) =>
        {
            var existing = await db.ArchiveDocuments.AsNoTracking().FirstOrDefaultAsync(d => d.Sha256 == sha256 && d.DisposedAt == null, cancellationToken);
            if (existing is not null)
            {
                return await DuplicateAsync(db, existing, upload, fileName, actor, journal, cancellationToken);
            }

            var settings = await ArchiveSettingsService.LoadAsync(db, cancellationToken);
            var company = await db.CompanyProfiles.AsNoTracking().FirstOrDefaultAsync(p => p.Id == CompanyProfile.SingletonId, cancellationToken);
            var direction = upload.Direction ?? inspected.Invoice switch
            {
                null => upload.PlainDirection,
                { } own when IsOwnInvoice(own, company) => ArchiveDirection.Outgoing,
                _ => ArchiveDirection.Incoming,
            };
            var facts = inspected.Invoice is { } view ? InvoiceFacts.FromView(view, direction) : null;
            var today = Display.Today(time);
            var retainUntil = RetentionRules.RetainUntil(today, facts?.InvoiceDate, settings.RetentionYears);

            // Erst die Datei, dann die Datenbank: Stürzt der Rechner dazwischen ab, liegt eine Datei ohne Eintrag da
            // (die Kontrolle meldet sie, erneutes Ablegen übernimmt sie) – nie ein Eintrag ohne Datei.
            var stored = await storage.SaveAsync(upload.Content, sha256, inspected.Kind, today.Year, cancellationToken);
            try
            {
                var document = new ArchiveDocument
                {
                    Kind = inspected.Kind,
                    Size = upload.Content.LongLength,
                    Sha256 = sha256,
                    StoragePath = stored.Path,
                    ArchivedAt = ledger.Now,
                    ArchivedBy = actor.Name,
                    Source = upload.Source,
                    SourceDetail = Limit(upload.SourceDetail, 500),
                    FactsFromFile = facts is not null,
                    FormatLabel = Limit(inspected.Invoice?.FormatLabel, 100),
                    OriginalFileName = fileName,
                    RetainUntil = retainUntil,
                    Direction = direction,
                    DocumentType = facts?.Type ?? ArchiveDocumentType.Invoice,
                    Partner = facts?.Partner,
                    InvoiceNumber = facts?.InvoiceNumber,
                    InvoiceDate = facts?.InvoiceDate,
                    GrossAmount = facts?.GrossAmount,
                    Currency = facts is null ? "EUR" : facts.Currency,
                    ValidationState = upload.Validation is not { } checkedBefore ? ArchiveValidationState.NotChecked
                        : checkedBefore.IsAcceptable ? ArchiveValidationState.Valid : ArchiveValidationState.Invalid,
                    ValidatedAt = upload.Validation is null ? null : ledger.Now,
                };
                db.ArchiveDocuments.Add(document);
                await db.SaveChangesAsync(cancellationToken);

                await journal.AppendAsync(actor, ArchiveAction.DocumentArchived, document, new
                {
                    file = fileName,
                    sha256,
                    size = document.Size,
                    kind = document.Kind.ToString(),
                    source = document.Source.ToString(),
                    sourceDetail = document.SourceDetail,
                    direction = document.Direction.ToString(),
                    retainUntil = Iso(retainUntil),
                    partner = document.Partner,
                    invoiceNumber = document.InvoiceNumber,
                    invoiceDate = Iso(document.InvoiceDate),
                    grossAmount = document.GrossAmount,
                    currency = document.Currency,
                    incomplete = incomplete ? true : (bool?)null,
                    acceptable = upload.Validation?.IsAcceptable,
                }, cancellationToken);

                return new ArchiveResult(ArchiveOutcome.Archived, fileName, document.Id, LacksDetails: document.LacksDetails,
                    ReadAsInvoice: inspected.Kind != ArchiveFileKind.Xml)
                {
                    LooksIncomplete = incomplete,
                };
            }
            catch
            {
                if (stored.Created)
                {
                    TryRemove(stored.Path);
                }

                throw;
            }
        }, cancellationToken);
    }

    private async Task<ArchiveResult?> KnownAsync(ArchiveUpload upload, string sha256, Actor actor, CancellationToken cancellationToken)
    {
        await using (var db = await dbFactory.CreateDbContextAsync(cancellationToken))
        {
            if (!await db.ArchiveDocuments.AsNoTracking().AnyAsync(d => d.Sha256 == sha256 && d.DisposedAt == null, cancellationToken))
            {
                return null;
            }
        }

        return await ledger.RunAsync(async (db, journal) =>
        {
            var existing = await db.ArchiveDocuments.AsNoTracking().FirstOrDefaultAsync(d => d.Sha256 == sha256 && d.DisposedAt == null, cancellationToken);
            return existing is null ? null
                : await DuplicateAsync(db, existing, upload, ArchiveFileNames.Clean(upload.FileName, existing.Kind), actor, journal, cancellationToken);
        }, cancellationToken);
    }

    /// <summary>
    /// Dieselbe Datei liegt schon im Archiv. Fehlt dort aber ihre Datei oder ist sie beschädigt, setzt die gelieferte sie
    /// wieder ein – sie hat nachweislich dieselbe Prüfsumme. So lässt sich ein Beleg aus einer Sicherung heilen.
    /// </summary>
    private async Task<ArchiveResult> DuplicateAsync(AppDbContext db, ArchiveDocument existing, ArchiveUpload upload, string fileName, Actor actor,
        JournalWriter journal, CancellationToken cancellationToken)
    {
        bool healthy;
        try
        {
            healthy = storage.Exists(existing.StoragePath) && await storage.HashAsync(existing.StoragePath, cancellationToken) == existing.Sha256;
        }
        catch (Exception first) when (first is IOException or UnauthorizedAccessException)
        {
            // Gerade gesperrt (Virenscanner, Sicherung) heißt nicht beschädigt – einen Moment später noch einmal nachsehen,
            // bevor eine heile Datei beiseitegelegt wird. Bleibt sie unlesbar, gilt sie als beschädigt.
            await Task.Delay(500, cancellationToken);
            try
            {
                healthy = storage.Exists(existing.StoragePath) && await storage.HashAsync(existing.StoragePath, cancellationToken) == existing.Sha256;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Nicht lesbar ist nicht dasselbe wie beschädigt: Ersetzt wird nur, was nachweislich nicht mehr stimmt.
                logger.LogWarning(ex, "Datei von Beleg {DocumentId} lässt sich nicht lesen", existing.Id);
                return new ArchiveResult(ArchiveOutcome.Rejected, fileName, existing.Id,
                    $"Diese Datei gehört zu Beleg {existing.Id}; seine Datei im Archiv lässt sich gerade nicht lesen. Bitte versuche es gleich noch einmal.")
                {
                    Temporary = true,
                };
            }
        }

        if (healthy)
        {
            return new ArchiveResult(ArchiveOutcome.Duplicate, fileName, existing.Id, IsVoided: existing.IsVoided)
            {
                Redirected = await RedirectAsync(db, existing.Id, upload, actor, journal, cancellationToken),
            };
        }

        try
        {
            await storage.RestoreAsync(upload.Content, existing.StoragePath, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Datei von Beleg {DocumentId} ließ sich nicht ersetzen", existing.Id);
            return new ArchiveResult(ArchiveOutcome.Rejected, fileName, existing.Id,
                $"Diese Datei gehört zu Beleg {existing.Id}; seine Datei im Archiv lässt sich gerade nicht ersetzen. Bitte versuche es gleich noch einmal.")
            {
                Temporary = true,
            };
        }

        var origin = upload.SourceDetail ?? fileName;
        await journal.AppendAsync(actor, ArchiveAction.FileRestored, existing, new { sha256 = existing.Sha256, from = origin }, cancellationToken);
        logger.LogWarning("Datei von Beleg {DocumentId} war nicht mehr in Ordnung und wurde wieder eingesetzt: {Origin}", existing.Id, origin);
        return new ArchiveResult(ArchiveOutcome.Restored, fileName, existing.Id, IsVoided: existing.IsVoided)
        {
            Redirected = await RedirectAsync(db, existing.Id, upload, actor, journal, cancellationToken),
        };
    }

    /// <summary>
    /// Wer einen Ordner noch einmal mit der anderen Richtung übernimmt, berichtigt damit den ersten Lauf – einzeln wären das
    /// womöglich Tausende Belege. Was jemand am Beleg selbst umgestellt hat, bleibt.
    /// </summary>
    private static async Task<bool> RedirectAsync(AppDbContext db, int id, ArchiveUpload upload, Actor actor, JournalWriter journal,
        CancellationToken cancellationToken)
    {
        if (upload.Source != ArchiveSource.Import)
        {
            return false;
        }

        var document = await db.ArchiveDocuments.FirstAsync(d => d.Id == id, cancellationToken);
        if (document is not { Source: ArchiveSource.Import, FactsFromFile: false, IsVoided: false } || document.Direction == upload.PlainDirection
            || await db.ArchiveJournal.AsNoTracking().AnyAsync(e => e.DocumentId == id && e.Action == ArchiveAction.DetailsChanged
                && e.DataJson!.Contains("\"direction\"") && !e.DataJson.Contains("\"byImport\""), cancellationToken))
        {
            return false;
        }

        var changes = new Dictionary<string, object?[]> { ["direction"] = [document.Direction.ToString(), upload.PlainDirection.ToString()] };
        document.Direction = upload.PlainDirection;
        await db.SaveChangesAsync(cancellationToken);
        await journal.AppendAsync(actor, ArchiveAction.DetailsChanged, document, new { changes, byImport = true }, cancellationToken);
        return true;
    }

    internal const string StrayGone = "Diese Datei gibt es nicht mehr.";

    /// <summary>
    /// Übernimmt eine Datei, die im Archivordner liegt, aber zu keinem Beleg gehört – etwa nach einem Absturz zwischen
    /// Ablegen und Eintragen. Sie wird ganz normal archiviert und steht damit im Protokoll; liegt ihr Inhalt danach an
    /// seinem richtigen Platz, wird der alte frei.
    /// </summary>
    public async Task<ArchiveResult> AdoptStrayAsync(string relativePath, Actor actor, CancellationToken cancellationToken = default)
    {
        var shownName = Path.GetFileName(relativePath ?? "");
        if (!actor.IsAdmin)
        {
            return new ArchiveResult(ArchiveOutcome.Rejected, shownName, Message: NotAllowed);
        }

        if (!ArchiveStorage.IsValidPath(relativePath) || !storage.Exists(relativePath!))
        {
            return new ArchiveResult(ArchiveOutcome.Rejected, shownName, Message: StrayGone);
        }

        if (await IsPathInUseAsync(relativePath!, cancellationToken))
        {
            return new ArchiveResult(ArchiveOutcome.Rejected, shownName, Message: "Diese Datei gehört inzwischen zu einem Beleg.");
        }

        byte[] content;
        try
        {
            content = await storage.ReadAsync(relativePath!, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ArchiveResult(ArchiveOutcome.Rejected, shownName, Message: "Diese Datei lässt sich nicht lesen.");
        }

        var result = await ArchiveAsync(new ArchiveUpload(shownName, content, ArchiveSource.Upload, "Datei ohne Beleg aus dem Archivordner übernommen"),
            actor, cancellationToken);
        if (result.Outcome != ArchiveOutcome.Rejected && !await IsPathInUseAsync(relativePath!, cancellationToken))
        {
            // Der Inhalt liegt jetzt bei seinem Beleg – diese Kopie an anderer Stelle braucht niemand mehr.
            TryRemove(relativePath!);
        }

        return result;
    }

    /// <summary>
    /// Nimmt eine Datei, die zu keinem Beleg gehört und sich auch nicht als Beleg übernehmen lässt, aus dem Archivordner
    /// heraus. Gelöscht wird sie nicht: Sie liegt danach im Datenordner unter „aussortiert“, und im Protokoll steht, was
    /// es war – mit Pfad und Prüfsumme. Ohne diesen Weg bliebe sie für immer eine Auffälligkeit der Kontrolle.
    /// </summary>
    public async Task<ServiceResult> SetAsideStrayAsync(string relativePath, Actor actor, CancellationToken cancellationToken = default)
    {
        if (!actor.IsAdmin)
        {
            return ServiceResult.Fail(NotAllowed);
        }

        if (await ledger.ClockProblemAsync(cancellationToken) is { } clock)
        {
            return ServiceResult.Fail(clock);
        }

        // Der Pfad kommt aus der Seite: Er darf nie aus dem Archivordner hinausführen.
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(storage.Root));
        string full;
        try
        {
            full = Path.GetFullPath(Path.Combine(root, (relativePath ?? "").Replace('/', Path.DirectorySeparatorChar)));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return ServiceResult.Fail(StrayGone);
        }

        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !File.Exists(full))
        {
            return ServiceResult.Fail(StrayGone);
        }

        var path = Path.GetRelativePath(root, full).Replace('\\', '/');
        return await ledger.RunAsync(async (db, journal) =>
        {
            if (!await IsStillAdminAsync(db, actor, cancellationToken))
            {
                return ServiceResult.Fail(NotAllowed);
            }

            // Im Tor des Archivs: Jetzt ist kein Ablegen unterwegs, dessen Datei schon liegt, aber noch nicht eingetragen ist.
            if (await db.ArchiveDocuments.AsNoTracking().AnyAsync(d => d.StoragePath == path && d.DisposedAt == null, cancellationToken))
            {
                return ServiceResult.Fail("Diese Datei gehört zu einem Beleg.");
            }

            try
            {
                string sha256;
                long size;
                await using (var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    size = stream.Length;
                    sha256 = await ArchiveHash.Sha256HexAsync(stream, cancellationToken);
                }

                var folder = Directory.CreateDirectory(Path.Combine(paths.Root, SetAsideFolder)).FullName;
                var target = Path.Combine(folder, $"{ledger.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}-{Path.GetFileName(full)}");
                for (var counter = 2; File.Exists(target); counter++)
                {
                    target = Path.Combine(folder, $"{ledger.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}-{counter}-{Path.GetFileName(full)}");
                }

                ArchiveStorage.Unprotect(full);
                File.Move(full, target);
                await journal.AppendAsync(actor, ArchiveAction.StraySetAside, new { path, sha256, size, to = $"{SetAsideFolder}/{Path.GetFileName(target)}" }, cancellationToken);
                return ServiceResult.Ok();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Datei {Path} ließ sich nicht aussortieren", path);
                return ServiceResult.Fail("Diese Datei lässt sich gerade nicht verschieben. Bitte versuche es noch einmal.");
            }
        }, cancellationToken);
    }

    /// <summary>Ordner im Datenordner für Dateien, die aus dem Archivordner herausgenommen wurden.</summary>
    public const string SetAsideFolder = "aussortiert";

    // ------------------------------------------------------------------ Finden

    public async Task<ArchivePage> ListAsync(ArchiveQuery query, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var documents = Filter(db.ArchiveDocuments.AsNoTracking(), query, Display.Today(time));
        var total = await documents.CountAsync(cancellationToken);
        var items = await documents
            .OrderByDescending(d => d.ArchivedAt)
            .ThenByDescending(d => d.Id)
            .Take(Math.Clamp(query.Take, 1, 5000))
            .ToListAsync(cancellationToken);

        // Eine genaue Belegnummer findet den Beleg immer – auch einen als irrtümlich markierten, den die Auswahl sonst ausblendet.
        if (DocumentNumber(query.Search) is { } number && items.All(d => d.Id != number)
            && await db.ArchiveDocuments.AsNoTracking().FirstOrDefaultAsync(d => d.Id == number && d.DisposedAt == null, cancellationToken) is { } exact)
        {
            items.Insert(0, exact);
            total++;
        }

        return new ArchivePage(items, total);
    }

    /// <summary>Der nächste Beleg derselben Auswahl – zum Abarbeiten, ohne jedes Mal zur Liste zurückzugehen.</summary>
    public async Task<int?> NextAsync(ArchiveQuery query, int currentId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var current = await db.ArchiveDocuments.AsNoTracking().Where(d => d.Id == currentId).Select(d => new { d.ArchivedAt, d.Id })
            .FirstOrDefaultAsync(cancellationToken);
        if (current is null)
        {
            return null;
        }

        // Dieselbe Reihenfolge wie die Liste: zuletzt Archiviertes zuerst.
        return await Filter(db.ArchiveDocuments.AsNoTracking(), query, Display.Today(time))
            .Where(d => d.ArchivedAt < current.ArchivedAt || (d.ArchivedAt == current.ArchivedAt && d.Id < current.Id))
            .OrderByDescending(d => d.ArchivedAt)
            .ThenByDescending(d => d.Id)
            .Select(d => (int?)d.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<ArchiveCounts> CountAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var today = Display.Today(time);
        var all = db.ArchiveDocuments.AsNoTracking();
        return new ArchiveCounts(
            await Filter(all, new ArchiveQuery(), today).CountAsync(cancellationToken),
            await Filter(all, new ArchiveQuery(Filter: ArchiveFilter.LacksDetails), today).CountAsync(cancellationToken),
            await Filter(all, new ArchiveQuery(Filter: ArchiveFilter.Open), today).CountAsync(cancellationToken),
            await Filter(all, new ArchiveQuery(Filter: ArchiveFilter.Expired), today).CountAsync(cancellationToken));
    }

    /// <summary>Jahre, für die es Belege gibt – das jüngste zuerst.</summary>
    public async Task<IReadOnlyList<int>> YearsAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await ArchivePeriods.YearsAsync(db.ArchiveDocuments.AsNoTracking().Where(d => d.DisposedAt == null), cancellationToken);
    }

    /// <summary>Namen, die schon vorkommen – als Vorschläge beim Eintragen.</summary>
    public async Task<IReadOnlyList<string>> PartnersAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.ArchiveDocuments.AsNoTracking()
            .Where(d => d.Partner != null && d.DisposedAt == null)
            .Select(d => d.Partner!)
            .Distinct()
            .OrderBy(p => p)
            .Take(500)
            .ToListAsync(cancellationToken);
    }

    public async Task<ArchiveDocument?> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.ArchiveDocuments.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, cancellationToken);
    }

    public async Task<IReadOnlyList<ArchiveJournalEntry>> HistoryAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.ArchiveJournal.AsNoTracking().Where(e => e.DocumentId == id).OrderBy(e => e.Sequence).ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Liest die Datei eines Belegs und rechnet ihre Prüfsumme nach – weiterverarbeitet wird nur, was noch genau so ist
    /// wie beim Archivieren.
    /// </summary>
    /// <exception cref="ArchiveIntegrityException">wenn die Datei fehlt oder verändert ist.</exception>
    public async Task<ArchiveContent?> ReadAsync(int id, CancellationToken cancellationToken = default)
    {
        var document = await GetAsync(id, cancellationToken);
        if (document is null || document.IsDisposed)
        {
            return null;
        }

        byte[] bytes;
        try
        {
            bytes = await storage.ReadAsync(document.StoragePath, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            logger.LogError(ex, "Datei von Beleg {DocumentId} ist nicht lesbar", id);
            throw new ArchiveIntegrityException(MissingFile);
        }

        if (ArchiveHash.Sha256Hex(bytes) != document.Sha256)
        {
            logger.LogError("Datei von Beleg {DocumentId} stimmt nicht mehr mit ihrer Prüfsumme überein", id);
            throw new ArchiveIntegrityException(ChangedFile);
        }

        return new ArchiveContent(document, bytes);
    }

    internal const string MissingFile = "Die Datei dieses Belegs fehlt oder lässt sich nicht lesen. Lege sie aus einer Sicherung erneut ins Archiv – sie wird dann wieder eingesetzt.";
    internal const string ChangedFile = "Die Datei dieses Belegs wurde verändert und wird nicht ausgeliefert. Lege sie aus einer Sicherung erneut ins Archiv – sie wird dann wieder eingesetzt.";

    /// <summary>
    /// Öffnet die Datei eines Belegs zum Ausliefern, nachdem ihre Prüfsumme nachgerechnet ist – ohne sie ganz in den
    /// Arbeitsspeicher zu laden.
    /// </summary>
    /// <exception cref="ArchiveIntegrityException">wenn die Datei fehlt oder verändert ist.</exception>
    public async Task<(ArchiveDocument Document, FileStream Stream)?> OpenAsync(int id, CancellationToken cancellationToken = default)
    {
        var document = await GetAsync(id, cancellationToken);
        if (document is null || document.IsDisposed)
        {
            return null;
        }

        string sha256;
        try
        {
            sha256 = await storage.HashAsync(document.StoragePath, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            logger.LogError(ex, "Datei von Beleg {DocumentId} ist nicht lesbar", id);
            throw new ArchiveIntegrityException(MissingFile);
        }

        if (sha256 != document.Sha256)
        {
            logger.LogError("Datei von Beleg {DocumentId} stimmt nicht mehr mit ihrer Prüfsumme überein", id);
            throw new ArchiveIntegrityException(ChangedFile);
        }

        try
        {
            return (document, storage.OpenRead(document.StoragePath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ArchiveIntegrityException(MissingFile);
        }
    }

    /// <summary>
    /// Sagt, was mit der Datei eines Belegs nicht stimmt – oder <c>null</c>, wenn sie da ist und zu ihrer Prüfsumme
    /// passt. Für die Belegseite: Dort soll stehen, was los ist und was hilft, statt einer leeren Vorschau.
    /// </summary>
    public async Task<string?> FileProblemAsync(int id, CancellationToken cancellationToken = default)
    {
        try
        {
            if (await OpenAsync(id, cancellationToken) is { } opened)
            {
                await opened.Stream.DisposeAsync();
            }

            return null;
        }
        catch (ArchiveIntegrityException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>Lesbare Ansicht einer archivierten E-Rechnung, frisch aus der unveränderten Datei.</summary>
    public async Task<InvoiceView?> ReadInvoiceAsync(int id, CancellationToken cancellationToken = default)
    {
        var content = await ReadAsync(id, cancellationToken);
        if (content is null || !content.Document.Kind.IsEInvoice())
        {
            return null;
        }

        try
        {
            return reader.Read(content.Bytes, ArchiveFileInspector.MaxFileBytes).View;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            // Die Datei ist unverändert; nur die Anzeige gelingt mit dieser Programmversion nicht.
            logger.LogWarning(ex, "E-Rechnung von Beleg {DocumentId} lässt sich nicht anzeigen", id);
            return null;
        }
    }

    /// <summary>Ein Anhang aus einer archivierten E-Rechnung – oder die Meldung, warum er sich nicht öffnen lässt.</summary>
    /// <exception cref="ArchiveIntegrityException">wenn die Datei des Belegs fehlt oder verändert ist.</exception>
    public async Task<(AttachmentContent? Attachment, string? Error)> ReadAttachmentAsync(int id, int index, CancellationToken cancellationToken = default)
    {
        var content = await ReadAsync(id, cancellationToken);
        if (content is null || !content.Document.Kind.IsEInvoice())
        {
            return (null, null);
        }

        try
        {
            return (reader.ReadAttachment(content.Bytes, index, ArchiveFileInspector.MaxFileBytes), null);
        }
        catch (EInvoiceReadException ex)
        {
            return (null, ex.Message);
        }
    }

    // ------------------------------------------------------------------ Pflegen

    /// <param name="id">Der Beleg.</param>
    /// <param name="form">Die neuen Angaben.</param>
    /// <param name="loaded">Die Angaben, wie die Seite sie geladen hat. Weichen sie vom gespeicherten Stand ab, hat inzwischen
    /// jemand anderes geändert – dann wird nichts überschrieben.</param>
    /// <param name="actor">Wer ändert.</param>
    /// <param name="cancellationToken">Bricht ab.</param>
    public async Task<ServiceResult> UpdateDetailsAsync(int id, ArchiveDetailsForm form, ArchiveDetailsForm? loaded, Actor actor,
        CancellationToken cancellationToken = default)
    {
        if (!actor.CanWrite)
        {
            return ServiceResult.Fail(NotAllowed);
        }

        var problems = ModelCheck.Validate(form);
        if (problems.Count > 0)
        {
            return ServiceResult.Fail(problems);
        }

        if (await ledger.ClockProblemAsync(cancellationToken) is { } clock)
        {
            return ServiceResult.Fail(clock);
        }

        // Bei einer E-Rechnung steht das Gegenüber in der Datei: beim Eingang der Rechnungssteller, beim Ausgang der Empfänger.
        InvoiceView? view = null;
        if (await GetAsync(id, cancellationToken) is { FactsFromFile: true, IsDisposed: false } current && current.Direction != form.Direction)
        {
            try
            {
                view = await ReadInvoiceAsync(id, cancellationToken);
            }
            catch (ArchiveIntegrityException ex)
            {
                return ServiceResult.Fail(ex.Message);
            }

            if (view is null)
            {
                return ServiceResult.Fail("Diese E-Rechnung lässt sich mit dieser Programmversion nicht lesen. Die Richtung bleibt, wie sie ist.");
            }
        }

        return await ledger.RunAsync(async (db, journal) =>
        {
            var document = await db.ArchiveDocuments.FirstOrDefaultAsync(d => d.Id == id, cancellationToken);
            if (document is null || document.IsDisposed)
            {
                return ServiceResult.Fail(Gone);
            }

            if (document.FactsFromFile != form.FactsFromFile || (loaded is not null && !loaded.SameAs(ArchiveDetailsForm.From(document))))
            {
                return ServiceResult.Fail(ChangedMeanwhile);
            }

            var changes = new Dictionary<string, object?[]>();
            void Change<T>(string field, T before, T after, Action apply, Func<T, object?>? show = null)
            {
                if (!EqualityComparer<T>.Default.Equals(before, after))
                {
                    changes[field] = [show is null ? before : show(before), show is null ? after : show(after)];
                    apply();
                }
            }

            if (!document.FactsFromFile)
            {
                var partner = FormRules.Clean(form.Partner);
                var number = FormRules.Clean(form.InvoiceNumber);
                var currency = FormRules.Clean(form.Currency)?.ToUpperInvariant();
                Change("direction", document.Direction, form.Direction, () => document.Direction = form.Direction, v => v.ToString());
                Change("documentType", document.DocumentType, form.DocumentType, () => document.DocumentType = form.DocumentType, v => v.ToString());
                Change("partner", document.Partner, partner, () => document.Partner = partner);
                Change("invoiceNumber", document.InvoiceNumber, number, () => document.InvoiceNumber = number);
                Change("invoiceDate", document.InvoiceDate, form.InvoiceDate, () => document.InvoiceDate = form.InvoiceDate, v => Iso(v));
                Change("grossAmount", document.GrossAmount, form.GrossAmount, () => document.GrossAmount = form.GrossAmount);
                Change("currency", document.Currency, currency, () => document.Currency = currency);

                // Liegt das Rechnungsdatum im Jahr nach dem Archivieren, zählt die Frist ab diesem Jahr – mit den Jahren,
                // die der Beleg beim Archivieren bekommen hat. Die Einstellung von heute gilt nur für neue Belege. Das
                // Ziel ist fest (Archivjahr + 1 + eigene Jahre): Ein Datum, das hin und her geändert wird, schiebt die
                // Frist nicht jedes Mal weiter, und kürzer wird sie nie.
                var archivedOn = DateOnly.FromDateTime(Display.ToGermanTime(document.ArchivedAt));
                if (RetentionRules.BaseYear(archivedOn, document.InvoiceDate) > archivedOn.Year
                    && await OwnRetentionYearsAsync(db, document.Id, archivedOn, cancellationToken) is { } years)
                {
                    var needed = RetentionRules.RetainUntil(archivedOn, document.InvoiceDate, years);
                    if (needed > document.RetainUntil && needed <= MaxRetention(document))
                    {
                        Change("retainUntil", document.RetainUntil, needed, () => document.RetainUntil = needed, v => Iso(v));
                    }
                }
            }

            else if (view is not null)
            {
                var partner = InvoiceFacts.FromView(view, form.Direction).Partner;
                Change("direction", document.Direction, form.Direction, () => document.Direction = form.Direction, v => v.ToString());
                Change("partner", document.Partner, partner, () => document.Partner = partner);
            }

            var note = FormRules.Clean(form.Note);
            Change("note", document.Note, note, () => document.Note = note);

            if (changes.Count == 0)
            {
                return ServiceResult.Ok(id);
            }

            await db.SaveChangesAsync(cancellationToken);
            await journal.AppendAsync(actor, ArchiveAction.DetailsChanged, document, new { changes }, cancellationToken);
            return ServiceResult.Ok(id);
        }, cancellationToken);
    }

    /// <summary>
    /// Die Aufbewahrungsjahre, die ein Beleg beim Archivieren bekommen hat – abgelesen an seinem Eintrag „Archiviert“.
    /// Für Belege mit eigenen Angaben stand dort noch kein Rechnungsdatum; die Frist zählte also ab dem Archivjahr.
    /// </summary>
    private static async Task<int?> OwnRetentionYearsAsync(AppDbContext db, int documentId, DateOnly archivedOn, CancellationToken cancellationToken)
    {
        var data = await db.ArchiveJournal.AsNoTracking()
            .Where(e => e.DocumentId == documentId && e.Action == ArchiveAction.DocumentArchived)
            .OrderBy(e => e.Sequence).Select(e => e.DataJson).FirstOrDefaultAsync(cancellationToken);
        if (data is null)
        {
            return null;
        }

        try
        {
            using var json = JsonDocument.Parse(data);
            if (json.RootElement.TryGetProperty("retainUntil", out var value)
                && DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var until))
            {
                var years = until.Year - archivedOn.Year;
                return years is >= RetentionRules.MinYears and <= RetentionRules.MaxYears ? years : null;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // Ohne lesbaren Eintrag bleibt die Frist, wie sie ist – die Kontrolle meldet den Eintrag.
        }

        return null;
    }

    public Task<ServiceResult> SetBookedAsync(int id, bool booked, Actor actor, CancellationToken cancellationToken = default) =>
        ChangeAsync(id, actor, requireAdmin: false, cancellationToken, (document, now) =>
        {
            if (document.IsBooked == booked)
            {
                return (null, null, null);
            }

            document.BookedAt = booked ? now : null;
            document.BookedBy = booked ? actor.Name : null;
            return (booked ? ArchiveAction.Booked : ArchiveAction.BookingRevoked, new { }, null);
        });

    public Task<ServiceResult> SetVoidedAsync(int id, bool voided, string? reason, Actor actor, CancellationToken cancellationToken = default) =>
        ChangeAsync(id, actor, requireAdmin: false, cancellationToken, (document, now) =>
        {
            if (document.IsVoided == voided)
            {
                return (null, null, null);
            }

            var cleaned = Limit(FormRules.Clean(reason), 500);
            if (voided && cleaned is null)
            {
                return (null, null, "Bitte gib einen Grund an.");
            }

            document.VoidedAt = voided ? now : null;
            document.VoidedBy = voided ? actor.Name : null;
            document.VoidReason = voided ? cleaned : null;
            return voided ? (ArchiveAction.Voided, new { reason = cleaned }, null) : (ArchiveAction.VoidRevoked, new { }, null);
        });

    public Task<ServiceResult> ExtendRetentionAsync(int id, DateOnly until, string? reason, Actor actor, CancellationToken cancellationToken = default) =>
        ChangeAsync(id, actor, requireAdmin: true, cancellationToken, (document, _) =>
        {
            var cleaned = Limit(FormRules.Clean(reason), 500);
            if (cleaned is null)
            {
                return (null, null, "Bitte gib einen Grund an.");
            }

            if (until <= document.RetainUntil)
            {
                return (null, null, "Die Aufbewahrung lässt sich nur verlängern.");
            }

            // Verlängern lässt sich nie zurücknehmen – ein Tippfehler soll keinen Beleg für Jahrzehnte festhalten.
            if (until > MaxRetention(document))
            {
                return (null, null, $"Länger als bis zum {GermanFormat.Date(MaxRetention(document))} lässt sich dieser Beleg nicht aufbewahren.");
            }

            var before = document.RetainUntil;
            document.RetainUntil = until;
            return (ArchiveAction.RetentionExtended, new { from = Iso(before), to = Iso(until), reason = cleaned }, null);
        });

    /// <summary>Hat jemand bestätigt, dass die Datei dieses Belegs verloren ist – und gilt das noch?</summary>
    public async Task<ConfirmedLoss?> LossAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return (await ArchiveLosses.LoadAsync(db, id, cancellationToken)).GetValueOrDefault(id);
    }

    /// <summary>
    /// Bestätigt, dass die Datei eines Belegs verloren ist. Kontrolle, Sicherung und Export nennen sie danach nur noch,
    /// statt an ihr hängen zu bleiben. Der Beleg selbst bleibt, samt Angaben, Prüfsumme und Protokoll – und taucht die
    /// Datei wieder auf, setzt erneutes Archivieren sie ein.
    /// </summary>
    public async Task<ServiceResult> ConfirmLossAsync(int id, string? reason, Actor actor, CancellationToken cancellationToken = default)
    {
        if (!actor.IsAdmin)
        {
            return ServiceResult.Fail(NotAllowed);
        }

        if (await GetAsync(id, cancellationToken) is not { IsDisposed: false } document)
        {
            return ServiceResult.Fail(Gone);
        }

        try
        {
            if (storage.Exists(document.StoragePath) && await storage.HashAsync(document.StoragePath, cancellationToken) == document.Sha256)
            {
                return ServiceResult.Fail("Die Datei dieses Belegs ist da und unverändert.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Gesperrt ist nicht verloren.
            logger.LogWarning(ex, "Datei von Beleg {DocumentId} lässt sich nicht lesen", id);
            return ServiceResult.Fail("Die Datei dieses Belegs ist da, lässt sich aber gerade nicht lesen. Bitte versuche es später noch einmal.");
        }
        catch (InvalidOperationException ex)
        {
            // Der Ablageort in der Datenbank ist keiner: Diese Datei findet niemand mehr.
            logger.LogWarning(ex, "Der Ablageort von Beleg {DocumentId} ist ungültig", id);
        }

        if (await LossAsync(id, cancellationToken) is not null)
        {
            return ServiceResult.Ok(id);
        }

        return await ChangeAsync(id, actor, requireAdmin: true, cancellationToken, (_, _) =>
            Limit(FormRules.Clean(reason), 500) is { } cleaned ? (ArchiveAction.LossConfirmed, new { reason = cleaned }, null) : (null, null, "Bitte gib einen Grund an."));
    }

    /// <summary>Späteste Frist, bis zu der sich ein Beleg verlängern lässt: 30 Jahre nach dem Jahr des Archivierens.</summary>
    public static DateOnly MaxRetention(ArchiveDocument document) =>
        new(Math.Max(Display.ToGermanTime(document.ArchivedAt).Year + RetentionRules.MaxYears, document.RetainUntil.Year), 12, 31);

    /// <summary>
    /// Löscht einen Beleg nach Ablauf seiner Aufbewahrungsfrist: Datei und Angaben verschwinden, Nummer, Prüfsumme und
    /// Protokoll bleiben als Nachweis. Vor Fristende lehnt das auch die Datenbank ab.
    /// </summary>
    public async Task<ServiceResult> DisposeAsync(int id, Actor actor, CancellationToken cancellationToken = default)
    {
        if (!actor.IsAdmin)
        {
            return ServiceResult.Fail(NotAllowed);
        }

        if (await ledger.ClockProblemAsync(cancellationToken) is { } clock)
        {
            return ServiceResult.Fail(clock);
        }

        string? path = null;
        ServiceResult result;
        try
        {
            result = await ledger.RunAsync(async (db, journal) =>
            {
                if (!await IsStillAdminAsync(db, actor, cancellationToken))
                {
                    return ServiceResult.Fail(NotAllowed);
                }

                var document = await db.ArchiveDocuments.FirstOrDefaultAsync(d => d.Id == id, cancellationToken);
                if (document is null || document.IsDisposed)
                {
                    return ServiceResult.Fail(Gone);
                }

                // Deutsche Zeit für die Anzeige, UTC für die Datenbank – beide müssen den letzten Tag der Frist hinter sich haben.
                var today = Display.Today(time);
                var utcToday = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
                if (!RetentionRules.IsExpired(document.RetainUntil, today) || !RetentionRules.IsExpired(document.RetainUntil, utcToday))
                {
                    return ServiceResult.Fail($"Dieser Beleg wird bis zum {GermanFormat.Date(document.RetainUntil)} aufbewahrt und lässt sich vorher nicht löschen.");
                }

                // Wurde an der Zeile vorbei am Protokoll etwas geändert (etwa die Frist), wird nicht gelöscht.
                if (await LastStateAsync(db, id, cancellationToken) != ArchiveDocumentState.Hash(document))
                {
                    logger.LogError("Löschen von Beleg {DocumentId} abgelehnt: Zeile weicht vom Protokoll ab", id);
                    return ServiceResult.Fail(ChangedOutside);
                }

                var retainUntil = document.RetainUntil;
                var archivedAt = document.ArchivedAt;
                path = document.StoragePath;
                document.DisposedAt = ledger.Now;
                document.DisposedBy = actor.Name;
                document.OriginalFileName = "";
                document.SourceDetail = null;
                document.Partner = null;
                document.InvoiceNumber = null;
                document.GrossAmount = null;
                document.Note = null;
                document.VoidReason = null;
                await db.SaveChangesAsync(cancellationToken);

                await journal.AppendAsync(actor, ArchiveAction.Disposed, document,
                    new { sha256 = document.Sha256, retainUntil = Iso(retainUntil), archivedAt = archivedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) },
                    cancellationToken);

                // Namen und Angaben aus früheren Einträgen dieses Belegs entfernen; die Kette bleibt über DataHash prüfbar.
                var disposed = ArchiveAction.Disposed;
                await db.ArchiveJournal
                    .Where(e => e.DocumentId == id && e.DataJson != null && e.Action != disposed)
                    .ExecuteUpdateAsync(update => update.SetProperty(e => e.DataJson, (string?)null), cancellationToken);
                return ServiceResult.Ok(id);
            }, cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            // Die Datenbank hat das letzte Wort – z. B. wenn ihre Uhr die Frist noch nicht als abgelaufen sieht.
            logger.LogWarning(ex, "Löschen von Beleg {DocumentId} von der Datenbank abgelehnt", id);
            return ServiceResult.Fail("Die Datenbank lässt das Löschen dieses Belegs noch nicht zu.");
        }

        if (result.Succeeded && path is not null && !await IsPathInUseAsync(path, cancellationToken))
        {
            // Erst nach dem Abschluss in der Datenbank. Scheitert das Entfernen, holt die tägliche Wartung es nach.
            TryRemove(path);
        }

        return result;
    }

    /// <summary>Prüft eine archivierte E-Rechnung mit dem KoSIT-Validator und merkt sich das Ergebnis.</summary>
    public async Task<(ServiceResult Result, ValidationReport? Report)> ValidateAsync(int id, Actor actor, CancellationToken cancellationToken = default)
    {
        if (!actor.CanWrite)
        {
            return (ServiceResult.Fail(NotAllowed), null);
        }

        ValidationReport report;
        try
        {
            var content = await ReadAsync(id, cancellationToken);
            if (content is null || !content.Document.Kind.IsEInvoice())
            {
                return (ServiceResult.Fail(Gone), null);
            }

            report = await validator.ValidateAsync(reader.ExtractXml(content.Bytes, ArchiveFileInspector.MaxFileBytes), cancellationToken);
        }
        catch (Exception ex) when (ex is ArchiveIntegrityException or ValidatorUnavailableException or EInvoiceReadException)
        {
            return (ServiceResult.Fail(ex.Message), null);
        }

        var result = await ChangeAsync(id, actor, requireAdmin: false, cancellationToken, (document, now) =>
        {
            document.ValidationState = report.IsAcceptable ? ArchiveValidationState.Valid : ArchiveValidationState.Invalid;
            document.ValidatedAt = now;
            return (ArchiveAction.Validated,
                new { acceptable = report.IsAcceptable, errors = report.ErrorCount, warnings = report.WarningCount, scenario = report.ScenarioName }, null);
        });
        return (result, report);
    }

    /// <summary>Dateien gelöschter Belege entfernen, falls das beim Löschen nicht gelang.</summary>
    public async Task<int> RemoveDisposedFilesAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var paths = await db.ArchiveDocuments.AsNoTracking().Where(d => d.DisposedAt != null).Select(d => d.StoragePath).ToListAsync(cancellationToken);
        var live = (await db.ArchiveDocuments.AsNoTracking().Where(d => d.DisposedAt == null).Select(d => d.StoragePath).ToListAsync(cancellationToken)).ToHashSet();
        var removed = 0;
        foreach (var path in paths.Where(p => ArchiveStorage.IsValidPath(p) && !live.Contains(p) && storage.Exists(p)))
        {
            if (TryRemove(path))
            {
                removed++;
            }
        }

        return removed;
    }

    // ------------------------------------------------------------------ intern

    internal static IQueryable<ArchiveDocument> Filter(IQueryable<ArchiveDocument> documents, ArchiveQuery query, DateOnly today)
    {
        documents = documents.Where(d => d.DisposedAt == null);
        documents = query.Filter switch
        {
            ArchiveFilter.Voided => documents.Where(d => d.VoidedAt != null),
            ArchiveFilter.Expired => documents.Where(d => d.RetainUntil < today),
            ArchiveFilter.Booked => documents.Where(d => d.VoidedAt == null && d.BookedAt != null),
            // Was aus dem Bestand übernommen wurde, ist längst erledigt – es steht weder hier noch unter „Angaben fehlen“.
            ArchiveFilter.Open => documents.Where(d => d.VoidedAt == null && d.BookedAt == null && d.Source != ArchiveSource.Import),
            // Dieselbe Regel wie ArchiveDocument.LacksDetails.
            ArchiveFilter.LacksDetails => documents.Where(d => d.VoidedAt == null && !d.FactsFromFile && d.Source != ArchiveSource.Import
                && (d.Partner == null || d.InvoiceDate == null
                    || (d.DocumentType != ArchiveDocumentType.Other && (d.InvoiceNumber == null || d.GrossAmount == null)))),
            _ => documents.Where(d => d.VoidedAt == null),
        };

        if (query.Year is { } year and >= 1 and <= 9998)
        {
            documents = ArchivePeriods.Between(documents, new DateOnly(year, 1, 1), new DateOnly(year, 12, 31));
        }

        foreach (var word in (query.Search ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(6))
        {
            var (plain, expanded) = new SearchWord(word);
            var number = int.TryParse(word.TrimStart('#'), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : -1;
            // Vom Kontoauszug aus sucht man nach dem Betrag: „119,00“ oder „1.234,50“.
            decimal? amount = GermanFormat.TryParseDecimal(word, out var value) && word.Contains(',') ? value : null;
            documents = documents.Where(d => SearchFunctions.Contains(d.Partner, plain, expanded)
                || SearchFunctions.Contains(d.InvoiceNumber, plain, expanded)
                || SearchFunctions.Contains(d.OriginalFileName, plain, expanded)
                || SearchFunctions.Contains(d.Note, plain, expanded)
                // Bei Belegen aus dem Bestand steht hier der Unterordner – oft das Jahr oder der Lieferant.
                || SearchFunctions.Contains(d.SourceDetail, plain, expanded)
                || d.Id == number
                || (amount != null && d.GrossAmount == amount));
        }

        return documents;
    }

    /// <summary>„123“, „#123“ oder „Nr. 123“ als einzige Eingabe.</summary>
    internal static int? DocumentNumber(string? search)
    {
        var text = (search ?? "").Trim();
        if (text.StartsWith("Nr.", StringComparison.OrdinalIgnoreCase))
        {
            text = text[3..];
        }

        text = text.Trim().TrimStart('#').Trim();
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 ? number : null;
    }

    /// <summary>Eine Änderung an einem Beleg mit genau einem Protokolleintrag.</summary>
    private async Task<ServiceResult> ChangeAsync(int id, Actor actor, bool requireAdmin, CancellationToken cancellationToken,
        Func<ArchiveDocument, DateTime, (ArchiveAction? Action, object? Data, string? Error)> change)
    {
        if (requireAdmin ? !actor.IsAdmin : !actor.CanWrite)
        {
            return ServiceResult.Fail(NotAllowed);
        }

        if (await ledger.ClockProblemAsync(cancellationToken) is { } clock)
        {
            return ServiceResult.Fail(clock);
        }

        return await ledger.RunAsync(async (db, journal) =>
        {
            if (requireAdmin && !await IsStillAdminAsync(db, actor, cancellationToken))
            {
                return ServiceResult.Fail(NotAllowed);
            }

            var document = await db.ArchiveDocuments.FirstOrDefaultAsync(d => d.Id == id, cancellationToken);
            if (document is null || document.IsDisposed)
            {
                return ServiceResult.Fail(Gone);
            }

            var (action, data, error) = change(document, ledger.Now);
            if (error is not null)
            {
                return ServiceResult.Fail(error);
            }

            if (action is null)
            {
                return ServiceResult.Ok(id);
            }

            await db.SaveChangesAsync(cancellationToken);
            await journal.AppendAsync(actor, action.Value, document, data ?? new { }, cancellationToken);
            return ServiceResult.Ok(id);
        }, cancellationToken);
    }

    /// <summary>
    /// Zustandsprüfsumme aus dem letzten Protokolleintrag zu diesem Beleg. Bewusst der jüngste Eintrag überhaupt, nicht
    /// der jüngste mit Einzelheiten: Fehlen sie dort, wurde am Protokoll vorbei etwas entfernt – dann gibt es keinen
    /// Stand, dem sich trauen ließe.
    /// </summary>
    private static async Task<string?> LastStateAsync(AppDbContext db, int documentId, CancellationToken cancellationToken)
    {
        var json = await db.ArchiveJournal.AsNoTracking()
            .Where(e => e.DocumentId == documentId)
            .OrderByDescending(e => e.Sequence)
            .Select(e => e.DataJson)
            .FirstOrDefaultAsync(cancellationToken);
        return ReadState(json);
    }

    internal static string? ReadState(string? dataJson) => ReadText(dataJson, JournalWriter.StateProperty);

    internal static string? ReadText(string? dataJson, string property)
    {
        if (dataJson is null)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(dataJson);
            return document.RootElement.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<bool> IsPathInUseAsync(string path, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.ArchiveDocuments.AsNoTracking().AnyAsync(d => d.StoragePath == path && d.DisposedAt == null, cancellationToken);
    }

    /// <summary>
    /// Was sich nicht zurücknehmen lässt (Frist verlängern, löschen), verlässt sich nicht auf die Rolle aus der Anmeldung:
    /// Das Konto muss in diesem Augenblick noch aktiv und Administrator sein.
    /// </summary>
    internal static async Task<bool> IsStillAdminAsync(AppDbContext db, Actor actor, CancellationToken cancellationToken)
    {
        if (!actor.IsAdmin)
        {
            return false;
        }

        if (ReferenceEquals(actor, Actor.System))
        {
            return true;
        }

        var key = AccountRules.Key(actor.Name);
        return await db.Users.AsNoTracking().AnyAsync(u => u.NormalizedUserName == key && u.IsActive && u.Role == UserRole.Admin, cancellationToken);
    }

    /// <summary>
    /// Eigene Rechnung: Der Rechnungssteller trägt unsere USt-IdNr., unsere Steuernummer oder unseren Firmennamen. Der Name
    /// zählt mit, weil oft nur eine der beiden Nummern eingetragen ist – und in der Rechnung die andere steht.
    /// </summary>
    internal static bool IsOwnInvoice(InvoiceView view, CompanyProfile? company)
    {
        if (company is null)
        {
            return false;
        }

        var vatId = Compact(company.VatId);
        var taxNumber = Digits(company.TaxNumber);
        if ((vatId.Length >= 8 && view.Seller.VatIds.Any(id => Compact(id) == vatId))
            || (taxNumber.Length >= 8 && view.Seller.TaxNumbers.Any(number => Digits(number) == taxNumber)))
        {
            return true;
        }

        // Tragen beide eine USt-IdNr. und sie weicht ab, ist es ein anderes Unternehmen – auch wenn es genauso heißt.
        var name = Compact(company.Name);
        return name.Length > 0 && name == Compact(view.Seller.Name) && (vatId.Length < 8 || view.Seller.VatIds.Count == 0);
    }

    private static string Compact(string? value) => new string((value ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();

    private static string Digits(string? value) => new((value ?? "").Where(char.IsAsciiDigit).ToArray());

    private bool TryRemove(string path)
    {
        try
        {
            storage.Remove(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            logger.LogWarning(ex, "Datei {Path} ließ sich nicht entfernen", path);
            return false;
        }
    }

    private static string? Limit(string? value, int length)
    {
        var text = value?.Trim();
        return string.IsNullOrEmpty(text) ? null : text.Length <= length ? text : text[..length];
    }

    internal static string? Iso(DateOnly? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>Prüft ein Formularmodell auch im Dienst – die Seite ist nicht die einzige Tür.</summary>
internal static class ModelCheck
{
    public static List<FieldError> Validate(object model)
    {
        var results = new List<ValidationResult>();
        var context = new ValidationContext(model);
        Validator.TryValidateObject(model, context, results, validateAllProperties: true);
        if (model is IValidatableObject validatable)
        {
            foreach (var extra in validatable.Validate(context))
            {
                if (!results.Any(r => r.ErrorMessage == extra.ErrorMessage))
                {
                    results.Add(extra);
                }
            }
        }

        return results.Select(r => new FieldError(r.MemberNames.FirstOrDefault(), r.ErrorMessage ?? "Ungültige Eingabe.")).ToList();
    }
}
