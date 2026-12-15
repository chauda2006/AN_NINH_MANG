using System.Net;
using System.Net.Mail;
using System.Text;

namespace FileGuard.MailService;

internal sealed class GmailSender
{
    private readonly NetworkCredential _credential;
    internal GmailSender(string? sender, string? password)
    {
        sender = sender?.Trim().ToLowerInvariant();
        password = password?.Replace(" ", "");
        if (!MailCodes.Valid(sender) || password is not { Length: 16 })
            throw new InvalidOperationException("Set FILEGUARD_SENDER and FILEGUARD_APP_PASSWORD on the mail server.");
        _credential = new NetworkCredential(sender, password);
    }

    internal async Task SendAsync(string email, string code, CancellationToken cancellation)
    {
        using var message = new MailMessage
        {
            From = new MailAddress(_credential.UserName, "FileGuard"),
            Subject = "Mã đặt lại mật khẩu FileGuard",
            SubjectEncoding = Encoding.UTF8, BodyEncoding = Encoding.UTF8,
            Body = $"Mã xác nhận của bạn là {code}.\r\n\r\n" +
                "Mã dùng một lần trong 5 phút để đặt lại mật khẩu đăng nhập FileGuard trên máy đã yêu cầu. " +
                "Không chia sẻ mã với bất kỳ ai.\r\n\r\nNếu bạn không yêu cầu đặt lại mật khẩu, hãy bỏ qua thư này."
        };
        message.To.Add(new MailAddress(email));
        using var smtp = new SmtpClient("smtp.gmail.com", 587)
        {
            EnableSsl = true, UseDefaultCredentials = false, Credentials = _credential
        };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        await smtp.SendMailAsync(message, deadline.Token);
    }
}
