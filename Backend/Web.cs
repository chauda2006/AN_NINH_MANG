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

    public static void MapExtras(this WebApplication app, FileGuardStore store, FolderMonitor monitor)
    {
        var accounts = new Accounts(store.DataPath);
        var uploads = Path.Combine(app.Environment.ContentRootPath, "uploads");
        Directory.CreateDirectory(uploads);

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

        string? Safe(string relative)
        {
            var full = Path.GetFullPath(Path.Combine(uploads, relative));
            return full.StartsWith(uploads + Path.DirectorySeparatorChar) ? full : null;
        }

        async Task<int> UploadFolderId()
        {
            var folder = (await store.FoldersAsync()).FirstOrDefault(f => f.Path.Equals(uploads, StringComparison.OrdinalIgnoreCase));
            if (folder is not null) return folder.Id;
            var id = await store.AddFolderAsync(uploads, true, true);
            await monitor.AddFolderAsync(id, uploads, true, true);
            return id;
        }

        app.MapPost("/api/upload", async (HttpRequest request) =>
        {
            var form = await request.ReadFormAsync();
            var file = form.Files.FirstOrDefault();
            var target = file is null ? null : Safe(form["path"].ToString());
            if (target is null) return Results.BadRequest(new { error = "Tên tập tin không hợp lệ." });
            var id = await UploadFolderId();
            var isNew = !File.Exists(target) && !(await store.FilesAsync(id)).Any(f => f.Path == target);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var temp = target + ".part";
            await using (var output = File.Create(temp)) await file!.CopyToAsync(output);
            File.Move(temp, target, true);
            await monitor.ScanFolderAsync(id, uploads);
            // File mới tải lên được lấy làm mốc; tải đè lên file cũ thì giữ cảnh báo.
            if (isNew)
                foreach (var alert in (await store.AlertsAsync()).Where(a => a.Path == target && a.Kind == "added"))
                    await monitor.AcknowledgeAlertAsync(alert.Id);
            if (!(await store.FilesAsync(id)).Any(f => f.Path == target))
            {
                var reason = !File.Exists(target) ? "file không còn trên đĩa (có thể bị phần mềm diệt virus xóa)"
                    : (await store.FolderAsync(id))?.ScanError ?? "file thuộc đuôi bị bỏ qua hoặc nằm trong thư mục con đang tắt quét (xem Cài đặt)";
                return Results.BadRequest(new { error = $"Đã ghi vào {target} nhưng chưa được giám sát: {reason}." });
            }
            return Results.Ok();
        });

        app.MapPost("/api/uploads/folder", async (NewFolderRequest request) =>
        {
            var target = Safe(request.Name.Trim());
            if (target is null) return Results.BadRequest(new { error = "Tên thư mục không hợp lệ." });
            await UploadFolderId();
            Directory.CreateDirectory(target);
            return Results.Ok(new { path = target });
        });

        app.MapPost("/api/uploads/new", async (NewFileRequest request) =>
        {
            var name = request.Name.Trim();
            if (request.Type is not ("docx" or "xlsx" or "pptx") || name == "" || name != Path.GetFileName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return Results.BadRequest(new { error = "Tên tập tin không hợp lệ." });
            var target = Safe($"{name}.{request.Type}")!;
            var id = await UploadFolderId();
            if (File.Exists(target)) return Results.Conflict(new { error = "Tập tin đã tồn tại." });
            File.Copy(Path.Combine(app.Environment.ContentRootPath, "templates", "blank." + request.Type), target);
            await monitor.ScanFolderAsync(id, uploads);
            foreach (var alert in (await store.AlertsAsync()).Where(a => a.Path == target && a.Kind == "added"))
                await monitor.AcknowledgeAlertAsync(alert.Id);
            var opened = false;
            if (OperatingSystem.IsWindows())
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true }); opened = true; }
                catch { /* Máy chưa cài phần mềm mở loại file này. */ }
            return Results.Ok(new { path = target, opened });
        });

        app.MapGet("/api/inspect", async (int folderId, string path) =>
        {
            // Chỉ đọc tập tin đang được giám sát, không đọc đường dẫn tùy ý.
            var file = (await store.FilesAsync(folderId)).FirstOrDefault(f => f.Path == path);
            if (file is null) return Results.NotFound(new { error = "Tập tin không còn được giám sát." });
            var lines = file.Status == "deleted" ? null : WordDiff.Load(store.DataPath, file.Hash);
            var before = WordDiff.Load(store.DataPath, file.BaselineHash);
            var changes = file.Status == "modified" && before is not null && lines is not null ? WordDiff.Compare(before, lines) : null;
            return Results.Ok(new { canDelete = file.Status != "deleted" && Safe(file.Path) == file.Path, file.Status, file.ModifiedAt, file.Hash, file.BaselineHash, savedBy = file.Status == "deleted" ? null : WordDiff.SavedBy(file.Path), lines, changes });
        });

        app.MapGet("/api/preview", async (int folderId, string path, bool? raw) =>
        {
            var file = (await store.FilesAsync(folderId)).FirstOrDefault(f => f.Path == path);
            if (file is null || !File.Exists(file.Path)) return Results.NotFound(new { error = "Tập tin không còn tồn tại." });
            var media = Preview.MediaType(file.Path);
            if (raw == true)
                return media is null ? Results.NotFound() : Results.File(new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), media);
            return Results.Ok(new { media, text = media is null ? Preview.Text(file.Path) : null });
        });

        // Chỉ xóa được tập tin trong uploads; cảnh báo "đã xóa" vẫn được tạo để lưu vết.
        app.MapDelete("/api/uploads/file", async (int folderId, string path) =>
        {
            var file = (await store.FilesAsync(folderId)).FirstOrDefault(f => f.Path == path);
            if (file is null || Safe(file.Path) != file.Path || !File.Exists(file.Path))
                return Results.BadRequest(new { error = "Chỉ xóa được tập tin đang có trong uploads." });
            try { File.Delete(file.Path); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { return Results.BadRequest(new { error = "Không xóa được. Hãy đóng phần mềm đang mở tập tin rồi thử lại." }); }
            await monitor.ScanFolderAsync(folderId, file.FolderPath);
            return Results.Ok();
        });

        app.MapGet("/api/word-changes", async () =>
        {
            var result = new List<object>();
            foreach (var alert in await store.AlertsAsync())
            {
                if (!alert.Path.EndsWith(".docx", StringComparison.OrdinalIgnoreCase) || alert.Kind != "modified") continue;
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
public sealed record NewFolderRequest(string Name);
public sealed record NewFileRequest(string Name, string Type);
