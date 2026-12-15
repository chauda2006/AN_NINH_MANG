using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace FileGuard.MailService;

internal static class MailEndpoints
{
    private record RequestCode(string? Email);
    private record CheckCode(string? Challenge, string? Code);

    internal static void MapMail(this WebApplication app, MailCodes codes)
    {
        app.Use(async (context, next) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            // Only a reverse proxy on the same host may terminate TLS before Kestrel.
            if (!context.Request.IsHttps && !(context.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip)))
            {
                context.Response.StatusCode = 403;
                return;
            }
            await next();
        });
        app.MapGet("/health", () => Results.NoContent());
        app.MapPost("/v1/request", async (RequestCode input, HttpContext context) =>
        {
            var (status, ticket) = await codes.IssueAsync(input.Email, context.Connection.RemoteIpAddress?.ToString() ?? "",
                context.RequestAborted);
            return ticket == null ? Results.StatusCode(status) : Results.Ok(new { challenge = ticket });
        });
        app.MapPost("/v1/verify", (CheckCode input) =>
            codes.Verify(input.Challenge, input.Code) ? Results.NoContent() : Results.BadRequest());
    }
}
