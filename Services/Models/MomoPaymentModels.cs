using System.Text.Json.Serialization;
using System.ComponentModel.DataAnnotations;

namespace KD_Restaurant.Services.Models
{
    public class MomoPaymentRequest
    {
        public string RequestId { get; set; } = string.Empty;
        public string OrderId { get; set; } = string.Empty;
        public string OrderInfo { get; set; } = string.Empty;
        public long Amount { get; set; }
        public string ReturnUrl { get; set; } = string.Empty;
        public string NotifyUrl { get; set; } = string.Empty;
        public string ExtraData { get; set; } = string.Empty;
    }

    public class MomoPaymentResult
    {
        public bool Success { get; }
        public string? PayUrl { get; }
        public string? Message { get; }
        public bool CanReleasePending { get; }
        public int? ResultCode { get; }

        public MomoPaymentResult(bool success, string? payUrl, string? message, bool canReleasePending = false, int? resultCode = null)
        {
            Success = success;
            PayUrl = payUrl;
            Message = message;
            CanReleasePending = canReleasePending;
            ResultCode = resultCode;
        }
    }

    // Query response is accepted only by the authenticated server-to-server HTTP client.
    public class MomoQueryResult
    {
        public string? PartnerCode { get; set; }
        public string? RequestId { get; set; }
        public string? OrderId { get; set; }
        public long? Amount { get; set; }
        public long? TransId { get; set; }
        public int? ResultCode { get; set; }
        public long? ResponseTime { get; set; }
        public string? ExtraData { get; set; }
    }

    internal class MomoCreatePaymentResponse
    {
        public string? PartnerCode { get; set; }
        public string? OrderId { get; set; }
        public string? RequestId { get; set; }
        public long? Amount { get; set; }
        [JsonPropertyName("resultCode")]
        public int? ResultCode { get; set; }

        [JsonPropertyName("message")]
        public string? Message { get; set; }

        [JsonPropertyName("payUrl")]
        public string? PayUrl { get; set; }

        [JsonPropertyName("deeplink")]
        public string? Deeplink { get; set; }

        [JsonPropertyName("qrCodeUrl")]
        public string? QrCodeUrl { get; set; }
    }

    // Nullable values distinguish missing fields from a successful resultCode=0.
    public class MomoCallbackModel
    {
        public string? PartnerCode { get; set; }
        public string? OrderId { get; set; }
        public string? RequestId { get; set; }
        public long? Amount { get; set; }
        public string? OrderInfo { get; set; }
        public string? OrderType { get; set; }
        public long? TransId { get; set; }
        public int? ResultCode { get; set; }
        [DisplayFormat(ConvertEmptyStringToNull = false)]
        public string? Message { get; set; }
        public string? PayType { get; set; }
        public long? ResponseTime { get; set; }
        [DisplayFormat(ConvertEmptyStringToNull = false)]
        public string? ExtraData { get; set; }
        public string? Signature { get; set; }
    }
}
