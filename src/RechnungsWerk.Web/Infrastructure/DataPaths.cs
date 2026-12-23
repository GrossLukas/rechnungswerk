using System.Globalization;
using Microsoft.Data.Sqlite;

namespace RechnungsWerk.Web.Infrastructure;

/// <summary>
/// Datenordner der Anwendung (Einstellung „Data:Path“, im Container /data): SQLite-Datenbank, archivierte Belege,
/// DataProtection-Schlüssel und der Einrichtungscode liegen gemeinsam hier und gehören zusammen in die Sicherung.
/// </summary>
public sealed class DataPaths
{
    public const string ConfigKey = "Data:Path";

    /// <param name="root">Der Datenordner.</param>
    /// <param name="create">Falsch, wenn nur nachgesehen wird – etwa ob noch eine Instanz läuft. Dann entsteht kein Ordner.</param>
    public DataPaths(string root, bool create = true)
    {
        Root = Path.GetFullPath(root);
        if (create)
        {
            Directory.CreateDirectory(Root);
            Directory.CreateDirectory(Keys);
        }
    }

    public string Root { get; }
    public string Database => Path.Combine(Root, "rechnungswerk.db");
    public string Keys => Path.Combine(Root, "keys");
    public string SetupCode => Path.Combine(Root, "setup-code.txt");

    /// <summary>Archivierte Belege im Originalformat, nach Jahr abgelegt; der Dateiname ist die SHA-256-Prüfsumme.</summary>
    public string Archive => Path.Combine(Root, "archive");

    /// <summary>
    /// Zwischendateien (z. B. ein Export, bevor er heruntergeladen ist). Im Datenordner statt in /tmp: Dort hat der
    /// Container nur Arbeitsspeicher, und Umbenennen in den Archivordner bleibt auf demselben Laufwerk.
    /// </summary>
    public string Temp => Path.Combine(Root, "tmp");

    /// <summary>Protokolldateien des Windows-Programms; im Container geht das Protokoll an Docker.</summary>
    public string Logs => Path.Combine(Root, "logs");

    public string ConnectionString => new SqliteConnectionStringBuilder
    {
        DataSource = Database,
        Mode = SqliteOpenMode.ReadWriteCreate,
        Cache = SqliteCacheMode.Private,
        // Damit die Löschsperren des Archivs auch dann greifen, wenn SQLite eine Zeile beim Ersetzen entfernt.
        RecursiveTriggers = true,
    }.ToString();

    /// <summary>Für die Tests: gemessener freier Platz statt des wirklichen.</summary>
    internal Func<long?>? MeasuredFreeBytes { get; set; }

    /// <summary>Freier Platz auf dem Datenträger des Datenordners; <c>null</c>, wenn er sich nicht ermitteln lässt.</summary>
    public long? FreeBytes()
    {
        if (MeasuredFreeBytes is { } measured)
        {
            return measured();
        }

        try
        {
            return new DriveInfo(Root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reserve, unter der das Archiv nichts mehr annimmt: Ein voller Datenträger hielte auch Datenbank und Protokoll an –
    /// und Platz schaffen kann hier niemand, weil Belege bis zum Fristende bleiben.
    /// </summary>
    public const long ReserveBytes = 512L * 1024 * 1024;

    /// <param name="configuration">Einstellungen; „Data:Path“ gewinnt immer.</param>
    /// <param name="environment">Für den Ordner der Anwendung.</param>
    /// <param name="desktop">Windows-Programm: Ohne Einstellung liegen die Daten im Benutzerprofil statt im Programmordner.</param>
    /// <param name="create">Den Ordner anlegen, wenn er fehlt.</param>
    public static DataPaths FromConfiguration(IConfiguration configuration, IHostEnvironment environment, bool desktop = false, bool create = true)
    {
        var configured = configuration[ConfigKey];
        if (string.IsNullOrWhiteSpace(configured) && desktop)
        {
            return new DataPaths(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RechnungsWerk"), create);
        }

        var path = string.IsNullOrWhiteSpace(configured) ? "App_Data" : configured.Trim();
        return new DataPaths(Path.IsPathRooted(path) ? path : Path.Combine(environment.ContentRootPath, path), create);
    }
}

/// <summary>
/// Hält den Datenordner für genau einen Prozess. Zwei Programme auf derselben Datenbank würden sich gegenseitig das
/// Protokoll zerreißen; und ein Befehl wie „--wiederherstellen“ darf nie neben einer laufenden Anwendung arbeiten.
/// </summary>
public sealed class DataLock : IDisposable
{
    private const string LockFile = "rechnungswerk.lock";
    private const string ProcessFile = "rechnungswerk.pid";

    private readonly FileStream handle;
    private readonly string processFile;
    private bool released;

    private DataLock(FileStream handle, string processFile)
    {
        this.handle = handle;
        this.processFile = processFile;
    }

    /// <summary>
    /// Gibt <c>null</c> zurück, wenn ein anderer Prozess den Datenordner schon hält – oder wenn sich dort gar nicht
    /// schreiben lässt; dann nennt <paramref name="problem"/> den Grund.
    /// </summary>
    public static DataLock? TryAcquire(DataPaths paths, out string? problem)
    {
        problem = null;
        FileStream handle;
        try
        {
            handle = new FileStream(Path.Combine(paths.Root, LockFile), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException ex) when (IsHeld(ex))
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Schreibgeschützt eingehängt, voll, kein Recht: Hier läuft nichts – es lässt sich nur nicht schreiben.
            problem = $"In den Datenordner {paths.Root} lässt sich nicht schreiben: {ex.Message}";
            return null;
        }

        var processFile = Path.Combine(paths.Root, ProcessFile);
        try
        {
            File.WriteAllText(processFile, Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Ohne die Nummer wartet „--beenden“ nur, bis die Sperre frei ist.
        }

        return new DataLock(handle, processFile);
    }

    public static DataLock? TryAcquire(DataPaths paths) => TryAcquire(paths, out _);

    /// <summary>Hält ein anderer Prozess die Datei? Windows meldet eine Freigabeverletzung, Unix „würde blockieren“.</summary>
    private static bool IsHeld(IOException exception) => OperatingSystem.IsWindows()
        ? exception.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021)
        : exception.HResult is 11 or 35;

    /// <summary>Prozessnummer dessen, der den Datenordner hält. Verlässlich nur, solange er gehalten wird.</summary>
    public static int? HolderProcessId(DataPaths paths)
    {
        try
        {
            return int.TryParse(File.ReadAllText(Path.Combine(paths.Root, ProcessFile)), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        // Ein zweites Mal darf nichts mehr geschehen: Die Datei mit der Nummer gehört dann womöglich schon der nächsten Instanz.
        if (released)
        {
            return;
        }

        released = true;
        try
        {
            File.Delete(processFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Bleibt liegen; die nächste Instanz überschreibt sie.
        }

        handle.Dispose();
    }
}
