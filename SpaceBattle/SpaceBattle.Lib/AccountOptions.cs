namespace SpaceBattle.Lib;

public class AccountOptions
{
    public string StoragePath { get; init; } = "snapshots/accounts.json";
    public int SessionMinutes { get; init; } = 1440;
    public int ResetMinutes { get; init; } = 30;
    public int ResetCooldownSeconds { get; init; } = 60;
    public string ResetUrl { get; init; } = "https://localhost/reset-password";
    public bool ModeratorCanBan { get; init; } = true;
    public bool ModeratorCanUnban { get; init; }
    public string SmtpHost { get; init; } = "";
    public int SmtpPort { get; init; } = 587;
    public string MailFrom { get; init; } = "noreply@spacebattle.local";
    public string SmtpUser { get; init; } = "";
    public string SmtpPasswordEnvironment { get; init; } = "SPACEBATTLE_SMTP_PASSWORD";

    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(StoragePath);
        if (SessionMinutes is < 1 or > 43200 || ResetMinutes is < 1 or > 1440 || ResetCooldownSeconds is < 1 or > 3600)
            throw new ArgumentException("Invalid account expiration settings.");
        if (!Uri.TryCreate(ResetUrl, UriKind.Absolute, out var url) || url.Scheme != "https" ||
            url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0)
            throw new ArgumentException("Reset URL must be an HTTPS URL without credentials, query or fragment.");
        if (SmtpPort is < 1 or > 65535 || !System.Net.Mail.MailAddress.TryCreate(MailFrom, out _) ||
            string.IsNullOrWhiteSpace(SmtpPasswordEnvironment)) throw new ArgumentException("Invalid email settings.");
    }
}
