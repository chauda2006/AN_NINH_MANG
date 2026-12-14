using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System.IO.Pipes;
using System.Net;

namespace FileGuard.Desktop;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var selected = args.Length == 1 && FileProtection.IsLocked(args[0]) && Path.IsPathFullyQualified(args[0]) ? args[0] : null;
        using var activate = new EventWaitHandle(false, EventResetMode.AutoReset,
            @"Local\FileGuard.Desktop.Activate", out var first);
        try
        {
            if (!first)
            {
                activate.Set();
                if (selected != null)
                {
                    using var pipe = new NamedPipeClientStream(".", MainWindow.PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
                    pipe.Connect(4000);
                    using var writer = new StreamWriter(pipe);
                    writer.WriteLine(selected);
                }
                return;
            }
            if (args.Length == 0) ExplorerAssociation.Register();
            var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FileGuard");
            var directory = AppContext.BaseDirectory;
            // The project copy can keep using existing absolute paths in the database.
            var workspace = File.Exists(Path.Combine(directory, "AN_NINH_MANG.csproj"))
                ? directory : Path.Combine(local, "Workspace");
            Directory.CreateDirectory(workspace);
            using var window = new MainWindow(workspace, Path.Combine(local, "WebView2"), activate, selected);
            Application.Run(window);
        }
        catch (Exception error) { ShowError(error); }
    }

    public static void ShowError(Exception error) =>
        MessageBox.Show(error is WebView2RuntimeNotFoundException
            ? "Hãy cài Microsoft Edge WebView2 Runtime rồi mở lại FileGuard."
            : "Không thể mở FileGuard.\n" + error.GetBaseException().Message,
            "FileGuard", MessageBoxButtons.OK, MessageBoxIcon.Error);
}

internal sealed class MainWindow : Form
{
    internal static readonly string PipeName = "FileGuard.Open." + System.Diagnostics.Process.GetCurrentProcess().SessionId;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly string? _selected;
    private bool _promptOpen;
    private readonly WebView2 _view = new() { Dock = DockStyle.Fill, Visible = false, AllowExternalDrop = false };
    private readonly System.Windows.Forms.Timer _activation = new() { Interval = 350 };
    private readonly string _workspace;
    private readonly string _profile;
    private readonly Label _status = new()
    {
        Dock = DockStyle.Fill, Text = "FileGuard\nĐang khởi động giám sát…",
        TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.FromArgb(28, 72, 48),
        Font = new Font("Segoe UI", 15, FontStyle.Bold)
    };
    private WebApplication? _app;
    private DesktopBridge? _bridge;
    private bool _loading = true, _closing;

    public MainWindow(string workspace, string profile, EventWaitHandle activate, string? selected)
    {
        _workspace = workspace;
        _profile = profile;
        _selected = selected;
        Text = "FileGuard";
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(800, 560);
        var screen = Screen.PrimaryScreen!.WorkingArea;
        Size = new Size(Math.Min(1360, screen.Width), Math.Min(880, screen.Height));
        BackColor = Color.FromArgb(247, 249, 244);
        Controls.Add(_view);
        Controls.Add(_status);
        _activation.Tick += (_, _) =>
        {
            if (!activate.WaitOne(0)) return;
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        };
        _activation.Start();
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try
        {
            _app = await Task.Run(async () =>
            {
                var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = _workspace });
                // Use the ASP.NET Core pipeline in memory. No listening socket or port.
                builder.WebHost.UseTestServer();
                var app = await FileGuardHost.CreateAsync(builder, serveStaticFiles: false);
                // Only this private desktop host can request an interactive password prompt.
                // Passwords are never submitted to the API or the web view.
                app.MapPost("/api/protection/prompt", async (PromptRequest request, FileGuardStore store) =>
                {
                    if (request.FolderId is int id)
                    {
                        var file = (await store.FilesAsync(id)).FirstOrDefault(f => f.Path == request.Path);
                        if (file == null || file.Hash != request.Hash || file.Status is "deleted" or "pending" || file.PreviousPath != null)
                            return Results.Conflict(new { error = "Hãy quét lại và xác nhận đúng vị trí tệp trước khi tiếp tục." });
                    }
                    else if (request.Path != null) return Results.BadRequest();
                    var result = await InvokeAsync(() => Prompt(request.Path, request.FolderId, request.Hash));
                    return Results.Ok(new { changed = result });
                });
                await app.StartAsync();
                return app;
            });
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: _profile);
            await _view.EnsureCoreWebView2Async(environment);
            var core = _view.CoreWebView2;
            var handler = _app.GetTestServer().CreateHandler(context => context.Connection.RemoteIpAddress = IPAddress.Loopback);
            _bridge = new DesktopBridge(environment, handler);
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
                CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += _bridge.Serve;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsWebMessageEnabled = false;
            core.NewWindowRequested += (_, args) => args.Handled = true;
            core.NavigationStarting += (_, args) => args.Cancel = !args.Uri.StartsWith(DesktopBridge.Origin, StringComparison.Ordinal);
            core.NavigationCompleted += (_, args) =>
            {
                _status.Visible = !args.IsSuccess;
                _view.Visible = args.IsSuccess;
                if (!args.IsSuccess) _status.Text = "Không tải được giao diện FileGuard.\n" + args.WebErrorStatus;
                else _view.Focus();
            };
            core.Navigate(DesktopBridge.Origin);
            _ = ReceiveOpenRequestsAsync(_lifetime.Token);
            if (_selected != null) BeginInvoke(() => OpenProtectedFile(_selected));
        }
        catch (Exception error) { Program.ShowError(error); _closing = true; }
        finally
        {
            _loading = false;
            if (_closing) Close();
        }
    }

    private sealed record PromptRequest(int? FolderId, string? Path, string? Hash);

    private bool Prompt(string? path, int? folderId, string? hash)
    {
        if (_promptOpen || _closing || _app == null) return false;
        _promptOpen = true;
        try
        {
            if (path == null)
            {
                using var picker = new OpenFileDialog { Filter = "Tệp FileGuard (*.fguard)|*.fguard", CheckFileExists = true };
                if (picker.ShowDialog(this) != DialogResult.OK || !FileProtection.IsLocked(picker.FileName)) return false;
                path = picker.FileName;
            }
            using var dialog = new PasswordDialog(path, _app.Services.GetRequiredService<FolderMonitor>(), folderId, hash);
            return dialog.ShowDialog(this) == DialogResult.OK;
        }
        finally { _promptOpen = false; }
    }

    private void OpenProtectedFile(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !FileProtection.IsLocked(path) || _closing) return;
        if (Prompt(path, null, null))
        {
            _view.CoreWebView2.Reload();
            MessageBox.Show(this, "Đã khôi phục tệp tại\n" + FileProtection.Destination(path), "FileGuard");
        }
    }

    private async Task ReceiveOpenRequestsAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(token);
                using var reader = new StreamReader(pipe);
                if (await reader.ReadLineAsync(token) is { Length: > 0 and <= 32768 } path)
                    OpenProtectedFile(path);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (IOException) { /* The in-app file picker remains available. */ }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _closing = true;
        if (_loading) { e.Cancel = true; _status.Text = "Đang đóng FileGuard…"; }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && _app != null)
        {
            _lifetime.Cancel();
            _lifetime.Dispose();
            _activation.Dispose();
            _view.Dispose();
            _bridge?.Dispose();
            var app = _app;
            _app = null;
            Task.Run(async () => { await app.StopAsync(); await app.DisposeAsync(); }).GetAwaiter().GetResult();
        }
        base.Dispose(disposing);
    }
}
