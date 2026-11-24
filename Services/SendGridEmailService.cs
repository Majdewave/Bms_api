using SendGrid;
using SendGrid.Helpers.Mail;

namespace Clienta.Api.Services;

public class SendGridEmailService : IEmailService
{
    private const string DefaultFromEmail = "clienta-support@digitalpenpro.co.il";
    private const string DefaultFromName = "Clienta Support";
    private readonly IConfiguration _config;

    public SendGridEmailService(IConfiguration config)
    {
        _config = config;
    }

    public async Task SendPasswordResetEmailAsync(string toEmail, string resetLink)
    {
        var apiKey = _config["SendGrid:ApiKey"];
        var client = new SendGridClient(apiKey);

        var from = CreateSender();
        var to = new EmailAddress(toEmail);

        var subject = "איפוס סיסמה";

        var htmlContent = $@"
        <div style='font-family:Arial; direction:rtl'>
            <h2>איפוס סיסמה</h2>
            <p>לחץ על הקישור הבא כדי לאפס סיסמה:</p>
            <a href='{resetLink}' style='background:#2563eb;color:white;padding:10px 20px;border-radius:5px;text-decoration:none'>
                איפוס סיסמה
            </a>
        </div>";

        var msg = MailHelper.CreateSingleEmail(from, to, subject, "", htmlContent);

        var response = await client.SendEmailAsync(msg);
        Console.WriteLine("SENDGRID STATUS: " + response.StatusCode);

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Body.ReadAsStringAsync();
            throw new Exception($"SendGrid error: {body}");
        }
    }

    public async Task SendEmailAsync(string to, string subject, string html)
    {
        var apiKey = _config["SendGrid:ApiKey"];
        var client = new SendGridClient(apiKey);

        var from = CreateSender();
        var toEmail = new EmailAddress(to);

        var msg = MailHelper.CreateSingleEmail(from, toEmail, subject, "", html);

        var response = await client.SendEmailAsync(msg);

        Console.WriteLine("SENDGRID STATUS: " + response.StatusCode);

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Body.ReadAsStringAsync();
            throw new Exception($"SendGrid error: {body}");
        }
    }


    public async Task SendTrialReminderAsync(string email, string companyName, string subdomain, int daysLeft, Guid tenantId, string language = "en")
    {
        var apiKey = _config["SendGrid:ApiKey"];
        var client = new SendGridClient(apiKey);

        var from = CreateSender();
        var to = new EmailAddress(email);

        var content = ClientaCustomerEmailTemplates.BuildTrialReminder(
            language,
            companyName,
            daysLeft,
            GetBillingUrl());

        var msg = MailHelper.CreateSingleEmail(from, to, content.Subject, "", content.HtmlBody);
        var response = await client.SendEmailAsync(msg);
        Console.WriteLine("SENDGRID STATUS: " + response.StatusCode);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Body.ReadAsStringAsync();
            throw new Exception($"SendGrid error: {body}");
        }
    }

    public async Task SendTrialExpiredAsync(string email, string companyName, string subdomain, Guid tenantId, string language = "en")
    {
        var apiKey = _config["SendGrid:ApiKey"];
        var client = new SendGridClient(apiKey);

        var from = CreateSender();
        var to = new EmailAddress(email);

        var content = ClientaCustomerEmailTemplates.BuildTrialExpired(
            language,
            companyName,
            GetBillingUrl());

        var msg = MailHelper.CreateSingleEmail(from, to, content.Subject, "", content.HtmlBody);
        var response = await client.SendEmailAsync(msg);
        Console.WriteLine("SENDGRID STATUS: " + response.StatusCode);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Body.ReadAsStringAsync();
            throw new Exception($"SendGrid error: {body}");
        }
    }


    public async Task SendInviteEmailAsync(string toEmail, string inviteLink)
    {
        Console.WriteLine("SendInviteEmailAsync by sendgrid");
        var apiKey = _config["SendGrid:ApiKey"];
        var client = new SendGridClient(apiKey);

        var from = CreateSender();
        var to = new EmailAddress(toEmail);

        var subject = "הזמנה למערכת";

        var htmlContent = $@"
    <div style='font-family:Arial; direction:rtl'>
        <h2>הוזמנת למערכת Clienta</h2>
        <p>לחץ על הקישור הבא כדי להפעיל את החשבון שלך:</p>
        <a href='{inviteLink}' style='background:#16a34a;color:white;padding:10px 20px;border-radius:5px;text-decoration:none'>
            הפעל חשבון
        </a>
    </div>";

        var msg = MailHelper.CreateSingleEmail(from, to, subject, "", htmlContent);

        var response = await client.SendEmailAsync(msg);

        Console.WriteLine("SENDGRID STATUS: " + response.StatusCode);

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Body.ReadAsStringAsync();
            throw new Exception($"SendGrid error: {body}");
        }
    }

    private EmailAddress CreateSender()
    {
        var configuredEmail = _config["SendGrid:FromEmail"];
        var configuredName = _config["SendGrid:FromName"];
        var email = string.IsNullOrWhiteSpace(configuredEmail) ? DefaultFromEmail : configuredEmail.Trim();
        var name = string.IsNullOrWhiteSpace(configuredName) ? DefaultFromName : configuredName.Trim();
        return new EmailAddress(email, name);
    }

    private string GetBillingUrl()
    {
        var baseUrl = (_config["App:BaseUrl"] ?? "https://clienta.digitalpenpro.com").TrimEnd('/');
        return $"{baseUrl}/billing";
    }
}
