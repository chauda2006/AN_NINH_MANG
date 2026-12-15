using FileGuard;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;

internal static class RecoveryTests
{
    private sealed class GoogleStub : HttpMessageHandler
    {
        public string Redirect = "https://script.googleusercontent.com/macros/echo?test=1";
        public int Status = 200;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            if (request.Method == HttpMethod.Post)
            {
                var body = await request.Content!.ReadAsStringAsync(cancellation);
                if (request.RequestUri!.AbsolutePath != "/macros/s/example/exec" ||
                    !body.Contains(Status == 200 ? "\"request\"" : "\"verify\"")) throw new Exception("Wrong Apps Script request");
                return new(System.Net.HttpStatusCode.Found) { Headers = { Location = new Uri(Redirect) } };
            }
            if (request.RequestUri!.Host != "script.googleusercontent.com" || request.Method != HttpMethod.Get ||
                request.Content != null) throw new Exception("Unexpected redirect target or body");
            return new(System.Net.HttpStatusCode.OK) { Content = System.Net.Http.Json.JsonContent.Create(
                new { service = "fileguard-recovery-v1", status = Status, challenge = Status == 200 ? new string('d',64) : null }) };
        }
    }
    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Mailbox : IRecoveryMail
    {
        private readonly FileGuard.MailService.MailCodes _service;
        public bool Available { get; set; }
        public bool Fail;
        public string? LastCode;
        public string? LastRecipient;

        public Mailbox(TimeProvider clock)
        {
            _service = new(clock, (recipient, code, _) =>
            {
                if (Fail) throw new IOException();
                LastRecipient = recipient;
                LastCode = code;
                return Task.CompletedTask;
            });
        }
        public async Task<string> RequestAsync(string recipient, CancellationToken cancellation)
        {
            var result = await _service.IssueAsync(recipient, "local", cancellation);
            return result.Ticket ?? throw new HttpRequestException("not sent", null, (System.Net.HttpStatusCode)result.Status);
        }
        public Task<bool> VerifyAsync(string ticket, string code, CancellationToken cancellation) =>
            Task.FromResult(_service.Verify(ticket, code));
    }

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("FAILED " + label);
        Console.WriteLine("PASS " + label);
    }

    public static async Task Run(string root)
    {
        Check(new RecoveryMail().Available, "default Apps Script endpoint is configured");
        var stub = new GoogleStub();
        using var client = new HttpClient(stub);
        var google = new RecoveryMail(client, "https://script.google.com/macros/s/example/exec");
        var ticket = await google.RequestAsync("sample@gmail.com", default);
        stub.Status = 400;
        Check(!await google.VerifyAsync(ticket,"123456",default),"Apps Script rejects invalid code");
        stub.Status = 204;
        Check(await google.VerifyAsync(ticket,"123456",default),"Google redirect and JSON verification");
        stub.Redirect = "https://example.com/";
        try { await google.VerifyAsync(ticket,"123456",default); throw new Exception("Untrusted redirect"); }
        catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.Forbidden)
        { Check(true, "untrusted redirect blocked"); }
        var directory = Directory.CreateDirectory(Path.Combine(root, "legacy")).FullName;
        const string email = "test.recovery@gmail.com";
        const string name = "legacy";
        var password = Guid.NewGuid().ToString();
        var updated = Guid.NewGuid().ToString();
        using (var db = new SqliteConnection($"Data Source={Path.Combine(directory, "users.db")}"))
        {
            db.Open();
            var salt = RandomNumberGenerator.GetBytes(16);
            using var command = db.CreateCommand();
            command.CommandText = """
                CREATE TABLE users(name TEXT PRIMARY KEY COLLATE NOCASE, salt BLOB NOT NULL, hash BLOB NOT NULL);
                INSERT INTO users VALUES('legacy',$salt,$hash);
                """;
            command.Parameters.AddWithValue("$salt", salt);
            command.Parameters.AddWithValue("$hash", Rfc2898DeriveBytes.Pbkdf2(password, salt, 210000, HashAlgorithmName.SHA256, 32));
            command.ExecuteNonQuery();
        }
        var accounts = new Accounts(directory);
        Check(accounts.Check(name, password, out var version) && accounts.Find(name)?.Email == null, "legacy login after migration");
        Check(accounts.LinkEmail(name, email, version) && !accounts.LinkEmail(name, "other@gmail.com", version), "link legacy email only once");
        Check(RecoveryMail.Gmail(" Test.Recovery@GMAIL.com ") == email && RecoveryMail.Gmail("abc@example.net") == null &&
            RecoveryMail.Gmail("test@gmail.com.invalid") == null && RecoveryMail.Gmail(null) == null, "Gmail validation");
        var time = new TestClock();
        var mail = new Mailbox(time);
        var recovery = new RecoveryCodes(accounts, mail, time);
        async Task<int?> Send(string user = name) =>
            ((IStatusCodeHttpResult)await recovery.RequestAsync(user, default)).StatusCode;
        async Task<bool> Finish(string code) => await recovery.CompleteAsync(name, code, updated, default) == null;
        Check(await Send() == 503, "absent mail service");
        mail.Available = true;
        Check(await Send("missing") == 204 && mail.LastCode == null, "unknown user receives nothing");
        mail.Fail = true;
        Check(await Send() == 503 && accounts.Check(name, password, out _), "send failure preserves login");
        mail.Fail = false;
        time.Now = time.Now.AddMinutes(1);
        Check(await Send() == 204 && await Send() == 429 && mail.LastCode?.Length == 6 &&
            mail.LastRecipient == email, "registered mailbox only, resend cooldown");
        var wrong = mail.LastCode == "123456" ? "654321" : "123456";
        for (var i = 0; i < 5; i++) if (await Finish(wrong)) throw new Exception("accepted wrong code");
        Check(!await Finish(mail.LastCode!), "attempt limit enforced");
        time.Now = time.Now.AddMinutes(1);
        await Send();
        time.Now = time.Now.AddMinutes(5);
        Check(!await Finish(mail.LastCode!), "expired code rejected");
        await Send();
        Check(await Finish(mail.LastCode!) && !await Finish(mail.LastCode!), "one use only");
        var reopened = new Accounts(directory);
        Check(!reopened.Check(name, password, out _) && reopened.Check(name, updated, out var next) && next == version + 1,
            "password and session revision changed, persisted after restart");
        time.Now = time.Now.AddHours(1);
        await Send();
        Check(accounts.ChangePassword(accounts.Find(name)!, password) && !await Finish(mail.LastCode!) &&
            accounts.Check(name, password, out _), "current-password change invalidates pending codes");

        var delivered = 0;
        var service = new FileGuard.MailService.MailCodes(time, (_,_,_) => { delivered++; return Task.CompletedTask; });
        Check((await service.IssueAsync("test@example.com","ip", default)).Status == 400 &&
            (await service.IssueAsync(email,"ip", default)).Status == 200 &&
            (await service.IssueAsync("testrecovery+alias@gmail.com","ip", default)).Status == 429 &&
            delivered == 1, "central service validates recipient and rate limits Gmail aliases");
    }
}
