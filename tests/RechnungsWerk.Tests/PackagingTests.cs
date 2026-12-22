using System.Text.RegularExpressions;

namespace RechnungsWerk.Tests;

/// <summary>
/// Der Prüfdienst kommt an zwei Stellen ins Produkt: ins Container-Image und ins Windows-Programm. Beide müssen dieselben
/// Dateien mit denselben Prüfsummen laden – sonst prüfte dieselbe Rechnung je nach Installation verschieden.
/// </summary>
public sealed partial class PackagingTests
{
    [Fact]
    public void Windows_package_and_container_ship_the_same_validator_and_rules()
    {
        var root = RepositoryRoot();
        var dockerfile = File.ReadAllText(Path.Combine(root, "docker", "validator", "Dockerfile"));
        var script = File.ReadAllText(Path.Combine(root, "build", "package-windows.ps1"));

        var container = Pinned().Matches(dockerfile).Select(m => (Sha: m.Groups[1].Value, Url: m.Groups[2].Value)).ToList();

        Assert.Equal(2, container.Count);
        foreach (var (sha, url) in container)
        {
            Assert.Contains($"'{url}'", script);
            Assert.Contains($"'{sha}'", script);
        }
    }

    [Fact]
    public void Installer_and_program_agree_on_the_command_that_stops_a_running_instance()
    {
        var installer = File.ReadAllText(Path.Combine(RepositoryRoot(), "installer", "rechnungswerk.iss"));

        Assert.Contains($"'{StartCommand.StopSwitch}'", installer);
    }

    private static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "RechnungsWerk.sln")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException("Der Projektordner mit RechnungsWerk.sln wurde nicht gefunden.");
    }

    [GeneratedRegex(@"--checksum=sha256:([0-9a-f]{64})\s*\\\s*(https://\S+)")]
    private static partial Regex Pinned();
}
