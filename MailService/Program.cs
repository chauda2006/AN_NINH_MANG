using FileGuard.MailService;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 1024);
var sender = new GmailSender(Environment.GetEnvironmentVariable("FILEGUARD_SENDER"),
    Environment.GetEnvironmentVariable("FILEGUARD_APP_PASSWORD"));
var codes = new MailCodes(TimeProvider.System, sender.SendAsync);
var app = builder.Build();
app.MapMail(codes);
app.Run();
