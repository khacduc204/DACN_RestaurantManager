using System.Security.Claims;
using KD_Restaurant.Models;
using KD_Restaurant.Security;
using KD_Restaurant.ViewModels;
using Microsoft.EntityFrameworkCore;
using KD_Restaurant.Extensions;
using KD_Restaurant.Utilities;
namespace KD_Restaurant.Services.Ai;

public sealed class AiChatService(KDContext db,AccessControl access,IGeminiClient gemini,RestaurantAiTools tools,AiRequestGate gate,
    AiActionService? actions=null,IHttpContextAccessor? http=null)
{
    public bool Ready=>gemini.Ready;
    public async Task<object> FiltersAsync(ClaimsPrincipal user,CancellationToken ct)
    {
        await UserId(user);
        return new{ready=Ready,branches=await db.tblBranch.AsNoTracking().Where(b=>b.IsActive).OrderBy(b=>b.IdBranch).Select(b=>new{b.IdBranch,b.BranchName}).ToListAsync(ct),slots=Utilities.BookingTimeSlotProvider.GetDefaultSlots()};
    }
    private async Task<int> UserId(ClaimsPrincipal user)
    {
        var actor=await access.CurrentAsync(user);if(actor?.Role?.RoleName!=Utilities.RoleNames.Customer)throw new UnauthorizedAccessException();return actor.IdUser;
    }
    private async Task<tblAiConversation> Own(ClaimsPrincipal user,Guid id,CancellationToken ct)
    {
        var uid=await UserId(user);return await db.AiConversations.SingleOrDefaultAsync(c=>c.Id==id&&c.IdUser==uid,ct)??throw new UnauthorizedAccessException();
    }
    public async Task<object> ListAsync(ClaimsPrincipal user,CancellationToken ct)
    {
        var uid=await UserId(user);return await db.AiConversations.AsNoTracking().Where(c=>c.IdUser==uid&&!c.IsArchived).OrderByDescending(c=>c.UpdatedAtUtc).Take(30).Select(c=>new{c.Id,c.Title,c.UpdatedAtUtc}).ToListAsync(ct);
    }
    public async Task<Guid> CreateAsync(ClaimsPrincipal user,CancellationToken ct)
    {
        var uid=await UserId(user);if(!gate.AdmitManagement(uid))throw new AiUnavailable("Bạn đang tạo hội thoại quá nhanh. Vui lòng chờ trước khi tạo thêm.","CONVERSATION_RATE_LIMIT",429);
        var now=DateTime.UtcNow;var c=new tblAiConversation{IdUser=uid,CreatedAtUtc=now,UpdatedAtUtc=now};db.Add(c);await db.SaveChangesAsync(ct);return c.Id;
    }
    public async Task<object> HistoryAsync(ClaimsPrincipal user,Guid id,CancellationToken ct)
    {
        await Own(user,id,ct);var rows=await db.AiMessages.AsNoTracking().Where(m=>m.ConversationId==id).OrderByDescending(m=>m.Id).Take(60).OrderBy(m=>m.Id).Select(m=>new{m.Id,m.Role,m.Content,m.CreatedAtUtc,m.Model,m.ClientRequestId}).ToListAsync(ct);
        var session=http?.HttpContext?.Features.Get<Microsoft.AspNetCore.Http.Features.ISessionFeature>()?.Session;
        var previews=actions!=null&&session!=null?await actions.ListAsync(user,id,session,ct):[];
        var userTurns=previews.Select(a=>a.TurnRequestId).Distinct().ToDictionary(turn=>new Guid(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("KD_AI_USER|"+turn.ToString("N"))).AsSpan(0,16)),turn=>turn);
        var visibleTurns=rows.Where(m=>m.ClientRequestId.HasValue).Select(m=>m.Role==2?m.ClientRequestId!.Value:userTurns.GetValueOrDefault(m.ClientRequestId!.Value)).ToHashSet();
        return new{messages=rows.Select(m=>new{m.Id,m.Role,Content=AiPrivacy.ForModel(m.Content),m.CreatedAtUtc,
            TurnRequestId=m.Role==2?m.ClientRequestId:m.ClientRequestId.HasValue&&userTurns.TryGetValue(m.ClientRequestId.Value,out var turn)?(Guid?)turn:null}),
            context=AiConversationState.Decode(rows.LastOrDefault(m=>m.Role==1)?.Model),actions=previews.Where(a=>visibleTurns.Contains(a.TurnRequestId))};
    }
    public async Task ArchiveAsync(ClaimsPrincipal user,Guid id,CancellationToken ct)
    {
        var c=await Own(user,id,ct);if(!gate.AdmitManagement(c.IdUser))throw new AiUnavailable("Bạn đang quản lý hội thoại quá nhanh. Vui lòng chờ.","CONVERSATION_RATE_LIMIT",429);
        if(!gate.Enter(id))throw new AiUnavailable("Hội thoại đang tư vấn. Vui lòng chờ.","CHAT_BUSY");
        try{c.IsArchived=true;c.UpdatedAtUtc=DateTime.UtcNow;await db.SaveChangesAsync(ct);}finally{gate.Exit(id);}
    }
    public async Task<AiReply> SendAsync(ClaimsPrincipal user,AiChatRequest r,CancellationToken ct)
    {
        var c=await Own(user,r.ConversationId,ct);
        if(c.IsArchived||r.RequestId==Guid.Empty||string.IsNullOrWhiteSpace(r.Text)||r.Text.Length>2000||r.People is <1 or >50||r.Budget is <1 or >100000000||r.OrderType.HasValue&&!Enum.IsDefined(r.OrderType.Value)||r.BranchId is <=0)throw new AiUnavailable("Nội dung hoặc bộ lọc không hợp lệ; hội thoại có thể đã được lưu trữ.");
        var safe=AiPrivacy.ForModel(r.Text);
        if(r.TimeSlot!=null&&!System.Text.RegularExpressions.Regex.IsMatch(r.TimeSlot,@"^(?:[01]\d|2[0-3]):[0-5]\d$"))throw new AiUnavailable("Giờ tư vấn chưa hợp lệ.");
        var recent=await db.AiMessages.AsNoTracking().Where(m=>m.ConversationId==c.Id).OrderByDescending(m=>m.Id).Take(24).OrderBy(m=>m.Id).ToListAsync(ct);
        var state=AiConversationState.Merge(AiConversationState.Decode(recent.LastOrDefault(m=>m.Role==1)?.Model),r,safe);
        var prior=await db.AiMessages.AsNoTracking().SingleOrDefaultAsync(m=>m.ConversationId==c.Id&&m.Role==2&&m.ClientRequestId==r.RequestId,ct);
        if(prior!=null)return new(prior.Content,[],true){ConversationId=c.Id,RequestId=r.RequestId,Context=state};
        if(!gate.Enter(c.Id))throw new AiUnavailable("Hội thoại đang xử lý. Không gửi lặp yêu cầu.","CHAT_BUSY");
        try
        {
            if(!gate.Admit(c.IdUser))throw new AiUnavailable($"Tối đa {gate.ChatLimit} lượt gửi chat mỗi phút/tài khoản. Vui lòng chờ.","CHAT_RATE_LIMIT",429);
            var userKey=new Guid(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("KD_AI_USER|"+r.RequestId.ToString("N"))).AsSpan(0,16));
            var question=safe;
            var saved=await db.AiMessages.SingleOrDefaultAsync(m=>m.ConversationId==c.Id&&m.Role==1&&m.ClientRequestId==userKey,ct);
            if(saved!=null&&saved.Content!=question)throw new AiUnavailable("Nội dung yêu cầu đã thay đổi. Hãy gửi bằng mã yêu cầu mới.","CHAT_REQUEST_CONFLICT");
            if(saved==null)
            {
                db.Add(new tblAiMessage{ConversationId=c.Id,Role=1,Content=question,ClientRequestId=userKey,Model=AiConversationState.Encode(state),CreatedAtUtc=DateTime.UtcNow});
                c.UpdatedAtUtc=DateTime.UtcNow;await db.SaveChangesAsync(ct);
            }
            // Save the privacy-safe question BEFORE the external API call. On failure
            // history retains the question, never a fabricated assistant response.
            if(!gemini.Ready)throw new AiUnavailable("Trợ lý AI chưa được cấu hình. Câu hỏi đã lưu; lịch sử vẫn xem được.","AI_NOT_CONFIGURED",503);
            var history=recent.Where(m=>m.ClientRequestId!=userKey&&!m.Content.StartsWith("Sở thích:",StringComparison.Ordinal)).Select(m=>new GeminiTurn(m.Role==1?"user":"model",AiPrivacy.HistoryForModel(m.Content))).ToList();
            var context="Câu hỏi hiện tại của khách: "+safe+"\nContext bổ sung từ hội thoại (null = chưa biết, không được suy ra giá trị mặc định): "+System.Text.Json.JsonSerializer.Serialize(state);
            var preferences=string.Join("\n",recent.Where(m=>m.Role==1&&!m.Content.StartsWith("Sở thích:",StringComparison.Ordinal)).Select(m=>AiPrivacy.ForModel(m.Content)).Append(safe));
            context+="\nCác sở thích tránh được khách nêu trong hội thoại: "+string.Join(", ",AiPrivacy.Avoided(preferences))+". Không tự suy ra thành phần/độ cay nếu catalog không xác nhận.";
            var tc=new AiToolContext(AiConversationState.ToolRequest(state,preferences)){CurrentText=safe};
            var n=AiPrivacy.Normalize(safe);var business=System.Text.RegularExpressions.Regex.IsMatch(n,@"\b(mon|combo|khuyen mai|ngan sach|nguoi|tiet kiem|cay|giao|phi|dat ban|gio mo)\b");
            // Product questions need fresh backend evidence even without the word
            // "Combo". Historical assistant prose is never existence evidence.
            var named=await AiComboLookup.SearchAsync(db,safe,state.BranchId,state.OrderType,ct);
            business|=named.Count>0;
            var intentText=n;
            foreach(var product in named.OrderByDescending(p=>p.Name.Length))intentText=intentText.Replace(AiPrivacy.Normalize(product.Name),"combo",StringComparison.Ordinal);
            var session=http?.HttpContext?.Features.Get<Microsoft.AspNetCore.Http.Features.ISessionFeature>()?.Session;
            var affirmation=System.Text.RegularExpressions.Regex.IsMatch(n,@"^(?:toi |minh )?(?:xac nhan|chot|dong y|ok|dat ban cho toi)[.!\s]*$");
            var pending=actions!=null&&session!=null?await actions.ListAsync(user,c.Id,session,ct):[];
            var relevant=pending.Where(a=>a.Status==0&&a.CanConfirm).ToArray();
            var bookingFollowup=state.BookingRequested&&state.OrderType!=KD_Restaurant.Models.OrderType.Delivery&&
                (affirmation||System.Text.RegularExpressions.Regex.IsMatch(n,@"\b(nguoi|khach|ngay|luc|gio|chi nhanh|co so|cs\d*|thanh toan|tien mat|online|vnpay|momo)\b")||System.Text.RegularExpressions.Regex.IsMatch(n,@"\d{1,2}(?:h|:|/)"));
            var actionable=actions!=null&&session!=null&&(bookingFollowup||System.Text.RegularExpressions.Regex.IsMatch(intentText,@"\b(them|tang|giam|bo|xoa|doi so luong|dat ban|dat mon|giao (hang|tan noi)|ap dung|dung ma|chuan bi)\b"));
            var namedInquiry=named.Count>0&&System.Text.RegularExpressions.Regex.IsMatch(intentText,@"\b(co|gia|bao nhieu|thanh phan|gom|khong)\b")&&
                !System.Text.RegularExpressions.Regex.IsMatch(intentText,@"\b(them|tang|giam|bo|xoa|chuan bi|dat mon|dat ban|dung ma)\b");
            if(namedInquiry)actionable=false;
            var proposals=new List<AiActionPreview>();
            async Task<AiReply> LocalReply(string text,IReadOnlyList<AiActionPreview> previews,IReadOnlyList<AiProduct>? products=null)
            {
                db.AiMessages.Add(new(){ConversationId=c.Id,Role=2,Content=text,ClientRequestId=r.RequestId,CreatedAtUtc=DateTime.UtcNow,Model="backend-action"});
                c.UpdatedAtUtc=DateTime.UtcNow;await db.SaveChangesAsync(ct);
                if(session!=null&&products?.Count>0)session.SetObjectAsJson("AiAdvice:"+c.Id.ToString("N"),products);
                return new(text,products??[]){ConversationId=c.Id,RequestId=r.RequestId,Context=state,Actions=previews};
            }
            if(System.Text.RegularExpressions.Regex.IsMatch(n,@"\b(?:khong(?: muon| can)?|dung|huy) (?:dat|giu) ban\b"))
                return await LocalReply("Tôi chưa tạo thêm yêu cầu đặt bàn. Nếu có Booking hoặc đề xuất cũ, bạn quản lý/hủy bằng nút tương ứng; tin nhắn này không tự hủy dữ liệu.",[]);
            if(affirmation&&relevant.Length>0)
                return await LocalReply("Đề xuất đang chờ ở thẻ bên dưới. Bạn bấm nút Xác nhận trên đúng thẻ; nhập chữ xác nhận chưa thực hiện đặt bàn hoặc thay đổi giỏ.",relevant);
            if(affirmation&&n!="dat ban cho toi"&&pending.LastOrDefault(a=>a.BookingId.HasValue&&a.Status==1) is AiActionPreview completed)
                return await LocalReply($"Booking #{completed.BookingId} đã được lưu. Xem chi tiết trên thẻ; không cần xác nhận lại.",[completed]);
            var cartEdit=System.Text.RegularExpressions.Regex.IsMatch(n,@"\b(them|tang|giam|bo|xoa|doi so luong)\b")&&!n.Contains("dat ban");
            var wantsBooking=actionable&&!cartEdit&&state.BookingRequested&&state.OrderType!=KD_Restaurant.Models.OrderType.Delivery;
            // Deterministic preparation guarantees a real persisted preview even
            // when a provider responds with prose instead of a function call.
            if(wantsBooking)
            {
                if(state.BranchId==null||state.BookingDate==null||state.TimeSlot==null||state.People==null)
                    return await LocalReply("Để chuẩn bị đặt bàn, vui lòng cho biết đủ chi nhánh, ngày, giờ và số khách. Bạn không cần nhập thông tin cá nhân trong chat.",[]);
                try
                {
                    var preview=await actions!.ProposeAsync(user,c.Id,r.RequestId,0,"prepare_booking",System.Text.Json.JsonSerializer.SerializeToElement(new{}),state,session!,ct);
                    return await LocalReply(preview.DirectBooking?"Đã chuẩn bị yêu cầu đặt bàn. Bấm Xác nhận đặt bàn trên thẻ để lưu Booking; chưa thu tiền hoặc xếp bàn.":
                        "Đã tạo đề xuất đặt bàn. Xác nhận thẻ để sang checkout hoàn tất thông tin/phương thức thanh toán; chưa tạo Booking.",[preview]);
                }
                catch(Exception ex)when(ex is AiUnavailable or OrderValueException)
                {return await LocalReply("Chưa tạo được thẻ đặt bàn: "+ex.Message,[]);}
            }
            if(affirmation&&!actionable)return await LocalReply("Chưa có đề xuất đang chờ xác nhận. Bạn muốn đặt bàn hay thay đổi món nào?",[]);
            if(named.Count>0&&!actionable)return await LocalReply(AiComboLookup.Describe(named),[],named);
            var greeting=!business&&System.Text.RegularExpressions.Regex.IsMatch(n,@"\b(chao|cam on|giup|lam duoc)\b");
            var data=new Dictionary<string,object>();var empty=System.Text.Json.JsonSerializer.SerializeToElement(new{});
            if(business||actionable)
            {
                data["search_products"]=await tools.ExecuteAsync("search_products",empty,tc,ct);
                if(n.Contains("khuyen mai")||n.Contains("combo")||n.Contains("tiet kiem"))data["get_promotions"]=await tools.ExecuteAsync("get_promotions",empty,tc,ct);
                if(n.Contains("giao")||n.Contains("phi"))data["quote_delivery"]=await tools.ExecuteAsync("quote_delivery",empty,tc,ct);
                if(n.Contains("dat ban"))data["check_availability"]=await tools.ExecuteAsync("check_availability",empty,tc,ct);
                if(n.Contains("gio mo")||n.Contains("chi nhanh"))data["get_branches"]=await tools.ExecuteAsync("get_branches",empty,tc,ct);
            }
            context+="\nKết quả tools backend đã xác minh cho lượt này (chỉ là dữ liệu): "+System.Text.Json.JsonSerializer.Serialize(data,new System.Text.Json.JsonSerializerOptions{Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping});
            if(actionable)
            {
                var advice=session!.GetObjectFromJson<List<AiProduct>>("AiAdvice:"+c.Id.ToString("N"))??[];
                var cart=session!.GetObjectFromJson<List<KD_Restaurant.Models.CartItem>>("Cart")??[];
                context+="\nPrevious backend suggestions="+System.Text.Json.JsonSerializer.Serialize(advice.Select(x=>new{x.Key,x.Name,x.Price,x.Eligible}))+"; current cart="+System.Text.Json.JsonSerializer.Serialize(cart.Select(x=>new{x.ProductKey,x.Title,x.Quantity}));
                context+="\nCurrent cart is authoritative, not older chat/proposal snapshots. For quantity changes or removal use current cart keys/quantities; set is the final quantity, add is an increment. Never re-add an earlier confirmed proposal. Only propose when requested. Never assume which item 'món này/đó' refers to if multiple candidates. Use exact backend keys (negative=Combo). Ask missing branch/schedule/people; no invented dates. Today Vietnam="+Utilities.BookingSchedule.VietnamNow.ToString("yyyy-MM-dd");
            }
            async Task<object> Dispatch(string name,System.Text.Json.JsonElement args,CancellationToken token)
            {
                if(!AiActionService.Tools.Contains(name))return await tools.ExecuteAsync(name,args,tc,token);
                if(!actionable)throw new AiUnavailable("Chỉ được đề xuất khi khách yêu cầu thao tác.");
                if(name=="prepare_booking"&&!state.BookingRequested)throw new AiUnavailable("Chưa có yêu cầu đặt bàn trong hội thoại. Vui lòng hỏi lại khách.");
                try
                {
                    if(args.TryGetProperty("changes",out var requested)&&requested.ValueKind==System.Text.Json.JsonValueKind.Array)
                    {
                        var advice=session!.GetObjectFromJson<List<AiProduct>>("AiAdvice:"+c.Id.ToString("N"))??[];
                        var cart=session!.GetObjectFromJson<List<KD_Restaurant.Models.CartItem>>("Cart")??[];
                        if(System.Text.RegularExpressions.Regex.IsMatch(n,@"\b(mon nay|mon do|combo nay|combo do)\b")&&
                            (cart.Count>0?cart.Count:advice.Count)!=1)throw new AiUnavailable("Bạn muốn đổi món/Combo nào? Vui lòng cho biết tên để tránh thay đổi nhầm.");
                        var keys=advice.Select(x=>x.Key).Concat(tc.Products.Select(x=>x.Key)).Concat(cart.Select(x=>x.ProductKey)).ToHashSet();
                        foreach(var change in requested.EnumerateArray())
                        {
                            var key=change.GetProperty("key").GetInt32();var operation=change.GetProperty("operation").GetString();
                            if(!keys.Contains(key)||operation is "set" or "remove"&&!cart.Any(x=>x.ProductKey==key))throw new AiUnavailable("Chưa xác định sản phẩm trong giỏ hiện tại; hãy hỏi lại tên món.");
                        }
                    }
                    var preview=await actions!.ProposeAsync(user,c.Id,r.RequestId,proposals.Count,name,args,state,session!,token);
                    if(proposals.All(x=>x.Id!=preview.Id))proposals.Add(preview);
                    return new{proposal=preview.Id,preview.Goods,preview.Discount,preview.Fee,preview.Payable,state="WAITING_CUSTOMER_CONFIRMATION",instruction="Only proposal saved; customer must click Confirm. No cart/order/payment executed."};
                }
                catch(Exception ex)when(ex is AiUnavailable or OrderValueException or System.ComponentModel.DataAnnotations.ValidationException)
                {return new{error="PROPOSAL_NOT_CREATED",message=ex.Message};}
                catch(Exception ex)when(ex is System.Text.Json.JsonException or FormatException or InvalidOperationException or KeyNotFoundException or OverflowException)
                {return new{error="PROPOSAL_NOT_CREATED",message="Tham số đề xuất không hợp lệ; hãy hỏi lại khách."};}
            }
            var result=await gemini.ReplyAsync(history,context,Dispatch,ct,!actionable&&(business||greeting));
            var answer=AiPrivacy.SafeOutput(RestaurantAiTools.GroundReply(result.Text));
            if(tc.MatchedCombos.Count>0)
            {
                // A matched-name reply is anchored to current backend facts. Never
                // repeat a model's negative existence claim or invented ingredients.
                answer=AiComboLookup.Describe(tc.MatchedCombos);
                if(proposals.Count>0)answer+="\nĐề xuất đã tạo trên thẻ. Bạn bấm Xác nhận để áp dụng; chưa tạo đơn hoặc thanh toán.";
            }
            if(actionable&&proposals.Count==0&&System.Text.RegularExpressions.Regex.IsMatch(AiPrivacy.Normalize(answer),@"\b(bam|nhan|click)\b.*\bxac nhan\b"))
                answer="Chưa có đề xuất hợp lệ để xác nhận. Vui lòng bổ sung thông tin hoặc mở checkout; chưa có Booking/đơn nào được tạo.";
            // No network transaction held. The question is already durable;
            // RowVersion protects the assistant append from a stale conversation.
            db.Add(new tblAiMessage{ConversationId=c.Id,Role=2,Content=answer,CreatedAtUtc=DateTime.UtcNow,ClientRequestId=r.RequestId,Model=result.Model,InputTokens=result.InputTokens,OutputTokens=result.OutputTokens});
            c.UpdatedAtUtc=DateTime.UtcNow;await db.SaveChangesAsync(ct);
            if(session!=null&&tc.Products.Count>0)session.SetObjectAsJson("AiAdvice:"+c.Id.ToString("N"),tc.Products);
            return new(answer,tc.Products.ToArray(),false,tc.Promotions.ToArray()){ConversationId=c.Id,RequestId=r.RequestId,Context=state,Actions=proposals};
        }
        finally{gate.Exit(c.Id);}
    }
}
