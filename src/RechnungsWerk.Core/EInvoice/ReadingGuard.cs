using System.Runtime.ExceptionServices;

namespace RechnungsWerk.Core.EInvoice;

/// <summary>Gerade hängen schon mehrere Dateien fest; später geht dieselbe Datei durch.</summary>
public sealed class ReadingBusyException()
    : EInvoiceReadException("Gerade lässt sich kein PDF lesen, weil andere Dateien das Lesen aufhalten. Bitte versuche es später noch einmal.");

/// <summary>
/// Liest fremde PDF-Dateien mit einer Zeitgrenze. Eine kaputte oder eigens gebaute Datei kann die Lesebibliothek in eine
/// Schleife führen, die nicht endet – ohne Grenze stünde dann das ganze Archiv. Abbrechen lässt sich ein solcher Lauf von
/// außen nicht: Er läuft auf einem eigenen Faden mit niedriger Priorität weiter, und niemand wartet mehr auf ihn. Ab
/// einer Handvoll solcher Fäden wird nichts Neues mehr angefangen.
/// </summary>
internal sealed class ReadingGuard
{
    /// <summary>Für alle Wege, auf denen fremde Dateien hereinkommen: Archiv, Eingangsordner, Anzeigen und Prüfen.</summary>
    public static readonly ReadingGuard Shared = new();

    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    public const int MaxStuck = 3;

    // Verschachtelte Objekte liest PDFsharp rekursiv; der übliche eine Megabyte wäre dafür knapp.
    private const int StackBytes = 16 * 1024 * 1024;

    private int stuck;

    /// <summary>So viele Läufe sind über ihre Zeit und noch nicht zu Ende.</summary>
    public int Stuck => Volatile.Read(ref stuck);

    /// <exception cref="EInvoiceReadException">wenn die Zeit um ist oder schon zu viele Läufe festhängen.</exception>
    public T Run<T>(Func<T> read, TimeSpan limit)
    {
        if (Stuck >= MaxStuck)
        {
            throw new ReadingBusyException();
        }

        T? result = default;
        ExceptionDispatchInfo? error = null;
        // 0 läuft, 1 fertig, 2 aufgegeben – wer zuerst wechselt, entscheidet, ob der Faden als hängend zählt.
        var state = 0;
        var thread = new Thread(() =>
        {
            try
            {
                result = read();
            }
            catch (Exception ex)
            {
                error = ExceptionDispatchInfo.Capture(ex);
            }

            if (Interlocked.CompareExchange(ref state, 1, 0) == 2)
            {
                Interlocked.Decrement(ref stuck);
            }
        }, StackBytes)
        {
            IsBackground = true,
            Name = "PDF lesen",
            Priority = ThreadPriority.BelowNormal,
        };
        thread.Start();

        if (!thread.Join(limit))
        {
            Interlocked.Increment(ref stuck);
            if (Interlocked.CompareExchange(ref state, 2, 0) == 0)
            {
                throw new EInvoiceReadException($"Das PDF ist so aufgebaut, dass es sich nicht innerhalb von {limit.TotalSeconds:0} Sekunden lesen lässt.");
            }

            // Genau jetzt doch noch fertig geworden.
            Interlocked.Decrement(ref stuck);
            thread.Join();
        }

        error?.Throw();
        return result!;
    }
}
