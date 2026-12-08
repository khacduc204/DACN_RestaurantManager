using System.Threading;
using System.Threading.Tasks;
using KD_Restaurant.Services.Models;

namespace KD_Restaurant.Services
{
    public interface IMomoPaymentService
    {
        bool NewPaymentsAllowed => true;
        string PartnerCode { get; }
        bool ValidateCallback(MomoCallbackModel callback);
        string? ConfigurationError();
        Task<MomoQueryResult?> QueryPaymentAsync(string orderId, CancellationToken cancellationToken = default);
        Task<MomoPaymentResult> CreatePaymentAsync(MomoPaymentRequest request, CancellationToken cancellationToken = default);
    }
}
