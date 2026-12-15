using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace FileGuard.MailService;

// Single-instance service. Tickets and code digests expire in memory.
internal sealed class MailCodes(TimeProvider clock, Func<string, string, CancellationToken, Task> send)
{
    private sealed record Entry(byte[] Digest, DateTimeOffset Until)
    {
        internal int Remaining = 5;
    }
    private readonly Dictionary<string, Entry> _pending = new();
    private readonly List<(string Mailbox, string Ip, DateTimeOffset Time)> _sent = new();
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    private readonly object _gate = new();
    private byte[] Digest(string ticket, string code) => HMACSHA256.HashData(_key, Encoding.ASCII.GetBytes(ticket + code));

    internal static bool Valid(string? email) => email is { Length: <= 74 } && !email.Contains("..") &&
        Regex.IsMatch(email, @"\A[a-z0-9]+(?:\.[a-z0-9]+)*(?:\+[a-z0-9._-]+)?@gmail\.com\z");

    internal async Task<(int Status, string? Ticket)> IssueAsync(string? email, string ip, CancellationToken cancellation)
    {
        if (email == null || !Valid(email)) return (400, null);
        var mailbox = email.Split('@')[0].Split('+')[0].Replace(".", "");
        var now = clock.GetUtcNow();
        lock (_gate)
        {
            foreach (var expired in _pending.Where(p => p.Value.Until <= now).Select(p => p.Key).ToArray())
                _pending.Remove(expired);
            _sent.RemoveAll(r => r.Time <= now.AddHours(-1));
            if (_sent.Count >= 100 || _sent.Count(r => r.Ip == ip && r.Time > now.AddMinutes(-10)) >= 20 ||
                _sent.Count(r => r.Mailbox == mailbox) >= 5 ||
                _sent.Any(r => r.Mailbox == mailbox && r.Time > now.AddMinutes(-1))) return (429, null);
            _sent.Add((mailbox, ip, now));
        }
        var ticket = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
        try { await send(email, code, cancellation); }
        catch (Exception) { return (503, null); }
        lock (_gate) _pending[ticket] = new(Digest(ticket, code), now.AddMinutes(5));
        return (200, ticket);
    }

    internal bool Verify(string? ticket, string? code)
    {
        if (ticket is not { Length: 64 } || code is not { Length: 6 } || !code.All(char.IsAsciiDigit)) return false;
        lock (_gate)
        {
            if (!_pending.TryGetValue(ticket, out var entry)) return false;
            var expired = clock.GetUtcNow() >= entry.Until;
            var valid = !expired && CryptographicOperations.FixedTimeEquals(entry.Digest, Digest(ticket, code));
            if (valid || expired || --entry.Remaining == 0) _pending.Remove(ticket);
            return valid;
        }
    }
}
