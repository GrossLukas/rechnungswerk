using Microsoft.Net.Http.Headers;

namespace RechnungsWerk.Web.Infrastructure;

public static class SecurityHeaders
{
    /// <summary>
    /// Nur eigene Skripte und Stile, keine Einbettung in fremde Seiten. Blazor Server kommt ohne Inline-Skripte aus;
    /// 'self' deckt nach CSP Level 3 auch die WebSocket-Verbindung zum eigenen Host ab.
    /// </summary>
    public const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; font-src 'self'; " +
        "connect-src 'self'; frame-ancestors 'none'; form-action 'self'; base-uri 'self'; object-src 'none'";

    /// <summary>
    /// Die PDF-Vorschau eines Belegs ist die einzige Antwort, die in einem Rahmen stehen darf – und nur in einem der
    /// eigenen Seite. Mehr Richtlinie braucht sie nicht: Typ und „nosniff“ stehen fest, und zusätzliche Vorgaben
    /// (object-src, sandbox) sperren die eingebauten PDF-Betrachter der Browser aus.
    /// </summary>
    public const string PreviewContentSecurityPolicy = "frame-ancestors 'self'";

    public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app) =>
        app.Use((context, next) =>
        {
            context.Response.OnStarting(static state =>
            {
                var http = (HttpContext)state;
                var headers = http.Response.Headers;
                headers[HeaderNames.XContentTypeOptions] = "nosniff";
                headers["Referrer-Policy"] = "no-referrer";
                headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=(), usb=()";
                headers["Cross-Origin-Opener-Policy"] = "same-origin";

                // Hier entschieden, nicht am Endpunkt: Scheitert die Vorschau (404, Datei verändert), gilt für die
                // Fehlerseite wieder die strenge Richtlinie.
                var preview = http.GetEndpoint()?.Metadata.GetMetadata<FramedPreviewAttribute>() is not null
                              && http.Response.StatusCode == StatusCodes.Status200OK
                              && http.Response.ContentType?.StartsWith("application/pdf", StringComparison.OrdinalIgnoreCase) == true;
                headers[HeaderNames.XFrameOptions] = preview ? "SAMEORIGIN" : "DENY";
                headers[HeaderNames.ContentSecurityPolicy] = preview ? PreviewContentSecurityPolicy : ContentSecurityPolicy;

                // Seiten mit Firmendaten sollen nicht im Browser-Cache landen; statische Dateien setzen eigene Regeln.
                if (!headers.ContainsKey(HeaderNames.CacheControl))
                {
                    headers[HeaderNames.CacheControl] = "no-store";
                }

                return Task.CompletedTask;
            }, context);

            return next(context);
        });
}

/// <summary>Markiert den Endpunkt, dessen PDF-Antwort in einem Rahmen der eigenen Seite stehen darf.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class FramedPreviewAttribute : Attribute;
