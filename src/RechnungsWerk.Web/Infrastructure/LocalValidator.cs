using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using RechnungsWerk.Core.Validation;

namespace RechnungsWerk.Web.Infrastructure;

/// <summary>
/// Der KoSIT-Validator als eigener Prozess des Windows-Programms. Im Container ist er ein eigener Dienst; hier liegt er
/// samt Java-Laufzeit im Programmordner unter <c>validator</c>, startet beim ersten Prüfen auf einem freien Port, der nur
/// von diesem Rechner aus erreichbar ist, und beendet sich nach einer Viertelstunde ohne Arbeit wieder.
/// </summary>
public sealed class LocalValidator : IDisposable
{
    internal static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(90);

    private readonly string java;
    private readonly string jar;
    private readonly string configuration;
    private readonly TimeProvider time;
    private readonly ILogger<LocalValidator> logger;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly ITimer idleTimer;
    private Process? process;
    private Uri? endpoint;
    private DateTimeOffset lastUsed;
    private nint job;

    private LocalValidator(string java, string jar, string configuration, TimeProvider time, ILogger<LocalValidator> logger)
    {
        this.java = java;
        this.jar = jar;
        this.configuration = configuration;
        this.time = time;
        this.logger = logger;
        idleTimer = time.CreateTimer(_ => StopIfIdle(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    /// <summary>
    /// Sucht Validator, Konfiguration und Java im Programmordner. Fehlt etwas davon, gibt es keinen eigenen Prüfdienst –
    /// dann gilt nur eine eingestellte Adresse (<c>Validator:Url</c>).
    /// </summary>
    public static LocalValidator? Find(string programFolder, IConfiguration config, TimeProvider time, ILogger<LocalValidator> logger)
    {
        var folder = Path.Combine(programFolder, "validator");
        var jar = Path.Combine(folder, "validator.jar");
        var configuration = Path.Combine(folder, "configuration");
        var java = config["Validator:Java"] is { Length: > 0 } configured
            ? configured
            : Path.Combine(folder, "jre", "bin", OperatingSystem.IsWindows() ? "java.exe" : "java");
        return File.Exists(jar) && File.Exists(Path.Combine(configuration, "scenarios.xml")) && File.Exists(java)
            ? new LocalValidator(java, jar, configuration, time, logger)
            : null;
    }

    /// <summary>Adresse des laufenden Prüfdienstes; startet ihn, wenn nötig.</summary>
    /// <exception cref="ValidatorUnavailableException">wenn er sich nicht starten lässt.</exception>
    public async Task<Uri> EnsureStartedAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            lastUsed = time.GetUtcNow();
            if (process is { HasExited: false } && endpoint is not null)
            {
                return endpoint;
            }

            // Ohne lebenden eigenen Prozess wird nichts gesendet – auf dem alten Port könnte inzwischen etwas anderes lauschen.

            StopProcess();
            var port = FreePort();
            var start = new ProcessStartInfo(java)
            {
                WorkingDirectory = Path.GetDirectoryName(jar)!,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var argument in new[]
                     {
                         // Klein halten: Der Prüfdienst läuft neben Browser und Büroprogrammen auf einem Arbeitsplatzrechner.
                         "-Xmx512m", "-XX:+UseSerialGC", "-Dfile.encoding=UTF-8",
                         "-jar", jar,
                         "-s", Path.Combine(configuration, "scenarios.xml"),
                         "-r", configuration,
                         // -D Daemon, -G ohne Weboberfläche: nur die Prüf-Schnittstelle, nur auf diesem Rechner.
                         "-D", "-G", "-H", "127.0.0.1", "-P", port.ToString(CultureInfo.InvariantCulture),
                     })
            {
                start.ArgumentList.Add(argument);
            }

            try
            {
                process = Process.Start(start) ?? throw new InvalidOperationException("Der Prozess wurde nicht gestartet.");
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
            {
                logger.LogError(ex, "Der Prüfdienst ließ sich nicht starten ({Java})", java);
                throw new ValidatorUnavailableException("Der Prüfdienst ließ sich nicht starten. Bitte installiere RechnungsWerk neu.", ex);
            }

            // Ausgaben abholen, sonst bleibt der Prozess stehen, sobald sein Ausgabepuffer voll ist.
            process.OutputDataReceived += (_, e) => LogOutput(e.Data);
            process.ErrorDataReceived += (_, e) => LogOutput(e.Data);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            BindToThisProcess(process);

            var address = new Uri($"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}/");
            if (!await WaitUntilListeningAsync(process, port, cancellationToken))
            {
                StopProcess();
                logger.LogError("Der Prüfdienst hat nach {Seconds} s nicht geantwortet", StartTimeout.TotalSeconds);
                throw new ValidatorUnavailableException("Der Prüfdienst ist nicht gestartet. Bitte versuche es noch einmal.");
            }

            logger.LogInformation("Prüfdienst gestartet auf {Address}", address);
            endpoint = address;
            return address;
        }
        finally
        {
            gate.Release();
        }
    }

    public void Dispose()
    {
        idleTimer.Dispose();
        StopProcess();
        gate.Dispose();
        if (job != 0 && OperatingSystem.IsWindows())
        {
            CloseHandle(job);
            job = 0;
        }
    }

    private void StopIfIdle()
    {
        if (process is null || time.GetUtcNow() - lastUsed < IdleTimeout || !gate.Wait(0))
        {
            return;
        }

        try
        {
            if (time.GetUtcNow() - lastUsed >= IdleTimeout)
            {
                logger.LogInformation("Prüfdienst nach {Minutes} Minuten ohne Arbeit beendet", IdleTimeout.TotalMinutes);
                StopProcess();
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private void StopProcess()
    {
        var running = process;
        process = null;
        endpoint = null;
        if (running is null)
        {
            return;
        }

        try
        {
            if (!running.HasExited)
            {
                running.Kill(entireProcessTree: true);
                running.WaitForExit(5000);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            // Schon beendet.
        }
        finally
        {
            running.Dispose();
        }
    }

    private void LogOutput(string? line)
    {
        if (!string.IsNullOrWhiteSpace(line))
        {
            logger.LogDebug("Prüfdienst: {Line}", line);
        }
    }

    private static async Task<bool> WaitUntilListeningAsync(Process process, int port, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < StartTimeout)
        {
            if (process.HasExited)
            {
                return false;
            }

            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, port, cancellationToken);
            }
            catch (SocketException)
            {
                await Task.Delay(300, cancellationToken);
                continue;
            }

            // Der Port antwortet. Gilt nur, wenn unser Prozess noch lebt: Hätte ein anderes Programm den Port zuerst
            // belegt, wäre Java beim Binden gescheitert und schon beendet.
            await Task.Delay(200, cancellationToken);
            return !process.HasExited;
        }

        return false;
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>
    /// Unter Windows endet der Prüfdienst zusammen mit RechnungsWerk – auch wenn RechnungsWerk abstürzt oder im
    /// Task-Manager beendet wird: Er hängt an einem Job-Objekt, das Windows beim Ende dieses Prozesses schließt.
    /// </summary>
    private void BindToThisProcess(Process child)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            if (job == 0)
            {
                job = CreateJobObjectW(0, null);
                if (job == 0)
                {
                    return;
                }

                var limits = new JobObjectExtendedLimitInformation
                {
                    BasicLimitInformation = new JobObjectBasicLimitInformation { LimitFlags = JobObjectLimitKillOnJobClose },
                };
                if (!SetInformationJobObject(job, JobObjectExtendedLimitInformationClass, ref limits, (uint)Marshal.SizeOf<JobObjectExtendedLimitInformation>()))
                {
                    CloseHandle(job);
                    job = 0;
                    return;
                }
            }

            AssignProcessToJobObject(job, child.Handle);
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException or InvalidOperationException)
        {
            // Ohne Job-Objekt endet der Prüfdienst beim normalen Beenden trotzdem (Dispose).
        }
    }

    private const int JobObjectExtendedLimitInformationClass = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x2000;

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInformation
    {
        public JobObjectBasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateJobObjectW(nint attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(nint job, int infoClass, ref JobObjectExtendedLimitInformation info, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(nint job, nint process);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
}
