using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KD_Restaurant.Extensions;
using KD_Restaurant.Models;
using KD_Restaurant.Security;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Services.Ai;

public sealed record AiCartChange(int Key,int Quantity,string Operation);
public sealed record AiQuantityChange(int Key,string Name,int Before,int After);
public sealed class AiActionPlan
{
    public string Binding { get; set; }="";
    public string Before { get; set; }="";
    public Guid ConfirmationKey { get; set; }=Guid.NewGuid();
    public Guid ChatRequestId { get; set; }
    public Guid ConversationId { get; set; }
    public AiConversationContext Context { get; set; }=new();
    public List<AiCartChange> Changes { get; set; }=[];
    public List<CartItem> Cart { get; set; }=[];
    public string? PromotionCode { get; set; }
    public int Goods { get; set; }
    public int Discount { get; set; }
    public int Fee { get; set; }
    public int Payable { get; set; }
    public string? NextUrl { get; set; }
    public string? After { get; set; }
    public Guid? CheckoutRequestKey { get; set; }
    public List<AiQuantityChange> QuantityChanges { get; set; }=[];
    public bool DirectBooking { get; set; }
    public int? BookingId { get; set; }
    public string? ContactProof { get; set; }
}
public sealed record AiActionPreview(Guid Id,byte Type,byte Status,string Version,Guid RequestId,DateTime ExpiresAtUtc,
    IReadOnlyList<CartItem> Items,int Goods,int Discount,int Fee,int Payable,string? PromotionCode,string? NextUrl,string Notice,AiConversationContext Context)
{
    public Guid TurnRequestId { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public IReadOnlyList<AiQuantityChange> QuantityChanges { get; init; }=[];
    public bool CanConfirm { get; init; }
    public string? Outcome { get; init; }
    public bool DirectBooking { get; init; }
    public int? BookingId { get; init; }
}
public sealed record AiActionCommand(Guid Id,string Version,Guid RequestId);

// No Order/Booking/payment writes. SQL action journal + absolute session target,
// with a durable session receipt to recover an ambiguous SQL commit without re-adding.
public sealed class AiActionService(KDContext db,AccessControl access,PromotionCatalogService promotions,
    MomoSettlementService? settlement=null,DeliveryOrderService? delivery=null)
{
    public static readonly string[] Tools=["propose_cart_change","prepare_booking","prepare_delivery"];
    public static object[] Declarations=>Tools.Select(name=>(object)new{name,description=name switch
    {"propose_cart_change"=>"Propose add/set/remove cart lines, or promotion. Never execute. Ambiguous product: ask first.","prepare_booking"=>"Propose Booking Draft, no assigned table or Order. Need branch/date/slot/people.",_=>"Propose delivery cart and quote. Need branch. Personal details only at checkout."},parameters=new{
        type="OBJECT",properties=new Dictionary<string,object>{
            ["changes"]=new{type="ARRAY",items=new{type="OBJECT",properties=new{key=new{type="INTEGER"},quantity=new{type="INTEGER"},operation=new{type="STRING",@enum=new[]{"add","set","remove"}}},required=new[]{"key","quantity","operation"}}},
            ["branchId"]=new{type="INTEGER"},["orderType"]=new{type="INTEGER",description="1 dine-in; 2 delivery"},["people"]=new{type="INTEGER"},
            ["bookingDate"]=new{type="STRING",description="yyyy-MM-dd"},["timeSlot"]=new{type="STRING",description="HH:mm"},["promotionCode"]=new{type="STRING"}
        }}}).ToArray();
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static string Binding(ISession session)
    {
        var value=session.GetString("AiSessionBinding");
        if(value==null){value=Guid.NewGuid().ToString("N");session.SetString("AiSessionBinding",value);}
        return Hash(session.Id+"|"+value);
    }
    private static string Fingerprint(ISession s)=>Hash(string.Join("|",new[]{"Cart","CartOrderType","CartPromotionCode","CartPromotionBranch","CartPromotionCustomer","BookingCheckoutDraft"}.Select(k=>k+":"+s.GetString(k))));
    private async Task<int> Owner(ClaimsPrincipal caller,Guid conversation,CancellationToken ct,bool requireOpen=true)
    {
        var user=await access.CurrentAsync(caller);
        if(user?.Role?.RoleName!=RoleNames.Customer||!await db.AiConversations.AnyAsync(c=>c.Id==conversation&&c.IdUser==user.IdUser&&(!requireOpen||!c.IsArchived),ct))throw new UnauthorizedAccessException();
        return user.IdUser;
    }
    private static AiActionPlan Read(tblAiAction action)=>JsonSerializer.Deserialize<AiActionPlan>(action.PayloadJson,Json)??throw new AiUnavailable("Đề xuất không hợp lệ.");
    private static bool Applied(tblAiAction a,AiActionPlan p,ISession s)=>s.GetString("AiApplied:"+a.Id.ToString("N"))==p.ConfirmationKey.ToString("N");
    private static string? InvalidReason(tblAiAction a,AiActionPlan p,ISession s)=>a.Status!=0||Applied(a,p,s)?null:
        a.ExpiresAtUtc<=DateTime.UtcNow?"AI_EXPIRED":Fingerprint(s)!=p.Before?"AI_STALE":null;
    private static AiActionPreview View(tblAiAction a,AiActionPlan p,ISession session)
    {
        var invalid=InvalidReason(a,p,session);var status=invalid!=null?(byte)3:a.Status;
        string? next=null;
        if(status==1&&p.BookingId.HasValue)next="/Reservations/Details/"+p.BookingId.Value;
        if(status==1&&p.After!=null&&p.After==Fingerprint(session)&&session.GetString("AiLatestApplied")==a.Id.ToString("N"))
        {
            if(a.ActionType==1&&p.Cart.Count>0)next="/Cart";
            if(a.ActionType==2&&p.CheckoutRequestKey.HasValue)
            {
                var draft=session.GetObjectFromJson<BookingCheckoutDraft>("BookingCheckoutDraft");
                if(draft?.RequestKey==p.CheckoutRequestKey&&DateTime.UtcNow<draft.CreatedAtUtc.AddMinutes(30)&&
                    session.GetString("BookingDraftSubmissionStarted:"+draft.RequestKey)==null)next="/Cart/BookingCheckout";
            }
            if(a.ActionType==3&&p.Cart.Count>0&&session.GetString("AiDeliveryPreparation")!=null&&session.GetString("DeliveryQuote")==null)next="/Delivery/Checkout";
        }
        var outcome=invalid??(a.ResultReference?.StartsWith("AI_",StringComparison.Ordinal)==true?a.ResultReference:null);
        return new(a.Id,a.ActionType,status,Convert.ToBase64String(a.RowVersion),p.ConfirmationKey,a.ExpiresAtUtc,
            status==0?p.Cart:[],p.Goods,p.Discount,p.Fee,p.Payable,p.PromotionCode,next,
            outcome=="AI_SUPERSEDED"?"Đề xuất đã được thay thế bởi yêu cầu mới.":outcome=="AI_STALE"?"Giỏ hàng đã thay đổi; đề xuất này không còn hiệu lực.":
                "Chỉ chuẩn bị giỏ/checkout, chưa đặt đơn, giữ bàn hoặc thanh toán. Chưa đổi điểm; khẩu phần cần nhà hàng xác nhận.",p.Context)
        {TurnRequestId=p.ChatRequestId,CreatedAtUtc=a.CreatedAtUtc,QuantityChanges=p.QuantityChanges,CanConfirm=status==0,Outcome=outcome,DirectBooking=p.DirectBooking,BookingId=p.BookingId};
    }
    public async Task<List<AiActionPreview>> ListAsync(ClaimsPrincipal user,Guid conversation,ISession session,CancellationToken ct)
    {
        await Owner(user,conversation,ct,false);var binding=Binding(session);
        var actions=await db.AiActions.Where(a=>a.ConversationId==conversation).OrderByDescending(a=>a.CreatedAtUtc).Take(20).ToListAsync(ct);
        var changed=false;
        foreach(var a in actions.Where(a=>a.Status==0))
        {
            var p=Read(a);if(p.Binding!=binding)continue;
            var reason=InvalidReason(a,p,session);if(reason==null)continue;
            a.Status=3;a.ResultReference=reason;changed=true;
        }
        // Persist lifecycle invalidation, retaining payload and audit. An observed
        // stale proposal must never become valid again if cart values are restored.
        // RowVersion rejects a race with confirmation; no business records change.
        if(changed)await db.SaveChangesAsync(ct);
        return actions.Select(a=>(a,p:Read(a))).Where(x=>x.p.Binding==binding).OrderBy(x=>x.a.CreatedAtUtc).ThenBy(x=>x.a.Id).Select(x=>View(x.a,x.p,session)).ToList();
    }
    public async Task<AiActionPreview> ProposeAsync(ClaimsPrincipal user,Guid conversation,Guid chatRequest,int ordinal,string name,JsonElement args,
        AiConversationContext state,ISession session,CancellationToken ct)
    {
        await Owner(user,conversation,ct);
        if(ordinal>2||args.ValueKind!=JsonValueKind.Object)throw new AiUnavailable("Mỗi lượt chỉ hỗ trợ tối đa ba đề xuất.");
        var known=new[]{"changes","branchId","orderType","bookingDate","timeSlot","people","promotionCode"};
        if(args.EnumerateObject().Any(p=>!known.Contains(p.Name)))throw new AiUnavailable("Đề xuất chứa trường không được phép.");
        var p=new AiActionPlan{Binding=Binding(session),Before=Fingerprint(session),ChatRequestId=chatRequest,ConversationId=conversation,
            Context=AiConversationState.Decode(AiConversationState.Encode(state)),PromotionCode=session.GetString("CartPromotionCode")};
        int? Number(string key)=>args.TryGetProperty(key,out var value)&&value.ValueKind!=JsonValueKind.Null?value.GetInt32():null;
        p.Context.BranchId=Number("branchId")??p.Context.BranchId;
        p.Context.People=Number("people")??p.Context.People;
        if(Number("orderType") is int type)p.Context.OrderType=(OrderType)type;
        if(args.TryGetProperty("bookingDate",out var date)&&date.ValueKind!=JsonValueKind.Null)p.Context.BookingDate=DateTime.ParseExact(date.GetString()!,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
        if(args.TryGetProperty("timeSlot",out var slot)&&slot.ValueKind!=JsonValueKind.Null)p.Context.TimeSlot=slot.GetString();
        if(args.TryGetProperty("promotionCode",out var code)&&code.ValueKind!=JsonValueKind.Null)
        {p.PromotionCode=code.GetString()?.Trim().ToUpperInvariant();if(p.PromotionCode?.Length>50)throw new AiUnavailable("Mã khuyến mãi không hợp lệ.");}
        if(args.TryGetProperty("changes",out var changes))
        {
            if(changes.ValueKind!=JsonValueKind.Array||changes.GetArrayLength()>8)throw new AiUnavailable("Tối đa tám thay đổi mỗi đề xuất.");
            foreach(var row in changes.EnumerateArray())
            {
                if(row.ValueKind!=JsonValueKind.Object||row.EnumerateObject().Any(x=>x.Name is not("key" or "quantity" or "operation")))throw new AiUnavailable("Dòng sản phẩm không hợp lệ.");
                p.Changes.Add(new(row.GetProperty("key").GetInt32(),row.GetProperty("quantity").GetInt32(),row.GetProperty("operation").GetString()??""));
            }
        }
        var kind=name switch{"propose_cart_change"=>(byte)1,"prepare_booking"=>(byte)2,"prepare_delivery"=>(byte)3,_=>throw new AiUnavailable("Tool không được phép.")};
        if(kind==2)p.Context.OrderType=OrderType.DineIn;if(kind==3)p.Context.OrderType=OrderType.Delivery;
        await Rebuild(user,p,kind,session,ct);
        var id=new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"AI_ACTION|{conversation:N}|{chatRequest:N}|{ordinal}")).AsSpan(0,16));
        var prior=await db.AiActions.SingleOrDefaultAsync(a=>a.Id==id,ct);
        if(prior!=null){var old=Read(prior);if(old.Binding!=p.Binding)throw new UnauthorizedAccessException();return View(prior,old,session);}
        var action=new tblAiAction{Id=id,ConversationId=conversation,ActionType=kind,CreatedAtUtc=DateTime.UtcNow,ExpiresAtUtc=DateTime.UtcNow.AddMinutes(10),PayloadJson=JsonSerializer.Serialize(p,Json)};
        if(Encoding.Unicode.GetByteCount(action.PayloadJson)>14000)throw new AiUnavailable("Giỏ quá lớn cho đề xuất AI. Vui lòng dùng giỏ hàng thông thường."); // Reserve room for confirmation/recovery metadata.
        // Keep original payload/audit; retire only pending alternatives from older
        // chat turns. Never retire a session write awaiting SQL reconciliation.
        var previous=await db.AiActions.Where(a=>a.ConversationId==conversation&&a.Status==0).ToListAsync(ct);
        foreach(var old in previous)
        {
            var oldPlan=Read(old);
            if(oldPlan.Binding==p.Binding&&oldPlan.ChatRequestId!=chatRequest&&!Applied(old,oldPlan,session))
            {old.Status=3;old.ResultReference="AI_SUPERSEDED";}
        }
        db.Add(action);await db.SaveChangesAsync(ct);return View(action,p,session);
    }
    private async Task Rebuild(ClaimsPrincipal caller,AiActionPlan p,byte kind,ISession session,CancellationToken ct)
    {
        var type=p.Context.OrderType??ComboCatalog.SelectedType(session);
        if(type.HasValue&&!Enum.IsDefined(type.Value))throw new AiUnavailable("Chọn hình thức phục vụ hợp lệ.");
        var selected=ComboCatalog.SelectedType(session);
        if(selected.HasValue&&type.HasValue&&selected!=type)throw new AiUnavailable("Giỏ đang dùng hình thức khác. Hãy chủ động đổi hình thức tại giỏ hàng trước khi xác nhận đề xuất.");
        p.Context.OrderType=type;
        if(p.Context.BranchId is int branch&&!await db.tblBranch.AnyAsync(b=>b.IdBranch==branch&&b.IsActive,ct))throw new AiUnavailable("Chi nhánh không hoạt động.");
        var cart=session.GetObjectFromJson<List<CartItem>>("Cart")??[];
        if(cart.Count>100||cart.Select(c=>c.ProductKey).Distinct().Count()!=cart.Count)throw new AiUnavailable("Giỏ hàng cần được kiểm tra tại trang giỏ hàng.");
        var before=cart.ToDictionary(c=>c.ProductKey,c=>(c.Title,c.Quantity));
        foreach(var change in p.Changes)
        {
            if(change.Key is 0 or int.MinValue||change.Quantity is <0 or >100||change.Operation is not("add" or "set" or "remove"))throw new AiUnavailable("Sản phẩm hoặc số lượng đề xuất không hợp lệ.");
            var row=cart.SingleOrDefault(c=>c.ProductKey==change.Key);
            if(change.Operation=="remove") {if(row==null)throw new AiUnavailable("Món cần bỏ không có trong giỏ. Hãy chọn lại.");cart.Remove(row);continue;}
            if(change.Quantity==0)throw new AiUnavailable("Số lượng phải lớn hơn 0; dùng thao tác bỏ món khi cần.");
            if(change.Operation=="set"&&row==null)throw new AiUnavailable("Chưa xác định được món cần đổi số lượng.");
            if(row==null){row=new(){IdMenuItem=change.Key>0?change.Key:0,IdCombo=change.Key<0?-change.Key:null};cart.Add(row);}
            row.Quantity=change.Operation=="add"?checked(row.Quantity+change.Quantity):change.Quantity;
        }
        var catalog=new ComboCatalog(db);if(type.HasValue)await catalog.RequireCartScopeAsync(cart,type.Value);
        foreach(var row in cart)
        {
            if(row.Quantity is <1 or >100)throw new AiUnavailable("Mỗi món tối đa 100 phần trong đề xuất AI.");
            var product=await catalog.ProductAsync(row.ProductKey,p.Context.BranchId,type)??throw new AiUnavailable("Món/Combo hoặc thành phần không còn khả dụng tại chi nhánh/hình thức đã chọn.");
            row.Price=OrderMoney.CatalogPrice(product.Price,product.PriceSale);row.OriginalPrice=product.Price;row.Title=product.Title;row.Image=product.Image;row.ComponentSummary=product.IdMenuItem<0?product.Detail:null;
        }
        p.Cart=cart;p.Goods=OrderMoney.CartTotal(cart);p.Discount=0;p.Fee=0;
        p.QuantityChanges=p.Changes.Select(c=>c.Key).Distinct().Select(key=>
        {
            var row=cart.SingleOrDefault(c=>c.ProductKey==key);var old=before.GetValueOrDefault(key);
            return new AiQuantityChange(key,row?.Title??old.Title??$"Sản phẩm #{key}",old.Quantity,row?.Quantity??0);
        }).ToList();
        if(!string.IsNullOrWhiteSpace(p.PromotionCode))
        {
            if(p.Context.BranchId==null||type==null)throw new AiUnavailable("Chọn chi nhánh và hình thức trước khi đề xuất khuyến mãi.");
            var offer=await promotions.QuoteAsync(p.Context.BranchId.Value,p.Goods,p.PromotionCode,OrderMoney.CartTotal(cart.Where(c=>c.IdCombo.HasValue)),type.Value);
            var customer=await PromotionCustomerIdentity.RequireAsync(db,caller);
            if(settlement==null)throw new AiUnavailable("Chưa thể xác minh hạn mức khuyến mãi. Hãy dùng checkout hiện có.");
            var promotionId=await db.tblPromotion.Where(x=>x.Code==offer.Code).Select(x=>x.IdPromotion).SingleAsync(ct);
            await new PromotionUsageService(db,settlement).CheckAvailableAsync(promotionId,customer);p.PromotionCode=offer.Code;p.Discount=offer.DiscountAmount;
        }
        if(kind==2)
        {
            if(p.Context.BranchId==null||p.Context.People is not(>=1 and <=50)||p.Context.BookingDate==null||p.Context.TimeSlot==null)throw new AiUnavailable("Bạn muốn đặt tại chi nhánh nào, ngày/giờ nào và bao nhiêu người?");
            BookingSchedule.RequireFuture(p.Context.BookingDate.Value,p.Context.TimeSlot);
            var ids=await db.tblTables.AsNoTracking().Where(t=>t.isActive&&t.Area!=null&&t.Area.isActive&&t.Area.IdBranch==p.Context.BranchId).Select(t=>t.IdTable).ToListAsync(ct);
            var available=false;foreach(var id in ids)if(await TableAvailability.AvailableAsync(db,id,p.Context.BookingDate.Value,p.Context.TimeSlot,branchId:p.Context.BranchId,guests:p.Context.People)){available=true;break;}
            if(!available)throw new AiUnavailable("Chưa có bàn khả dụng theo yêu cầu. Hãy chọn giờ hoặc chi nhánh khác.");
            var draft=session.GetObjectFromJson<BookingCheckoutDraft>("BookingCheckoutDraft");
            if(draft!=null&&(draft.UserId!=caller.FindFirstValue(ClaimTypes.NameIdentifier)||DateTime.UtcNow>draft.CreatedAtUtc.AddMinutes(30)||
                session.GetString("BookingDraftSubmissionStarted:"+draft.RequestKey)!=null||
                !await db.AiActions.AnyAsync(a=>a.Id==draft.RequestKey&&a.ConversationId==p.ConversationId&&a.ActionType==2&&a.Status==1,ct)))
                throw new AiUnavailable("Bản nháp hiện tại không thể sửa qua AI hoặc đã bắt đầu đặt đơn. Hãy tiếp tục tại checkout.");
            p.NextUrl="/Cart/BookingCheckout";
            var contact=await ContactAsync(caller,ct);
            p.DirectBooking=p.Context.PaymentChoice=="IN_STORE"&&draft==null&&contact!=null&&settlement!=null&&session.GetString("DeliveryQuote")==null;
            p.ContactProof=p.DirectBooking?ContactHash(contact!):null;
        }
        if(kind==3)
        {
            if(cart.Count==0||p.Context.BranchId==null)throw new AiUnavailable("Chọn món và chi nhánh trước khi chuẩn bị giao hàng.");
            if(p.Context.BookingDate.HasValue!=(p.Context.TimeSlot!=null))throw new AiUnavailable("Lịch giao cần đủ ngày và giờ; không tự chuyển thành giao ngay. Vui lòng bổ sung lịch hoặc chọn giao ngay.");
            if(p.Context.TimeSlot!=null&&!System.Text.RegularExpressions.Regex.IsMatch(p.Context.TimeSlot,@"^(?:[01]\d|2[0-3]):[0-5]\d$"))throw new AiUnavailable("Giờ giao hàng không hợp lệ. Vui lòng chọn giờ HH:mm.");
            if(delivery==null)throw new AiUnavailable("Báo giá giao hàng chưa sẵn sàng.");
            var quote=await delivery.QuotePreparationAsync(caller,p.Context.BranchId.Value,cart,p.PromotionCode,
                p.Context.BookingDate.HasValue&&p.Context.TimeSlot!=null?BookingSchedule.Appointment(p.Context.BookingDate.Value,p.Context.TimeSlot):null);
            p.Goods=quote.Goods;p.Discount=quote.Promotion;p.Fee=quote.Fee;p.NextUrl="/Delivery/Checkout";
        }
        p.Payable=OrderMoney.Payable(p.Goods,0,p.Discount,p.Fee);
    }
    public async Task<AiActionPreview> ConfirmAsync(ClaimsPrincipal user,AiActionCommand command,ISession session,bool cancel,CancellationToken ct)
    {
        // Action lock is held through session commit and SQL journal commit.
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
        var resource="AiAction:"+command.Id.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource={resource},@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=10000; IF @r<0 THROW 51000,'AI action busy',1;",ct);
        var action=await db.AiActions.SingleOrDefaultAsync(a=>a.Id==command.Id,ct)??throw new UnauthorizedAccessException();
        await Owner(user,action.ConversationId,ct);var p=Read(action);
        if(p.Binding!=Binding(session)||command.RequestId!=p.ConfirmationKey)throw new UnauthorizedAccessException();
        if(action.Status!=0){await tx.CommitAsync(ct);if(action.Status==1&&p.BookingId.HasValue)await ClearBookedCart(p,session,ct);return View(action,p,session);}
        // The session receipt is authoritative evidence that the absolute target was
        // committed. Reconcile journal only, even if user subsequently edited cart.
        var applied=session.GetString("AiApplied:"+action.Id.ToString("N"))==p.ConfirmationKey.ToString("N");
        if(!applied)
        {
            byte[] version;try{version=Convert.FromBase64String(command.Version);}catch(FormatException){throw new AiUnavailable("Phiên bản đề xuất không hợp lệ.");}
            if(!version.SequenceEqual(action.RowVersion))throw new AiUnavailable("Đề xuất đã thay đổi. Vui lòng tải lại.");
            var invalid=InvalidReason(action,p,session);
            if(invalid!=null){action.Status=3;action.ResultReference=invalid;await Journal(action,"Đề xuất AI đã hết hiệu lực; không thay đổi giỏ hàng.",ct);await tx.CommitAsync(ct);return View(action,p,session);}
            if(cancel){action.Status=2;await Journal(action,"Khách đã hủy đề xuất AI.",ct);await tx.CommitAsync(ct);return View(action,p,session);}
            var expected=JsonSerializer.Serialize(new{p.Cart,p.Goods,p.Discount,p.Fee,p.Payable,p.DirectBooking,p.ContactProof},Json);
            await Rebuild(user,p,action.ActionType,session,ct);
            if(expected!=JsonSerializer.Serialize(new{p.Cart,p.Goods,p.Discount,p.Fee,p.Payable,p.DirectBooking,p.ContactProof},Json))throw new AiUnavailable("Giá, hồ sơ, khả dụng hoặc báo giá đã thay đổi. Hãy yêu cầu đề xuất mới để xác nhận lại.","ACTION_REQUOTE");
            if(action.ActionType==2&&p.DirectBooking)
            {
                var customer=await ContactAsync(user,ct)??throw new AiUnavailable("Hoàn thiện hồ sơ tại checkout trước khi đặt bàn.");
                var bookingDraft=new BookingCheckoutDraft{RequestKey=action.Id,UserId=user.FindFirstValue(ClaimTypes.NameIdentifier),IdBranch=p.Context.BranchId!.Value,
                    BookingDate=p.Context.BookingDate!.Value,TimeSlot=p.Context.TimeSlot!,NumberGuests=p.Context.People!.Value,Cart=p.Cart,
                    PromotionCode=p.PromotionCode,PromotionPreviewDiscount=p.Discount,FullName=customer.FullName!,PhoneNumber=customer.PhoneNumber!,Email=customer.Email!,ReservationOnly=p.Cart.Count==0};
                var created=await BookingCheckoutWriter.StageAsync(db,bookingDraft,customer,settlement!,settlement!.RedeemUnitVnd);
                await BookingCheckoutLifecycle.CompleteAsync(db,created.Booking,created.Order,settlement!.RedeemUnitVnd);
                if(created.Order!=null)
                {
                    OrderMoney.AssertInvariant(created.Order,created.Order.tblOrder_detail,settlement.RedeemUnitVnd);
                    await new PromotionUsageService(db,settlement).ReserveAsync(created.Order);
                    created.Order.PaymentMethod="Thanh toán tại nhà hàng";
                }
                p.BookingId=created.Booking.IdBooking;p.NextUrl="/Reservations/Details/"+p.BookingId;
                action.Status=1;action.ResultReference=p.NextUrl;action.PayloadJson=JsonSerializer.Serialize(p,Json);
                await Journal(action,$"Đặt bàn thành công. Mã Booking #{p.BookingId}. Chờ nhà hàng xác nhận/xếp bàn; chưa thu tiền.",ct);
                await tx.CommitAsync(ct);
                // SQL Booking + Action + journal commit atomically. A session failure
                // cannot duplicate Booking on retry; recover cart cleanup from status.
                await ClearBookedCart(p,session,ct);return View(action,p,session);
            }
            // Build everything that can fail BEFORE changing session.
            BookingCheckoutDraft? draft=null;
            if(action.ActionType==2)
            {
                draft=session.GetObjectFromJson<BookingCheckoutDraft>("BookingCheckoutDraft")??new(){RequestKey=action.Id,UserId=user.FindFirstValue(ClaimTypes.NameIdentifier)};
                draft.IdBranch=p.Context.BranchId!.Value;draft.BookingDate=p.Context.BookingDate!.Value;draft.TimeSlot=p.Context.TimeSlot!;draft.NumberGuests=p.Context.People!.Value;
                draft.ReservationOnly=p.Cart.Count==0;draft.Cart=p.Cart;draft.PromotionCode=p.PromotionCode;
            }
            var promotionCustomer=!string.IsNullOrWhiteSpace(p.PromotionCode)?await PromotionCustomerIdentity.RequireAsync(db,user):(int?)null;
            session.SetObjectAsJson("Cart",p.Cart);
            if(p.Context.OrderType.HasValue)session.SetInt32("CartOrderType",(int)p.Context.OrderType.Value);
            if(promotionCustomer.HasValue){session.SetString("CartPromotionCode",p.PromotionCode!);session.SetString("CartPromotionBranch",p.Context.BranchId!.Value.ToString());session.SetInt32("CartPromotionCustomer",promotionCustomer.Value);}
            if(draft!=null)session.SetObjectAsJson("BookingCheckoutDraft",draft);
            if(action.ActionType==3)session.SetObjectAsJson("AiDeliveryPreparation",p.Context);
            p.CheckoutRequestKey=draft?.RequestKey;
            p.After=Fingerprint(session);
            session.SetString("AiAppliedState:"+action.Id.ToString("N"),p.After);
            session.SetString("AiLatestApplied",action.Id.ToString("N"));
            session.SetString("AiApplied:"+action.Id.ToString("N"),p.ConfirmationKey.ToString("N"));
            await session.CommitAsync(ct);
        }
        else
        {
            p.After=session.GetString("AiAppliedState:"+action.Id.ToString("N"));
            if(action.ActionType==2)p.CheckoutRequestKey=session.GetObjectFromJson<BookingCheckoutDraft>("BookingCheckoutDraft")?.RequestKey;
        }
        action.PayloadJson=JsonSerializer.Serialize(p,Json);
        action.Status=1;action.ResultReference=p.NextUrl??"/Cart";
        await Journal(action,"Đã xác nhận đề xuất AI; chỉ cập nhật giỏ/bản nháp, chưa tạo đơn hoặc thanh toán.",ct);
        await tx.CommitAsync(ct);return View(action,p,session);
    }
    private async Task<tblCustomer?> ContactAsync(ClaimsPrincipal user,CancellationToken ct)
    {
        if(!int.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier),out var uid))return null;
        var rows=await db.tblCustomer.Where(c=>c.IdUser==uid&&c.IsActive).Take(2).ToListAsync(ct);
        var c=rows.Count==1?rows[0]:null;
        if(c==null||string.IsNullOrWhiteSpace(c.FullName)||c.FullName.Length>200||string.IsNullOrWhiteSpace(c.PhoneNumber)||
            !System.Text.RegularExpressions.Regex.IsMatch(c.PhoneNumber,@"^[+0-9 ()\-]{8,30}$")||string.IsNullOrWhiteSpace(c.Email)||c.Email.Length>255||
            !new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(c.Email))return null;
        return c;
    }
    private static string ContactHash(tblCustomer c)=>Hash(c.IdCustomer+"|"+c.FullName+"|"+c.PhoneNumber+"|"+c.Email);
    private static async Task ClearBookedCart(AiActionPlan p,ISession session,CancellationToken ct)
    {
        // Only clear the exact cart which was confirmed, never a later user's edit.
        if(Fingerprint(session)==p.Before){session.Remove("Cart");session.Remove("CartPromotionCode");await session.CommitAsync(ct);}
    }
    private async Task Journal(tblAiAction action,string text,CancellationToken ct)
    {
        if(!await db.AiMessages.AnyAsync(m=>m.ConversationId==action.ConversationId&&m.ClientRequestId==action.Id,ct))
            db.AiMessages.Add(new(){ConversationId=action.ConversationId,Role=2,Content=text,CreatedAtUtc=DateTime.UtcNow,ClientRequestId=action.Id,Model="backend-action"});
        await db.SaveChangesAsync(ct);
    }
}
