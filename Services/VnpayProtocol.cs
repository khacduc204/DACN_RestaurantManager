using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using KD_Restaurant.Options;
using Microsoft.Extensions.Options;

namespace KD_Restaurant.Services;

public sealed record VnpayRequest(string TxnRef,int Amount,string OrderInfo,DateTime CreatedUtc,DateTime ExpiresUtc,string IpAddress);
public sealed record VnpayCallback(string TxnRef,string TmnCode,long AmountMinor,string OrderInfo,string TransactionNo,
    string ResponseCode,string TransactionStatus,DateTime? PayDateUtc,string Fingerprint,string? Currency)
{
    public bool Success=>ResponseCode=="00"&&TransactionStatus=="00";
}
public interface IVnpayGateway
{
    string BuildUrl(VnpayRequest request);
    VnpayCallback? Verify(IEnumerable<KeyValuePair<string,string[]>> query);
}

// PAY 2.1.0, official .NET/PHP sample: ordinal keys, form URL encoding UTF8, HMAC-SHA512.
// No HttpClient: this adapter only constructs a redirect and verifies signed inputs.
public sealed class VnpayProtocol(IOptions<VnpayOptions> options):IVnpayGateway
{
    public VnpayEndpointOptions Configuration()
    {
        var c=OutboundConfiguration();
        var localReturn=options.Value.AllowLocalhostSandboxReturn&&Uri.TryCreate(c.ReturnUrl,UriKind.Absolute,out var r)&&
            r.IsLoopback&&r.Host=="localhost"&&r.Scheme=="https"&&r.UserInfo==""&&r.Query==""&&r.Fragment==""&&r.AbsolutePath=="/Vnpay/Return";
        if((!PublicHttps(c.ReturnUrl)&&!localReturn)||(!string.IsNullOrWhiteSpace(c.IpnUrl)&&!PublicHttps(c.IpnUrl)))throw new InvalidOperationException("Thiếu URL callback VNPAY hợp lệ.");
        return c;
    }
    // Outbound QueryDR/refund do not require an inbound callback or a public web host.
    public VnpayEndpointOptions OutboundConfiguration()
    {
        var o=options.Value;
        // Production deliberately remains unavailable until a separately approved deployment.
        if(!o.Enabled||o.Environment!="Sandbox"||o.TimeoutMinutes is <5 or >30)
            throw new InvalidOperationException("VNPAY Sandbox chưa được cấu hình/kích hoạt hợp lệ.");
        var c=o.Sandbox;
        if(c.PaymentUrl is not ("https://sandbox.vnpayment.vn/paymentv2/vpcpay.html" or "https://sandbox.vnpaytest.vn/paymentv2/vpcpay.html")||
            !Regex.IsMatch(c.TmnCode,@"^[A-Za-z0-9]{8}$")||string.IsNullOrWhiteSpace(c.HashSecret))throw new InvalidOperationException("Thiếu cấu hình VNPAY Sandbox hợp lệ.");
        return c;
    }
    private static bool PublicHttps(string value)=>Uri.TryCreate(value,UriKind.Absolute,out var u)&&u.Scheme=="https"&&
        !u.IsLoopback&&u.UserInfo==""&&u.Fragment==""&&u.Query=="";
    public static string Canonical(IEnumerable<KeyValuePair<string,string>> values)=>string.Join("&",values
        .Where(p=>p.Key.StartsWith("vnp_",StringComparison.Ordinal)&&p.Key is not("vnp_SecureHash" or "vnp_SecureHashType")&&!string.IsNullOrEmpty(p.Value))
        .OrderBy(p=>p.Key,StringComparer.Ordinal).Select(p=>WebUtility.UrlEncode(p.Key)+"="+WebUtility.UrlEncode(p.Value)));
    public static string Signature(string canonical,string secret)=>Convert.ToHexString(HMACSHA512.HashData(Encoding.UTF8.GetBytes(secret),Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    public string BuildUrl(VnpayRequest r)
    {
        var c=Configuration();
        if(r.Amount<=0||!Regex.IsMatch(r.TxnRef,@"^[a-f0-9]{32}$")||!IPAddress.TryParse(r.IpAddress,out _)||
            r.ExpiresUtc<=r.CreatedUtc||r.OrderInfo.Length>255)throw new InvalidOperationException("Yêu cầu VNPAY không hợp lệ.");
        var values=new Dictionary<string,string>
        {
            ["vnp_Version"]="2.1.0",["vnp_Command"]="pay",["vnp_TmnCode"]=c.TmnCode,
            ["vnp_Amount"]=checked((long)r.Amount*100).ToString(CultureInfo.InvariantCulture),["vnp_CurrCode"]="VND",
            ["vnp_TxnRef"]=r.TxnRef,["vnp_OrderInfo"]=r.OrderInfo,["vnp_OrderType"]="other",["vnp_Locale"]="vn",
            ["vnp_ReturnUrl"]=c.ReturnUrl,["vnp_IpAddr"]=r.IpAddress,
            ["vnp_CreateDate"]=r.CreatedUtc.AddHours(7).ToString("yyyyMMddHHmmss",CultureInfo.InvariantCulture),
            ["vnp_ExpireDate"]=r.ExpiresUtc.AddHours(7).ToString("yyyyMMddHHmmss",CultureInfo.InvariantCulture)
        };
        var canonical=Canonical(values);return c.PaymentUrl+"?"+canonical+"&vnp_SecureHash="+Signature(canonical,c.HashSecret);
    }
    public VnpayCallback? Verify(IEnumerable<KeyValuePair<string,string[]>> query)
    {
        var c=OutboundConfiguration();var input=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var p in query)
        {
            if(!p.Key.StartsWith("vnp_",StringComparison.Ordinal)||p.Value.Length!=1||p.Key.Length>64||p.Value[0].Length>1024||!input.TryAdd(p.Key,p.Value[0]))return null;
            if(input.Count>32)return null;
        }
        if(!input.TryGetValue("vnp_SecureHash",out var received)||!Regex.IsMatch(received,@"^[a-fA-F0-9]{128}$"))return null;
        if(input.TryGetValue("vnp_SecureHashType",out var hashType)&&!string.Equals(hashType,"HMACSHA512",StringComparison.OrdinalIgnoreCase))return null;
        var canonical=Canonical(input);
        if(!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(received),Convert.FromHexString(Signature(canonical,c.HashSecret))))return null;
        string Get(string key)=>input.GetValueOrDefault(key)??"";
        if(Get("vnp_TmnCode")!=c.TmnCode||!Regex.IsMatch(Get("vnp_TxnRef"),@"^[a-f0-9]{32}$")||
            !Regex.IsMatch(Get("vnp_Amount"),@"^[0-9]{1,12}$")||!long.TryParse(Get("vnp_Amount"),out var amount)||
            !Regex.IsMatch(Get("vnp_ResponseCode"),@"^[0-9]{2}$")||!Regex.IsMatch(Get("vnp_TransactionStatus"),@"^[0-9]{2}$")||
            !Regex.IsMatch(Get("vnp_TransactionNo"),@"^[0-9]{1,20}$")||Get("vnp_OrderInfo").Length is 0 or >255)return null;
        DateTime? paid=null;
        if(DateTime.TryParseExact(Get("vnp_PayDate"),"yyyyMMddHHmmss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var local))paid=DateTime.SpecifyKind(local.AddHours(-7),DateTimeKind.Utc);
        return new(Get("vnp_TxnRef"),c.TmnCode,amount,Get("vnp_OrderInfo"),Get("vnp_TransactionNo"),Get("vnp_ResponseCode"),Get("vnp_TransactionStatus"),paid,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant(),input.GetValueOrDefault("vnp_CurrCode"));
    }
}
