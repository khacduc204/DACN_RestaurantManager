using System.Net;
using System.Net.Mail;
using KD_Restaurant.Options;
using Microsoft.Extensions.Options;
namespace KD_Restaurant.Services;

public class SmtpEmailSender(IOptions<SmtpOptions> options, ILogger<SmtpEmailSender> logger) : IEmailSender
{
    public async Task SendEmailAsync(string toEmail,string subject,string htmlBody,CancellationToken cancellationToken=default)
    {
        var result=await SendOutboxAsync(Guid.NewGuid(),toEmail,subject,htmlBody,cancellationToken);
        if(result.State!=EmailDeliveryState.Sent) throw new InvalidOperationException(result.ErrorCode??"EMAIL_NOT_SENT");
    }
    public async Task<EmailDeliveryResult> SendOutboxAsync(Guid outboxId,string toEmail,string subject,string htmlBody,CancellationToken cancellationToken=default)
    {
        var o=options.Value;
        if(string.IsNullOrWhiteSpace(o.Host)||string.IsNullOrWhiteSpace(o.FromEmail)) return new(EmailDeliveryState.Failed,"SMTP_NOT_CONFIGURED");
        MailAddress recipient,from;
        try { recipient=new MailAddress(toEmail);from=new MailAddress(o.FromEmail,o.FromName); }
        catch(Exception ex)when(ex is FormatException or ArgumentException){return new(EmailDeliveryState.Failed,"INVALID_ADDRESS");}
        using var client=new SmtpClient(o.Host,o.Port){EnableSsl=o.EnableSsl,Timeout=o.Timeout};
        if(!string.IsNullOrWhiteSpace(o.UserName))client.Credentials=new NetworkCredential(o.UserName,o.Password);
        using var message=new MailMessage{From=from,Subject=subject,Body=htmlBody,IsBodyHtml=true};
        message.To.Add(recipient);message.Headers.Add("Message-ID",$"<booking-{outboxId:N}@kd-restaurant.local>");
        try { await client.SendMailAsync(message,cancellationToken);return new(EmailDeliveryState.Sent); }
        catch(SmtpFailedRecipientsException){return new(EmailDeliveryState.Failed,"SMTP_RECIPIENT_REJECTED");}
        catch(SmtpException ex) when ((int)ex.StatusCode>=500){return new(EmailDeliveryState.Failed,"SMTP_REJECTED");}
        catch(Exception ex) when(ex is SmtpException or OperationCanceledException or IOException)
        {
            logger.LogWarning("Email outbox {OutboxId} delivery outcome unknown; manual review required.",outboxId);
            return new(EmailDeliveryState.NeedsReview,"SMTP_OUTCOME_UNKNOWN");
        }
    }
}
