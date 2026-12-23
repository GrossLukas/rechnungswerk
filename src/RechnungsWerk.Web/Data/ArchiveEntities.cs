using RechnungsWerk.Core.Archive;
using RechnungsWerk.Web.Infrastructure;

namespace RechnungsWerk.Web.Data;

/// <summary>Woher ein Beleg ins Archiv kam.</summary>
public enum ArchiveSource
{
    /// <summary>Von einer angemeldeten Person hochgeladen.</summary>
    Upload,

    /// <summary>Aus dem Eingangsordner übernommen (Scanner, Mail-Regel).</summary>
    Folder,

    /// <summary>Beim Versand einer eigenen Rechnung abgelegt.</summary>
    Dispatch,

    /// <summary>Aus einem vorhandenen Bestand übernommen (Ordner mit Unterordnern).</summary>
    Import,
}

public enum ArchiveValidationState
{
    NotChecked,
    Valid,
    Invalid,
}

/// <summary>
/// Ein archivierter Beleg. Die Datei selbst liegt unverändert im Datenordner; diese Zeile beschreibt sie.
/// Welche Spalten sich nie oder nur in eine Richtung ändern dürfen, erzwingt die Datenbank selbst (siehe
/// <see cref="ArchiveGuards"/>) – auch gegen Fehler in diesem Programm. Änderungen an den übrigen Spalten schreibt das
/// Programm ins Protokoll; die Kontrolle findet, was daran vorbei geändert wurde.
/// </summary>
public sealed class ArchiveDocument
{
    /// <summary>Fortlaufende Belegnummer.</summary>
    public int Id { get; set; }

    // ----- unveränderlich -----
    public ArchiveFileKind Kind { get; set; }
    public long Size { get; set; }

    /// <summary>SHA-256 der Datei in Hex. Dieselbe Datei gibt es nur einmal im Archiv (gelöschte Belege ausgenommen).</summary>
    public string Sha256 { get; set; } = "";

    /// <summary>Ort der Datei unter dem Archivordner, z. B. „2026/ab12….pdf“.</summary>
    public string StoragePath { get; set; } = "";

    public DateTime ArchivedAt { get; set; }
    public string ArchivedBy { get; set; } = "";
    public ArchiveSource Source { get; set; }

    /// <summary>Die Angaben stammen aus der Datei (E-Rechnung) und lassen sich nicht ändern.</summary>
    public bool FactsFromFile { get; set; }

    /// <summary>Bei E-Rechnungen das erkannte Format, z. B. „XRechnung 3.0 (UBL)“.</summary>
    public string? FormatLabel { get; set; }

    // ----- unveränderlich bis zur Aussonderung -----
    public string OriginalFileName { get; set; } = "";

    /// <summary>Einzelheiten zur Herkunft, z. B. der Dateiname im Eingangsordner oder die Nummer der versendeten Rechnung.</summary>
    public string? SourceDetail { get; set; }

    // ----- nur verlängerbar -----
    /// <summary>Letzter Tag der Aufbewahrungsfrist. Vorher lässt sich der Beleg von niemandem aussondern.</summary>
    public DateOnly RetainUntil { get; set; }

    // ----- Angaben: änderbar mit Protokolleintrag, bei E-Rechnungen gesperrt -----
    public ArchiveDirection Direction { get; set; }
    public ArchiveDocumentType DocumentType { get; set; }

    /// <summary>Lieferant (Eingang) oder Kunde (Ausgang).</summary>
    public string? Partner { get; set; }

    public string? InvoiceNumber { get; set; }
    public DateOnly? InvoiceDate { get; set; }
    public decimal? GrossAmount { get; set; }
    public string? Currency { get; set; }

    // ----- Bearbeitung: änderbar mit Protokolleintrag -----
    public string? Note { get; set; }
    public DateTime? BookedAt { get; set; }
    public string? BookedBy { get; set; }
    public DateTime? VoidedAt { get; set; }
    public string? VoidedBy { get; set; }
    public string? VoidReason { get; set; }
    public ArchiveValidationState ValidationState { get; set; }
    public DateTime? ValidatedAt { get; set; }

    // ----- Aussonderung nach Fristende: einmalig -----
    public DateTime? DisposedAt { get; set; }
    public string? DisposedBy { get; set; }

    public bool IsBooked => BookedAt is not null;
    public bool IsVoided => VoidedAt is not null;
    public bool IsDisposed => DisposedAt is not null;

    /// <summary>
    /// Aus einem vorhandenen Bestand übernommen: längst geprüft und gebucht, bevor es dieses Archiv gab. Solche Belege
    /// stehen nicht in den Listen dessen, was noch zu tun ist.
    /// </summary>
    public bool IsStock => Source == ArchiveSource.Import;

    /// <summary>
    /// Für die Suche fehlt noch etwas: Lieferant und Datum braucht jeder Beleg, Rechnungen und Gutschriften zusätzlich
    /// Nummer und Betrag. Dieselbe Regel steht als Abfrage in <see cref="Services.ArchiveService"/>.
    /// </summary>
    public bool LacksDetails => !FactsFromFile && !IsDisposed && !IsStock
        && (Partner is null || InvoiceDate is null
            || (DocumentType != ArchiveDocumentType.Other && (InvoiceNumber is null || GrossAmount is null)));

    /// <summary>Davor gab es keine Rechnung, die hier noch jemand archiviert.</summary>
    public const int EarliestInvoiceYear = 1990;

    /// <summary>
    /// Kann das Rechnungsdatum stimmen? In einer fremden E-Rechnung steht, was ihr Absender hineingeschrieben hat – auch
    /// das Jahr 0001 oder 9999. Dieselbe Regel steht als Abfrage in <see cref="Services.ArchivePeriods"/>.
    /// </summary>
    public bool HasUsableInvoiceDate => InvoiceDate is { } date && date.Year >= EarliestInvoiceYear && date.Year <= ArchivedAt.Year + 1;

    /// <summary>
    /// Der Tag, unter dem der Beleg einsortiert wird – in der Auswahl nach Jahr, im Export und in dessen Ordnern: das
    /// Rechnungsdatum, sonst der Tag des Archivierens in Deutschland.
    /// </summary>
    public DateOnly FiledUnder => HasUsableInvoiceDate ? InvoiceDate!.Value : DateOnly.FromDateTime(Display.ToGermanTime(ArchivedAt));

    /// <summary>
    /// Titel in Listen und im Seitenkopf: der Name des Gegenübers, sonst „Beleg 123“ – Scans heißen alle ähnlich, ihr
    /// Dateiname steht deshalb nur in der Zeile darunter.
    /// </summary>
    public string Title => string.IsNullOrWhiteSpace(Partner) ? $"Beleg {Id}" : Partner;
}

/// <summary>
/// Ein Eintrag im Protokoll des Archivs. Einträge werden nur angefügt und sind über Prüfsummen verkettet
/// (siehe <see cref="JournalChain"/>).
/// </summary>
public sealed class ArchiveJournalEntry
{
    /// <summary>Lückenlos ab 1; die Datenbank lehnt jede andere Nummer als „letzte + 1“ ab.</summary>
    public long Sequence { get; set; }

    public int Version { get; set; }
    public DateTime At { get; set; }

    /// <summary>E-Mail-Adresse des Kontos oder der Name des Systemteils (z. B. „Eingangsordner“).</summary>
    public string Actor { get; set; } = "";

    public ArchiveAction Action { get; set; }
    public int? DocumentId { get; set; }

    /// <summary>Einzelheiten als JSON. Wird beim Aussondern des Belegs geleert; die Kette läuft über <see cref="DataHash"/>.</summary>
    public string? DataJson { get; set; }

    public string DataHash { get; set; } = "";
    public string PreviousHash { get; set; } = "";
    public string Hash { get; set; } = "";
}

public enum ArchiveAction
{
    DocumentArchived,
    DetailsChanged,
    Booked,
    BookingRevoked,
    Voided,
    VoidRevoked,
    RetentionExtended,
    Validated,
    Disposed,
    Exported,
    IntegrityChecked,
    BackupCreated,
    SealSent,
    GuardsRestored,

    /// <summary>Eine fehlende oder beschädigte Datei wurde durch eine Kopie mit derselben Prüfsumme ersetzt.</summary>
    FileRestored,

    /// <summary>Die Verwaltung hat bestätigt, dass das Datum des Rechners stimmt.</summary>
    ClockConfirmed,

    /// <summary>Der Datenbestand stammt aus einer zurückgespielten Sicherung.</summary>
    DataRestored,

    /// <summary>Die Sicherung wurde nach einer Abweichung bewusst neu begonnen.</summary>
    BackupRestarted,
    SettingsChanged,
    UserCreated,
    UserChanged,
    PasswordReset,

    /// <summary>Eine Übernahme vorhandener Rechnungen aus einem Ordner ist zu Ende.</summary>
    ImportFinished,

    /// <summary>Eine Sicherung ist nicht gelungen. Steht einmal da, nicht bei jedem weiteren Versuch mit demselben Ergebnis.</summary>
    BackupFailed,

    /// <summary>Eine Datei im Archivordner, die zu keinem Beleg gehört, wurde aus dem Archivordner herausgenommen.</summary>
    StraySetAside,

    /// <summary>Eine Übernahme vorhandener Rechnungen hat begonnen.</summary>
    ImportStarted,

    /// <summary>Ein Administrator hat bestätigt, dass die Datei eines Belegs verloren ist – mit Grund.</summary>
    LossConfirmed,

    /// <summary>Angaben unter „Einstellungen → Firma“ wurden geändert.</summary>
    CompanyChanged,

    /// <summary>Der Zugang für den Versand wurde geändert.</summary>
    MailSettingsChanged,

    /// <summary>Eine gestellte Rechnung ging per E-Mail an den Kunden.</summary>
    InvoiceSent,

    /// <summary>Ein Entwurf mit Rechnungsnummer wurde gelöscht; seine Nummer fehlt im Nummernkreis.</summary>
    DraftDeleted,
}

/// <summary>Einstellungen und letzter Zustand des Archivs. Es gibt genau einen Datensatz.</summary>
public sealed class ArchiveSettings
{
    public const int SingletonId = 1;

    public int Id { get; set; } = SingletonId;

    /// <summary>Aufbewahrungsjahre für neu archivierte Belege; bestehende Fristen ändert die Einstellung nicht.</summary>
    public int RetentionYears { get; set; } = RetentionRules.DefaultYears;

    /// <summary>Zielordner der automatischen Sicherung, z. B. eine zweite Platte oder ein eingehängter Ordner.</summary>
    public string? BackupFolder { get; set; }

    /// <summary>
    /// Kennung, die beim Einrichten in den Sicherungsordner geschrieben wird. Fehlt sie dort, ist das Laufwerk nicht
    /// eingehängt oder der Ordner ein anderer – dann wird nicht gesichert, statt an die falsche Stelle zu schreiben.
    /// </summary>
    public string? BackupMarker { get; set; }

    public bool WatchFolderEnabled { get; set; }

    /// <summary>Eingangsordner, aus dem neue Dateien archiviert werden.</summary>
    public string? WatchFolder { get; set; }

    /// <summary>Adresse außerhalb des Servers, an die täglich das Siegel geht.</summary>
    public string? SealRecipient { get; set; }

    // ----- Zustand der täglichen Wartung -----
    public DateTime? LastMaintenanceAt { get; set; }
    public DateTime? LastIntegrityAt { get; set; }
    public bool? LastIntegrityOk { get; set; }
    public string? LastIntegritySummary { get; set; }
    public DateTime? LastBackupAt { get; set; }

    /// <summary>Beginn der letzten Sicherung, die vollständig gelungen ist.</summary>
    public DateTime? LastBackupSuccessAt { get; set; }

    /// <summary>
    /// Bis zu diesem Protokolleintrag reicht die letzte gelungene Sicherung. Was danach steht, ist noch ungesichert – das
    /// sagt die Nummer, nicht die Uhr: Eine vorgegangene Uhr ließe Neues sonst für alt halten oder Altes für neu.
    /// </summary>
    public long? LastBackupSequence { get; set; }

    /// <summary>Bis zu diesem Protokolleintrag reichte der letzte Lauf, der am Ziel ankam – auch ein misslungener.</summary>
    public long? LastBackupAttemptSequence { get; set; }

    public bool? LastBackupOk { get; set; }
    public string? LastBackupSummary { get; set; }
    public DateTime? LastSealAt { get; set; }
    public string? LastSealError { get; set; }
}
