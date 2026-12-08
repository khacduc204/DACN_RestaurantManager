using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using KD_Restaurant.ViewModels;
namespace KD_Restaurant.Services.Ai;

// Preserve natural language. Redact labelled personal data and recognizable PII;
// fail closed for sensitive content that cannot be safely separated.
public static class AiPrivacy
{
    public static string Normalize(string text)
    {
        var b=new StringBuilder();foreach(var c in text.Normalize(NormalizationForm.FormD))if(CharUnicodeInfo.GetUnicodeCategory(c)!=UnicodeCategory.NonSpacingMark)b.Append(c is 'đ' or 'Đ'?'d':char.ToLowerInvariant(c));return b.ToString();
    }
    public static string ForModel(string text)
    {
        if(string.IsNullOrWhiteSpace(text))return "";
        if(text.Any(c=>char.IsControl(c)&&c is not('\n' or '\r' or '\t')))throw new AiUnavailable("Câu hỏi chứa ký tự không an toàn. Vui lòng diễn đạt lại, bỏ thông tin cá nhân.","AI_PRIVACY_REPHRASE",400);
        string Mask(string pattern,string value)=>Regex.Replace(value,pattern,"[đã ẩn]",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
        text=Mask(@"https?://\S+|[\w.+-]+@[\w.-]+\.[a-zA-Z]{2,}|\bAIza[\w-]+\b|\b(?:sk-|Bearer\s+)[A-Za-z0-9_./+\-=]+",text);
        text=Mask(@"\b(?:(?:tôi|toi|mình|minh|em)\s+(?:tên|ten)|(?:họ\s*tên|ho\s*ten|người\s*nhận|nguoi\s*nhan))\s*[:=]?\s+[^,;.!?\r\n]+",text);
        text=Regex.Replace(text,@"\b(?:[Tt]ôi là|[Tt]oi la|[Mm]ình là|[Mm]inh la)\s+\p{Lu}[\p{L}'-]*(?:\s+\p{Lu}[\p{L}'-]*){0,3}","[đã ẩn]",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
        text=Mask(@"\b(?:địa\s*chỉ|dia\s*chi|nhà\s*tôi|nha\s*toi|số\s*tài\s*khoản|so\s*tai\s*khoan|cccd|cmnd|mật\s*khẩu|mat\s*khau|password|secret|api\s*key|token)\s*[:=]?\s*[^,;.!?\r\n]+",text);
        text=Mask(@"\b\d+[\w/-]*\s+(?:đường|duong|phố|pho|ngõ|ngo|hẻm|hem)\s+[^,;.!?\r\n]+",text);
        text=Mask(@"\b(?:Nguyễn|Nguyen|Trần|Tran|Lê|Le|Phạm|Pham|Hoàng|Hoang|Huỳnh|Huynh|Đặng|Dang|Đỗ|Do|Bùi|Bui)\s+(?:[\p{L}'-]+\s+){0,2}[\p{L}'-]+",text);
        text=Mask(@"(?<!\d)(?:\+?\d[\s().-]*){8,}(?!\d)",text);
        if(Regex.IsMatch(Normalize(text),@"\b(?:the ngan hang|so the|ma otp|thong tin tai khoan|chuyen khoan vao)\b",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100))||Regex.IsMatch(text,@"\b[A-Za-z0-9_\-]{28,}\b",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)))throw new AiUnavailable("Vui lòng bỏ thông tin tài khoản, thanh toán hoặc chuỗi bí mật rồi hỏi lại về món ăn/nhà hàng.","AI_PRIVACY_REPHRASE",400);
        return text.Trim();
    }
    public static string[] Avoided(string text)
    {
        var avoided=new HashSet<string>();
        foreach(Match m in Regex.Matches(Normalize(text),@"\b(?<negative>khong )?(?:an |thich (?:an )?|dung )?(?:mon )?(?<food>hai san|bo|ga|heo|ca|cay|dau)\b",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)))
        {
            if(m.Groups["negative"].Success)avoided.Add(m.Groups["food"].Value);
            else if(m.Value.StartsWith("thich ",StringComparison.Ordinal)||m.Value.StartsWith("an ",StringComparison.Ordinal))avoided.Remove(m.Groups["food"].Value);
        }
        return avoided.ToArray();
    }
    public static void ReadPreferences(AiChatRequest r)
    {
        var n=Normalize(r.Text);
        var people=Regex.Match(n,@"\b(\d{1,2})\s*(?:nguoi|khach)\b",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
        if(people.Success&&int.TryParse(people.Groups[1].Value,out var p)&&p is >=1 and <=50)r.People=p;
        var money=Regex.Match(n,@"\b(\d{1,3}(?:[.,]\d{3})+|\d{1,9}(?:[.,]\d{1,2})?)\s*(trieu|tr|nghin|ngan|k|dong|d)\b",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
        if(!money.Success)return;
        var unit=money.Groups[2].Value;var value=money.Groups[1].Value;
        value=unit is "trieu" or "tr"?value.Replace(',','.'):value.Replace(".","").Replace(",","");
        if(decimal.TryParse(value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var amount))
        {amount*=unit is "trieu" or "tr"?1000000:unit is "k" or "ngan" or "nghin"?1000:1;if(amount is >0 and <=100000000)r.Budget=(int)amount;}
    }
    public static string HistoryForModel(string text)
    {
        var r=new AiChatRequest{Text=text};ReadPreferences(r);
        return ForModel(text);
    }
    public static string SafeOutput(string text)
    {
        text=ForModel(text);
        // Do not turn a generated request for PII into meaningless masked prose.
        text=Regex.Replace(text,@"[^\n.!?]*(?:\[đã ẩn\]|(?:(?:cung cấp|cho biết|nhập|gửi|xin|cho mình|cho tôi)[^\n.!?]*(?:địa chỉ|điện thoại|email|họ tên)))[^\n.!?]*[.!?]?",
            "Thông tin liên hệ và nhận hàng chỉ nhập tại form checkout của website.",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
        return text.Length>6000?text[..6000]:text;
    }
}
