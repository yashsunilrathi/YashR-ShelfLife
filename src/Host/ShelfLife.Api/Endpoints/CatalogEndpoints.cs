using Microsoft.AspNetCore.Mvc;
using ShelfLife.Catalog.Application;
using ShelfLife.Lending.Application;
namespace ShelfLife.Api.Endpoints;
// A namespace is a logical container used to organize related classes, interfaces, and other code elements.
//  It prevents naming conflicts and keeps the project well structured. for example Catalog.Book and Inventory.Book C# wouldn't know which Book you mean.
// without use using we required to write every time full name for example Microsoft.AspNetCore.Mvc.IResult. if we used it then we simply write IResult.
public static class CatalogEndpoints
{
    public static RouteGroupBuilder MapCatalogEndpoints(this RouteGroupBuilder group)
    {
        group.MapPost("/books", async (
            [FromBody] AddBookByIsbnCommand cmd,
            AddBookByIsbnHandler handler,
            CancellationToken ct) =>
        {
            var result = await handler.HandleAsync(cmd, ct);
            return result.IsSuccess ? Results.Created($"/api/catalog/books/{result.Value}", new { id = result.Value })
                                    : Results.BadRequest(result.Error);
        }).RequireAuthorization("Librarian");

        group.MapPost("/books/manual", async (
            [FromBody] AddBookManuallyCommand cmd,
            AddBookManuallyHandler handler,
            CancellationToken ct) =>
        {
            var result = await handler.HandleAsync(cmd, ct);
            return result.IsSuccess ? Results.Created($"/api/catalog/books/{result.Value}", new { id = result.Value })
                                    : Results.BadRequest(result.Error);
        }).RequireAuthorization("Librarian");

        group.MapPost("/books/{bookTitleId:guid}/copies", async (
            Guid bookTitleId,
            [FromBody] AddCopyRequest req,
            AddCopyHandler handler,
            ProcessHoldQueueHandler holdQueueHandler,
            CancellationToken ct) =>
        {
            var result = await handler.HandleAsync(new AddCopyCommand(bookTitleId, req.Barcode), ct);
            if (!result.IsSuccess)
                return Results.BadRequest(result.Error);

            // A new copy increases availability, so run the same hold-processing logic
            // that fires on return — the first waiting member is promoted to Ready.
            await holdQueueHandler.HandleAsync(new ProcessHoldQueueCommand(bookTitleId), ct);

            return Results.Created($"/api/catalog/copies/{result.Value}", new { id = result.Value });
        }).RequireAuthorization("Librarian");

        group.MapGet("/books", async (
            int page,
            int pageSize,
            string? search,
            GetBooksHandler handler,
            CancellationToken ct) =>
        {
            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 100);
            return Results.Ok(await handler.HandleAsync(new GetBooksQuery(page, pageSize, search), ct));
        });

        group.MapDelete("/books/{bookTitleId:guid}", async (
            Guid bookTitleId,
            ArchiveBookHandler handler,
            CancellationToken ct) =>
        {
            var result = await handler.HandleAsync(new ArchiveBookCommand(bookTitleId), ct);
            return result.IsSuccess ? Results.NoContent()
                                    : Results.BadRequest(result.Error);
        }).RequireAuthorization("Librarian");

        return group;
    }
}

public sealed record AddCopyRequest(string Barcode);
