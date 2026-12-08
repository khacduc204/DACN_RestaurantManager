using System.Text.Json;
using KD_Restaurant.Models;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.EntityFrameworkCore;
namespace KD_Restaurant.Services.Ai;

public sealed class AiToolContext(AiChatRequest request)
{
    public AiChatRequest Request { get; }=request;
    public string CurrentText { get; init; }=request.Text;
    public List<AiProduct> Products { get; }=[];
    public List<AiProduct> MatchedCombos { get; }=[];
    public List<AiPromotion> Promotions { get; }=[];
}
public sealed class RestaurantAiTools(KDContext db,PromotionCatalogService promotions)
{
    // Catalog does not contain verified spice/allergen metadata. Never let the
    // absence of an attribute become a guarantee in a generated recommendation.
    public static string GroundReply(string text)
    {
        var warned=false;
        return string.Concat(System.Text.RegularExpressions.Regex.Split(text,@"(\r?\n|(?<=[.!?])\s+)").Select(sentence=>
        {
            var n=AiPrivacy.Normalize(sentence);
            if(!System.Text.RegularExpressions.Regex.IsMatch(n,@"\b(?:khong (?:co )?(?:mon )?cay|khong gay di ung|an toan (?:cho )?di ung)\b"))return sentence;
            if(warned)return "";warned=true;
            return "Catalog chưa xác minh độ cay hoặc dị ứng; bạn cần hỏi nhà hàng trước khi chọn món. ";
        }));
    }
    public static readonly string[] Allowed=["search_products","get_branches","get_promotions","check_availability","quote_delivery"];
    public static object[] Declarations=>Allowed.Select(n=>(object)new{name=n,description=n switch{
        "search_products"=>"Món/Combo công khai, giá server, phạm vi và gợi ý theo tổng ngân sách/số người đã chọn.",
        "get_branches"=>"Chi nhánh hoạt động và giờ nhà hàng; không có thông tin khách hàng.",
        "get_promotions"=>"Ước tính mã khuyến mãi theo giỏ gợi ý; chưa cam kết quota cá nhân.",
        "check_availability"=>"Số bàn khả dụng theo ngày/giờ/số người đã chọn; không giữ hoặc phân bàn.",
        _=>"Phí giao tham khảo theo tiền món sau khuyến mãi, không tạo đơn."}}).ToArray();
    public async Task<object> ExecuteAsync(string name,JsonElement args,AiToolContext c,CancellationToken ct)
    {
        if(!Allowed.Contains(name)||args.ValueKind!=JsonValueKind.Object||args.EnumerateObject().Any())throw new AiUnavailable("AI đề nghị thao tác ngoài phạm vi tư vấn. Vui lòng thử lại.");
        var r=c.Request;
        if(r.OrderType.HasValue&&!Enum.IsDefined(r.OrderType.Value)||r.BranchId is <=0)throw new AiUnavailable("Chọn chi nhánh và hình thức phục vụ hợp lệ.");
        if(r.BranchId.HasValue&&!await db.tblBranch.AnyAsync(b=>b.IdBranch==r.BranchId&&b.IsActive,ct))throw new AiUnavailable("Chi nhánh không còn hoạt động.");
        if(name=="search_products")return await Products(c,ct);
        if(name=="get_branches")
        {
            var branches=await db.tblBranch.AsNoTracking().Where(b=>b.IsActive).OrderBy(b=>b.IdBranch).Take(15).Select(b=>new{b.IdBranch,b.BranchName}).ToListAsync(ct);
            var info=await db.tblRestaurantInfo.AsNoTracking().OrderBy(i=>i.Id).FirstOrDefaultAsync(ct);
            return new{branches,open=info?.OpenTime?.ToString(@"hh\:mm"),close=info?.CloseTime?.ToString(@"hh\:mm"),note="Giờ cấu hình chung của nhà hàng; không tự suy ra giờ riêng từng chi nhánh."};
        }
        if(name=="check_availability")
        {
            if(r.BranchId==null||r.BookingDate==null||r.TimeSlot==null||r.People==null)return new{notice="Chọn chi nhánh, ngày, giờ và số người trong bộ lọc chat để kiểm tra."};
            try{BookingSchedule.RequireFuture(r.BookingDate.Value,r.TimeSlot);}catch(OrderValueException ex){return new{notice=ex.Message};}
            var ids=await db.tblTables.AsNoTracking().Where(t=>t.isActive&&t.Area!=null&&t.Area.isActive&&t.Area.IdBranch==r.BranchId).Select(t=>t.IdTable).Take(100).ToArrayAsync(ct);
            var count=0;foreach(var id in ids){ct.ThrowIfCancellationRequested();if(await TableAvailability.AvailableAsync(db,id,r.BookingDate.Value,r.TimeSlot,branchId:r.BranchId,guests:r.People))count++;}
            return new{available=count,durationMinutes=BookingSchedule.UsageMinutes,note="Chỉ tham khảo tại thời điểm tra cứu; không giữ bàn, khách không tự chọn bàn. Nhà hàng xác nhận và xếp bàn."};
        }
        if(c.Products.Count==0)await Products(c,ct);
        var eligible=c.Products.Where(p=>p.Eligible).Take(4).ToArray();
        var goods=eligible.Sum(p=>p.Price);var combo=eligible.Where(p=>p.Combo).Sum(p=>p.Price);
        if(r.BranchId==null||r.OrderType==null)return new{notice="Chọn chi nhánh và hình thức phục vụ để báo giá/khuyến mãi."};
        if(name=="quote_delivery"&&r.OrderType!=OrderType.Delivery)return new{notice="Chọn hình thức Giao hàng trong bộ lọc để kiểm tra đúng phạm vi khuyến mãi và phí giao."};
        var offers=await promotions.OffersAsync(r.BranchId.Value,goods,combo,r.OrderType.Value);
        c.Promotions.Clear();c.Promotions.AddRange(offers.Take(5).Select(o=>new AiPromotion(o.Code,o.Name,o.DiscountAmount)));
        var discount=offers.Count==0?0:offers.Max(o=>o.DiscountAmount);
        if(name=="get_promotions")return new{offers=offers.Take(5),goods,notice="Ước tính cho mỗi sản phẩm gợi ý một phần; checkout kiểm tra lại quota, giá và điều kiện. Chưa đổi điểm."};
        var setting=await db.BranchDeliverySettings.AsNoTracking().SingleOrDefaultAsync(s=>s.IdBranch==r.BranchId&&s.IsEnabled,ct);
        if(setting==null)return new{notice="Chi nhánh chưa nhận giao hàng."};
        if(r.BookingDate.HasValue&&r.TimeSlot!=null)
        {
            var local=BookingSchedule.Appointment(r.BookingDate.Value,r.TimeSlot);
            try{DeliveryPolicy.Schedule(DeliveryMode.Scheduled,local,await db.tblRestaurantInfo.AsNoTracking().OrderBy(i=>i.Id).FirstOrDefaultAsync(ct),DateTime.UtcNow);}
            catch(OrderValueException ex){return new{notice=ex.Message};}
        }
        return new{goods,promotionEstimate=discount,redeem=0,deliveryFee=DeliveryMoney.Quote(setting,goods,discount),payableEstimate=OrderMoney.Payable(goods,0,discount,DeliveryMoney.Quote(setting,goods,discount)),freeThreshold=setting.FreeShippingThreshold,note="Phí tham khảo dùng DeliveryMoney chung với DeliveryOrderService; miễn phí xét sau khuyến mãi trước đổi điểm; chưa tạo đơn."};
    }
    private async Task<object> Products(AiToolContext c,CancellationToken ct)
    {
        var r=c.Request;var catalog=new ComboCatalog(db);
        var matches=await AiComboLookup.SearchAsync(db,c.CurrentText,r.BranchId,r.OrderType,ct);
        c.MatchedCombos.Clear();c.MatchedCombos.AddRange(matches);
        if(matches.Count>0)
        {
            c.Products.Clear();c.Products.AddRange(matches);
            return new{matchedCombos=matches.Select(AiComboLookup.Payload),
                people=r.People,budget=r.Budget,suggestedTotal=matches.Where(p=>p.Eligible).Sum(p=>p.Price),
                note="Fresh named/price Combo lookup, NOT limited by menu suggestions/budget. Each match is an alternative, not a basket of all matches. Use exact name/price/components/typed key/reason. Eligible means purchasable scope, not verified servings or budget. Never say Combo does not exist when it is just ineligible."};
        }
        var items=await db.tblMenuItem.AsNoTracking().Where(m=>m.IsActive&&m.Category!=null&&m.Category.IsActive).OrderBy(m=>m.IdMenuItem).Take(60).ToListAsync(ct);
        var combos=await catalog.ForDisplay(r.BranchId).OrderBy(x=>x.IdCombo).Take(30).ToListAsync(ct);
        var comboExists=await catalog.ForDisplay().AnyAsync(ct);
        var rows=items.Select(m=>new AiProduct(m.IdMenuItem,m.Title??"Món ăn",OrderMoney.CatalogPrice(m.Price,m.PriceSale),m.Image,false,"Cả hai hình thức",true,"/Menu/Details/"+m.IdMenuItem))
            .Concat(combos.Select(x=>new AiProduct(-x.IdCombo,x.Name,x.Price,x.Image,true,ComboCatalog.ScopeLabel(x.OrderTypeScope),!r.OrderType.HasValue||ComboCatalog.Supports(x.OrderTypeScope,r.OrderType.Value),"/Combo"))).ToList();
        var preferences=new[]{"hai san","bo","ga","heo","ca","rau","lau","nuong","an chay"}.Where(w=>RegexName(r.Text,w)).ToArray();
        var avoided=AiPrivacy.Avoided(r.Text);
        var comboQuestion=AiPrivacy.Normalize(c.CurrentText).Contains("combo");
        var ordered=rows.Where(p=>!avoided.Any(w=>RegexName(p.Name,w))).OrderByDescending(p=>comboQuestion&&p.Combo&&p.Eligible).ThenByDescending(p=>preferences.Any(w=>RegexName(p.Name,w))).ThenByDescending(p=>p.Eligible).ThenBy(p=>p.Price);
        var selected=new List<AiProduct>();long total=0;
        foreach(var p in ordered){if(selected.Count>=Math.Clamp(r.People??4,1,4))break;if(p.Eligible&&(!r.Budget.HasValue||total+p.Price<=r.Budget.Value)){selected.Add(p);total+=p.Price;}}
        // Out-of-scope Combo remains visible as information, never suggested as purchasable.
        selected.AddRange(rows.Where(p=>p.Combo&&!p.Eligible).Take(2));c.Products.Clear();c.Products.AddRange(selected.DistinctBy(p=>p.Key));
        return new{products=c.Products.Select(p=>new{p.Key,p.Name,p.Price,p.Combo,p.Scope,p.Eligible}),comboExistsInCatalog=comboExists,comboAtBranch=combos.Count,matchingComboCount=c.Products.Count(p=>p.Combo&&p.Eligible),suggestedTotal=total,people=r.People,budget=r.Budget,spiceAndAllergens="UNVERIFIED",note="Một phần mỗi sản phẩm chỉ để tính giá, không phải khẩu phần cho số người. Combo không khớp bộ lọc không có nghĩa nhà hàng không bán Combo. Thay đổi số phần qua đề xuất rồi xác nhận. Không đảm bảo dị ứng/độ cay."};
    }
    private static bool RegexName(string name,string word)=>System.Text.RegularExpressions.Regex.IsMatch(AiPrivacy.Normalize(name),@"(?<![a-z])"+System.Text.RegularExpressions.Regex.Escape(word)+@"(?![a-z])",System.Text.RegularExpressions.RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
}
