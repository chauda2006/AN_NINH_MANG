using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace FileGuard;

public static class Web
{
    public static void AddLocalLogin(this WebApplicationBuilder builder) =>
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
        {
            o.Cookie.SameSite = SameSiteMode.Strict; // chặn CSRF từ trang web khác
            o.Cookie.HttpOnly = true;
        });

    public static void MapExtras(this WebApplication app, FileGuardStore store)
    {
        var accounts = new Accounts(store.DataPath);
        app.UseAuthentication();
        app.Use(async (context, next) =>
        {
            var path = context.Request.Path;
            if (path.StartsWithSegments("/api") && !path.StartsWithSegments("/api/auth") && context.User.Identity?.IsAuthenticated != true)
                context.Response.StatusCode = 401;
            else await next();
        });

        app.MapGet("/api/auth/me", (HttpContext c) => Results.Ok(new { name = c.User.FindFirstValue(ClaimTypes.Name) }));

        async Task SignIn(HttpContext c, string name) => await c.SignInAsync(new ClaimsPrincipal(
            new ClaimsIdentity([new Claim(ClaimTypes.Name, name)], CookieAuthenticationDefaults.AuthenticationScheme)));

        app.MapPost("/api/auth/register", async (HttpContext c, LoginRequest r) =>
        {
            var name = r.Name?.Trim() ?? "";
            if (name.Length is < 3 or > 32) return Results.BadRequest(new { error = "Tên đăng nhập từ 3 đến 32 ký tự." });
            if (r.Password is null || r.Password.Length is < 8 or > 128) return Results.BadRequest(new { error = "Mật khẩu từ 8 đến 128 ký tự." });
            if (!accounts.Register(name, r.Password)) return Results.Conflict(new { error = "Tên đăng nhập đã tồn tại." });
            await SignIn(c, name);
            return Results.Ok();
        });
        app.MapPost("/api/auth/login", async (HttpContext c, LoginRequest r) =>
        {
            var name = r.Name?.Trim() ?? "";
            if (accounts.Locked(name)) return Results.Json(new { error = "Sai quá 5 lần, thử lại sau 1 phút." }, statusCode: 429);
            if (!accounts.Check(name, r.Password ?? "")) return Results.Json(new { error = "Sai tên đăng nhập hoặc mật khẩu." }, statusCode: 401);
            await SignIn(c, name);
            return Results.Ok();
        });
        app.MapPost("/api/auth/logout", async (HttpContext c) => { await c.SignOutAsync(); return Results.Ok(); });

        app.MapGet("/api/inspect", async (int folderId, string path) =>
        {
            // Chỉ đọc tập tin đang được giám sát, không đọc đường dẫn tùy ý.
            var files = await store.FilesAsync(folderId);
            var file = files.FirstOrDefault(f => f.Path == path || f.PreviousPath == path)
                ?? (await store.FolderAsync(folderId) is { IsFile: true } ? files.SingleOrDefault() : null);
            if (file is null) return Results.NotFound(new { error = "Tập tin không còn được giám sát." });
            var lines = file.Status == "deleted" || file.IsLocked ? null : WordDiff.Load(store.DataPath, file.Hash);
            var before = file.IsLocked ? null : WordDiff.Load(store.DataPath, file.BaselineHash);
            var changes = file.Hash != file.BaselineHash && before is not null && lines is not null ? WordDiff.Compare(before, lines) : null;
            return Results.Ok(new { file.Path, file.PreviousPath, file.Status, file.IsLocked, file.ModifiedAt, file.Hash, file.BaselineHash, savedBy = file.Status == "deleted" || file.IsLocked ? null : WordDiff.SavedBy(file.Path), lines, changes });
        });

        app.MapGet("/api/preview", async (int folderId, string path, bool? raw) =>
        {
            var file = (await store.FilesAsync(folderId)).FirstOrDefault(f => f.Path == path);
            if (file is null || !File.Exists(file.Path)) return Results.NotFound(new { error = "Tập tin không còn tồn tại." });
            if (file.IsLocked) return Results.BadRequest(new { error = "Hãy mở khóa trước khi xem nội dung." });
            var media = Preview.MediaType(file.Path);
            if (raw == true)
                return media is null ? Results.NotFound() : Results.File(new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), media);
            return Results.Ok(new { media, text = media is null ? Preview.Text(file.Path) : null });
        });

        app.MapGet("/api/word-changes", async () =>
        {
            var result = new List<object>();
            foreach (var alert in await store.AlertsAsync())
            {
                if (!alert.Path.EndsWith(".docx", StringComparison.OrdinalIgnoreCase) ||
                    alert.Kind is not ("modified" or "moved" or "renamed") || alert.CurrentHash == alert.OldHash) continue;
                var before = WordDiff.Load(store.DataPath, alert.OldHash);
                var after = WordDiff.Load(store.DataPath, alert.CurrentHash);
                var changes = before is null || after is null ? null : WordDiff.Compare(before, after);
                result.Add(new { alert.Path, alert.OccurredAt, changes });
            }
            return Results.Ok(result);
        });
    }
}

public sealed record LoginRequest(string? Name, string? Password);
