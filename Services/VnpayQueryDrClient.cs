using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using Microsoft.Extensions.Options;

namespace KD_Restaurant.Services;

public interface IVnpayQueryDrClient
{
    Task<VnpayCallback?> QueryAsync(VnpayPayment attempt, DateTime now, CancellationToken ct = default);
}

// QueryDR has a pipe-delimited checksum, NOT the PAY URL checksum.
// https://sandbox.vnpayment.vn/apis/docs/truy-van-hoan-tien/querydr%26refund.html
public sealed class VnpayQueryDrClient(HttpClient http, IOptions<VnpayOptions> options) : IVnpayQueryDrClient
{
    public const string SandboxEndpoint = "https://sandbox.vnpayment.vn/merchant_webapi/api/transaction";
    private static readonly string[] RequestFields = ["vnp_RequestId","vnp_Version","vnp_Command","vnp_TmnCode","vnp_TxnRef","vnp_TransactionDate","vnp_CreateDate","vnp_IpAddr","vnp_OrderInfo"];
    private static readonly string[] ResponseFields = ["vnp_ResponseId","vnp_Command","vnp_ResponseCode","vnp_Message","vnp_TmnCode","vnp_TxnRef","vnp_Amount","vnp_BankCode","vnp_PayDate","vnp_TransactionNo","vnp_TransactionType","vnp_TransactionStatus","vnp_OrderInfo","vnp_PromotionCode","vnp_PromotionAmount"];
    private static string Data(IReadOnlyDictionary<string,string> fields, IEnumerable<string> order) => string.Join("|",order.Select(k=>fields.GetValueOrDefault(k)??""));
    public async Task<VnpayCallback?> QueryAsync(VnpayPayment attempt, DateTime now, CancellationToken ct = default)
    {
        var o=options.Value;
        if(!o.Enabled||!o.QueryDrEnabled||o.Environment!="Sandbox"||attempt.Environment!="Sandbox"||attempt.TmnCode!=o.Sandbox.TmnCode||
            !IPAddress.TryParse(o.QueryDrServerIp,out var ip)||ip.Equals(IPAddress.Any)||ip.Equals(IPAddress.IPv6Any))
            throw new InvalidOperationException("QueryDR Sandbox configuration is incomplete.");
        var c=new VnpayProtocol(options).OutboundConfiguration();
        string Local(DateTime utc)=>utc.AddHours(7).ToString("yyyyMMddHHmmss",CultureInfo.InvariantCulture);
        var request=new Dictionary<string,string>
        {
            ["vnp_RequestId"]=Guid.NewGuid().ToString("N"),["vnp_Version"]="2.1.0",["vnp_Command"]="querydr",
            ["vnp_TmnCode"]=attempt.TmnCode,["vnp_TxnRef"]=attempt.TxnRef,["vnp_TransactionDate"]=Local(attempt.CreatedAtUtc),
            ["vnp_CreateDate"]=Local(now),["vnp_IpAddr"]=o.QueryDrServerIp,["vnp_OrderInfo"]=attempt.OrderInfo
        };
        request["vnp_SecureHash"]=VnpayProtocol.Signature(Data(request,RequestFields),c.HashSecret);
        // No automatic HTTP retry. No raw request/response/signature logging.
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var message=new HttpRequestMessage(HttpMethod.Post,SandboxEndpoint){Content=JsonContent.Create(request)};
        using var response=await http.SendAsync(message,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        if(!response.IsSuccessStatusCode)
            throw new HttpRequestException("VNPAY QueryDR HTTP error",null,response.StatusCode);
        await using var stream=await response.Content.ReadAsStreamAsync(timeout.Token);
        using var bytes=new MemoryStream();var buffer=new byte[4096];int read;
        while((read=await stream.ReadAsync(buffer,timeout.Token))>0)
        {if(bytes.Length+read>16384)return null;bytes.Write(buffer,0,read);}
        using var json=JsonDocument.Parse(bytes.ToArray());
        if(json.RootElement.ValueKind!=JsonValueKind.Object)return null;
        var fields=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var field in json.RootElement.EnumerateObject())
            if(field.Value.ValueKind!=JsonValueKind.String||!fields.TryAdd(field.Name,field.Value.GetString()!)||fields.Count>32||fields[field.Name].Length>1024)return null;
        string Get(string key)=>fields.GetValueOrDefault(key)??"";
        var hash=Get("vnp_SecureHash");if(!Regex.IsMatch(hash,@"^[a-fA-F0-9]{128}$"))return null;
        var data=Data(fields,ResponseFields);
        if(!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(hash),Convert.FromHexString(VnpayProtocol.Signature(data,c.HashSecret))))return null;
        if(Get("vnp_ResponseId").Length is <1 or >32||Get("vnp_Command") is not("" or "querydr")||
            Get("vnp_TmnCode")!=attempt.TmnCode||Get("vnp_TxnRef")!=attempt.TxnRef||Get("vnp_ResponseCode")!="00"||
            Get("vnp_TransactionType")!="01"||!Regex.IsMatch(Get("vnp_Amount"),@"^[0-9]{1,12}$")||
            !long.TryParse(Get("vnp_Amount"),out var amount)||!Regex.IsMatch(Get("vnp_TransactionStatus"),@"^[0-9]{2}$")||
            !Regex.IsMatch(Get("vnp_TransactionNo"),@"^[0-9]{1,20}$")||Get("vnp_OrderInfo").Length is <1 or >255)return null;
        DateTime? paid=null;
        if(DateTime.TryParseExact(Get("vnp_PayDate"),"yyyyMMddHHmmss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var local))paid=DateTime.SpecifyKind(local.AddHours(-7),DateTimeKind.Utc);
        // Fingerprint includes source, excludes signature; never manufacture an IPN signature.
        var fingerprint=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("QUERYDR|"+data))).ToLowerInvariant();
        return new(attempt.TxnRef,attempt.TmnCode,amount,Get("vnp_OrderInfo"),Get("vnp_TransactionNo"),"00",Get("vnp_TransactionStatus"),paid,fingerprint,null);
    }
}

// Sandbox host is single-process. Bound retries per stored attempt; restart resets this budget.
// No background polling, no retry on network failure; all starts count toward the budget.
public sealed class VnpayQueryDrLimit
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid,(int Count,DateTime Next)> attempts=new();
    public bool TryBegin(Guid id,DateTime now)
    {
        lock(attempts)
        {
            if(attempts.TryGetValue(id,out var prior))
            {if(prior.Count>=5||now<prior.Next)return false;attempts[id]=(prior.Count+1,now.AddMinutes(5));}
            else{if(attempts.Count>=10000)return false;attempts[id]=(1,now.AddMinutes(5));}
            return true;
        }
    }
}
