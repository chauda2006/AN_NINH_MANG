using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FileGuard;

public static class Web
{
    public static void AddLocalLogin(this WebApplicationBuilder builder)
    {
        builder.Services.AddSingleton(sp => new Accounts(sp.GetRequiredService<FileGuardStore>().DataPath));
        builder.Services.TryAddSingleton<IRecoveryMail, RecoveryMail>();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<RecoveryCodes>();
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
        {
            o.Cookie.SameSite = SameSiteMode.Strict; // chặn CSRF từ trang web khác
            o.Cookie.HttpOnly = true;
            o.Events.OnValidatePrincipal = context =>
            {
                var name = context.Principal?.Identity?.Name;
                var current = name == null ? null : context.HttpContext.RequestServices.GetRequiredService<Accounts>().Find(name);
                if (current == null || current.Revision.ToString() != context.Principal?.FindFirstValue("revision"))
                    context.RejectPrincipal();
                return Task.CompletedTask;
            };
        });
    }

    public static void MapExtras(this WebApplication app, FileGuardStore store)
    {
        var accounts = app.Services.GetRequiredService<Accounts>();
        var recovery = app.Services.GetRequiredService<RecoveryCodes>();
        app.UseAuthentication();
        app.Use(async (context, next) =>
        {
            var path = context.Request.Path;
            if (path.StartsWithSegments("/api") && !path.StartsWithSegments("/api/auth") && context.User.Identity?.IsAuthenticated != true)
                context.Response.StatusCode = 401;
            else await next();
        });

        app.MapGet("/api/auth/me", (HttpContext c) =>
        {
            var user = c.User.Identity?.Name is { } name ? accounts.Find(name) : null;
            return Results.Ok(new { name = user?.Name, hasEmail = user?.Email != null });
        });

        async Task SignIn(HttpContext c, string name, long revision) => await c.SignInAsync(new ClaimsPrincipal(
            new ClaimsIdentity([new Claim(ClaimTypes.Name, name), new Claim("revision", revision.ToString())], CookieAuthenticationDefaults.AuthenticationScheme)));

        app.MapPost("/api/auth/register", async (HttpContext c, LoginRequest r) =>
        {
            var name = r.Name?.Trim() ?? "";
            if (name.Length is < 3 or > 32) return Results.BadRequest(new { error = "Tên đăng nhập từ 3 đến 32 ký tự." });
            if (r.Password is null || r.Password.Length is < 8 or > 128) return Results.BadRequest(new { error = "Mật khẩu từ 8 đến 128 ký tự." });
            if (RecoveryMail.Gmail(r.Email) is not { } email) return Results.BadRequest(new { error = "Hãy nhập địa chỉ @gmail.com hợp lệ." });
            if (!accounts.Register(name, r.Password, email)) return Results.Conflict(new { error = "Tên đăng nhập đã tồn tại." });
            await SignIn(c, name, 0);
            return Results.Ok();
        });
        app.MapPost("/api/auth/login", async (HttpContext c, LoginRequest r) =>
        {
            var name = r.Name?.Trim() ?? "";
            if (accounts.Locked(name)) return Results.Json(new { error = "Sai quá 5 lần, thử lại sau 1 phút." }, statusCode: 429);
            if (!accounts.Check(name, r.Password ?? "", out var revision)) return Results.Json(new { error = "Sai tên đăng nhập hoặc mật khẩu." }, statusCode: 401);
            await SignIn(c, name, revision);
            return Results.Ok();
        });
        app.MapPost("/api/auth/logout", async (HttpContext c) => { await c.SignOutAsync(); return Results.Ok(); });

        app.MapPost("/api/account/link-gmail", (HttpContext c, LoginRequest r) =>
        {
            if (c.User.Identity?.Name is not { } name) return Results.Unauthorized();
            if (RecoveryMail.Gmail(r.Email) is not { } email) return Results.BadRequest(new { error = "Hãy nhập Gmail hợp lệ." });
            if (accounts.Locked(name) || !accounts.Check(name, r.Password ?? "", out var revision))
                return Results.BadRequest(new { error = "Mật khẩu hiện tại không đúng hoặc tài khoản đang tạm khóa." });
            return accounts.LinkEmail(name, email, revision) ? Results.NoContent()
                : Results.Conflict(new { error = "Tài khoản này đã liên kết Gmail." });
        });
        app.MapPost("/api/auth/change", async (HttpContext c, PasswordChange r) =>
        {
            var name = c.User.Identity?.Name ?? r.Name?.Trim() ?? "";
            if (name.Length is < 3 or > 32 || r.CurrentPassword is not { Length: >= 1 and <= 128 })
                return Results.BadRequest(new { error = "Hãy nhập tên đăng nhập và mật khẩu hiện tại." });
            if (r.Password is not { Length: >= 8 and <= 128 } || r.CurrentPassword == r.Password)
                return Results.BadRequest(new { error = "Mật khẩu mới cần từ 8 đến 128 ký tự và khác mật khẩu hiện tại." });
            if (accounts.Locked(name)) return Results.Json(new { error = "Hãy đợi 1 phút rồi thử lại." }, statusCode: 429);
            if (!accounts.Check(name, r.CurrentPassword, out var revision))
                return Results.Json(new { error = "Sai tên đăng nhập hoặc mật khẩu hiện tại." }, statusCode: 401);
            var account = accounts.Find(name);
            if (account == null || account.Revision != revision || !accounts.ChangePassword(account, r.Password))
                return Results.Conflict(new { error = "Tài khoản vừa thay đổi. Hãy thử lại." });
            await c.SignOutAsync();
            return Results.NoContent();
        });
        app.MapPost("/api/auth/request-code", async (HttpContext c, ResetRequest r) =>
        {
            if (!WindowsFolderPicker.IsLocalRequest(c.Connection.RemoteIpAddress)) return Results.StatusCode(403);
            if (r.Name?.Trim().Length is not (>= 3 and <= 32))
                return Results.BadRequest(new { error = "Hãy nhập tên đăng nhập đã đăng ký." });
            return await recovery.RequestAsync(r.Name.Trim(), c.RequestAborted);
        });
        app.MapPost("/api/auth/reset", async (HttpContext c, ResetRequest r) =>
        {
            if (!WindowsFolderPicker.IsLocalRequest(c.Connection.RemoteIpAddress)) return Results.StatusCode(403);
            if (r.Password is not { Length: >= 8 and <= 128 })
                return Results.BadRequest(new { error = "Mật khẩu mới cần từ 8 đến 128 ký tự." });
            var failure = await recovery.CompleteAsync(r.Name?.Trim() ?? "", r.Code ?? "", r.Password, c.RequestAborted);
            if (failure != null) return failure;
            await c.SignOutAsync();
            return Results.NoContent();
        });

        app.MapPost("/api/files/compare-hash", async (HttpContext c, CompareHashRequest request) =>
        {
            if (!WindowsFolderPicker.IsLocalRequest(c.Connection.RemoteIpAddress)) return Results.StatusCode(403);
            var file = (await store.FilesAsync(request.FolderId)).FirstOrDefault(f => f.Path == request.Path);
            if (file == null || file.Status is "deleted" or "pending")
                return Results.Conflict(new { error = "Tệp không còn ở vị trí đang giám sát. Hãy quét lại." });
            try
            {
                string? otherPath = null;
                if (request.ExpectedHash == null)
                {
                    if (!OperatingSystem.IsWindows()) return Results.BadRequest(new { error = "Hãy dán mã SHA-256 để so sánh." });
                    var selected = await WindowsFolderPicker.OpenAsync(c.RequestAborted, true, "Chọn tệp nhận được để so sánh SHA-256");
                    if (selected.Cancelled || selected.Path == null) return Results.NoContent();
                    otherPath = selected.Path;
                }
                return Results.Ok(await HashComparison.CheckAsync(file, request.ExpectedHash, otherPath, c.RequestAborted));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            { return Results.BadRequest(new { error = ex.Message }); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { return Results.Conflict(new { error = "Không đọc được tệp. Kiểm tra vị trí, đóng ứng dụng đang ghi tệp rồi thử lại." }); }
        });

        var downloads = app.MapGroup("/api/downloads");
        downloads.AddEndpointFilter(async (context, next) =>
        {
            if (!WindowsFolderPicker.IsLocalRequest(context.HttpContext.Connection.RemoteIpAddress))
                return Results.StatusCode(403);
            try { return await next(context); }
            catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return Results.Conflict(new { error = "Không thể xử lý tệp. Hãy đóng tài liệu, kiểm tra quyền truy cập và thử lại." });
            }
        });
        downloads.MapGet("", (FolderMonitor monitor) => monitor.FindDownloadsAsync());
        downloads.MapPost("/compare", (DownloadRequest request, FolderMonitor monitor) => monitor.CompareDownloadAsync(request.Id));
        downloads.MapPost("/ignore", async (DownloadRequest request, FolderMonitor monitor) =>
        {
            await monitor.IgnoreDownloadAsync(request.Id);
            return Results.NoContent();
        });
        downloads.MapPost("/replace", async (DownloadRequest request, FolderMonitor monitor) =>
        {
            await monitor.ReplaceDownloadAsync(request);
            return Results.NoContent();
        });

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

public sealed record LoginRequest(string? Name, string? Password, string? Email = null);
public sealed record ResetRequest(string? Name, string? Code = null, string? Password = null);
public sealed record PasswordChange(string? Name, string? CurrentPassword, string? Password);
