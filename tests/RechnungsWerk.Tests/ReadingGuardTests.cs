using RechnungsWerk.Core.EInvoice;

namespace RechnungsWerk.Tests;

/// <summary>Eine Datei, deren Lesen nie endet, darf weder das Archiv noch die offenen Seiten anhalten.</summary>
public sealed class ReadingGuardTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Eigenes Exemplar: Am gemeinsamen lesen gerade andere Tests.
    private readonly ReadingGuard guard = new();

    [Fact]
    public void Results_and_errors_come_through_unchanged()
    {
        Assert.Equal(7, guard.Run(() => 7, ReadingGuard.Limit));
        Assert.Equal("kaputt", Assert.Throws<FormatException>(() => guard.Run<int>(() => throw new FormatException("kaputt"), ReadingGuard.Limit)).Message);
    }

    [Fact]
    public async Task Nobody_waits_longer_than_the_limit_and_only_a_few_may_hang_at_once()
    {
        using var release = new ManualResetEventSlim();
        int Endless()
        {
            release.Wait(Ct);
            return 0;
        }

        var limit = TimeSpan.FromMilliseconds(50);
        for (var i = 0; i < ReadingGuard.MaxStuck; i++)
        {
            Assert.IsNotType<ReadingBusyException>(Assert.ThrowsAny<EInvoiceReadException>(() => guard.Run(Endless, limit)));
        }

        // Jeder weitere Versuch endete genauso und bände noch einen Faden – er beginnt gar nicht erst.
        Assert.Throws<ReadingBusyException>(() => guard.Run(() => 7, limit));

        release.Set();
        for (var i = 0; i < 100 && guard.Stuck > 0; i++)
        {
            await Task.Delay(20, Ct);
        }

        Assert.Equal(0, guard.Stuck);
        Assert.Equal(7, guard.Run(() => 7, ReadingGuard.Limit));
    }
}
