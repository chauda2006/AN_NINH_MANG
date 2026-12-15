using System.Net;

namespace FileGuard;

// Only the in-process backend holds the service ticket. A caller cannot present a ticket
// for another mailbox, choose a destination or submit a successful verification flag.
internal sealed class RecoveryCodes(Accounts accounts, IRecoveryMail mail, TimeProvider clock)
{
    private sealed record Challenge(Accounts.Account Account, string Ticket, DateTimeOffset Expires);
    private readonly object _gate = new();
    private readonly Dictionary<string, Challenge> _pending = new();
    private readonly Dictionary<string, DateTimeOffset> _cooldowns = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<DateTimeOffset> _requests = new();

    private static IResult Unavailable(string message) => Results.Json(new { error = message }, statusCode: 503);
    private static IResult MailFailure(Exception error) => error switch
    {
        OperationCanceledException => Unavailable("Hết thời gian chờ gửi thư. Kiểm tra hộp thư trước khi thử lại."),
        HttpRequestException { StatusCode: HttpStatusCode.ServiceUnavailable } =>
            Unavailable("Dịch vụ đã nhận yêu cầu nhưng chưa gửi được email. Vui lòng thử lại sau."),
        HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized } =>
            Unavailable("Google chưa cho phép FileGuard truy cập dịch vụ gửi mã. Hãy liên hệ chủ dự án."),
        HttpRequestException { StatusCode: null } =>
            Unavailable("Không kết nối được với dịch vụ gửi mã. Kiểm tra Internet rồi thử lại."),
        _ => Unavailable("Dịch vụ gửi mã trả về phản hồi không hợp lệ. Vui lòng thử lại sau.")
    };
    private static IResult Limited() => Results.Json(new {
        error = "Đã đạt giới hạn gửi mã. Hãy đợi ít nhất 60 giây. Nếu vẫn gặp lỗi, hộp thư gửi có thể đã hết hạn mức."
    }, statusCode: 429);

    internal async Task<IResult> RequestAsync(string name, CancellationToken cancellation)
    {
        if (!mail.Available) return Unavailable("FileGuard chưa được kết nối với dịch vụ gửi email của dự án. Chưa có mã nào được gửi.");
        var now = clock.GetUtcNow();
        lock (_gate)
        {
            foreach (var old in _pending.Where(p => p.Value.Expires <= now).Select(p => p.Key).ToArray()) _pending.Remove(old);
            foreach (var old in _cooldowns.Where(p => p.Value <= now).Select(p => p.Key).ToArray()) _cooldowns.Remove(old);
            while (_requests.TryPeek(out var time) && time <= now.AddMinutes(-10)) _requests.Dequeue();
            if (_requests.Count >= 20 || _cooldowns.ContainsKey(name)) return Limited();
            _requests.Enqueue(now);
            _cooldowns[name] = now.AddMinutes(1);
        }
        var account = accounts.Find(name);
        if (account?.Email is not { } email) return Results.NoContent();
        try
        {
            var ticket = await mail.RequestAsync(email, cancellation);
            lock (_gate) _pending[account.Name] = new(account, ticket, now.AddMinutes(5));
            return Results.NoContent();
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.TooManyRequests) { return Limited(); }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            lock (_gate) _cooldowns.Remove(name);
            return MailFailure(e);
        }
    }

    internal async Task<IResult?> CompleteAsync(string name, string code, string password, CancellationToken cancellation)
    {
        var invalid = Results.BadRequest(new { error = "Mã không đúng, đã hết hạn hoặc đã được sử dụng. Hãy kiểm tra lại hoặc yêu cầu mã mới." });
        var account = accounts.Find(name);
        if (account?.Email == null || code.Length != 6 || !code.All(char.IsAsciiDigit)) return invalid;
        Challenge? item;
        lock (_gate) item = _pending.GetValueOrDefault(account.Name);
        if (item == null || item.Account != account || item.Expires <= clock.GetUtcNow()) return invalid;
        try
        {
            if (!await mail.VerifyAsync(item.Ticket, code, cancellation)) return invalid;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        { return Unavailable("Không liên lạc được với dịch vụ xác nhận mã. Hãy thử lại khi có kết nối."); }
        lock (_gate)
        {
            if (_pending.GetValueOrDefault(account.Name) != item || item.Expires <= clock.GetUtcNow()) return invalid;
            _pending.Remove(account.Name);
        }
        return accounts.ChangePassword(account, password) ? null : invalid;
    }
}
