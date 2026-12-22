using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;
using RechnungsWerk.Core.EInvoice;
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

        endpoints.MapGet("/rechnungen/{id:int}/datei/{format}", async (int id, string format, InvoiceService invoices, HttpContext context,
            CancellationToken cancellationToken) =>
        {
            if (!EInvoiceFormats.TryParse(format, out var parsed))
            {
                return Results.NotFound();
            }

            GeneratedFile? file;
            try
            {
                file = await invoices.RenderAsync(id, parsed, cancellationToken);
            }
            catch (EInvoiceWriteException ex)
            {
                return Results.Text(ex.Message, statusCode: StatusCodes.Status422UnprocessableEntity);
            }

            if (file is null)
            {
                return Results.NotFound();
            }

            context.Response.Headers[HeaderNames.CacheControl] = "no-store";
            return Results.File(file.Content, file.ContentType, file.FileName);
        }).RequireAuthorization(policy => policy.RequireRole(AppRoles.Admin, AppRoles.Accountant));

        return endpoints;
    }
}
