using System.Net;
using System.Net.Mail;

namespace SpaceBattle.Lib;

public interface IAccountMail
{
    Task SendResetAsync(string email, string link, CancellationToken token);
}

public class SmtpAccountMail : IAccountMail
{
    private readonly AccountOptions _options;
    private readonly Func<SmtpClient, MailMessage, CancellationToken, Task> _send;
    public SmtpAccountMail(AccountOptions options) : this(options, (client, message, token) => client.SendMailAsync(message, token)) { }
    internal SmtpAccountMail(AccountOptions options, Func<SmtpClient, MailMessage, CancellationToken, Task> send)
    {
        _options = options;
        _send = send;
    }

    public async Task SendResetAsync(string email, string link, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(_options.SmtpHost)) throw new InvalidOperationException("SMTP is not configured.");
        using var client = new SmtpClient(_options.SmtpHost, _options.SmtpPort) { EnableSsl = true };
        if (!string.IsNullOrEmpty(_options.SmtpUser))
            client.Credentials = new NetworkCredential(_options.SmtpUser, Environment.GetEnvironmentVariable(_options.SmtpPasswordEnvironment));
        using var message = new MailMessage(_options.MailFrom, email, "SpaceBattle: password reset", "Reset your password: " + link);
        await _send(client, message, token);
    }
}
