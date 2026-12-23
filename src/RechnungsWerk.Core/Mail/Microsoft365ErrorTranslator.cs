using System.Net;

namespace RechnungsWerk.Core.Mail;

/// <summary>Übersetzt die Antworten von Microsoft in Hinweise, mit denen man etwas anfangen kann.</summary>
internal static class Microsoft365ErrorTranslator
{
    /// <summary>Die Anmeldung der Anwendung ist gescheitert; <paramref name="code"/> ist die Nummer hinter „AADSTS“.</summary>
    public static string SignIn(int status, int? code, string? description) => code switch
    {
        90002 or 900023 => "Dieses Verzeichnis gibt es bei Microsoft nicht. Bitte prüfe die Verzeichnis-ID (Mandant).",
        700016 => "In diesem Verzeichnis gibt es keine solche Anwendung. Bitte prüfe die Anwendungs-ID (Client) und die Verzeichnis-ID (Mandant).",
        7000215 => "Der geheime Schlüssel stimmt nicht. Trag den „Wert“ des Clientschlüssels ein, nicht seine ID.",
        7000222 => "Der geheime Schlüssel ist abgelaufen. Leg in Microsoft Entra einen neuen an und trag ihn unter Einstellungen → Versand ein.",
        7000112 => "Die Anwendung ist in Microsoft Entra deaktiviert.",
        53003 => "Eine Richtlinie für den bedingten Zugriff in Microsoft Entra sperrt die Anmeldung der Anwendung.",
        _ when description is { Length: > 0 } => $"Microsoft hat die Anmeldung abgelehnt: {Quote(description)}",
        _ => $"Microsoft hat auf die Anmeldung unerwartet geantwortet ({status}). Versuch es in ein paar Minuten noch einmal.",
    };

    /// <summary>Angemeldet, aber die Mail wurde nicht angenommen.</summary>
    public static string Send(int status, string? code, string? message, string mailbox)
    {
        bool Says(string part) => (code ?? "").Contains(part, StringComparison.OrdinalIgnoreCase) || (message ?? "").Contains(part, StringComparison.OrdinalIgnoreCase);

        return (HttpStatusCode)status switch
        {
            HttpStatusCode.RequestEntityTooLarge => TooLarge,
            _ when Says("request length") || Says("MessageSizeExceeded") => TooLarge,
            _ when Says("SendAsDenied") =>
                $"Das Postfach „{mailbox}“ darf nicht unter dieser Absenderadresse senden. Trag als Absender die Adresse des Postfachs ein.",
            HttpStatusCode.Forbidden =>
                $"Die Anwendung darf aus dem Postfach „{mailbox}“ nicht senden. Ihr fehlt in Microsoft Entra die Anwendungsberechtigung „Mail.Send“ mit " +
                "Zustimmung eines Administrators – oder sie gilt nur für andere Postfächer. Änderungen daran wirken manchmal erst nach zwei Stunden.",
            HttpStatusCode.NotFound =>
                $"Das Postfach „{mailbox}“ gibt es in diesem Microsoft 365 nicht. Es braucht ein eigenes oder ein freigegebenes Postfach; ein Verteiler genügt nicht.",
            HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError =>
                $"Microsoft 365 nimmt gerade keine Nachrichten an ({status}). Versuch es in ein paar Minuten noch einmal.",
            HttpStatusCode.Unauthorized =>
                $"Microsoft 365 hat die Anmeldung der Anwendung nicht anerkannt ({status}). Versuch es in ein paar Minuten noch einmal.",
            _ when Says("Recipient") => $"Microsoft 365 hat den Empfänger abgelehnt ({status}). Bitte prüfe die E-Mail-Adresse des Kunden.",
            _ when string.IsNullOrWhiteSpace(message) => $"Microsoft 365 meldet einen Fehler ({string.Join(", ", new[] { $"{status}", code }.OfType<string>())}).",
            _ => $"Microsoft 365 meldet einen Fehler ({string.Join(", ", new[] { $"{status}", code }.OfType<string>())}): {Quote(message)}",
        };
    }

    public static string Unreachable(Exception exception, string host) => exception switch
    {
        OperationCanceledException => $"Zeitüberschreitung: „{host}“ hat nicht rechtzeitig geantwortet. Versuch es in ein paar Minuten noch einmal.",
        HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } =>
            $"Die verschlüsselte Verbindung zu „{host}“ kam nicht zustande. Stimmt die Uhrzeit dieses Rechners? Manchmal greift auch ein Virenscanner oder Proxy ein.",
        _ => $"Keine Verbindung zu „{host}“. Besteht eine Internetverbindung? Manchmal blockiert eine Firewall den Zugriff.",
    };

    private const string TooLarge =
        "Die E-Mail ist für Microsoft 365 zu groß; auf diesem Weg gehen samt Anlagen nur rund 2 MB. Lade die Rechnung herunter und verschick sie aus deinem Mailprogramm.";

    /// <summary>Was Microsoft schreibt, in einer Zeile und ohne die Kennnummern zur Nachverfolgung.</summary>
    private static string Quote(string text)
    {
        var line = text.ReplaceLineEndings(" ");
        var end = line.IndexOf("Trace ID:", StringComparison.Ordinal);
        line = (end < 0 ? line : line[..end]).Trim();
        return line.Length <= 200 ? line : line[..200] + "…";
    }
}
