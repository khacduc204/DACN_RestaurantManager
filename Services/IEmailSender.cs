using System.Threading;
using System.Threading.Tasks;

namespace KD_Restaurant.Services
{
    public interface IEmailSender
    {
        Task SendEmailAsync(string toEmail, string subject, string htmlBody, CancellationToken cancellationToken = default);
        Task<EmailDeliveryResult> SendOutboxAsync(Guid outboxId, string toEmail, string subject, string htmlBody, CancellationToken cancellationToken = default)
            => Task.FromResult(new EmailDeliveryResult(EmailDeliveryState.Failed, "OUTBOX_SENDER_UNSUPPORTED"));
    }
    public enum EmailDeliveryState { Sent, Failed, NeedsReview }
    public sealed record EmailDeliveryResult(EmailDeliveryState State, string? ErrorCode = null);
}
