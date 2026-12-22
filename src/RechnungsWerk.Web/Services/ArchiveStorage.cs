using System.Text.RegularExpressions;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Web.Infrastructure;

namespace RechnungsWerk.Web.Services;

/// <summary>
/// Legt Belegdateien im Datenordner ab: <c>archive/{Jahr}/{SHA-256}{Endung}</c>. Der Name ist die Prüfsumme des Inhalts –
/// jede Kopie der Datei lässt sich damit ohne dieses Programm prüfen, und dieselbe Datei gibt es nur einmal.
/// Geschrieben wird genau einmal; danach ist die Datei schreibgeschützt.
/// </summary>
public sealed partial class ArchiveStorage(DataPaths paths)
{
    private const string TempSuffix = ".tmp";

    public string Root => paths.Archive;

    /// <summary>Die Datenbankdatei neben dem Archivordner – für die Sicherung, die wissen muss, wie groß ein Stand wird.</summary>
    public string DatabaseFile => paths.Database;

    /// <summary>Ergebnis des Ablegens.</summary>
    /// <param name="Path">Ort unter dem Archivordner, mit „/“ als Trenner.</param>
    /// <param name="Created">Falsch, wenn dieselbe Datei schon dalag (z. B. nach einem Absturz kurz vor dem Eintrag in die Datenbank).</param>
    public sealed record StoredFile(string Path, bool Created);

    public static string RelativePath(int year, string sha256, ArchiveFileKind kind) => $"{year:0000}/{sha256}{kind.Extension()}";

    public const string DamagedSuffix = ".defekt";

    public async Task<StoredFile> SaveAsync(byte[] content, string sha256, ArchiveFileKind kind, int year, CancellationToken cancellationToken = default)
    {
        var relative = RelativePath(year, sha256, kind);
        var target = FullPath(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        if (File.Exists(target))
        {
            // Der Name verspricht den Inhalt – trauen darf man ihm erst nach dem Nachrechnen.
            if (await HashFileAsync(target, cancellationToken) == sha256)
            {
                return new StoredFile(relative, Created: false);
            }

            // Eine Datei unter diesem Namen, aber mit anderem Inhalt, ist beschädigt. Sie bleibt als Beleg dafür liegen.
            SetAside(target);
        }

        await WriteAsync(content, target, cancellationToken);
        return new StoredFile(relative, Created: true);
    }

    /// <summary>
    /// Setzt die Datei eines Belegs wieder ein, wenn sie fehlt oder beschädigt ist. Der Inhalt ist nachweislich der
    /// richtige: Der Aufrufer hat seine Prüfsumme mit der des Belegs verglichen.
    /// </summary>
    public async Task RestoreAsync(byte[] content, string relativePath, CancellationToken cancellationToken = default)
    {
        var target = FullPath(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (File.Exists(target))
        {
            SetAside(target);
        }

        await WriteAsync(content, target, cancellationToken);
    }

    /// <summary>
    /// Zu welcher Belegdatei gehört eine beiseitegelegte? <c>2026/abc….pdf.defekt</c> und <c>2026/abc….pdf.2.defekt</c>
    /// gehören zu <c>2026/abc….pdf</c>; alles andere ist keine.
    /// </summary>
    public static string? DamagedOriginal(string relativePath)
    {
        if (!relativePath.EndsWith(DamagedSuffix, StringComparison.Ordinal))
        {
            return null;
        }

        var original = relativePath[..^DamagedSuffix.Length];
        if (IsValidPath(original))
        {
            return original;
        }

        var dot = original.LastIndexOf('.');
        return dot > 0 && original.AsSpan(dot + 1).IndexOfAnyExceptInRange('0', '9') < 0 && IsValidPath(original[..dot]) ? original[..dot] : null;
    }

    private static void SetAside(string target)
    {
        var aside = target + DamagedSuffix;
        for (var counter = 2; File.Exists(aside); counter++)
        {
            aside = $"{target}.{counter}{DamagedSuffix}";
        }

        Unprotect(target);
        File.Move(target, aside);
    }

    private static async Task WriteAsync(byte[] content, string target, CancellationToken cancellationToken)
    {

        var temp = target + "." + Guid.NewGuid().ToString("N") + TempSuffix;
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                await stream.WriteAsync(content, cancellationToken);
                // Erst wenn die Bytes wirklich auf der Platte sind, bekommt die Datei ihren endgültigen Namen.
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            Protect(temp);
            File.Move(temp, target, overwrite: false);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    public bool Exists(string relativePath) => File.Exists(FullPath(relativePath));

    public long Length(string relativePath) => new FileInfo(FullPath(relativePath)).Length;

    public FileStream OpenRead(string relativePath) =>
        new(FullPath(relativePath), FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);

    public async Task<byte[]> ReadAsync(string relativePath, CancellationToken cancellationToken = default) =>
        await File.ReadAllBytesAsync(FullPath(relativePath), cancellationToken);

    public Task<string> HashAsync(string relativePath, CancellationToken cancellationToken = default) =>
        HashFileAsync(FullPath(relativePath), cancellationToken);

    /// <summary>Entfernt eine Datei: nach Fristende oder wenn der Eintrag in die Datenbank gescheitert ist.</summary>
    public void Remove(string relativePath)
    {
        var path = FullPath(relativePath);
        if (File.Exists(path))
        {
            Unprotect(path);
            File.Delete(path);
        }
    }

    /// <summary>Alle Belegdateien unter dem Archivordner, als Pfade wie in der Datenbank.</summary>
    public IEnumerable<string> EnumerateFiles()
    {
        if (!Directory.Exists(Root))
        {
            yield break;
        }

        foreach (var file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
        {
            if (!file.EndsWith(TempSuffix, StringComparison.OrdinalIgnoreCase))
            {
                yield return Path.GetRelativePath(Root, file).Replace('\\', '/');
            }
        }
    }

    /// <summary>Reste abgebrochener Schreibvorgänge, älter als eine Stunde.</summary>
    public int RemoveStaleTempFiles(DateTime utcNow)
    {
        if (!Directory.Exists(Root))
        {
            return 0;
        }

        var removed = 0;
        foreach (var file in Directory.EnumerateFiles(Root, "*" + TempSuffix, SearchOption.AllDirectories))
        {
            if (utcNow - File.GetLastWriteTimeUtc(file) > TimeSpan.FromHours(1) && TryDelete(file))
            {
                removed++;
            }
        }

        return removed;
    }

    /// <summary>
    /// Voller Pfad zu einem Ort aus der Datenbank. Die Form wird geprüft, damit ein verfälschter Eintrag nie aus dem
    /// Archivordner hinausführt.
    /// </summary>
    public string FullPath(string relativePath) => Combine(Root, relativePath);

    /// <summary>Derselbe Ort unter einem anderen Ordner (Sicherung) – mit derselben Formprüfung.</summary>
    public static string Combine(string root, string relativePath)
    {
        if (!IsValidPath(relativePath))
        {
            throw new InvalidOperationException("Der Ablageort eines Belegs hat nicht die erwartete Form.");
        }

        return Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
    }

    public static bool IsValidPath(string? relativePath) => relativePath is not null && StoragePathPattern().IsMatch(relativePath);

    /// <summary>Schreibschutz gegen versehentliches Überschreiben – auch durch dieses Programm.</summary>
    public static void Protect(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
        }
        else
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.GroupRead);
        }
    }

    public static void Unprotect(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
        }
        else
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        }
    }

    private static async Task<string> HashFileAsync(string fullPath, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return await ArchiveHash.Sha256HexAsync(stream, cancellationToken);
    }

    private static bool TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                Unprotect(path);
                File.Delete(path);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    [GeneratedRegex(@"^\d{4}/[0-9a-f]{64}\.(pdf|xml|jpg|png|tif)$")]
    private static partial Regex StoragePathPattern();
}
