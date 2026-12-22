using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace RechnungsWerk.Web.Infrastructure;

/// <summary>
/// Einstellungen des Windows-Programms. Dort läuft RechnungsWerk ohne Docker auf dem eigenen Rechner: Daten im
/// Benutzerprofil, erreichbar nur über localhost, der Browser öffnet sich von selbst.
/// </summary>
/// <param name="Enabled">Läuft als Windows-Programm.</param>
/// <param name="Port">Wunschport auf localhost.</param>
/// <param name="OpenBrowser">Beim Start die Seite öffnen.</param>
public sealed record DesktopSettings(bool Enabled, int Port, bool OpenBrowser)
{
    public const int DefaultPort = 5036;

    /// <summary>Eigenes Fenster und Meldungen zeigen. Aus nur für unbeaufsichtigte Läufe – dann steht alles in der Ausgabe.</summary>
    public bool Window { get; init; } = true;

    /// <summary>Mit dem Fenster in der Taskleiste starten – so ruft der Autostart das Programm auf.</summary>
    public bool Minimized { get; init; }

    public string Url => $"http://localhost:{Port.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>Das Windows-Paket wird mit dieser Kennzeichnung gebaut (siehe build/package-windows.ps1).</summary>
    public static bool IsDesktopBuild { get; } = typeof(DesktopSettings).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Any(a => a.Key == "RechnungsWerk.Desktop" && string.Equals(a.Value, "true", StringComparison.OrdinalIgnoreCase));

    public static DesktopSettings From(IConfiguration configuration)
    {
        var enabled = bool.TryParse(configuration["Desktop:Enabled"], out var configured) ? configured : IsDesktopBuild;
        var port = int.TryParse(configuration["Desktop:Port"], NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is > 0 and < 65536
            ? number
            : DefaultPort;
        var openBrowser = !bool.TryParse(configuration["Desktop:OpenBrowser"], out var open) || open;
        return new DesktopSettings(enabled, port, openBrowser)
        {
            Window = !bool.TryParse(configuration["Desktop:Window"], out var window) || window,
            Minimized = bool.TryParse(configuration["Desktop:Minimized"], out var minimized) && minimized,
        };
    }

    /// <summary>Hat jemand ausdrücklich Adressen vorgegeben? Dann gelten die, nicht der Standard des Windows-Programms.</summary>
    public static bool HasExplicitUrls(IConfiguration configuration) =>
        !string.IsNullOrWhiteSpace(configuration["urls"]) || !string.IsNullOrWhiteSpace(configuration["http_ports"])
        || !string.IsNullOrWhiteSpace(configuration["https_ports"]) || configuration.GetSection("Kestrel:Endpoints").GetChildren().Any();
}

/// <summary>
/// Die Bitte an das laufende Windows-Programm, sich zu beenden (<c>RechnungsWerk.exe --beenden</c>, z. B. vom Installer
/// vor einem Update). Sie liegt als Datei im Datenordner: Dort darf nur das eigene Windows-Konto schreiben. Ein benanntes
/// Signal des Systems könnte dagegen jedes Konto am selben Rechner vorab anlegen – und das Programm damit am Start
/// hindern oder gleich wieder beenden. Ob überhaupt eine Instanz läuft, sagt allein die Sperre des Datenordners
/// (<see cref="DataLock"/>).
/// </summary>
public static class StopRequest
{
    private const string FileName = "beenden.anfrage";

    // Eine ältere Datei stammt von einem Aufruf, der selbst abgebrochen wurde – sie gilt nicht mehr.
    private static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// Bittet die laufende Instanz, sich zu beenden, und wartet, bis ihr Prozess wirklich zu Ende ist – erst dann sind
    /// ihre Dateien frei, etwa für ein Update.
    /// </summary>
    /// <returns>Falsch, wenn sie nach der Wartezeit noch läuft.</returns>
    public static bool Send(DataPaths paths, TimeSpan timeout)
    {
        if (!Directory.Exists(paths.Root))
        {
            // Ohne Datenordner lief hier noch nie etwas – und durch die Frage soll auch keiner entstehen.
            return true;
        }

        var file = Path.Combine(paths.Root, FileName);
        var watch = Stopwatch.StartNew();
        int? holder = null;
        try
        {
            while (true)
            {
                if (DataLock.TryAcquire(paths, out var problem) is { } free)
                {
                    free.Dispose();
                    break;
                }

                if (problem is not null)
                {
                    // In diesen Datenordner lässt sich nicht schreiben – dann läuft dort auch nichts.
                    return true;
                }

                holder ??= DataLock.HolderProcessId(paths);
                if (watch.Elapsed >= timeout)
                {
                    return false;
                }

                // Immer wieder hinlegen: Eine Instanz, die gerade erst startet, sieht die Bitte dann auch. Klappt es einmal
                // nicht (die alte Datei wird gerade erst gelöscht), dann beim nächsten Mal.
                try
                {
                    if (!System.IO.File.Exists(file))
                    {
                        System.IO.File.WriteAllText(file, "");
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Gewartet wird trotzdem weiter: Gehalten wird der Datenordner ja noch.
                }

                Thread.Sleep(Poll);
            }
        }
        finally
        {
            TryDelete(file);
        }

        // Die Sperre ist frei, der Prozess räumt noch auf: Seine Programmdateien sind erst frei, wenn er ganz zu Ende ist.
        return holder is not { } id || id == Environment.ProcessId || HasExited(id, timeout - watch.Elapsed);
    }

    /// <summary>Ruft <paramref name="stop"/> auf, sobald jemand um das Beenden bittet.</summary>
    public static IDisposable Watch(DataPaths paths, Action stop)
    {
        var file = Path.Combine(paths.Root, FileName);
        var asked = 0;
        return new Timer(_ =>
        {
            try
            {
                if (!System.IO.File.Exists(file))
                {
                    return;
                }

                var fresh = DateTime.UtcNow - System.IO.File.GetLastWriteTimeUtc(file) < FreshFor;
                System.IO.File.Delete(file);
                if (fresh && Interlocked.Exchange(ref asked, 1) == 0)
                {
                    stop();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Beim nächsten Blick noch einmal.
            }
        }, null, Poll, Poll);
    }

    private static bool HasExited(int processId, TimeSpan timeout)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            using var current = Process.GetCurrentProcess();
            if (!string.Equals(process.ProcessName, current.ProcessName, StringComparison.OrdinalIgnoreCase))
            {
                // Die Nummer gehört inzwischen einem anderen Programm.
                return true;
            }

            return process.WaitForExit(timeout < TimeSpan.Zero ? TimeSpan.Zero : timeout);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Den Prozess gibt es schon nicht mehr.
            return true;
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            System.IO.File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Eine liegen gebliebene Bitte verfällt von selbst.
        }
    }
}

/// <summary>
/// Merkt sich im Datenordner, auf welchem Port das Windows-Programm gerade läuft. Ein zweiter Start öffnet nur dann den
/// Browser, wenn dort wirklich die eigene Instanz antwortet – nie blind die Seite eines fremden Programms auf dem Port.
/// </summary>
public static class DesktopPort
{
    private static string File(DataPaths paths) => Path.Combine(paths.Root, "desktop.json");

    /// <summary>Der Wunschport, wenn er frei ist – sonst ein freier.</summary>
    public static int Choose(int preferred) => IsFree(preferred) ? preferred : FreePort();

    public static void Write(DataPaths paths, int port)
    {
        try
        {
            System.IO.File.WriteAllText(File(paths),
                JsonSerializer.Serialize(new Entry(port, Environment.ProcessId)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Ohne Datei öffnet ein zweiter Start nur keinen Browser.
        }
    }

    public static void Delete(DataPaths paths)
    {
        try
        {
            System.IO.File.Delete(File(paths));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Bleibt liegen; beim nächsten Lesen zeigt die Prozessnummer, dass niemand mehr läuft.
        }
    }

    /// <summary>Prozessnummer aus der Datei – ohne zu prüfen, ob der Prozess noch lebt.</summary>
    public static int? ReadProcessId(DataPaths paths)
    {
        try
        {
            return JsonSerializer.Deserialize<Entry>(System.IO.File.ReadAllText(File(paths)))?.ProcessId;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Port der laufenden Instanz – nur wenn ihr Prozess noch lebt.</summary>
    public static int? ReadRunning(DataPaths paths)
    {
        try
        {
            var entry = JsonSerializer.Deserialize<Entry>(System.IO.File.ReadAllText(File(paths)));
            if (entry is not { Port: > 0 and < 65536 })
            {
                return null;
            }

            using var process = Process.GetProcessById(entry.ProcessId);
            using var current = Process.GetCurrentProcess();
            return !process.HasExited && string.Equals(process.ProcessName, current.ProcessName, StringComparison.OrdinalIgnoreCase) ? entry.Port : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static bool IsFree(int port)
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            listener.Start();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed record Entry(int Port, int ProcessId);
}

public static class DesktopShell
{
    /// <summary>
    /// Die Seite, die sich beim Start öffnet. Solange noch kein Konto angelegt ist, führt sie zur Einrichtung und bringt
    /// den Einrichtungscode gleich mit – die Person sitzt vor genau dem Rechner, auf dem er liegt. Der Code gilt einmal.
    /// </summary>
    public static string StartUrl(DesktopSettings settings, string? setupCode) =>
        setupCode is null ? settings.Url : $"{settings.Url}/einrichtung?code={Uri.EscapeDataString(setupCode)}";

    public static void OpenBrowser(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            // Kein Standardbrowser: Die Adresse steht im Fenster.
        }
    }

    /// <summary>
    /// Stellt die Ausgabe auf UTF-8, bevor die erste Zeile erscheint – sonst kämen Umlaute je nach Voreinstellung der
    /// Eingabeaufforderung falsch an.
    /// </summary>
    public static void PrepareConsole()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch (IOException)
        {
            // Ohne Konsole gestartet.
        }
    }

    /// <summary>
    /// Zeigt das Programm eigene Fenster? Nicht, wenn seine Ausgabe in eine Datei oder ein anderes Programm geht: Dann
    /// arbeitet ein Skript damit, und niemand säße davor, um ein Fenster zu schließen.
    /// </summary>
    public static bool HasWindow(DesktopSettings settings) =>
        settings is { Enabled: true, Window: true } && OperatingSystem.IsWindows() && Environment.UserInteractive && !IsOutputPiped();

    /// <summary>
    /// Das Fenster, solange RechnungsWerk läuft. Schließen beendet RechnungsWerk; minimieren lässt es in der Taskleiste.
    /// </summary>
    /// <param name="settings">Für die Adresse.</param>
    /// <param name="paths">Für den Datenordner.</param>
    /// <param name="setupCode">Liefert den Einrichtungscode, solange noch kein Konto angelegt ist.</param>
    /// <param name="stop">Beendet die Anwendung.</param>
    /// <param name="stopAndWait">Beendet sie und wartet, bis alles gespeichert ist – beim Herunterfahren von Windows.</param>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static DesktopWindow OpenStatusWindow(DesktopSettings settings, DataPaths paths, Func<string?> setupCode, Action stop, Action stopAndWait)
    {
        const int open = 100;
        void Browse() => OpenBrowser(StartUrl(settings, setupCode()));
        return DesktopWindow.Open(new WindowText(
            "RechnungsWerk läuft",
            $"<a href=\"open\">{settings.Url}</a>\n\nDaten: {paths.Root}\n\n"
            + "Lass dieses Fenster offen, solange du arbeitest – du kannst es in die Taskleiste legen. Schließt du es, ist RechnungsWerk beendet.")
        {
            Footer = $"Version {Version}",
            Buttons = [new WindowButton(open, "Im Browser öffnen"), new WindowButton(DesktopWindow.Closed, "Beenden")],
            CanMinimize = true,
            StartMinimized = settings.Minimized,
            OnLink = _ => Browse(),
            OnSessionEnd = stopAndWait,
            OnClick = button =>
            {
                if (button == open)
                {
                    Browse();
                    return false;
                }

                stop();
                return true;
            },
        });
    }

    /// <summary>Fenster mit laufendem Balken, solange etwas dauert; <c>Dispose</c> schließt es. Ohne Fenster geschieht nichts.</summary>
    public static IDisposable? OpenBusyWindow(DesktopSettings settings, string heading, string message) =>
        HasWindow(settings) && OperatingSystem.IsWindows()
            ? DesktopWindow.Open(new WindowText(heading, message) { Busy = true, Buttons = [new WindowButton(100, "Bitte warten …")] })
            : null;

    /// <param name="settings">Für die Adresse.</param>
    /// <param name="paths">Für den Datenordner.</param>
    /// <param name="setupCode">Einrichtungscode, solange noch kein Konto angelegt ist. Er steht nie im Protokoll.</param>
    public static void WriteBanner(DesktopSettings settings, DataPaths paths, string? setupCode)
    {
        Console.WriteLine();
        Console.WriteLine($"  RechnungsWerk {Version}");
        Console.WriteLine();
        Console.WriteLine($"  Läuft unter       {settings.Url}");
        Console.WriteLine($"  Daten             {paths.Root}");
        if (setupCode is not null)
        {
            Console.WriteLine($"  Einrichtungscode  {setupCode}");
        }

        Console.WriteLine();
    }

    /// <summary>
    /// Meldung oder Ergebnis eines Befehls: als Fenster, wenn jemand davorsitzt – sonst als Text in der Ausgabe.
    /// </summary>
    /// <param name="settings">Entscheidet, ob es ein Fenster gibt.</param>
    /// <param name="heading">Was los ist, in wenigen Worten.</param>
    /// <param name="message">Einzelheiten.</param>
    /// <param name="copy">Text, den ein eigener Knopf in die Zwischenablage legt (z. B. ein Einmal-Passwort).</param>
    /// <param name="failed">Fehler gehen ohne Fenster auf die Fehlerausgabe.</param>
    public static void Tell(DesktopSettings settings, string heading, string message, string? copy = null, bool failed = false)
    {
        if (HasWindow(settings) && OperatingSystem.IsWindows())
        {
            try
            {
                ShowMessage(heading, message, copy);
                return;
            }
            catch (InvalidOperationException)
            {
                // Ohne Fenster bleibt die Ausgabe.
            }
        }

        (failed ? Console.Error : Console.Out).WriteLine(message);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void ShowMessage(string heading, string message, string? copy)
    {
        const int copyButton = 100;
        var close = new WindowButton(DesktopWindow.Closed, "Schließen");
        DesktopWindow.Show(new WindowText(heading, message)
        {
            Buttons = copy is null ? [close] : [new WindowButton(copyButton, "Passwort kopieren"), close],
            OnClick = button =>
            {
                if (button == copyButton && copy is not null)
                {
                    DesktopWindow.Copy(copy);
                    return false;
                }

                return true;
            },
        });
    }

    private static bool IsOutputPiped()
    {
        if (!OperatingSystem.IsWindows())
        {
            return Console.IsOutputRedirected;
        }

        // Console.IsOutputRedirected meldet bei einem Programm ohne Konsole immer „ja“ – gefragt ist, ob wirklich eine Datei
        // oder ein anderes Programm mitliest.
        const int standardOutput = -11;
        var handle = GetStdHandle(standardOutput);
        return handle != 0 && handle != -1 && GetFileType(handle) is 1 or 3;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr GetStdHandle(int which);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetFileType(IntPtr handle);

    public static string Version { get; } = typeof(DesktopShell).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        .Split('+')[0] ?? "";
}

/// <summary>
/// Schreibt das Protokoll des Windows-Programms in Tagesdateien im Datenordner. Im Container übernimmt das Docker.
/// </summary>
internal sealed class FileLoggerProvider(string folder, TimeProvider time) : ILoggerProvider
{
    private const int KeptFiles = 30;

    private readonly Lock gate = new();
    private DateOnly cleanedOn;

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    /// <summary>Hält einen Fehler fest, der schon beim Start auftritt – bevor es ein Protokoll gibt.</summary>
    public static void WriteCrash(string folder, Exception exception)
    {
        using var provider = new FileLoggerProvider(folder, TimeProvider.System);
        provider.Write($"KRIT Start: {exception.Message}{Environment.NewLine}{exception}");
    }

    public void Dispose()
    {
    }

    private void Write(string line)
    {
        var now = time.GetLocalNow();
        var day = DateOnly.FromDateTime(now.DateTime);
        try
        {
            lock (gate)
            {
                Directory.CreateDirectory(folder);
                File.AppendAllText(Path.Combine(folder, $"rechnungswerk-{day:yyyyMMdd}.log"), $"{now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}", Encoding.UTF8);
                if (cleanedOn != day)
                {
                    cleanedOn = day;
                    foreach (var old in Directory.EnumerateFiles(folder, "rechnungswerk-*.log").OrderByDescending(Path.GetFileName, StringComparer.Ordinal).Skip(KeptFiles))
                    {
                        File.Delete(old);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Ein volles oder gesperrtes Laufwerk darf die Anwendung nicht anhalten.
        }
    }

    private sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var level = logLevel switch
            {
                LogLevel.Critical => "KRIT",
                LogLevel.Error => "FEHL",
                LogLevel.Warning => "WARN",
                LogLevel.Information => "INFO",
                _ => "DBG ",
            };
            var text = formatter(state, exception).ReplaceLineEndings(" ");
            provider.Write(exception is null ? $"{level} {category}: {text}" : $"{level} {category}: {text}{Environment.NewLine}{exception}");
        }
    }
}
