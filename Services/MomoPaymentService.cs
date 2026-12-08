using System;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Globalization;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using KD_Restaurant.Options;
using KD_Restaurant.Services.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KD_Restaurant.Services
{
    public class MomoPaymentService : IMomoPaymentService
    {
        public bool NewPaymentsAllowed => _options.NewPaymentsEnabled;
        private readonly HttpClient _httpClient;
        private readonly MomoOptions _options;
        private readonly ILogger<MomoPaymentService> _logger;

        public string PartnerCode => _options.PartnerCode;

        public string? ConfigurationError()
        {
            if (string.IsNullOrWhiteSpace(_options.PartnerCode) || string.IsNullOrWhiteSpace(_options.AccessKey) ||
                string.IsNullOrWhiteSpace(_options.SecretKey)) return "Chưa cấu hình đầy đủ MoMo.";
            if (!_options.AutoCapture || _options.RequestType != "captureWallet")
                return "Chỉ hỗ trợ MoMo captureWallet thanh toán một bước.";
            if (!Uri.TryCreate(_options.Endpoint, UriKind.Absolute, out var endpoint) ||
                endpoint.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(endpoint.UserInfo) ||
                !string.IsNullOrEmpty(endpoint.Query) || !endpoint.AbsolutePath.EndsWith("/api/create", StringComparison.Ordinal))
                return "Endpoint MoMo không hợp lệ.";
            return null;
        }

        public bool ValidateCallback(MomoCallbackModel callback)
        {
            if (!_options.AutoCapture || _options.RequestType != "captureWallet" ||
                string.IsNullOrWhiteSpace(_options.SecretKey) || string.IsNullOrWhiteSpace(_options.AccessKey) ||
                string.IsNullOrWhiteSpace(_options.PartnerCode) || callback.PartnerCode != _options.PartnerCode ||
                string.IsNullOrWhiteSpace(callback.OrderId) || string.IsNullOrWhiteSpace(callback.RequestId) ||
                callback.Amount is null or <= 0 || callback.ResultCode is null || callback.TransId is null ||
                (MomoResultCodes.IsSuccess(callback.ResultCode) && callback.TransId <= 0) || callback.ResponseTime is null or <= 0 ||
                string.IsNullOrWhiteSpace(callback.OrderInfo) || string.IsNullOrWhiteSpace(callback.OrderType) ||
                string.IsNullOrWhiteSpace(callback.PayType) || callback.Message is null || callback.ExtraData is null ||
                callback.Signature is null || callback.Signature.Length != 64)
                return false;

            // MoMo captureWallet v2: official payment-result signature, NOT create-response signature.
            // https://developers.momo.vn/v3/docs/payment/api/wallet/onetime/
            var raw = $"accessKey={_options.AccessKey}&amount={callback.Amount.Value.ToString(CultureInfo.InvariantCulture)}" +
                $"&extraData={callback.ExtraData}&message={callback.Message}&orderId={callback.OrderId}" +
                $"&orderInfo={callback.OrderInfo}&orderType={callback.OrderType}&partnerCode={callback.PartnerCode}" +
                $"&payType={callback.PayType}&requestId={callback.RequestId}" +
                $"&responseTime={callback.ResponseTime.Value.ToString(CultureInfo.InvariantCulture)}" +
                $"&resultCode={callback.ResultCode.Value.ToString(CultureInfo.InvariantCulture)}" +
                $"&transId={callback.TransId.Value.ToString(CultureInfo.InvariantCulture)}";
            try
            {
                return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(Sign(raw, _options.SecretKey)),
                    Convert.FromHexString(callback.Signature));
            }
            catch (FormatException) { return false; }
        }

        public MomoPaymentService(HttpClient httpClient, IOptions<MomoOptions> options, ILogger<MomoPaymentService> logger)
        {
            _httpClient = httpClient;
            _options = options.Value;
            _logger = logger;
        }

        public async Task<MomoPaymentResult> CreatePaymentAsync(MomoPaymentRequest request, CancellationToken cancellationToken = default)
        {
            if (!NewPaymentsAllowed) return new MomoPaymentResult(false, null, "MoMo đã ngừng nhận giao dịch mới. Vui lòng chọn thanh toán tại nhà hàng.");
            var configurationError = ConfigurationError();
            if (configurationError != null) return new(false, null, configurationError, canReleasePending: true);
            if (string.IsNullOrWhiteSpace(request.RequestId) || request.Amount < 1000 || request.Amount > 50000000)
                return new(false, null, "Số tiền MoMo phải từ 1.000 đến 50.000.000 đồng.", canReleasePending: true);
            var requestId = request.RequestId;
            var rawSignature =
                $"accessKey={_options.AccessKey}" +
                $"&amount={request.Amount}" +
                $"&extraData={request.ExtraData}" +
                $"&ipnUrl={request.NotifyUrl}" +
                $"&orderId={request.OrderId}" +
                $"&orderInfo={request.OrderInfo}" +
                $"&partnerCode={_options.PartnerCode}" +
                $"&redirectUrl={request.ReturnUrl}" +
                $"&requestId={requestId}" +
                $"&requestType={_options.RequestType}";

            var signature = Sign(rawSignature, _options.SecretKey);

            var payload = new
            {
                partnerCode = _options.PartnerCode,
                partnerName = string.IsNullOrWhiteSpace(_options.PartnerName) ? "KD Restaurant" : _options.PartnerName,
                storeId = string.IsNullOrWhiteSpace(_options.StoreId) ? "KD_Restaurant" : _options.StoreId,
                requestId,
                amount = request.Amount.ToString(CultureInfo.InvariantCulture),
                orderId = request.OrderId,
                orderInfo = request.OrderInfo,
                redirectUrl = request.ReturnUrl,
                ipnUrl = request.NotifyUrl,
                lang = _options.Lang,
                requestType = _options.RequestType,
                extraData = request.ExtraData,
                orderGroupId = _options.OrderGroupId ?? string.Empty,
                autoCapture = _options.AutoCapture,
                signature
            };

            var json = JsonSerializer.Serialize(payload);
            using var httpContent = new StringContent(json, Encoding.UTF8, "application/json");

            HttpResponseMessage response;
            try
            {
                response = await _httpClient.PostAsync(_options.Endpoint, httpContent, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Không thể tạo yêu cầu thanh toán MoMo");
                return new MomoPaymentResult(false, null, "Không thể kết nối MoMo. Vui lòng thử lại sau.");
            }

            using var responseScope = response;
            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("MoMo API trả về HTTP {Status}", response.StatusCode);
                return new MomoPaymentResult(false, null, "MoMo tạm thời không khả dụng. Vui lòng thử lại.");
            }

            MomoCreatePaymentResponse? momoResponse;
            try
            {
                momoResponse = JsonSerializer.Deserialize<MomoCreatePaymentResponse>(responseBody, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });
            }
            catch (Exception ex)
            {
                _logger.LogError("Không thể phân tích phản hồi MoMo ({Type})", ex.GetType().Name);
                return new MomoPaymentResult(false, null, "Không đọc được phản hồi từ MoMo.");
            }

            if (momoResponse == null || momoResponse.PartnerCode != _options.PartnerCode ||
                momoResponse.RequestId != request.RequestId || momoResponse.OrderId != request.OrderId ||
                momoResponse.Amount != request.Amount)
                return new(false, null, "Phản hồi tạo giao dịch không khớp; cần đối soát.");
            if (MomoResultCodes.IsFinalFailure(momoResponse.ResultCode))
                return new(false, null, "MoMo đã từ chối giao dịch. Bạn có thể chọn phương thức khác.", true, momoResponse.ResultCode);
            if (momoResponse.ResultCode != 0 || string.IsNullOrWhiteSpace(momoResponse.PayUrl) ||
                !Uri.TryCreate(momoResponse.PayUrl, UriKind.Absolute, out var payUri) || payUri.Scheme != Uri.UriSchemeHttps)
            {
                _logger.LogWarning("MoMo không trả về yêu cầu thanh toán khớp dữ liệu đã gửi.");
                return new MomoPaymentResult(false, null, "Không tạo được liên kết thanh toán hợp lệ.");
            }

            return new MomoPaymentResult(true, momoResponse.PayUrl, momoResponse.Message);
        }

        public async Task<MomoQueryResult?> QueryPaymentAsync(string orderId, CancellationToken cancellationToken = default)
        {
            if (ConfigurationError() != null || string.IsNullOrWhiteSpace(orderId)) return null;
            var requestId = Guid.NewGuid().ToString("N");
            // English official query contract includes requestId in the request signature.
            // https://developers.momo.vn/v3/docs/payment/api/payment-api/query/
            var raw = $"accessKey={_options.AccessKey}&orderId={orderId}&partnerCode={_options.PartnerCode}&requestId={requestId}";
            using var content = new StringContent(JsonSerializer.Serialize(new
            {
                partnerCode = _options.PartnerCode, orderId, requestId, lang = _options.Lang,
                signature = Sign(raw, _options.SecretKey)
            }), Encoding.UTF8, "application/json");
            try
            {
                using var response = await _httpClient.PostAsync(new Uri(new Uri(_options.Endpoint), "query"), content, cancellationToken);
                if (!response.IsSuccessStatusCode) return null;
                var result = JsonSerializer.Deserialize<MomoQueryResult>(await response.Content.ReadAsStringAsync(cancellationToken),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (result?.PartnerCode != _options.PartnerCode || result.OrderId != orderId ||
                    result.RequestId != requestId || result.ResultCode == null || result.Amount == null ||
                    result.ResponseTime is null or <= 0 ||
                    (MomoResultCodes.IsSuccess(result.ResultCode) && result.TransId is null or <= 0)) return null;
                return result;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                _logger.LogWarning("Chưa thể đối soát MoMo ({Type}).", ex.GetType().Name);
                return null;
            }
        }

        private static string Sign(string rawData, string secretKey)
        {
            using var hmac = new System.Security.Cryptography.HMACSHA256(Encoding.UTF8.GetBytes(secretKey));
            var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(rawData));
            var builder = new StringBuilder(hash.Length * 2);
            foreach (var b in hash)
            {
                builder.AppendFormat("{0:x2}", b);
            }
            return builder.ToString();
        }
    }
}
