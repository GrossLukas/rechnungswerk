using RechnungsWerk.Web.Infrastructure;

namespace RechnungsWerk.Tests.Web;

/// <summary>
/// Das Windows-Programm läuft je Datenordner einmal, und der Installer bittet es vor einem Update, sich zu beenden. Beides
/// hängt allein am Datenordner – dort darf nur das eigene Windows-Konto schreiben.
/// </summary>
public sealed class DesktopStopTests : IDisposable
{
    private readonly string folder = Path.Combine(AppContext.BaseDirectory, "testdaten", Guid.NewGuid().ToString("N"));

    private DataPaths Paths => new(folder);

    private string RequestFile => Path.Combine(folder, "beenden.anfrage");

    public void Dispose()
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Aufräumen ist nur nett.
        }
    }

    [Fact]
    public void Only_one_process_holds_a_data_folder()
    {
        var paths = Paths;
        using (var first = DataLock.TryAcquire(paths, out var firstProblem))
        {
            Assert.NotNull(first);
            Assert.Null(firstProblem);
            Assert.Equal(Environment.ProcessId, DataLock.HolderProcessId(paths));

            // Kein Schreibproblem, sondern schlicht belegt: Das ist die Auskunft „läuft schon“.
            Assert.Null(DataLock.TryAcquire(paths, out var secondProblem));
            Assert.Null(secondProblem);
        }

        Assert.Null(DataLock.HolderProcessId(paths));
        using var again = DataLock.TryAcquire(paths);
        Assert.NotNull(again);
    }

    [Fact]
    public void Asking_to_stop_creates_no_data_folder_where_there_is_none()
    {
        // Der Installer fragt auch auf einem Rechner nach, auf dem RechnungsWerk noch nie lief.
        var paths = new DataPaths(folder, create: false);

        Assert.True(StopRequest.Send(paths, TimeSpan.FromSeconds(5)));

        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void A_folder_nobody_holds_but_that_cannot_be_written_is_not_reported_as_running()
    {
        var paths = Paths;
        // An der Stelle der Sperrdatei liegt ein Ordner: Öffnen scheitert, gehalten wird nichts.
        Directory.CreateDirectory(Path.Combine(folder, "rechnungswerk.lock"));

        Assert.Null(DataLock.TryAcquire(paths, out var problem));

        Assert.Contains("lässt sich nicht schreiben", problem);
    }

    [Fact]
    public void When_nothing_runs_stopping_succeeds_at_once_and_leaves_nothing_behind()
    {
        var paths = Paths;

        Assert.True(StopRequest.Send(paths, TimeSpan.FromSeconds(5)));

        Assert.False(File.Exists(RequestFile));
    }

    [Fact]
    public void A_running_program_is_asked_to_stop_and_the_caller_waits_until_the_folder_is_free()
    {
        var paths = Paths;
        var running = DataLock.TryAcquire(paths)!;
        var asked = 0;
        using var watch = StopRequest.Watch(paths, () =>
        {
            Interlocked.Increment(ref asked);
            // So endet das Programm: aufräumen, dann die Sperre freigeben.
            running.Dispose();
        });

        Assert.True(StopRequest.Send(paths, TimeSpan.FromSeconds(20)));

        Assert.Equal(1, Volatile.Read(ref asked));
        Assert.False(File.Exists(RequestFile));
    }

    [Fact]
    public void A_program_that_does_not_stop_in_time_is_reported_as_still_running()
    {
        var paths = Paths;
        using var running = DataLock.TryAcquire(paths)!;

        Assert.False(StopRequest.Send(paths, TimeSpan.FromSeconds(1)));

        // Die Bitte bleibt nicht liegen – sonst beendete sich das Programm beim nächsten Start von selbst.
        Assert.False(File.Exists(RequestFile));
    }

    [Fact]
    public async Task A_request_left_over_from_long_ago_does_not_stop_anything()
    {
        var paths = Paths;
        await File.WriteAllTextAsync(RequestFile, "", TestContext.Current.CancellationToken);
        File.SetLastWriteTimeUtc(RequestFile, DateTime.UtcNow.AddMinutes(-10));
        var asked = 0;

        using (StopRequest.Watch(paths, () => Interlocked.Increment(ref asked)))
        {
            for (var wait = 0; wait < 50 && File.Exists(RequestFile); wait++)
            {
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }
        }

        Assert.False(File.Exists(RequestFile));
        Assert.Equal(0, Volatile.Read(ref asked));
    }
}
