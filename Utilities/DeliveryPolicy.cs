using KD_Restaurant.Models;
namespace KD_Restaurant.Utilities;

public static class DeliveryPolicy
{
    public static bool Terminal(DeliveryState s)=>s is DeliveryState.Delivered or DeliveryState.Cancelled or DeliveryState.Failed;
    public static IEnumerable<DeliveryState> Next(DeliveryState s)=>s switch
    {
        DeliveryState.AwaitingAcceptance=>[DeliveryState.Accepted,DeliveryState.Cancelled],
        DeliveryState.Accepted=>[DeliveryState.Preparing,DeliveryState.Cancelled],
        DeliveryState.Preparing=>[DeliveryState.OutForDelivery,DeliveryState.Cancelled],
        DeliveryState.OutForDelivery=>[DeliveryState.Delivered,DeliveryState.Failed],
        _=>[]
    };
    public static string Label(DeliveryState s)=>s switch
    {
        DeliveryState.AwaitingAcceptance=>"Chờ tiếp nhận",DeliveryState.Accepted=>"Đã xác nhận",DeliveryState.Preparing=>"Đang chuẩn bị",
        DeliveryState.OutForDelivery=>"Đang giao",DeliveryState.Delivered=>"Đã giao",DeliveryState.Cancelled=>"Đã hủy",DeliveryState.Failed=>"Giao thất bại",_=>"Chưa xác định"
    };
    public static DateTime? Schedule(DeliveryMode mode,DateTime? local,tblRestaurantInfo? info,DateTime utc)
    {
        if(info?.OpenTime is not TimeSpan open||info.CloseTime is not TimeSpan close||open==close)
            throw new OrderValueException("Nhà hàng chưa cấu hình đầy đủ giờ hoạt động để nhận giao hàng.");
        var now=BookingSchedule.VietnamTime(utc);
        if(!Enum.IsDefined(mode))throw new OrderValueException("Chọn giao ngay hoặc giao theo lịch.");
        var when=mode==DeliveryMode.Immediate?now:local??throw new OrderValueException("Chọn ngày giờ giao hàng.");
        if(when<now||when>now.AddDays(30)||mode==DeliveryMode.Scheduled&&(when.Minute%30!=0||when.Second!=0||when.Millisecond!=0))
            throw new OrderValueException("Lịch giao phải trong 30 ngày tới, phút 00 hoặc 30.");
        var time=when.TimeOfDay;
        if(!(open<close?time>=open&&time<close:time>=open||time<close))throw new OrderValueException("Thời gian giao nằm ngoài giờ hoạt động nhà hàng.");
        return mode==DeliveryMode.Immediate?null:Services.PromotionCatalogService.ToUtc(when);
    }
}
