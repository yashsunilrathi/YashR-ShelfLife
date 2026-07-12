using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShelfLife.Identity.Application;

namespace ShelfLife.Api.Endpoints;

public static class IdentityEndpoints
{
    public static RouteGroupBuilder MapIdentityEndpoints(this RouteGroupBuilder group)
    {
        group.MapPost("/register", async (
            [FromBody] RegisterMemberCommand cmd,
            RegisterMemberHandler handler,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(cmd?.Email) ||
                string.IsNullOrWhiteSpace(cmd?.Password) ||
                string.IsNullOrWhiteSpace(cmd?.FullName))
                return Results.BadRequest("Email, password, and name are required.");

            var result = await handler.HandleAsync(cmd, ct);
            return result.IsSuccess ? Results.Created($"/api/v1/identity/{result.Value}", new { id = result.Value })
                                    : Results.BadRequest(result.Error);
        });

        group.MapPost("/login", async (
            [FromBody] LoginCommand cmd,
            LoginHandler handler,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(cmd?.Email) || string.IsNullOrWhiteSpace(cmd?.Password))
                return Results.BadRequest("Email and password are required.");

            var result = await handler.HandleAsync(cmd, ct);
            return result.IsSuccess ? Results.Ok(result.Value)
                                    : Results.Unauthorized();
        });

        group.MapGet("/confirm", async (
            Guid token,
            ConfirmEmailHandler handler,
            CancellationToken ct) =>
        {
            var result = await handler.HandleAsync(new ConfirmEmailCommand(token), ct);
            var title = result.IsSuccess ? "Email confirmed" : "Confirmation failed";
            var message = result.IsSuccess
                ? "Your email address is confirmed. You can now sign in to ShelfLife."
                : result.Error;

            // Self-contained HTML so the emailed link renders a friendly page with no UI dependency.
            var html =
                "<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\">" +
                "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">" +
                "<title>" + title + "</title>" +
                "<style>body{font-family:system-ui,-apple-system,'Segoe UI',sans-serif;background:#f4f6fc;" +
                "color:#171a29;display:grid;place-items:center;min-height:100vh;margin:0}" +
                ".card{background:#fff;padding:40px;border-radius:14px;box-shadow:0 8px 30px rgba(20,20,60,.10);" +
                "max-width:420px;text-align:center}h1{margin:0 0 10px;font-size:1.35rem}p{color:#474d66;margin:0}</style>" +
                "</head><body><div class=\"card\"><h1>" + title + "</h1><p>" + message + "</p></div></body></html>";
            return Results.Content(html, "text/html");
        });

        group.MapGet("/members", async (
            int page,
            int pageSize,
            string? search,
            GetMembersHandler handler,
            CancellationToken ct) =>
        {
            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 100);
            return Results.Ok(await handler.HandleAsync(new GetMembersQuery(page, pageSize, search), ct));
        }).RequireAuthorization("Librarian");

        return group;
    }
}
