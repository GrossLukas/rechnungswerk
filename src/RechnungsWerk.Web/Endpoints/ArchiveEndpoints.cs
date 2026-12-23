using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using RechnungsWerk.Core.Archive;
using RechnungsWerk.Web.Data;
using RechnungsWerk.Web.Infrastructure;
using RechnungsWerk.Web.Services;

namespace RechnungsWerk.Web.Endpoints;

/// <summary>Dateien des Archivs: Original, Vorschau, Export und Protokoll. Alle nur nach Anmeldung.</summary>
public static class ArchiveEndpoints
{
    public static IEndpointRouteBuilder MapArchiveEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var archive = endpoints.MapGroup("/archiv").RequireAuthorization();

        // Original zum Speichern – immer als Download, nie im Fenster.
        archive.MapGet("/{id:int}/datei", async (int id, ArchiveService service, HttpContext context, CancellationToken cancellationToken) =>
        {
            var (opened, problem) = await OpenAsync(service, id, cancellationToken);
            if (opened is not { } file)
            {
                return problem!;
            }

            context.Response.Headers[HeaderNames.CacheControl] = "no-store";
            return Results.File(file.Stream, file.Document.Kind.ContentType(), file.Document.OriginalFileName);
        });

        // Anhang aus einer E-Rechnung, frisch aus der unveränderten Datei – immer als Download.
        archive.MapGet("/{id:int}/anhang/{index:int}", async (int id, int index, ArchiveService service, HttpContext context, CancellationToken cancellationToken) =>
        {
            context.Response.Headers[HeaderNames.CacheControl] = "no-store";
            try
            {
                var (attachment, error) = await service.ReadAttachmentAsync(id, index, cancellationToken);
                return attachment is not null ? Results.File(attachment.Bytes, attachment.ContentType, attachment.FileName)
                    : error is not null ? Results.Text(error, statusCode: StatusCodes.Status422UnprocessableEntity)
                    : Results.NotFound();
            }
            catch (ArchiveIntegrityException ex)
            {
                return Results.Text(ex.Message, statusCode: StatusCodes.Status409Conflict);
            }
        });

        // Vorschau im Fenster – nur für PDF und Bilder, mit dem Typ, den die Inhaltsprüfung beim Archivieren festgestellt hat.
        archive.MapGet("/{id:int}/vorschau", [FramedPreview] async (int id, ArchiveService service, HttpContext context, CancellationToken cancellationToken) =>
        {
            var document = await service.GetAsync(id, cancellationToken);
            if (document is null || document.IsDisposed || !document.Kind.HasPreview())
            {
                return Results.NotFound();
            }

            var (opened, problem) = await OpenAsync(service, id, cancellationToken);
            if (opened is not { } file)
            {
                return problem!;
            }

            context.Response.Headers[HeaderNames.CacheControl] = "no-store";
            // Ohne Dateinamen: Der Browser zeigt die Datei an, statt sie zu speichern.
            return Results.File(file.Stream, file.Document.Kind.ContentType());
        });

        // Der Export entsteht auf der Seite (mit Fortschritt und nur einmal zugleich); hier wird er genau einmal abgeholt.
        archive.MapGet("/export/{ticket:guid}/belege.zip", (Guid ticket, ExportTickets tickets, HttpContext context) =>
        {
            if (Actor.From(context.User) is not { } actor || tickets.Take(ticket, actor.Name) is not { } export || !File.Exists(export.Path))
            {
                return Results.NotFound();
            }

            context.Response.Headers[HeaderNames.CacheControl] = "no-store";
            // Die Zwischendatei verschwindet, sobald sie ausgeliefert ist.
            var stream = new FileStream(export.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
            return Results.File(stream, "application/zip", export.DownloadName);
        });

        archive.MapGet("/protokoll/protokoll.csv", (IDbContextFactory<AppDbContext> dbFactory, HttpContext context) =>
        {
            context.Response.Headers[HeaderNames.CacheControl] = "no-store";
            var isAdmin = Actor.From(context.User) is { IsAdmin: true };
            return Results.Stream(async body =>
            {
                await using var db = await dbFactory.CreateDbContextAsync(context.RequestAborted);
                await using var writer = new StreamWriter(body, ArchiveCsv.Encoding, 81920, leaveOpen: true);
                await writer.WriteAsync(ArchiveCsv.JournalHeader + "\r\n");
                await foreach (var entry in db.ArchiveJournal.AsNoTracking().OrderBy(e => e.Sequence).AsAsyncEnumerable().WithCancellation(context.RequestAborted))
                {
                    await writer.WriteAsync(ArchiveCsv.JournalRow(entry, isAdmin) + "\r\n");
                }
            }, "text/csv; charset=utf-8", "Protokoll.csv");
        });

        return endpoints;
    }

    private static async Task<((ArchiveDocument Document, FileStream Stream)? Opened, IResult? Problem)> OpenAsync(ArchiveService service, int id,
        CancellationToken cancellationToken)
    {
        try
        {
            var opened = await service.OpenAsync(id, cancellationToken);
            return opened is null ? (null, Results.NotFound()) : (opened, null);
        }
        catch (ArchiveIntegrityException ex)
        {
            return (null, Results.Text(ex.Message, statusCode: StatusCodes.Status409Conflict));
        }
    }
}
