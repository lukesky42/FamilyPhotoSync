using FamilyPhotoSync.Core.Options;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace FamilyPhotoSync.Core.Email;

public interface IEmailSender
{
    Task SendAsync(SmtpOptions options, string subject, string htmlBody, string textBody, CancellationToken cancellationToken = default);
}

public sealed class MailKitEmailSender(ILogger<MailKitEmailSender> logger) : IEmailSender
{
    public async Task SendAsync(
        SmtpOptions options,
        string subject,
        string htmlBody,
        string textBody,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(options.Host))
        {
            throw new InvalidOperationException("SMTP host is not configured.");
        }

        if (options.ToAddresses.Count == 0)
        {
            throw new InvalidOperationException("No digest recipients are configured.");
        }

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(options.FromDisplayName, options.FromAddress));
        foreach (var recipient in options.ToAddresses)
        {
            message.To.Add(MailboxAddress.Parse(recipient));
        }

        message.Subject = subject;
        message.Body = new BodyBuilder { HtmlBody = htmlBody, TextBody = textBody }.ToMessageBody();

        using var client = new SmtpClient
        {
            Timeout = (int)TimeSpan.FromSeconds(Math.Max(5, options.TimeoutSeconds)).TotalMilliseconds
        };

        var secureOptions = options.UseSslOnConnect
            ? SecureSocketOptions.SslOnConnect
            : options.UseStartTls
                ? SecureSocketOptions.StartTls
                : SecureSocketOptions.None;

        await client.ConnectAsync(options.Host, options.Port, secureOptions, cancellationToken).ConfigureAwait(false);

        if (!string.IsNullOrEmpty(options.Username))
        {
            await client.AuthenticateAsync(options.Username, options.Password ?? string.Empty, cancellationToken).ConfigureAwait(false);
        }

        await client.SendAsync(message, cancellationToken).ConfigureAwait(false);
        await client.DisconnectAsync(quit: true, cancellationToken).ConfigureAwait(false);

        logger.LogInformation("Email '{Subject}' sent to {Recipients} recipient(s).", subject, options.ToAddresses.Count);
    }
}
