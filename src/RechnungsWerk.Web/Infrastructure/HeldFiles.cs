namespace RechnungsWerk.Web.Infrastructure;

/// <summary>
/// Behält hochgeladene Dateien im Arbeitsspeicher, solange ihre Ansicht offen ist – nur so lassen sich die Anhänge einer
/// Rechnung speichern, die nirgends abgelegt wird. „Anzeigen“ geht ohne Anmeldung: Eine gemeinsame Obergrenze verhindert,
/// dass viele offene Ansichten den Arbeitsspeicher füllen.
/// </summary>
public sealed class HeldFiles
{
    public const long MaxBytes = 100L * 1024 * 1024;

    private long held;

    /// <summary>Die Datei zum Behalten – oder <c>null</c>, wenn dafür gerade kein Platz ist.</summary>
    public HeldFile? TryHold(byte[] content)
    {
        if (Interlocked.Add(ref held, content.LongLength) <= MaxBytes)
        {
            return new HeldFile(this, content);
        }

        Interlocked.Add(ref held, -content.LongLength);
        return null;
    }

    private void Release(byte[] content) => Interlocked.Add(ref held, -content.LongLength);

    /// <summary>Gibt den Platz beim Schließen der Ansicht wieder frei.</summary>
    public sealed class HeldFile(HeldFiles owner, byte[] content) : IDisposable
    {
        private byte[]? content = content;

        public byte[]? Content => content;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref content, null) is { } released)
            {
                owner.Release(released);
            }
        }
    }
}
