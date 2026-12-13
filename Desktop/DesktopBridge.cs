using Microsoft.Web.WebView2.Core;
using System.Net;
using System.Net.Http;
using System.Text;

namespace FileGuard.Desktop;

// Only embedded UI assets and the in-process FileGuard API are accessible from the web view.
internal sealed class DesktopBridge(CoreWebView2Environment environment, HttpMessageHandler handler) : IDisposable
{
    public const string Origin = "https://fileguard.invalid/";
    private readonly HttpClient _client = new(handler) { Timeout = Timeout.InfiniteTimeSpan };
    private readonly CookieContainer _cookies = new();
    private bool _disposed;

    public async void Serve(object? sender, CoreWebView2WebResourceRequestedEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            var request = args.Request;
            if (!request.Uri.StartsWith(Origin, StringComparison.Ordinal))
            {
                args.Response = environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
                return;
            }
            var uri = new Uri(request.Uri);
            if (!uri.AbsolutePath.StartsWith("/api/", StringComparison.Ordinal))
            {
                args.Response = Asset(uri.AbsolutePath);
                return;
            }

            var target = new Uri("https://localhost" + uri.PathAndQuery);
            using var message = new HttpRequestMessage(new HttpMethod(request.Method), target);
            if (request.Content is { } body)
            {
                using var buffer = new MemoryStream();
                body.CopyTo(buffer);
                message.Content = new ByteArrayContent(buffer.ToArray());
                if (request.Headers.Contains("Content-Type"))
                    message.Content.Headers.TryAddWithoutValidation("Content-Type", request.Headers.GetHeader("Content-Type"));
            }
            var session = _cookies.GetCookieHeader(target);
            if (session.Length > 0) message.Headers.TryAddWithoutValidation("Cookie", session);
            using var result = await _client.SendAsync(message);
            if (_disposed) return;
            if (result.Headers.TryGetValues("Set-Cookie", out var cookies))
                foreach (var cookie in cookies) _cookies.SetCookies(target, cookie);
            var headers = new StringBuilder("Cache-Control: no-store\r\n");
            foreach (var name in new[] { "Content-Type", "Content-Disposition" })
                if (result.Content.Headers.TryGetValues(name, out var values))
                    headers.Append(name).Append(": ").AppendJoin(", ", values).Append("\r\n");
            var bytes = await result.Content.ReadAsByteArrayAsync();
            args.Response = environment.CreateWebResourceResponse(bytes.Length == 0 ? null : new MemoryStream(bytes),
                (int)result.StatusCode, result.ReasonPhrase ?? "Response", headers.ToString());
        }
        catch (Exception) when (_disposed) { }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceError(error.ToString());
            args.Response = environment.CreateWebResourceResponse(null, 500, "FileGuard error", "");
        }
        finally { if (!_disposed) deferral.Complete(); }
    }

    private CoreWebView2WebResourceResponse Asset(string path)
    {
        var name = path == "/" ? "index.html" : path[1..];
        using var resource = typeof(DesktopBridge).Assembly.GetManifestResourceStream("UI." + name);
        if (resource == null) return environment.CreateWebResourceResponse(null, 404, "Not Found", "");
        var type = Path.GetExtension(name) switch
        {
            ".html" => "text/html", ".css" => "text/css", ".js" => "text/javascript",
            _ => "application/octet-stream"
        };
        using var reader = new StreamReader(resource);
        var text = reader.ReadToEnd();
        if (name == "index.html")
            text = string.Join('\n', text.Split('\n').Where(line => !line.Contains("https://fonts.")));
        return environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(text)), 200, "OK",
            $"Content-Type: {type}; charset=utf-8\r\nCache-Control: no-store\r\n");
    }

    public void Dispose()
    {
        _disposed = true;
        _client.Dispose();
    }
}
