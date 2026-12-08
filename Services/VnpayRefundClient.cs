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

public sealed record VnpayRefundEvidence(VnpayRefundState State,string ResponseCode,string TransactionStatus,string TransactionNo,string Fingerprint);
public interface IVnpayRefundClient
{
    Task<VnpayRefundEvidence?> SendAsync(VnpayPayment payment,VnpayRefund refund,CancellationToken ct=default);
}

public sealed class VnpayRefundClient(HttpClient http,IOptions<VnpayOptions> options):IVnpayRefundClient
{
    public static void ValidateConfiguration(IOptions<VnpayOptions> options)
    {
        var o=options.Value;
        if(!o.Enabled||!o.RefundEnabled||o.Environment!="Sandbox"||!IPAddress.TryParse(o.QueryDrServerIp,out var ip)||ip.Equals(IPAddress.Any)||ip.Equals(IPAddress.IPv6Any))throw new InvalidOperationException("Refund Sandbox configuration missing.");
        _=new VnpayProtocol(options).OutboundConfiguration();
    }
    public async Task<VnpayRefundEvidence?> SendAsync(VnpayPayment p,VnpayRefund r,CancellationToken ct=default)
    {
        var o=options.Value;
        if(!o.Enabled||!o.RefundEnabled||o.Environment!="Sandbox"||p.Environment!="Sandbox"||p.TmnCode!=o.Sandbox.TmnCode||
            !IPAddress.TryParse(o.QueryDrServerIp,out var ip)||ip.Equals(IPAddress.Any)||ip.Equals(IPAddress.IPv6Any))throw new InvalidOperationException("Refund Sandbox configuration missing.");
        ValidateConfiguration(options);
        var config=new VnpayProtocol(options).OutboundConfiguration();
        static string Date(DateTime t)=>t.AddHours(7).ToString("yyyyMMddHHmmss",CultureInfo.InvariantCulture);
        var d=new Dictionary<string,string>{["vnp_RequestId"]=r.RequestId,["vnp_Version"]="2.1.0",["vnp_Command"]="refund",["vnp_TmnCode"]=p.TmnCode,
            ["vnp_TransactionType"]=r.TransactionType,["vnp_TxnRef"]=p.TxnRef,["vnp_Amount"]=checked((long)r.Amount*100).ToString(CultureInfo.InvariantCulture),
            ["vnp_TransactionNo"]=p.TransactionNo??"",["vnp_TransactionDate"]=Date(p.CreatedAtUtc),["vnp_CreateBy"]=r.ActorId.ToString(CultureInfo.InvariantCulture),
            ["vnp_CreateDate"]=Date(r.CreatedAtUtc),["vnp_IpAddr"]=o.QueryDrServerIp,["vnp_OrderInfo"]="Refund "+r.RequestId};
        var fields=new[]{"vnp_RequestId","vnp_Version","vnp_Command","vnp_TmnCode","vnp_TransactionType","vnp_TxnRef","vnp_Amount","vnp_TransactionNo","vnp_TransactionDate","vnp_CreateBy","vnp_CreateDate","vnp_IpAddr","vnp_OrderInfo"};
        d["vnp_SecureHash"]=VnpayProtocol.Signature(string.Join("|",fields.Select(k=>d[k])),config.HashSecret);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var request=new HttpRequestMessage(HttpMethod.Post,VnpayQueryDrClient.SandboxEndpoint){Content=JsonContent.Create(d)};
        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);if(!response.IsSuccessStatusCode)return null;
        await using var stream=await response.Content.ReadAsStreamAsync(timeout.Token);using var bytes=new MemoryStream();var buffer=new byte[4096];int n;
        while((n=await stream.ReadAsync(buffer,timeout.Token))>0){if(bytes.Length+n>16384)return null;bytes.Write(buffer,0,n);}
        using var json=JsonDocument.Parse(bytes.ToArray());if(json.RootElement.ValueKind!=JsonValueKind.Object)return null;
        var data=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var prop in json.RootElement.EnumerateObject())if(prop.Value.ValueKind!=JsonValueKind.String||!data.TryAdd(prop.Name,prop.Value.GetString()!)||data.Count>32||data[prop.Name].Length>1024)return null;
        string Get(string k)=>data.GetValueOrDefault(k)??"";
        fields=["vnp_ResponseId","vnp_Command","vnp_ResponseCode","vnp_Message","vnp_TmnCode","vnp_TxnRef","vnp_Amount","vnp_BankCode","vnp_PayDate","vnp_TransactionNo","vnp_TransactionType","vnp_TransactionStatus","vnp_OrderInfo"];
        var canonical=string.Join("|",fields.Select(Get));var hash=Get("vnp_SecureHash");
        if(!Regex.IsMatch(hash,@"^[a-fA-F0-9]{128}$")||!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(hash),Convert.FromHexString(VnpayProtocol.Signature(canonical,config.HashSecret))))return null;
        if(Get("vnp_ResponseId").Length is <1 or >32||Get("vnp_Command") is not("" or "refund")||Get("vnp_TmnCode")!=p.TmnCode||Get("vnp_TxnRef")!=p.TxnRef||
            Get("vnp_Amount")!=d["vnp_Amount"]||Get("vnp_TransactionType")!=r.TransactionType||Get("vnp_OrderInfo")!=d["vnp_OrderInfo"]||
            !Regex.IsMatch(Get("vnp_ResponseCode"),@"^[0-9]{2}$")||!Regex.IsMatch(Get("vnp_TransactionStatus"),@"^[0-9]{2}$"))return null;
        var state=VnpayRefundState.Unknown;var code=Get("vnp_ResponseCode");var status=Get("vnp_TransactionStatus");
        if(code=="00"&&status=="00"&&Regex.IsMatch(Get("vnp_TransactionNo"),@"^[0-9]{1,20}$")&&Get("vnp_TransactionNo").TrimStart('0').Length>0&&
            DateTime.TryParseExact(Get("vnp_PayDate"),"yyyyMMddHHmmss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date)&&date.AddHours(-7)>=r.CreatedAtUtc.AddSeconds(-1)&&date.AddHours(-7)<=DateTime.UtcNow.AddMinutes(1))state=VnpayRefundState.Succeeded;
        else if(code=="94"||code=="00"&&status is "01" or "05" or "06")state=VnpayRefundState.Pending;
        else if(code is "02" or "03" or "91" or "95" or "97"||code=="00"&&status is "02" or "09")state=VnpayRefundState.Failed;
        return new(state,code,status,Get("vnp_TransactionNo").TrimStart('0'),Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("REFUND|"+canonical))).ToLowerInvariant());
    }
}
