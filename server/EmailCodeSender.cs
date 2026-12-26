using System.Net;
using System.Net.Mail;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace NexaRemote.Server;

public sealed class EmailCodeSender
{
    private readonly IConfiguration configuration;
    private readonly ILogger<EmailCodeSender> logger;

    public EmailCodeSender(IConfiguration configuration, ILogger<EmailCodeSender> logger)
    {
        this.configuration = configuration;
        this.logger = logger;
    }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(configuration["NEXA_REMOTE_SMTP_HOST"]) &&
        !string.IsNullOrWhiteSpace(configuration["NEXA_REMOTE_SMTP_FROM"]);

    public async Task SendAsync(string email, string code, CancellationToken cancellationToken)
    {
        var host = configuration["NEXA_REMOTE_SMTP_HOST"];
        var from = configuration["NEXA_REMOTE_SMTP_FROM"];
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(from))
        {
            logger.LogWarning(
                "NexaDesk login code for {Email} is {Code}. Configure NEXA_REMOTE_SMTP_HOST and NEXA_REMOTE_SMTP_FROM to send codes by email.",
                email,
                code);
            return;
        }

        var port = int.TryParse(configuration["NEXA_REMOTE_SMTP_PORT"], out var parsedPort)
            ? parsedPort
            : 587;
        using var message = new MailMessage(from, email)
        {
            Subject = "Your NexaDesk verification code",
            Body =
                $"Your NexaDesk verification code is {code}.{Environment.NewLine}{Environment.NewLine}" +
                "The code expires in 10 minutes. If you did not request it, you can ignore this email.",
        };
        using var client = new SmtpClient(host, port)
        {
            EnableSsl = !string.Equals(
                configuration["NEXA_REMOTE_SMTP_SSL"],
                "false",
                StringComparison.OrdinalIgnoreCase),
        };
        var user = configuration["NEXA_REMOTE_SMTP_USER"];
        if (!string.IsNullOrWhiteSpace(user))
        {
            client.Credentials = new NetworkCredential(
                user,
                configuration["NEXA_REMOTE_SMTP_PASSWORD"]);
        }

        await client.SendMailAsync(message, cancellationToken);
    }
}
