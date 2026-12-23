using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Core.Pdf;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;
using RechnungsWerk.Web.Services;

namespace RechnungsWerk.Web.Endpoints;

public static class AppEndpoints
{
    public static IEndpointRouteBuilder MapAppEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Abmelden nur per POST mit Antiforgery-Token (das Formular-Feld sorgt für die Prüfung; ungültige Token leitet Program.cs um).
        endpoints.MapPost("/abmelden", async ([FromForm] string? returnUrl, HttpContext context, SignInManager<AppUser> signInManager,
            SignOutBroadcast signOuts) =>
        {
            // Neuer Sicherheitsstempel: Das beendet die Sitzungen des Kontos auch in anderen Browsern und in offenen Tabs.
            if (await signInManager.UserManager.GetUserAsync(context.User) is { } user)
            {
                await signInManager.UserManager.UpdateSecurityStampAsync(user);
            }

            await signInManager.SignOutAsync();
            signOuts.Announce();
            return TypedResults.LocalRedirect("/anmelden");
        });

        var invoiceFiles = endpoints.MapGroup("/rechnungen/{id:int}").RequireAuthorization(policy => policy.RequireRole(AppRoles.Admin, AppRoles.Accountant));

        // Die gestellte Rechnung: genau die Datei aus dem Archiv, nie eine neu erzeugte.
        invoiceFiles.MapGet("/datei", (int id, InvoiceIssueService issuer, HttpContext context, CancellationToken cancellationToken) =>
            InvoiceFileAsync(context, issuer.FileAsync(id, cancellationToken), "attachment"));

        // Zum Ansehen und Drucken: öffnet sich im Browser, statt gespeichert zu werden.
        invoiceFiles.MapGet("/ansicht.pdf", (int id, InvoiceIssueService issuer, HttpContext context, CancellationToken cancellationToken) =>
            InvoiceFileAsync(context, issuer.ViewAsync(id, cancellationToken), "inline"));

        // Das Firmenlogo für die Einstellungen; auf Rechnungen kommt es direkt aus der Datenbank.
        endpoints.MapGet("/firma/logo", async (CompanyService companies, HttpContext context, CancellationToken cancellationToken) =>
        {
            context.Response.Headers[HeaderNames.CacheControl] = "no-store";
            return await companies.GetLogoAsync(cancellationToken) is { } logo ? Results.File(logo, LogoImage.ContentType(logo)) : Results.NotFound();
        }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Admin));

        return endpoints;
    }

    private static async Task<IResult> InvoiceFileAsync(HttpContext context, Task<GeneratedFile?> loading, string disposition)
    {
        try
        {
            context.Response.Headers[HeaderNames.CacheControl] = "no-store";
            if (await loading is not { } file)
            {
                return Results.NotFound();
            }

            var header = new ContentDispositionHeaderValue(disposition);
            header.SetHttpFileName(file.FileName);
            context.Response.Headers[HeaderNames.ContentDisposition] = header.ToString();
            return Results.File(file.Content, file.ContentType);
        }
        catch (ArchiveIntegrityException ex)
        {
            return Results.Text(ex.Message, statusCode: StatusCodes.Status409Conflict);
        }
    }
}
