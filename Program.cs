using System.Net;
using FileGuard;

var app = await FileGuardHost.CreateAsync(WebApplication.CreateBuilder(args));
await app.RunAsync();

public static class FileGuardHost
{
    public static async Task<WebApplication> CreateAsync(WebApplicationBuilder builder, bool serveStaticFiles = true)
    {
        builder.Services.AddSingleton<FileGuardStore>();
        builder.Services.AddSingleton<FolderMonitor>();
        builder.Services.AddHostedService(provider => provider.GetRequiredService<FolderMonitor>());

        builder.AddLocalLogin();

        var app = builder.Build();
        if (serveStaticFiles)
        {
            app.UseDefaultFiles();
            app.UseStaticFiles();
        }

        var store = app.Services.GetRequiredService<FileGuardStore>();
        var monitor = app.Services.GetRequiredService<FolderMonitor>();
        await store.InitializeAsync();
        await monitor.RestoreAsync();
        app.MapExtras(store);

        app.MapGet("/api/dashboard", () => store.DashboardAsync());
        app.MapGet("/api/folders", () => store.FoldersAsync());
        app.MapGet("/api/folders/{id:int}", async (int id) => await store.FolderAsync(id) is { } folder ? Results.Ok(folder) : Results.NotFound());
        app.MapGet("/api/files", (int? folderId, string? status, string? search) => store.FilesAsync(folderId, status, search));
        app.MapGet("/api/alerts", () => store.AlertsAsync());
        app.MapGet("/api/alerts/unread-count", async () => Results.Ok(new { count = await store.OpenAlertCountAsync() }));
        app.MapGet("/api/events", (int? limit) => store.EventsAsync(Math.Clamp(limit ?? 100, 1, 10000)));
        app.MapGet("/api/settings", () => store.SettingsAsync());
        app.MapGet("/api/common-folders", () =>
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var candidates = new[]
            {
                new { name = "Desktop", path = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory) },
                new { name = "Documents", path = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) },
                new { name = "Downloads", path = Path.Combine(profile, "Downloads") },
                new { name = "Pictures", path = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures) }
            };
            return Results.Ok(candidates.Where(item => !string.IsNullOrWhiteSpace(item.path) && Directory.Exists(item.path))
                .DistinctBy(item => item.path, StringComparer.OrdinalIgnoreCase));
        });
        app.MapGet("/api/pick-folder", () => Results.Ok(new { hint = "Gọi POST /api/browse-folder từ phiên FileGuard cục bộ để mở hộp thoại chọn thư mục Windows." }));

        app.MapPost("/api/browse-folder", async (HttpContext context, bool? file, CancellationToken cancellationToken) =>
        {
            var address = context.Connection.RemoteIpAddress;
            if (address?.IsIPv4MappedToIPv6 == true) address = address.MapToIPv4();
            if (!WindowsFolderPicker.IsLocalRequest(address)) return Results.Forbid();
            try { return Results.Ok(await WindowsFolderPicker.OpenAsync(cancellationToken, file == true)); }
            catch (Exception error) { return Results.Problem($"Không thể mở hộp thoại chọn đường dẫn: {error.Message}", statusCode: 500); }
        });

        app.MapPost("/api/folders", async (AddFolderRequest request) =>
        {
            if (string.IsNullOrWhiteSpace(request.Path)) return Results.BadRequest(new { error = "Vui lòng chọn hoặc nhập đường dẫn." });
            string path;
            try { path = Path.GetFullPath(Environment.ExpandEnvironmentVariables(request.Path.Trim().Trim('"'))); }
            catch (Exception error) { return Results.BadRequest(new { error = $"Đường dẫn không hợp lệ: {error.Message}" }); }
            if (request.IsFile ? !File.Exists(path) : !Directory.Exists(path))
                return Results.BadRequest(new { error = request.IsFile ? "Không tìm thấy tệp gốc hoặc không có quyền đọc." : "Thư mục không tồn tại hoặc ứng dụng không có quyền truy cập." });
            if (await store.FolderExistsAsync(path)) return Results.Conflict(new { error = "Đường dẫn này đã được giám sát." });
            var settings = await store.SettingsAsync();
            var recursive = !request.IsFile && (request.IncludeSubdirectories ?? settings.IncludeSubdirectories);
            var id = await store.AddFolderAsync(path, recursive, request.IgnoreTemporary, request.IsFile);
            try
            {
                await monitor.AddFolderAsync(id, path, recursive, request.IgnoreTemporary);
                return Results.Ok(await store.FolderAsync(id));
            }
            catch (Exception error)
            {
                monitor.Stop(id);
                await store.RemoveFolderAsync(id);
                return Results.Problem($"Không thể giám sát đường dẫn đã chọn: {error.Message}", statusCode: 422);
            }
        });

        app.MapDelete("/api/folders/{id:int}", async (int id) =>
        {
            monitor.Stop(id);
            return await store.RemoveFolderAsync(id) ? Results.NoContent() : Results.NotFound();
        });

        app.MapPost("/api/folders/{id:int}/pause", async (int id, PauseFolderRequest request) =>
        {
            try { await monitor.SetPausedAsync(id, request.Paused); return Results.Ok(await store.FolderAsync(id)); }
            catch (InvalidOperationException error) { return Results.NotFound(new { error = error.Message }); }
            catch (Exception error) { return Results.Problem($"Không thể cập nhật trạng thái giám sát: {error.Message}", statusCode: 422); }
        });

        app.MapPost("/api/folders/{id:int}/scan", async (int id) =>
        {
            var path = await store.FolderPathAsync(id);
            if (path is null) return Results.NotFound(new { error = "Thư mục không còn trong danh sách giám sát." });
            try { return Results.Ok(await monitor.ScanFolderAsync(id, path)); }
            catch (Exception error) { return Results.Problem($"Quét thư mục thất bại: {error.Message}", statusCode: 422); }
        });

        app.MapPost("/api/folders/{id:int}/baseline", async (int id) =>
        {
            var path = await store.FolderPathAsync(id);
            if (path is null) return Results.NotFound(new { error = "Thư mục không còn trong danh sách giám sát." });
            try { return Results.Ok(await monitor.ScanFolderAsync(id, path, baseline: true)); }
            catch (Exception error) { return Results.Problem($"Không thể tạo mốc đối chiếu: {error.Message}", statusCode: 422); }
        });

        app.MapPost("/api/scan", async () => Results.Ok(await monitor.ScanAllAsync()));
        app.MapPost("/api/alerts/{id:long}/locate", async (long id, LocateFileRequest request) =>
        {
            if (string.IsNullOrWhiteSpace(request.Path) || !Path.IsPathFullyQualified(request.Path))
                return Results.BadRequest(new { error = "Hãy chọn tệp ở vị trí mới." });
            try { await monitor.LocateAsync(id, request.Path); return Results.Ok(new { located = true }); }
            catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            { return Results.BadRequest(new { error = "Không đọc được tệp đã chọn." }); }
        });
        app.MapPost("/api/alerts/{id:long}/acknowledge", async (long id) =>
        {
            try { await monitor.AcknowledgeAlertAsync(id); return Results.Ok(new { acknowledged = true }); }
            catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
            catch (Exception error) { return Results.Problem($"Không thể xác nhận cảnh báo: {error.Message}", statusCode: 422); }
        });
        app.MapPost("/api/alerts/{id:long}/accept", async (long id) =>
        {
            try { await monitor.AcknowledgeAlertAsync(id); return Results.Ok(new { accepted = true }); }
            catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
            catch (Exception error) { return Results.Problem($"Không thể chấp nhận thay đổi: {error.Message}", statusCode: 422); }
        });
        app.MapPost("/api/alerts/{id:long}/resolve", async (long id) =>
        {
            try { await monitor.DismissAlertAsync(id); return Results.Ok(new { resolved = true }); }
            catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
            catch (Exception error) { return Results.Problem($"Không thể đóng cảnh báo: {error.Message}", statusCode: 422); }
        });

        app.MapPut("/api/settings", async (SaveSettingsRequest settings) =>
        {
            if (settings.ScanIntervalMinutes is not (0 or 1 or 5 or 15 or 30 or 60)) return Results.BadRequest(new { error = "Chu kỳ quét không hợp lệ." });
            if (settings.IgnoredExtensions?.Length > 500) return Results.BadRequest(new { error = "Danh sách đuôi tập tin ngoại lệ quá dài." });
            var previous = await store.SettingsAsync();
            await store.SaveSettingsAsync(settings);
            var current = await store.SettingsAsync();
            await monitor.ReconfigureAsync(current);
            if (!previous.IgnoredExtensions.Equals(current.IgnoredExtensions, StringComparison.OrdinalIgnoreCase)) await monitor.ScanAllAsync("settings_scan");
            return Results.Ok(current);
        });

        app.MapPost("/api/database/backup", async () =>
        {
            var backupPath = await store.CreateBackupAsync();
            return Results.File(backupPath, "application/vnd.sqlite3", Path.GetFileName(backupPath));
        });
        app.MapGet("/api/events/export.csv", async () => Results.File(await store.ExportEventsCsvAsync(), "text/csv; charset=utf-8", $"FileGuard_LichSu_{DateTime.Now:yyyyMMdd}.csv"));
        app.MapDelete("/api/events", async () => { await store.ClearEventsAsync(); return Results.NoContent(); });
        app.MapGet("/api/search", async (string? q) =>
        {
            if (string.IsNullOrWhiteSpace(q)) return Results.Ok(new { folders = Array.Empty<FolderDto>(), files = Array.Empty<FileDto>() });
            var query = q.Trim();
            var folders = (await store.FoldersAsync()).Where(folder => folder.Path.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(6);
            var files = (await store.FilesAsync(search: query)).Take(8);
            return Results.Ok(new { folders, files });
        });

        return app;
    }
}
