using Clienta.Api.Entities;

namespace Clienta.Api.Services;

public interface IEmailService
{
    Task SendInviteEmailAsync(string email, string inviteLink);
    Task SendPasswordResetEmailAsync(string email, string resetLink);
    Task SendEmailAsync(string email, string subject, string body);
    Task SendTrialReminderAsync(string email, string companyName, string subdomain, int daysLeft, Guid tenantId, string language = "en");
    Task SendTrialExpiredAsync(string email, string companyName, string subdomain, Guid tenantId, string language = "en");
}

public class SmtpEmailService : IEmailService
{
    private readonly string _smtpHost;
    private readonly int _smtpPort;
    private readonly string _smtpUsername;
    private readonly string _smtpPassword;
    private readonly string _fromEmail;
    private readonly string _fromName;
    private readonly string _appBaseUrl;

    public SmtpEmailService(IConfiguration config)
    {
        _smtpHost = config["Email:SmtpHost"] ?? throw new InvalidOperationException("Email:SmtpHost not configured");
        _smtpPort = int.Parse(config["Email:SmtpPort"] ?? "587");
        _smtpUsername = config["Email:SmtpUsername"] ?? "";
        _smtpPassword = config["Email:SmtpPassword"] ?? "";
        _fromEmail = config["Email:FromEmail"] ?? throw new InvalidOperationException("Email:FromEmail not configured");
        _fromName = config["Email:FromName"] ?? "BMS";
        _appBaseUrl = (config["App:BaseUrl"] ?? "https://clienta.digitalpenpro.com").TrimEnd('/');
    }

    public async Task SendInviteEmailAsync(string email, string inviteLink)
    {
        var subject = "Welcome to BMS - Accept Your Invitation";
        var body = $@"
            <h2>Welcome to BMS!</h2>
            <p>You've been invited to join our Business Management System.</p>
            <p><a href='{inviteLink}'>Accept Invitation</a></p>
            <p>This link expires in 24 hours.</p>
        ";

        await SendEmailCoreAsync(email, subject, body);
    }

    public async Task SendPasswordResetEmailAsync(string email, string resetLink)
    {
        var subject = "Reset Your BMS Password";
        var body = $@"
            <h2>Password Reset</h2>
            <p>Click the link below to reset your password:</p>
            <p><a href='{resetLink}'>Reset Password</a></p>
            <p>This link expires in 1 hour.</p>
        ";

        await SendEmailCoreAsync(email, subject, body);
    }

    public async Task SendEmailAsync(string email, string subject, string body)
    {
        await SendEmailCoreAsync(email, subject, body);
    }

    public async Task SendTrialReminderAsync(string email, string companyName, string subdomain, int daysLeft, Guid tenantId, string language = "en")
    {
        var content = ClientaCustomerEmailTemplates.BuildTrialReminder(
            language,
            companyName,
            daysLeft,
            $"{_appBaseUrl}/billing");

        await SendEmailCoreAsync(email, content.Subject, content.HtmlBody);
    }

    public async Task SendTrialExpiredAsync(string email, string companyName, string subdomain, Guid tenantId, string language = "en")
    {
        var content = ClientaCustomerEmailTemplates.BuildTrialExpired(language, companyName, $"{_appBaseUrl}/billing");

        await SendEmailCoreAsync(email, content.Subject, content.HtmlBody);
    }

    private async Task SendEmailCoreAsync(string toEmail, string subject, string htmlBody)
    {
        using (var client = new System.Net.Mail.SmtpClient(_smtpHost, _smtpPort))
        {
            client.EnableSsl = true;
            client.Credentials = new System.Net.NetworkCredential(_smtpUsername, _smtpPassword);

            var mailMessage = new System.Net.Mail.MailMessage
            {
                From = new System.Net.Mail.MailAddress(_fromEmail, _fromName),
                Subject = subject,
                Body = htmlBody,
                IsBodyHtml = true
            };

            mailMessage.To.Add(toEmail);

            await client.SendMailAsync(mailMessage);
        }
    }
}
