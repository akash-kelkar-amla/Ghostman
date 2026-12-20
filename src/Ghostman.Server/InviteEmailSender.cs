using System.Net;
using System.Net.Mail;

namespace Ghostman.Server;

/// <summary>Sends email notifications when a user is invited to a team.</summary>
public interface IInviteEmailSender
{
    Task SendTeamInviteAsync(string toEmail, string teamName, string invitedByEmail, CancellationToken ct = default);
}

/// <summary>Raised when an invite email could not be sent (SMTP unconfigured or delivery failed).</summary>
public sealed class EmailDeliveryException(string message, int statusCode, Exception? innerException = null)
    : Exception(message, innerException)
{
    public int StatusCode { get; } = statusCode;
}

public record EmailSettings(
    string SmtpHost = "",
    int SmtpPort = 587,
    bool UseSsl = true,
    string? Username = null,
    string? Password = null,
    string FromAddress = "",
    string FromName = "Ghostman")
{
    public bool IsConfigured => !string.IsNullOrWhiteSpace(SmtpHost) && !string.IsNullOrWhiteSpace(FromAddress);

    public static EmailSettings FromConfig(IConfiguration cfg) => new(
        SmtpHost: cfg["Email:SmtpHost"] ?? "",
        SmtpPort: int.TryParse(cfg["Email:SmtpPort"], out var p) && p > 0 ? p : 587,
        UseSsl: !bool.TryParse(cfg["Email:UseSsl"], out var ssl) || ssl,
        Username: cfg["Email:Username"],
        Password: cfg["Email:Password"],
        FromAddress: cfg["Email:FromAddress"] ?? "",
        FromName: string.IsNullOrWhiteSpace(cfg["Email:FromName"]) ? "Ghostman" : cfg["Email:FromName"]!);
}

internal sealed class SmtpInviteEmailSender(EmailSettings settings, ILogger<SmtpInviteEmailSender> logger) : IInviteEmailSender
{
    public async Task SendTeamInviteAsync(string toEmail, string teamName, string invitedByEmail, CancellationToken ct = default)
    {
        using var message = new MailMessage
        {
            From = new MailAddress(settings.FromAddress, settings.FromName),
            Subject = $"You're invited to join team \"{teamName}\" on Ghostman",
            Body = $"""
                {invitedByEmail} invited you to join the team "{teamName}" on Ghostman.

                To accept this invitation:
                1. Open Ghostman Desktop.
                2. Sign in with your verified email address ({toEmail}).
                3. Open Account -> Teams and click Accept under Pending team invitations.
                """,
            IsBodyHtml = false,
        };
        message.To.Add(toEmail);

        using var smtp = new SmtpClient(settings.SmtpHost, settings.SmtpPort)
        {
            EnableSsl = settings.UseSsl,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            UseDefaultCredentials = false,
        };
        if (!string.IsNullOrWhiteSpace(settings.Username))
            smtp.Credentials = new NetworkCredential(settings.Username, settings.Password ?? "");

        try
        {
            await smtp.SendMailAsync(message, ct);
            logger.LogInformation("Sent team invite email to {ToEmail} for team {TeamName}.", toEmail, teamName);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Failed to send team invite email via SMTP host {SmtpHost}:{SmtpPort}", settings.SmtpHost, settings.SmtpPort);
            throw new EmailDeliveryException("Failed to send invitation email. Please try again later.", StatusCodes.Status502BadGateway, ex);
        }
    }
}

internal sealed class NoOpInviteEmailSender(ILogger<NoOpInviteEmailSender> logger) : IInviteEmailSender
{
    public Task SendTeamInviteAsync(string toEmail, string teamName, string invitedByEmail, CancellationToken ct = default)
    {
        logger.LogInformation("SMTP is not configured (Email:SmtpHost / Email:FromAddress); skipping invite email for team {TeamName}.", teamName);
        throw new EmailDeliveryException("Email delivery is not configured on this server.", StatusCodes.Status503ServiceUnavailable);
    }
}
