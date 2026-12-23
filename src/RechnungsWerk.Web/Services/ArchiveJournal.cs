using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Core.Formatting;
using RechnungsWerk.Core.Mail;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;

namespace RechnungsWerk.Web.Services;

/// <summary>Grenzen, innerhalb derer das Archiv der Uhr des Rechners traut.</summary>
public sealed class ArchiveOptions
{
    /// <summary>
    /// Vor diesem Tag kann es keine Einträge geben – diese Fassung des Programms gab es noch nicht. Eine Uhr, die davor
    /// steht (leere Batterie, Datum 2016), würde Belegen eine Frist geben, die bei richtiger Uhr längst abgelaufen wäre.
    /// </summary>
    public DateTime NotBefore { get; init; } = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>Kleine Korrekturen der Uhr nach hinten sind normal.</summary>
    public TimeSpan BackwardTolerance { get; init; } = TimeSpan.FromDays(1);

    /// <summary>
    /// Liegt der letzte Eintrag länger zurück, will das Archiv das Datum bestätigt haben: Eine weit vorgestellte Uhr
    /// ließe sonst alle Fristen als abgelaufen erscheinen – und Löschen ist endgültig.
    /// </summary>
    public TimeSpan MaxGap { get; init; } = TimeSpan.FromDays(400);
}

/// <summary>Die Uhr des Rechners passt nicht zum Protokoll; <see cref="Exception.Message"/> darf angezeigt werden.</summary>
public sealed class ArchiveClockException(string message) : Exception(message);

/// <summary>
/// Jede Änderung am Archiv läuft durch dieses Tor: eine nach der anderen, in einer Transaktion zusammen mit ihrem
/// Protokolleintrag. Ein Prozess, eine SQLite-Datei – das Tor hält die Kette des Protokolls lückenlos; die Datenbank
/// lehnt außerdem jeden Eintrag ab, der nicht genau an den letzten anschließt.
/// </summary>
public sealed class ArchiveLedger(IDbContextFactory<AppDbContext> dbFactory, TimeProvider time, ArchiveOptions options, PendingEntries pending)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public DateTime Now => ArchiveClock.Now(time);

    public async Task<T> RunAsync<T>(Func<AppDbContext, JournalWriter, Task<T>> work, CancellationToken cancellationToken = default)
    {
        await Gate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var journal = await JournalWriter.BeginAsync(db, time, options, cancellationToken);
            var result = await work(db, journal);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// Mit einem vorhandenen Datenbank-Kontext – für die Kontenverwaltung, deren Änderung und Protokolleintrag in
    /// derselben Transaktion stehen sollen.
    /// </summary>
    public async Task<T> RunAsync<T>(AppDbContext db, Func<JournalWriter, Task<T>> work, CancellationToken cancellationToken = default)
    {
        await Gate.WaitAsync(cancellationToken);
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var journal = await JournalWriter.BeginAsync(db, time, options, cancellationToken);
            var result = await work(journal);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Ein einzelner Eintrag ohne weitere Änderung, z. B. „Archiv kontrolliert“.</summary>
    public Task AppendAsync(Actor actor, ArchiveAction action, object data, CancellationToken cancellationToken = default) =>
        RunAsync(async (_, journal) =>
        {
            await journal.AppendAsync(actor, action, data, cancellationToken);
            return true;
        }, cancellationToken);

    /// <summary>
    /// Speichert, was im Kontext geändert wurde, zusammen mit seinem Protokolleintrag. Traut das Protokoll der Uhr gerade
    /// nicht, wird trotzdem gespeichert – Firmendaten und Versand hängen nicht am Datum –, und der Eintrag folgt später.
    /// </summary>
    public async Task SaveAsync(AppDbContext db, Actor actor, ArchiveAction action, object data, CancellationToken cancellationToken = default)
    {
        if (await ClockProblemAsync(cancellationToken) is not null)
        {
            await db.SaveChangesAsync(cancellationToken);
            Defer(actor, action, data);
            return;
        }

        await RunAsync(db, async journal =>
        {
            await db.SaveChangesAsync(cancellationToken);
            await journal.AppendAsync(actor, action, data, cancellationToken);
            return true;
        }, cancellationToken);
    }

    /// <summary>
    /// Für etwas, das schon geschehen ist oder jetzt geschehen muss: Traut das Protokoll der Uhr gerade nicht, wird der
    /// Eintrag aufgehoben und nachgetragen, sobald sie wieder stimmt (<see cref="WritePendingAsync"/>).
    /// </summary>
    public async Task AppendOrDeferAsync(Actor actor, ArchiveAction action, object data, CancellationToken cancellationToken = default)
    {
        if (await ClockProblemAsync(cancellationToken) is null)
        {
            await AppendAsync(actor, action, data, cancellationToken);
        }
        else
        {
            Defer(actor, action, data);
        }
    }

    /// <summary>Hebt einen Eintrag auf, bis das Protokoll der Uhr wieder traut.</summary>
    public void Defer(Actor actor, ArchiveAction action, object data) => pending.Add(actor, action, data, Now);

    /// <summary>
    /// Trägt aufgehobene Einträge nach – nie, solange die Uhr fraglich ist: Ein nachgetragener Eintrag soll kein falsches
    /// Datum bestätigen. Jeder nennt, was die Uhr zeigte, als es geschah.
    /// </summary>
    public async Task WritePendingAsync(CancellationToken cancellationToken = default)
    {
        if (!pending.Any || await ClockProblemAsync(cancellationToken) is not null)
        {
            return;
        }

        var entries = pending.Read();
        await RunAsync(async (db, journal) =>
        {
            foreach (var entry in entries)
            {
                // Endete der letzte Versuch zwischen dem Festschreiben und dem Entfernen aus der Datei, steht er schon da.
                if (await db.ArchiveJournal.AnyAsync(e => e.Action == entry.Action && e.DataJson != null && e.DataJson.Contains(entry.Id), cancellationToken))
                {
                    continue;
                }

                entry.Data[PendingEntries.ClockProperty] = entry.Clock.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                entry.Data[PendingEntries.IdProperty] = entry.Id;
                await journal.AppendAsync(new Actor(entry.Actor, UserRole.Admin), entry.Action, entry.Data, cancellationToken);
            }

            return true;
        }, cancellationToken);
        pending.Remove(entries.Select(e => e.Id).ToList());
    }

    /// <summary>
    /// Sagt, warum das Archiv der Uhr gerade nicht traut – oder <c>null</c>, wenn alles passt. Dienste fragen vorher,
    /// damit aus einer falschen Uhr eine verständliche Meldung wird und kein Abbruch mitten in der Arbeit.
    /// </summary>
    public async Task<string?> ClockProblemAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var last = await db.ArchiveJournal.AsNoTracking().OrderByDescending(e => e.Sequence).Select(e => (DateTime?)e.At).FirstOrDefaultAsync(cancellationToken);
        return ArchiveClock.Problem(Now, last, options);
    }

    /// <summary>
    /// Die Verwaltung bestätigt, dass das Datum des Rechners stimmt. Danach gilt dieser Eintrag als Bezugspunkt –
    /// ohne diesen Ausweg bliebe das Archiv nach einer einmal falsch gestellten Uhr für immer gesperrt.
    /// </summary>
    public async Task<ServiceResult> ConfirmClockAsync(Actor actor, CancellationToken cancellationToken = default)
    {
        if (!actor.IsAdmin)
        {
            return ServiceResult.Fail(ArchiveService.NotAllowed);
        }

        if (Now < options.NotBefore)
        {
            return ServiceResult.Fail(ArchiveClock.Problem(Now, null, options)!);
        }

        var result = await RunAsync(async (db, journal) =>
        {
            if (!await ArchiveService.IsStillAdminAsync(db, actor, cancellationToken))
            {
                return ServiceResult.Fail(ArchiveService.NotAllowed);
            }

            await journal.AppendAsync(actor, ArchiveAction.ClockConfirmed,
                new { previous = journal.LastAt?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) }, cancellationToken);
            return ServiceResult.Ok();
        }, cancellationToken);
        if (result.Succeeded)
        {
            await WritePendingAsync(cancellationToken);
        }

        return result;
    }
}

/// <summary>Fügt Einträge an das Protokoll an. Ein Exemplar gilt für genau eine Transaktion.</summary>
public sealed class JournalWriter
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        // Umlaute lesbar statt als \u00fc – der Text steht nur in der Datenbank und in CSV-Dateien.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly AppDbContext db;
    private readonly TimeProvider time;
    private readonly ArchiveOptions options;
    private long sequence;
    private string hash;

    private JournalWriter(AppDbContext db, TimeProvider time, ArchiveOptions options, long sequence, string hash, DateTime? lastAt)
    {
        this.db = db;
        this.time = time;
        this.options = options;
        this.sequence = sequence;
        this.hash = hash;
        LastAt = lastAt;
    }

    /// <summary>Zeit des letzten Eintrags, an dem die Uhr gemessen wird.</summary>
    public DateTime? LastAt { get; private set; }

    internal static async Task<JournalWriter> BeginAsync(AppDbContext db, TimeProvider time, ArchiveOptions options, CancellationToken cancellationToken)
    {
        var last = await db.ArchiveJournal.AsNoTracking()
            .OrderByDescending(e => e.Sequence)
            .Select(e => new { e.Sequence, e.Hash, e.At })
            .FirstOrDefaultAsync(cancellationToken);
        return new JournalWriter(db, time, options, last?.Sequence ?? 0, last?.Hash ?? JournalChain.Genesis, last?.At);
    }

    /// <summary>
    /// Eintrag zu einem Beleg. Er trägt eine Prüfsumme über den vollständigen Stand der Zeile nach der Änderung – so
    /// findet die Kontrolle auch Angaben und Fristen, die an diesem Protokoll vorbei geändert wurden.
    /// </summary>
    public Task<ArchiveJournalEntry> AppendAsync(Actor actor, ArchiveAction action, ArchiveDocument document, object data, CancellationToken cancellationToken) =>
        AppendCoreAsync(actor, action, document.Id, data, ArchiveDocumentState.Hash(document), cancellationToken);

    /// <summary>Eintrag ohne Beleg (Einstellungen, Benutzer, Kontrolle, Sicherung).</summary>
    public Task<ArchiveJournalEntry> AppendAsync(Actor actor, ArchiveAction action, object data, CancellationToken cancellationToken) =>
        AppendCoreAsync(actor, action, null, data, null, cancellationToken);

    /// <summary>Speichert sofort: Die Datenbank prüft jeden Eintrag gegen seinen Vorgänger, die Reihenfolge muss stimmen.</summary>
    private async Task<ArchiveJournalEntry> AppendCoreAsync(Actor actor, ArchiveAction action, int? documentId, object data, string? state,
        CancellationToken cancellationToken)
    {
        var now = ArchiveClock.Now(time);
        if (action != ArchiveAction.ClockConfirmed && ArchiveClock.Problem(now, LastAt, options) is { } problem)
        {
            throw new ArchiveClockException(problem);
        }

        var node = JsonSerializer.SerializeToNode(data, Json) as JsonObject ?? [];
        if (state is not null)
        {
            node[StateProperty] = state;
        }

        // Zufallswert: Sind die Einzelheiten später geleert, lässt sich ihr Inhalt nicht durch Ausprobieren aus der
        // verbleibenden Prüfsumme zurückgewinnen.
        node[NonceProperty] = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

        var json = node.ToJsonString(Json);
        var entry = new ArchiveJournalEntry
        {
            Sequence = sequence + 1,
            Version = JournalChain.CurrentVersion,
            At = now,
            Actor = actor.Name,
            Action = action,
            DocumentId = documentId,
            DataJson = json,
            DataHash = JournalChain.DataHash(json),
            PreviousHash = hash,
        };
        entry.Hash = JournalChain.Hash(entry.Version, entry.Sequence, entry.At, entry.Actor, entry.Action.ToString(), entry.DocumentId,
            entry.DataHash, entry.PreviousHash);

        db.ArchiveJournal.Add(entry);
        await db.SaveChangesAsync(cancellationToken);
        sequence = entry.Sequence;
        hash = entry.Hash;
        LastAt = entry.At;
        return entry;
    }

    public const string StateProperty = "state";
    public const string NonceProperty = "nonce";
}

internal static class ArchiveClock
{
    /// <summary>Auf Millisekunden gekürzt: genau so kommt die Zeit aus jeder Datenbank und jeder CSV-Datei zurück.</summary>
    public static DateTime Now(TimeProvider time)
    {
        var now = time.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerMillisecond), DateTimeKind.Utc);
    }

    public static string? Problem(DateTime nowUtc, DateTime? lastEntryUtc, ArchiveOptions options)
    {
        var shown = Display.Timestamp(nowUtc);
        if (nowUtc < options.NotBefore)
        {
            return $"Die Uhr dieses Rechners steht auf {shown} – das kann nicht stimmen. Bitte stelle Datum und Uhrzeit richtig; bis dahin ändert sich im Archiv nichts.";
        }

        if (lastEntryUtc is not { } last)
        {
            return null;
        }

        if (nowUtc < last - options.BackwardTolerance)
        {
            return $"Die Uhr dieses Rechners steht auf {shown}, der letzte Eintrag im Protokoll ist aber vom {Display.Timestamp(last)}. "
                   + "Stelle die Uhr richtig oder bestätige unter „Archiv → Kontrolle“, dass das heutige Datum stimmt.";
        }

        if (nowUtc > last + options.MaxGap)
        {
            return $"Der letzte Eintrag im Protokoll ist vom {Display.Timestamp(last)}, die Uhr dieses Rechners steht auf {shown}. "
                   + "Bestätige unter „Archiv → Kontrolle“, dass das heutige Datum stimmt.";
        }

        return null;
    }
}

/// <summary>
/// Prüfsumme über alle Spalten eines Belegs in fester Reihenfolge. Sie steht in jedem Protokolleintrag zu diesem Beleg;
/// die Kontrolle rechnet sie nach und findet so jede Änderung, die nicht durch dieses Programm gegangen ist.
/// </summary>
public static class ArchiveDocumentState
{
    public static string Hash(ArchiveDocument d)
    {
        var text = new StringBuilder(512);
        Add(text, d.Id.ToString(CultureInfo.InvariantCulture));
        Add(text, d.Kind.ToString());
        Add(text, d.Size.ToString(CultureInfo.InvariantCulture));
        Add(text, d.Sha256);
        Add(text, d.StoragePath);
        Add(text, Ticks(d.ArchivedAt));
        Add(text, d.ArchivedBy);
        Add(text, d.Source.ToString());
        Add(text, d.FactsFromFile ? "1" : "0");
        Add(text, d.FormatLabel);
        Add(text, d.OriginalFileName);
        Add(text, d.SourceDetail);
        Add(text, Date(d.RetainUntil));
        Add(text, d.Direction.ToString());
        Add(text, d.DocumentType.ToString());
        Add(text, d.Partner);
        Add(text, d.InvoiceNumber);
        Add(text, Date(d.InvoiceDate));
        // Ohne angehängte Nullen: 119, 119.0 und 119.00 sind derselbe Betrag und kommen je nach Weg verschieden zurück.
        Add(text, d.GrossAmount?.ToString("0.############################", CultureInfo.InvariantCulture));
        Add(text, d.Currency);
        Add(text, d.Note);
        Add(text, Ticks(d.BookedAt));
        Add(text, d.BookedBy);
        Add(text, Ticks(d.VoidedAt));
        Add(text, d.VoidedBy);
        Add(text, d.VoidReason);
        Add(text, d.ValidationState.ToString());
        Add(text, Ticks(d.ValidatedAt));
        Add(text, Ticks(d.DisposedAt));
        Add(text, d.DisposedBy);
        return ArchiveHash.Sha256Hex(Encoding.UTF8.GetBytes(text.ToString()));
    }

    // „Länge:Wert“ wie in der Kette des Protokolls; ein fehlender Wert ist etwas anderes als ein leerer.
    private static void Add(StringBuilder text, string? value)
    {
        if (value is null)
        {
            text.Append("-\n");
        }
        else
        {
            text.Append(Encoding.UTF8.GetByteCount(value).ToString(CultureInfo.InvariantCulture)).Append(':').Append(value).Append('\n');
        }
    }

    private static string? Ticks(DateTime? value) => value?.Ticks.ToString(CultureInfo.InvariantCulture);

    private static string? Date(DateOnly? value) => value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>Macht aus einem Protokolleintrag einen deutschen Satz für die Oberfläche und die CSV-Datei.</summary>
public static class JournalText
{
    public static string Title(ArchiveAction action) => action switch
    {
        ArchiveAction.DocumentArchived => "Archiviert",
        ArchiveAction.DetailsChanged => "Angaben geändert",
        ArchiveAction.Booked => "Gebucht",
        ArchiveAction.BookingRevoked => "Buchung zurückgenommen",
        ArchiveAction.Voided => "Als irrtümlich markiert",
        ArchiveAction.VoidRevoked => "Markierung „irrtümlich“ entfernt",
        ArchiveAction.RetentionExtended => "Aufbewahrung verlängert",
        ArchiveAction.Validated => "Geprüft",
        ArchiveAction.Disposed => "Nach Fristende gelöscht",
        ArchiveAction.Exported => "Exportiert",
        ArchiveAction.IntegrityChecked => "Archiv kontrolliert",
        ArchiveAction.BackupCreated => "Gesichert",
        ArchiveAction.SealSent => "Siegel gesendet",
        ArchiveAction.GuardsRestored => "Sperren der Datenbank wiederhergestellt",
        ArchiveAction.FileRestored => "Datei wieder eingesetzt",
        ArchiveAction.ClockConfirmed => "Datum bestätigt",
        ArchiveAction.DataRestored => "Sicherung zurückgespielt",
        ArchiveAction.BackupRestarted => "Sicherung neu begonnen",
        ArchiveAction.SettingsChanged => "Einstellungen geändert",
        ArchiveAction.UserCreated => "Benutzer angelegt",
        ArchiveAction.UserChanged => "Benutzer geändert",
        ArchiveAction.PasswordReset => "Passwort neu gesetzt",
        ArchiveAction.ImportFinished => "Bestand übernommen",
        ArchiveAction.BackupFailed => "Sicherung fehlgeschlagen",
        ArchiveAction.StraySetAside => "Datei ohne Beleg aussortiert",
        ArchiveAction.ImportStarted => "Übernahme des Bestands begonnen",
        ArchiveAction.LossConfirmed => "Verlust der Datei bestätigt",
        ArchiveAction.CompanyChanged => "Firmendaten geändert",
        ArchiveAction.MailSettingsChanged => "Versand geändert",
        ArchiveAction.InvoiceSent => "Per E-Mail versendet",
        ArchiveAction.DraftDeleted => "Rechnungsentwurf gelöscht",
        _ => action.ToString(),
    };

    /// <summary>
    /// Einträge aus der Verwaltung: Ihre Einzelheiten (Ordner, Adressen, Konten) sieht nur der Administrator. Dass es den
    /// Eintrag gibt, wer ihn ausgelöst hat und seine Prüfsumme bleiben für alle sichtbar.
    /// </summary>
    public static bool IsAdministrative(ArchiveAction action) => action is ArchiveAction.SettingsChanged or ArchiveAction.UserCreated
        or ArchiveAction.UserChanged or ArchiveAction.PasswordReset or ArchiveAction.BackupCreated or ArchiveAction.BackupRestarted
        or ArchiveAction.SealSent or ArchiveAction.DataRestored or ArchiveAction.ImportStarted or ArchiveAction.ImportFinished or ArchiveAction.BackupFailed
        or ArchiveAction.MailSettingsChanged;

    /// <summary>Einzelheiten des Eintrags in einer Zeile; leer, wenn der Titel alles sagt.</summary>
    public static string Details(ArchiveJournalEntry entry)
    {
        if (entry.DataJson is null)
        {
            return "Einzelheiten mit dem Beleg gelöscht";
        }

        try
        {
            using var document = JsonDocument.Parse(entry.DataJson);
            var data = document.RootElement;
            return Join(Describe(entry.Action, data), Deferred(data));
        }
        catch (JsonException)
        {
            return "";
        }
    }

    /// <summary>Nachgetragen, weil das Protokoll der Uhr damals nicht traute – dann zeigt der Eintrag, wo sie stand.</summary>
    private static string? Deferred(JsonElement data) =>
        DateTime.TryParseExact(Text(data, PendingEntries.ClockProperty), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var clock)
            ? $"nachgetragen, die Uhr stand auf {Display.Timestamp(clock)}"
            : null;

    private static string Describe(ArchiveAction action, JsonElement data) => action switch
    {
        ArchiveAction.DocumentArchived => Join(Text(data, "file"), KindLabel(Text(data, "kind")), SourceLabel(Text(data, "source")),
            Text(data, "retainUntil") is { } until ? $"Aufbewahrung bis {German(until)}" : null,
            Flag(data, "incomplete") == true ? "sah unvollständig aus" : null,
            Flag(data, "acceptable") is { } acceptable ? (acceptable ? "amtlich geprüft" : "amtliche Prüfung nicht bestanden") : null),
        ArchiveAction.DetailsChanged or ArchiveAction.SettingsChanged or ArchiveAction.UserChanged or ArchiveAction.CompanyChanged
            or ArchiveAction.MailSettingsChanged => Changes(data),
        ArchiveAction.Voided or ArchiveAction.LossConfirmed => Text(data, "reason") ?? "",
        ArchiveAction.RetentionExtended => Join($"{German(Text(data, "from"))} → {German(Text(data, "to"))}", Text(data, "reason")),
        ArchiveAction.Validated => Flag(data, "acceptable") == true
            ? Join("gültig", Count(data, "warnings", "Warnung", "Warnungen"))
            : Join("nicht gültig", Count(data, "errors", "Fehler", "Fehler"), Count(data, "warnings", "Warnung", "Warnungen")),
        ArchiveAction.Exported => Join(Period(Text(data, "from"), Text(data, "to")), Count(data, "documents", "Beleg", "Belege"),
            Count(data, "missing", "Datei fehlte oder war verändert", "Dateien fehlten oder waren verändert")),
        ArchiveAction.IntegrityChecked => Join(Count(data, "documents", "Beleg", "Belege"),
            Number(data, "problems") is > 0 and var problems ? (problems == 1 ? "1 Auffälligkeit" : $"{problems} Auffälligkeiten") : "in Ordnung"),
        ArchiveAction.BackupCreated or ArchiveAction.BackupFailed => Join(Text(data, "target"), Text(data, "result")),
        ArchiveAction.SealSent => Text(data, "recipient") ?? "",
        ArchiveAction.GuardsRestored => Join(Text(data, "guards"), Flag(data, "afterUpdate") == true ? "nach einem unterbrochenen Update" : null),
        ArchiveAction.DataRestored => Join(Text(data, "snapshot"), Text(data, "seal") is { } restoredSeal ? $"Siegel {restoredSeal}" : null),
        ArchiveAction.BackupRestarted => Text(data, "target") ?? "",
        ArchiveAction.FileRestored => Text(data, "from") ?? "",
        ArchiveAction.StraySetAside => Join(Text(data, "path"), Text(data, "sha256") is { } strayHash ? $"SHA-256 {strayHash}" : null),
        ArchiveAction.UserCreated => Join(Text(data, "email"), RoleLabel(Text(data, "role"))),
        ArchiveAction.PasswordReset => Text(data, "email") ?? "",
        ArchiveAction.InvoiceSent => Text(data, "recipient") is { } recipient ? $"an {recipient}" : "",
        ArchiveAction.DraftDeleted => Join(Text(data, "number"), Text(data, "partner"),
            data.TryGetProperty("grossAmount", out var gross) && gross.TryGetDecimal(out var amount) ? GermanFormat.Money(amount) : null),
        ArchiveAction.ImportStarted => Join(Text(data, "folder"), Count(data, "files", "Datei", "Dateien"),
            Enum.TryParse<ArchiveDirection>(Text(data, "direction"), out var direction) ? direction.Label() : null),
        ArchiveAction.ImportFinished => Join(Text(data, "folder"), Count(data, "archived", "archiviert", "archiviert"),
            Count(data, "duplicates", "schon vorhanden", "schon vorhanden"), Count(data, "redirected", "umgestellt", "umgestellt"),
            Count(data, "rejected", "abgelehnt", "abgelehnt"),
            Count(data, "skipped", "übergangen", "übergangen"), Flag(data, "complete") == false ? "nicht zu Ende gelaufen" : null),
        _ => "",
    };

    private static string Changes(JsonElement data)
    {
        if (!data.TryGetProperty("changes", out var changes) || changes.ValueKind != JsonValueKind.Object)
        {
            return Text(data, "email") ?? "";
        }

        var parts = new List<string>();
        if (Text(data, "email") is { } email)
        {
            parts.Add(email);
        }

        foreach (var change in changes.EnumerateObject())
        {
            if (change.Value.ValueKind != JsonValueKind.Array || change.Value.GetArrayLength() != 2)
            {
                continue;
            }

            var before = Value(change.Name, change.Value[0]);
            var after = Value(change.Name, change.Value[1]);
            // Das Passwort und lange Texte stehen nicht im Protokoll – nur, was mit ihnen geschah.
            parts.Add(change.Name is "password" or "bodyTemplate" or "logo" ? $"{FieldLabel(change.Name)}: {after}" : $"{FieldLabel(change.Name)}: {before} → {after}");
        }

        return string.Join(" · ", parts);
    }

    private static string Value(string field, JsonElement value)
    {
        var text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "ja",
            JsonValueKind.False => "nein",
            _ => null,
        };

        if (string.IsNullOrEmpty(text))
        {
            return "–";
        }

        return field switch
        {
            "invoiceDate" or "retainUntil" => German(text),
            "grossAmount" when decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) =>
                amount.ToString("#,##0.00", GermanFormat.Culture),
            "documentType" when Enum.TryParse<ArchiveDocumentType>(text, out var type) => type.Label(),
            "direction" when Enum.TryParse<ArchiveDirection>(text, out var direction) => direction.Label(),
            "role" => RoleLabel(text) ?? text,
            "retentionYears" => $"{text} Jahre",
            "defaultPaymentDays" => $"{text} Tage",
            "defaultFormat" when Enum.TryParse<EInvoiceFormat>(text, out var format) => format.Label(),
            "security" when Enum.TryParse<SmtpSecurity>(text, out var security) => security.Label(),
            "transport" when Enum.TryParse<MailTransport>(text, out var transport) => transport.Label(),
            "isSmallBusiness" or "usesCashAccounting" or "watchFolderEnabled" or "isActive" or "password" or "clientSecret" or "bodyTemplate" or "logo" => text,
            _ => $"„{text}“",
        };
    }

    private static string FieldLabel(string field) => field switch
    {
        "partner" => "Lieferant/Kunde",
        "invoiceNumber" => "Rechnungsnummer",
        "invoiceDate" => "Rechnungsdatum",
        "grossAmount" => "Betrag",
        "currency" => "Währung",
        "documentType" => "Art",
        "direction" => "Richtung",
        "note" => "Notiz",
        "retainUntil" => "Aufbewahrung bis",
        "retentionYears" => "Aufbewahrung",
        "backupFolder" => "Sicherungsordner",
        "backupTarget" => "Sicherungsziel",
        "watchFolder" => "Eingangsordner",
        "watchFolderEnabled" => "Eingangsordner aktiv",
        "sealRecipient" => "Siegel an",
        "email" => "E-Mail",
        "role" => "Rolle",
        "displayName" => "Name",
        "isActive" => "Aktiv",
        "companyName" => "Firmenname",
        "street" => "Straße",
        "postalCode" => "PLZ",
        "city" => "Ort",
        "countryCode" => "Land",
        "vatId" => "USt-IdNr.",
        "taxNumber" => "Steuernummer",
        "contactName" => "Ansprechperson",
        "phone" => "Telefon",
        "iban" => "IBAN",
        "bic" => "BIC",
        "bankName" => "Bank",
        "accountHolder" => "Kontoinhaber",
        "isSmallBusiness" => "Kleinunternehmer",
        "legalSeat" => "Sitz",
        "registerCourt" => "Registergericht",
        "registerNumber" => "Registernummer",
        "management" => "Geschäftsführung",
        "creditorId" => "Gläubiger-ID",
        "usesCashAccounting" => "Versteuerung nach vereinnahmten Entgelten",
        "logo" => "Logo",
        "invoiceNumberPrefix" => "Vorsatz der Rechnungsnummer",
        "nextInvoiceNumber" => "Nächste Rechnungsnummer",
        "defaultPaymentDays" => "Zahlungsziel",
        "defaultFormat" => "Format",
        "transport" => "Versand über",
        "tenantId" => "Verzeichnis-ID",
        "clientId" => "Anwendungs-ID",
        "clientSecret" => "Geheimer Schlüssel",
        "mailbox" => "Postfach",
        "host" => "Server",
        "port" => "Port",
        "security" => "Verschlüsselung",
        "userName" => "Benutzername",
        "password" => "Passwort",
        "senderName" => "Absender",
        "senderEmail" => "Absenderadresse",
        "subjectTemplate" => "Betreff",
        "bodyTemplate" => "Text der Mail",
        _ => field,
    };

    private static string? KindLabel(string? kind) => Enum.TryParse<ArchiveFileKind>(kind, out var parsed) ? parsed.Label() : kind;

    private static string? SourceLabel(string? source) => source switch
    {
        nameof(ArchiveSource.Folder) => "aus dem Eingangsordner",
        nameof(ArchiveSource.Dispatch) => "eigene Rechnung",
        nameof(ArchiveSource.Import) => "aus dem Bestand",
        _ => null,
    };

    private static string? RoleLabel(string? role) => Enum.TryParse<UserRole>(role, out var parsed) ? parsed.Label() : role;

    private static bool? Flag(JsonElement data, string name) => data.TryGetProperty(name, out var value)
        ? value.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null }
        : null;

    private static string? Text(JsonElement data, string name) =>
        data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? Number(JsonElement data, string name) =>
        data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : null;

    private static string? Count(JsonElement data, string name, string one, string many) =>
        Number(data, name) is { } count and > 0 ? $"{count} {(count == 1 ? one : many)}" : null;

    private static string? Period(string? from, string? to) => (from, to) switch
    {
        (null, null) => "alle Belege",
        (not null, null) => $"ab {German(from)}",
        (null, not null) => $"bis {German(to)}",
        _ => $"{German(from)} – {German(to)}",
    };

    private static string German(string? isoDate) =>
        DateOnly.TryParseExact(isoDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? GermanFormat.Date(date) : isoDate ?? "";

    private static string Join(params string?[] parts) => string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
}
