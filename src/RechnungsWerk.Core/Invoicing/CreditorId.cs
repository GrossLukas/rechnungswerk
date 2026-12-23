namespace RechnungsWerk.Core.Invoicing;

/// <summary>
/// Prüfung der Gläubiger-Identifikationsnummer für SEPA-Lastschriften. Aufgebaut ist sie wie eine IBAN; die Stellen 5 bis 7
/// legt der Gläubiger selbst fest, sie zählen bei der Prüfziffer nicht mit.
/// </summary>
public static class CreditorId
{
    public static string Normalize(string? value) => Iban.Normalize(value);

    public static bool IsValid(string? value)
    {
        var id = Normalize(value);
        return id.Length is >= 9 and <= 35
               && (!id.StartsWith("DE", StringComparison.Ordinal) || id.Length == 18)
               && Iban.HasValidCheckDigits(id[..4] + id[7..]);
    }
}
