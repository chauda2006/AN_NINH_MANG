using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;

namespace FileGuard;

internal interface IRecoveryMail
{
    bool Available { get; }
    Task<string> RequestAsync(string recipient, CancellationToken cancellation);
    Task<bool> VerifyAsync(string challenge, string code, CancellationToken cancellation);
}

internal sealed class RecoveryMail : IRecoveryMail
{
    private static readonly HttpClient Transport = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(25) };
    private readonly HttpClient _client;
    private readonly Uri? _baseUrl;
    private readonly bool _google;

    public RecoveryMail() : this(Transport, typeof(RecoveryMail).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "FileGuardMailUrl")?.Value) { }

    internal RecoveryMail(HttpClient client, string? url)
    {
        _client = client;
        if (!Uri.TryCreate(url?.Trim().TrimEnd('/'), UriKind.Absolute, out var endpoint) ||
            endpoint.Scheme != Uri.UriSchemeHttps || endpoint.UserInfo != "" ||
            endpoint.Query != "" || endpoint.Fragment != "") return;
        _google = endpoint.Host == "script.google.com";
        if (_google && (!endpoint.IsDefaultPort || !Regex.IsMatch(endpoint.AbsolutePath,
            @"\A/macros/s/[a-zA-Z0-9_-]+/exec\z"))) return;
        _baseUrl = _google ? endpoint : new Uri(endpoint.AbsoluteUri.TrimEnd('/') + "/");
    }

    public bool Available => _baseUrl != null;

    internal static string? Gmail(string? input)
    {
        var address = input?.Trim().ToLowerInvariant();
        if (address is null || address.Length > 74 || address.Contains("..") ||
            !Regex.IsMatch(address, @"\A[a-z0-9]+(?:\.[a-z0-9]+)*(?:\+[a-z0-9._-]+)?@gmail\.com\z"))
            return null;
        return address;
    }

    public async Task<string> RequestAsync(string recipient, CancellationToken cancellation)
    {
        string? token;
        if (_google)
        {
            var reply = await PostGoogleAsync(new { action = "request", email = recipient }, cancellation);
            token = reply.Status == 200 ? reply.Challenge : null;
        }
        else
        {
            using var response = await _client.PostAsJsonAsync(new Uri(_baseUrl!, "v1/request"), new { email = recipient }, cancellation);
            response.EnsureSuccessStatusCode();
            token = (await response.Content.ReadFromJsonAsync<Ticket>(cancellation))?.Challenge;
        }
        return token is { Length: 64 } value && value.All(char.IsAsciiHexDigit)
            ? value : throw new HttpRequestException("Invalid recovery response");
    }

    public async Task<bool> VerifyAsync(string challenge, string code, CancellationToken cancellation)
    {
        if (_google)
        {
            var reply = await PostGoogleAsync(new { action = "verify", challenge, code }, cancellation);
            return reply.Status == 204;
        }
        using var response = await _client.PostAsJsonAsync(new Uri(_baseUrl!, "v1/verify"), new { challenge, code }, cancellation);
        if (response.StatusCode == HttpStatusCode.BadRequest) return false;
        response.EnsureSuccessStatusCode();
        return response.StatusCode == HttpStatusCode.NoContent;
    }

    private sealed record Ticket(string Challenge);
    private sealed record ScriptReply(string? Service, int Status, string? Challenge);

    private async Task<ScriptReply> PostGoogleAsync<T>(T body, CancellationToken cancellation)
    {
        using var response = await _client.PostAsJsonAsync(_baseUrl, body, cancellation);
        // Fetch only Google's one-time result link. Never forward the original POST.
        if (response.StatusCode is HttpStatusCode.Found or HttpStatusCode.SeeOther)
        {
            if (response.Headers.Location is not { IsAbsoluteUri: true, Scheme: "https",
                Host: "script.googleusercontent.com", UserInfo: "", IsDefaultPort: true } location)
                throw new HttpRequestException("Unexpected Google redirect", null, HttpStatusCode.Forbidden);
            using var redirected = await _client.GetAsync(location, cancellation);
            return await ParseGoogleAsync(redirected, cancellation);
        }
        return await ParseGoogleAsync(response, cancellation);
    }

    private static async Task<ScriptReply> ParseGoogleAsync(HttpResponseMessage response, CancellationToken cancellation)
    {
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentType?.MediaType != "application/json")
            throw new HttpRequestException("Google access denied", null, HttpStatusCode.Forbidden);
        var reply = await response.Content.ReadFromJsonAsync<ScriptReply>(cancellation);
        if (reply?.Service != "fileguard-recovery-v1" || reply.Status is not (200 or 204 or 400 or 429 or 503))
            throw new HttpRequestException("Invalid service response", null, HttpStatusCode.BadGateway);
        if (reply.Status is 429 or 503)
            throw new HttpRequestException("Google delivery failed", null, (HttpStatusCode)reply.Status);
        return reply;
    }
}
