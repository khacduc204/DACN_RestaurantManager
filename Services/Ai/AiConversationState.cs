using KD_Restaurant.Models;
using KD_Restaurant.ViewModels;
using System.Globalization;
using System.Text.RegularExpressions;
namespace KD_Restaurant.Services.Ai;

public static class AiConversationState
{
    // Versioned, non-PII context in optional metadata of USER messages only.
    // Assistant Model continues to contain the actual provider model name.
    public static string Encode(AiConversationContext c)=>$"CTX1|{c.Budget}|{c.People}|{c.BranchId}|{(byte?)c.OrderType}|{c.BookingDate:yyyyMMdd}|{c.TimeSlot}|{(c.BookingRequested?1:0)}|{c.PaymentChoice}";
    public static AiConversationContext Decode(string? model)
    {
        var c=new AiConversationContext();if(model?.StartsWith("CTX1|",StringComparison.Ordinal)!=true)return c;
        var p=model.Split('|');if(p.Length is not(7 or 9))return c;
        int? N(int i)=>int.TryParse(p[i],out var n)?n:null;
        c.Budget=N(1);c.People=N(2);c.BranchId=N(3);c.OrderType=N(4) is 1 or 2?(OrderType?)N(4):null;
        c.BookingDate=DateTime.TryParseExact(p[5],"yyyyMMdd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var d)?d:null;c.TimeSlot=string.IsNullOrEmpty(p[6])?null:p[6];
        if(p.Length==9){c.BookingRequested=p[7]=="1";c.PaymentChoice=p[8] is "IN_STORE" or "ONLINE"?p[8]:null;}return c;
    }
    public static AiConversationContext Merge(AiConversationContext previous,AiChatRequest r,string text)
    {
        var c=new AiConversationContext{Budget=r.Budget??previous.Budget,People=r.People??previous.People,BranchId=r.BranchId??previous.BranchId,OrderType=r.OrderType??previous.OrderType,BookingDate=r.BookingDate??previous.BookingDate,TimeSlot=r.TimeSlot??previous.TimeSlot,BookingRequested=previous.BookingRequested,PaymentChoice=previous.PaymentChoice};
        var parsed=new AiChatRequest{Text=text};AiPrivacy.ReadPreferences(parsed);c.Budget=parsed.Budget??c.Budget;c.People=parsed.People??c.People;
        var n=AiPrivacy.Normalize(text);
        var declined=Regex.IsMatch(n,@"\b(?:khong(?: muon| can)?|dung|huy) (?:dat|giu) ban\b");
        if(Regex.IsMatch(n,@"\b(?:dat|giu) ban\b")&&!declined)c.BookingRequested=true;
        if(declined)c.BookingRequested=false;
        if(Regex.IsMatch(n,@"\b(thanh toan tai (nha hang|quan)|tien mat|tra tai (nha hang|quan))\b"))c.PaymentChoice="IN_STORE";
        if(Regex.IsMatch(n,@"\b(online|vnpay|momo|dat coc)\b"))c.PaymentChoice="ONLINE";
        if(Regex.IsMatch(n,@"\b(giao (hang|tan noi)|mang ve|ship)\b")){c.OrderType=OrderType.Delivery;c.BookingRequested=false;}
        else if(Regex.IsMatch(n,@"\b(an tai (nha hang|quan)|dat ban)\b"))c.OrderType=OrderType.DineIn;
        var branch=Regex.Match(n,@"\b(?:chi nhanh|co so|cs)\s*(\d{1,6})\b");if(branch.Success)c.BranchId=int.Parse(branch.Groups[1].Value,CultureInfo.InvariantCulture);
        var date=Regex.Match(n,@"\b(\d{1,2})/(\d{1,2})(?:/(\d{4}))?\b");
        if(date.Success&&DateTime.TryParseExact($"{date.Groups[1].Value.PadLeft(2,'0')}/{date.Groups[2].Value.PadLeft(2,'0')}/{(date.Groups[3].Success?date.Groups[3].Value:Utilities.BookingSchedule.VietnamNow.Year.ToString())}","dd/MM/yyyy",CultureInfo.InvariantCulture,DateTimeStyles.None,out var day))c.BookingDate=day;
        else if(n.Contains("ngay mai"))c.BookingDate=Utilities.BookingSchedule.VietnamNow.Date.AddDays(1);
        else if(n.Contains("hom nay"))c.BookingDate=Utilities.BookingSchedule.VietnamNow.Date;
        var time=Regex.Match(n,@"\b([01]?\d|2[0-3])(?:h|:)([0-5]\d)?\b");if(time.Success)c.TimeSlot=time.Groups[1].Value.PadLeft(2,'0')+":"+(time.Groups[2].Success?time.Groups[2].Value:"00");
        if(n.Contains("giao ngay")){c.BookingDate=null;c.TimeSlot=null;}
        return c;
    }
    public static AiChatRequest ToolRequest(AiConversationContext c,string preferences)=>new(){Text=preferences,Budget=c.Budget,People=c.People,BranchId=c.BranchId,OrderType=c.OrderType,BookingDate=c.BookingDate,TimeSlot=c.TimeSlot};
}
