using RechnungsWerk.Web.Infrastructure;

namespace RechnungsWerk.Tests.Web;

/// <summary>„Anzeigen“ geht ohne Anmeldung – offene Ansichten dürfen den Arbeitsspeicher nicht füllen.</summary>
public sealed class HeldFilesTests
{
    private static readonly byte[] Large = new byte[25 * 1024 * 1024];

    [Fact]
    public void Files_beyond_the_shared_budget_are_not_kept()
    {
        var files = new HeldFiles();
        var open = Enumerable.Range(0, (int)(HeldFiles.MaxBytes / Large.Length)).Select(_ => files.TryHold(Large)).ToList();

        Assert.All(open, Assert.NotNull);
        Assert.Null(files.TryHold(Large));
        // Ein abgelehnter Versuch darf den Platz nicht belegen.
        Assert.Null(files.TryHold([1]));

        open[0]!.Dispose();
        Assert.NotNull(files.TryHold(Large));
    }

    [Fact]
    public void Closing_twice_frees_the_space_once()
    {
        var files = new HeldFiles();
        var first = files.TryHold(Large)!;
        var others = Enumerable.Range(0, 3).Select(_ => files.TryHold(Large)).ToList();

        first.Dispose();
        first.Dispose();

        Assert.Null(first.Content);
        Assert.Equal(3, others.Count);
        Assert.NotNull(files.TryHold(Large));
        Assert.Null(files.TryHold(Large));
    }
}
