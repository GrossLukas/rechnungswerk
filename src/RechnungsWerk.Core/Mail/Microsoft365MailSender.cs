using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace RechnungsWerk.Core.Mail;

/// <summary>Zugang einer Anwendung, die in Microsoft Entra registriert ist und in Microsoft 365 Mails senden darf.</summary>
public sealed record Microsoft365ConnectionSettings : MailConnection
{
    /// <summary>Verzeichnis-ID (Mandant) – oder eine Domäne des Verzeichnisses.</summary>
    public required string TenantId { get; init; }

    /// <summary>Anwendungs-ID (Client).</summary>
    public required string ClientId { get; init; }

    /// <summary>Wert des geheimen Clientschlüssels.</summary>
    public required string ClientSecret { get; init; }

    /// <summary>Anmeldename des Postfachs, wenn er anders lautet als die Absenderadresse.</summary>
    public string? Mailbox { get; init; }

    internal string MailboxOrSender => (string.IsNullOrWhiteSpace(Mailbox) ? SenderEmail : Mailbox).Trim();
}

/// <summary>
/// Versendet Mails über Microsoft Graph. Anders als bei SMTP meldet sich nicht ein Postfach mit Passwort an, sondern die
/// Anwendung selbst (Client Credentials) – den Weg mit Passwort schaltet Microsoft 2027 ab. Die Mail geht als fertige
/// MIME-Nachricht hinaus, also genau so wie über SMTP, und liegt danach in „Gesendete Elemente“.
/// </summary>
public sealed class Microsoft365MailSender(HttpClient http, ILogger<Microsoft365MailSender> logger)
{
    internal const string LoginHost = "login.microsoftonline.com";
    internal const string GraphHost = "graph.microsoft.com";

    public async Task SendAsync(Microsoft365ConnectionSettings settings, OutgoingMail mail, CancellationToken cancellationToken = default)
    {
        using var message = MailSender.BuildMessage(settings, mail);
        using var buffer = new MemoryStream();
        await message.WriteToAsync(buffer, cancellationToken).ConfigureAwait(false);

        var token = await SignInAsync(settings, cancellationToken).ConfigureAwait(false);
        var mailbox = Uri.EscapeDataString(EmailAddresses.Ascii(settings.MailboxOrSender));
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{GraphHost}/v1.0/users/{mailbox}/sendMail");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = new StringContent(Convert.ToBase64String(buffer.GetBuffer(), 0, (int)buffer.Length), Encoding.ASCII, new MediaTypeHeaderValue("text/plain"));

        var (status, body) = await ExchangeAsync(request, GraphHost, cancellationToken).ConfigureAwait(false);
        if (status is >= 200 and < 300)
        {
            return;
        }

        var (code, text) = GraphError(body);
        logger.LogWarning("Mailversand über Microsoft 365 abgelehnt (HTTP {Status}, {Code})", status, code);
        throw new MailSendException(Microsoft365ErrorTranslator.Send(status, code, text, settings.MailboxOrSender), null);
    }

    /// <summary>Holt für jede Mail ein eigenes Zugangszeichen: Es sind wenige, und ein geänderter Schlüssel gilt so sofort.</summary>
    private async Task<string> SignInAsync(Microsoft365ConnectionSettings settings, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{LoginHost}/{Uri.EscapeDataString(settings.TenantId.Trim())}/oauth2/v2.0/token");
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["client_id"] = settings.ClientId.Trim(),
            ["scope"] = $"https://{GraphHost}/.default",
            ["client_secret"] = settings.ClientSecret.Trim(),
            ["grant_type"] = "client_credentials",
        });

        var (status, body) = await ExchangeAsync(request, LoginHost, cancellationToken).ConfigureAwait(false);
        using var answer = Parse(body);
        if (status is >= 200 and < 300 && Text(answer, "access_token") is { Length: > 0 } token)
        {
            return token;
        }

        var code = answer?.RootElement is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty("error_codes", out var codes)
            && codes.ValueKind == JsonValueKind.Array && codes.GetArrayLength() > 0 && codes[0].TryGetInt32(out var number) ? number : (int?)null;
        logger.LogWarning("Anmeldung bei Microsoft 365 abgelehnt (HTTP {Status}, AADSTS{Code})", status, code);
        throw new MailSendException(Microsoft365ErrorTranslator.SignIn(status, code, Text(answer, "error_description")), null);
    }

    private async Task<(int Status, string Body)> ExchangeAsync(HttpRequestMessage request, string host, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("{Host} ist nicht erreichbar ({ErrorType})", host, ex.GetType().Name);
            throw new MailSendException(Microsoft365ErrorTranslator.Unreachable(ex, host), ex);
        }
    }

    private static (string? Code, string? Message) GraphError(string body)
    {
        using var answer = Parse(body);
        return answer?.RootElement is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object
            ? (Text(error, "code"), Text(error, "message"))
            : (null, null);
    }

    private static JsonDocument? Parse(string body)
    {
        try
        {
            return JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            // Dazwischen kann ein Proxy sitzen, der mit einer eigenen Seite antwortet.
            return null;
        }
    }

    private static string? Text(JsonDocument? document, string name) => document is null ? null : Text(document.RootElement, name);

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
