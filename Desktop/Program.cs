using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System.Net;

namespace FileGuard.Desktop;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        using var activate = new EventWaitHandle(false, EventResetMode.AutoReset,
            @"Local\FileGuard.Desktop.Activate", out var first);
        if (!first) { activate.Set(); return; }
        try
        {
            var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FileGuard");
            var directory = AppContext.BaseDirectory;
            // The project copy can keep using existing absolute paths in the database.
            var workspace = File.Exists(Path.Combine(directory, "AN_NINH_MANG.csproj"))
                ? directory : Path.Combine(local, "Workspace");
            Directory.CreateDirectory(workspace);
            using var window = new MainWindow(workspace, Path.Combine(local, "WebView2"), activate);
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

    public MainWindow(string workspace, string profile, EventWaitHandle activate)
    {
        _workspace = workspace;
        _profile = profile;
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
        }
        catch (Exception error) { Program.ShowError(error); _closing = true; }
        finally
        {
            _loading = false;
            if (_closing) Close();
        }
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
