using System.Security.Claims;
using System.Text.Json;
using KD_Restaurant.Extensions;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.Services.Ai;
using KD_Restaurant.Services.Models;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

internal static class ActionChecks
{
    internal static async Task<int> RunAsync(DbContextOptions<KDContext> options,IConfiguration cfg)
    {
        var count=0;void Check(bool ok,string label){if(!ok)throw new Exception(label);count++;Console.WriteLine("PASS ACTION: "+label);}
        async Task Deny(Func<Task> work,string label){try{await work();}catch(Exception e)when(e is AiUnavailable or UnauthorizedAccessException or OrderValueException or IOException){Check(true,label);return;}throw new Exception("Expected deny: "+label);}
        var user=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,"1"),new(ClaimTypes.Role,"Customer")],"fixture"));
        var other=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,"2"),new(ClaimTypes.Role,"Customer")],"fixture"));
        Guid conversation;
        await using(var db=new Fixture(options))
        {
            var c=new tblAiConversation{IdUser=1,CreatedAtUtc=DateTime.UtcNow,UpdatedAtUtc=DateTime.UtcNow};db.Add(c);await db.SaveChangesAsync();conversation=c.Id;
            db.AddRange(new tblCustomer{IdUser=1,IsActive=true,FullName="Synthetic AI"},new tblArea{IdBranch=1,isActive=true,AreaName="Synthetic"},new tblTable_status{isActive=true,StatusName="Empty"});await db.SaveChangesAsync();
            db.Add(new tblTable{IdArea=1,IdStatus=1,isActive=true,TableName="AI-only"});await db.SaveChangesAsync();
        }
        AiActionService Service(KDContext db)
        {
            var membership=new MembershipService(db);var settlement=new MomoSettlementService(db,new NeverProvider(),membership);
            return new(db,new AccessControl(db,cfg),new PromotionCatalogService(db,settlement),settlement,
                new DeliveryOrderService(db,new AccessControl(db,cfg),membership,settlement,Options.Create(new PaymentLedgerOptions{Enabled=true}),TimeProvider.System));
        }
        var session=new ActionSession();
        var state=new AiConversationContext{BranchId=1,OrderType=OrderType.DineIn,People=4};
        await using(var db=new Fixture(options))
        {
            using var handler=new Capture();
            handler.Responses.Enqueue((System.Net.HttpStatusCode.OK,"""{"candidates":[{"content":{"role":"model","parts":[{"functionCall":{"name":"propose_cart_change","args":{"changes":[{"key":-1,"quantity":2,"operation":"add"}]}}}]}}]}"""));
            handler.Responses.Enqueue((System.Net.HttpStatusCode.OK,"""{"candidates":[{"content":{"parts":[{"text":"Đã tạo đề xuất. Bạn bấm Xác nhận để thêm Combo vào giỏ."}]}}]}"""));
            var context=new DefaultHttpContext{User=user};context.Features.Set<Microsoft.AspNetCore.Http.Features.ISessionFeature>(new ActionSessionFeature{Session=session});
            var client=new GeminiClient(new HttpClient(handler),Options.Create(new GeminiOptions{Enabled=true,ApiKey="synthetic-phase3-only"}));
            var chat=new AiChatService(db,new AccessControl(db,cfg),client,new RestaurantAiTools(db,new PromotionCatalogService(db)),new AiRequestGate(),Service(db),new HttpContextAccessor{HttpContext=context});
            var reply=await chat.SendAsync(user,new(){ConversationId=conversation,RequestId=Guid.NewGuid(),Text="Thêm Combo nhà hàng vào giỏ",BranchId=1,OrderType=OrderType.DineIn},default);
            Check(reply.Actions.Count==1&&reply.Actions[0].Goods==300000&&session.GetString("Cart")==null,"real GeminiClient protocol -> service -> SQL proposal without executing cart");
            Check(handler.Bodies.Last().Contains("functionResponse")&&handler.Bodies.First().Contains("propose_cart_change"),"typed Function Calling request and result schema is wired end to end");
        }
        async Task<AiActionPreview> Propose(string body,string tool="propose_cart_change",ActionSession? s=null)
        {await using var db=new Fixture(options);using var document=JsonDocument.Parse(body);var target=s??session;var result=await Service(db).ProposeAsync(user,conversation,Guid.NewGuid(),0,tool,document.RootElement,state,target,default);await target.CommitAsync();return result;}
        async Task<AiActionPreview> Confirm(AiActionPreview preview,bool cancel=false,ActionSession? s=null,ClaimsPrincipal? caller=null)
        {await using var db=new Fixture(options);return await Service(db).ConfirmAsync(caller??user,new(preview.Id,preview.Version,preview.RequestId),s??session,cancel,default);}
        var first=await Propose("""{"changes":[{"key":1,"quantity":2,"operation":"add"},{"key":-1,"quantity":1,"operation":"add"}]}""");
        Check(first.Goods==350000&&session.GetString("Cart")==null,"preview prices from SQL and no premature cart writes");
        await Deny(()=>Confirm(first,caller:other),"foreign owner denied");
        await Deny(()=>Confirm(first,s:new ActionSession()),"foreign session denied");
        var applied=await Confirm(first);await Confirm(first);
        Check(applied.Status==1&&session.GetObjectFromJson<List<CartItem>>("Cart").Count==2&&session.GetObjectFromJson<List<CartItem>>("Cart")[0].Quantity==2,"confirmation and retry apply exactly once");
        var set=await Propose("""{"changes":[{"key":1,"quantity":3,"operation":"set"}]}""");await Confirm(set);
        Check(session.GetObjectFromJson<List<CartItem>>("Cart").Single(x=>x.ProductKey==1).Quantity==3,"set quantity preserves Combo");
        var remove=await Propose("""{"changes":[{"key":1,"quantity":0,"operation":"remove"}]}""");await Confirm(remove);
        Check(session.GetObjectFromJson<List<CartItem>>("Cart").Single().ProductKey==-1,"remove only requested product");
        await Deny(()=>Propose("""{"changes":[{"key":-2,"quantity":1,"operation":"add"}]}"""),"Combo wrong serving scope denied");
        await Deny(()=>Propose("""{"changes":[{"key":999999,"quantity":1,"operation":"add"}]}"""),"fabricated product ID denied");
        await Deny(()=>Propose("""{"price":1,"changes":[]}"""),"client/provider price cannot override quote");
        var price=await Propose("""{"changes":[{"key":1,"quantity":1,"operation":"add"}]}""");
        await using(var db=new Fixture(options)){(await db.tblMenuItem.SingleAsync(x=>x.IdMenuItem==1)).Price=110000;await db.SaveChangesAsync();}
        await Deny(()=>Confirm(price),"changed price requires fresh proposal");
        var cancel=await Propose("""{"changes":[]}""");Check((await Confirm(cancel,true)).Status==2,"cancel leaves cart unchanged");
        var expired=await Propose("""{"changes":[]}""");await using(var db=new Fixture(options)){var a=await db.AiActions.SingleAsync(x=>x.Id==expired.Id);a.CreatedAtUtc=DateTime.UtcNow.AddMinutes(-20);a.ExpiresAtUtc=DateTime.UtcNow.AddMinutes(-10);await db.SaveChangesAsync();expired=expired with{Version=Convert.ToBase64String(a.RowVersion)};}
        Check((await Confirm(expired)).Status==3,"expired action cannot execute");
        var stale=await Propose("""{"changes":[]}""");session.SetString("CartPromotionBranch","2");Check((await Confirm(stale)).Status==3,"cart context changes invalidate confirmation");session.Remove("CartPromotionBranch");
        var recovering=await Propose("""{"changes":[{"key":1,"quantity":1,"operation":"add"}]}""");session.FailAfterCommit=true;
        await Deny(()=>Confirm(recovering),"failure after session persistence rolls back SQL journal");
        var reloaded=new ActionSession(session);var recovered=await Confirm(recovering,s:reloaded);
        Check(recovered.Status==1&&reloaded.GetObjectFromJson<List<CartItem>>("Cart").Single(x=>x.ProductKey==1).Quantity==1,"new session reconciles receipt without re-adding");
        session=reloaded;
        // Required regression: advice -> add -> confirm -> increase -> confirm ->
        // remove -> history reload, always deriving targets from live cart session.
        var flow=new ActionSession();
        var add=await Propose("""{"changes":[{"key":1,"quantity":1,"operation":"add"}]}""",s:flow);
        Check(add.QuantityChanges.Single().Before==0&&add.QuantityChanges.Single().After==1,"new Action DTO reports quantity 0 -> 1");
        var added=await Confirm(add,s:flow);
        Check(added.Items.Count==0&&added.NextUrl=="/Cart","confirmed Action is compact and current cart link is available");
        var increase=await Propose("""{"changes":[{"key":1,"quantity":3,"operation":"set"}]}""",s:flow);
        Check(increase.QuantityChanges.Single().Before==1&&increase.QuantityChanges.Single().After==3&&increase.Goods==330000,"increase uses live quantity and new SQL cart total");
        await Confirm(increase,s:flow);
        Check((await Confirm(add,s:flow)).NextUrl==null,"old confirmed Action cannot advertise stale checkout");
        var removed=await Propose("""{"changes":[{"key":1,"quantity":0,"operation":"remove"}]}""",s:flow);
        Check(removed.QuantityChanges.Single().Before==3&&removed.QuantityChanges.Single().After==0&&removed.Goods==0,"remove preview shows live quantity 3 -> 0");
        await Confirm(removed,s:flow);await Confirm(removed,s:flow);
        Check(flow.GetObjectFromJson<List<CartItem>>("Cart").Count==0,"remove/replay never restores older cart snapshots");
        await using(var db=new Fixture(options))
        {
            var history=await Service(db).ListAsync(user,conversation,flow,default);
            Check(history.Count==3&&history.Select(x=>x.Id).Distinct().Count()==3&&history.All(x=>x.Items.Count==0&&!x.CanConfirm&&x.NextUrl==null),"history returns one compact record per Action with no obsolete checkout");
            Check(history.Single(x=>x.Id==add.Id).TurnRequestId!=Guid.Empty,"Action is bound to its original chat turn");
        }
        var oldProposal=await Propose("""{"changes":[{"key":1,"quantity":1,"operation":"add"}]}""",s:flow);
        var replacement=await Propose("""{"changes":[{"key":1,"quantity":2,"operation":"add"}]}""",s:flow);
        var rejected=await Confirm(oldProposal,s:flow);
        Check(rejected.Status==3&&rejected.Outcome=="AI_SUPERSEDED"&&flow.GetObjectFromJson<List<CartItem>>("Cart").Count==0,"superseded proposal is disabled server-side without cart mutation");
        Check((await Confirm(replacement,s:flow)).Status==1&&flow.GetObjectFromJson<List<CartItem>>("Cart").Single().Quantity==2,"only latest pending proposal is applied");
        var observed=await Propose("""{"changes":[{"key":1,"quantity":1,"operation":"add"}]}""",s:flow);
        var savedCart=flow.GetString("Cart")!;flow.SetString("Cart","[]");
        await using(var db=new Fixture(options))Check((await Service(db).ListAsync(user,conversation,flow,default)).Single(a=>a.Id==observed.Id).Status==3,"history retires a proposal that no longer matches live cart");
        flow.SetString("Cart",savedCart);
        Check((await Confirm(observed,s:flow)).Status==3&&flow.GetObjectFromJson<List<CartItem>>("Cart").Single().Quantity==2,"restoring old cart values never revives an invalidated Action");
        var chatSession=new ActionSession();Guid turnConversation;
        await using(var db=new Fixture(options))
        {var c=new tblAiConversation{IdUser=1,CreatedAtUtc=DateTime.UtcNow,UpdatedAtUtc=DateTime.UtcNow};db.Add(c);await db.SaveChangesAsync();turnConversation=c.Id;}
        var chatGate=new AiRequestGate();
        var steps=new[]{("Tư vấn Gà nướng",(string?)null,0),
            ("Thêm Gà nướng","""{"changes":[{"key":1,"quantity":1,"operation":"add"}]}""",0),
            ("Tăng Gà nướng lên 3","""{"changes":[{"key":1,"quantity":3,"operation":"set"}]}""",1),
            ("Xóa Gà nướng","""{"changes":[{"key":1,"quantity":0,"operation":"remove"}]}""",3)};
        foreach(var (question,change,quantity) in steps)
        {
            await using var db=new Fixture(options);using var handler=new Capture();
            if(change!=null)handler.Responses.Enqueue((System.Net.HttpStatusCode.OK,"{\"candidates\":[{\"content\":{\"role\":\"model\",\"parts\":[{\"functionCall\":{\"name\":\"propose_cart_change\",\"args\":"+change+"}}]}}]}"));
            handler.Responses.Enqueue((System.Net.HttpStatusCode.OK,"""{"candidates":[{"content":{"parts":[{"text":"Gà nướng từ catalog; đề xuất chỉ áp dụng sau xác nhận."}]}}]}"""));
            var ctx=new DefaultHttpContext{User=user};ctx.Features.Set<Microsoft.AspNetCore.Http.Features.ISessionFeature>(new ActionSessionFeature{Session=chatSession});
            var chat=new AiChatService(db,new AccessControl(db,cfg),new GeminiClient(new HttpClient(handler),Options.Create(new GeminiOptions{Enabled=true,ApiKey="synthetic-sequence"})),new RestaurantAiTools(db,new PromotionCatalogService(db)),chatGate,Service(db),new HttpContextAccessor{HttpContext=ctx});
            var reply=await chat.SendAsync(user,new(){ConversationId=turnConversation,RequestId=Guid.NewGuid(),Text=question,BranchId=1,OrderType=OrderType.DineIn},default);
            if(change!=null)
            {
                Check(reply.Actions.Count==1&&reply.Actions[0].QuantityChanges.Single().Before==quantity,"AiChatService quantity proposal starts from actual session: "+question);
                using var body=JsonDocument.Parse(handler.Bodies[0]);var prompt=body.RootElement.GetProperty("contents").EnumerateArray().Last().GetProperty("parts")[0].GetProperty("text").GetString()!;
                Check(quantity==0?prompt.Contains("current cart=[]"):prompt.Contains("\"Quantity\":"+quantity),"Gemini payload receives live cart instead of old Action snapshot");
                await Confirm(reply.Actions[0],s:chatSession);
            }
        }
        await using(var db=new Fixture(options))
        {
            var ctx=new DefaultHttpContext{User=user};ctx.Features.Set<Microsoft.AspNetCore.Http.Features.ISessionFeature>(new ActionSessionFeature{Session=chatSession});
            var chat=new AiChatService(db,new AccessControl(db,cfg),new FakeGemini(),new RestaurantAiTools(db,new PromotionCatalogService(db)),chatGate,Service(db),new HttpContextAccessor{HttpContext=ctx});
            var history=JsonSerializer.SerializeToElement(await chat.HistoryAsync(user,turnConversation,default),new JsonSerializerOptions(JsonSerializerDefaults.Web));
            var actions=history.GetProperty("actions").EnumerateArray().ToArray();var messages=history.GetProperty("messages").EnumerateArray().ToArray();
            Check(actions.Length==3&&actions.All(a=>messages.Any(m=>m.GetProperty("turnRequestId").ValueKind==JsonValueKind.String&&m.GetProperty("turnRequestId").GetGuid()==a.GetProperty("turnRequestId").GetGuid())),"history binds every Action to the correct persisted conversation turn");
            Check(chatSession.GetObjectFromJson<List<CartItem>>("Cart").Count==0&&actions.All(a=>a.GetProperty("items").GetArrayLength()==0&&!a.GetProperty("canConfirm").GetBoolean()),"full service sequence reload returns compact terminal Actions without re-execution");
        }
        var race=await Propose("""{"changes":[{"key":1,"quantity":1,"operation":"add"}]}""");
        await Task.WhenAll(Confirm(race),Confirm(race));Check(session.GetObjectFromJson<List<CartItem>>("Cart").Single(x=>x.ProductKey==1).Quantity==2,"SQL applock serializes concurrent double confirm");
        var booking=await Propose("""{"changes":[],"bookingDate":"2099-01-02","timeSlot":"12:00","people":4,"branchId":1}""","prepare_booking");await Confirm(booking);
        var draft=session.GetObjectFromJson<BookingCheckoutDraft>("BookingCheckoutDraft");Check(draft.RequestKey==booking.Id&&draft.Cart.Count==2&&draft.PhoneNumber==""&&draft.Email=="","Booking Draft uses existing session contract with no fake contact");
        var update=await Propose("""{"changes":[],"bookingDate":"2099-01-02","timeSlot":"14:00","people":6,"branchId":1}""","prepare_booking");await Confirm(update);
        Check(session.GetObjectFromJson<BookingCheckoutDraft>("BookingCheckoutDraft").RequestKey==booking.Id&&session.GetObjectFromJson<BookingCheckoutDraft>("BookingCheckoutDraft").NumberGuests==6,"AI draft update preserves checkout idempotency key");
        session.SetString("BookingDraftSubmissionStarted:"+booking.Id,"1");
        await Deny(()=>Propose("""{"changes":[],"bookingDate":"2099-01-02","timeSlot":"12:00","people":4,"branchId":1}""","prepare_booking"),"AI cannot change a draft after checkout submission starts");
        var ship=new ActionSession();state.OrderType=OrderType.Delivery;
        var delivery=await Propose("""{"changes":[{"key":-2,"quantity":1,"operation":"add"}],"branchId":1}""","prepare_delivery",ship);
        Check(delivery.Goods==160000&&delivery.Fee==20000&&delivery.Payable==180000,"delivery uses shared quote without invented PII");await Confirm(delivery,s:ship);
        Check(ship.GetObjectFromJson<AiConversationContext>("AiDeliveryPreparation").BranchId==1,"delivery handoff targets existing checkout");
        await using(var db=new Fixture(options))
        {
            Check(!await db.tblBooking.AnyAsync()&&!await db.tblOrder.AnyAsync()&&!await db.OrderPayments.AnyAsync(),"all actions create no Booking/Order/receipt/payment");
            Check(await db.AiMessages.CountAsync(m=>m.ConversationId==conversation&&m.ClientRequestId==recovering.Id)==1,"recovery journal is unique and durable");
        }
        return count;
    }
}
internal sealed class ActionSession:ISession
{
    private readonly Dictionary<string,byte[]> durable;
    private Dictionary<string,byte[]> data;
    public ActionSession(){durable=new();data=new();Id=Guid.NewGuid().ToString();}
    public ActionSession(ActionSession previous){durable=previous.durable;data=durable.ToDictionary(x=>x.Key,x=>x.Value.ToArray());Id=previous.Id;}
    public bool FailAfterCommit;
    public string Id{get;}public bool IsAvailable=>true;public IEnumerable<string> Keys=>data.Keys;
    public void Clear()=>data.Clear();public void Remove(string key)=>data.Remove(key);public void Set(string key,byte[] value)=>data[key]=value;
    public bool TryGetValue(string key,out byte[] value)=>data.TryGetValue(key,out value!);
    public Task LoadAsync(CancellationToken ct=default)=>Task.CompletedTask;
    public Task CommitAsync(CancellationToken ct=default){lock(durable){durable.Clear();foreach(var row in data)durable[row.Key]=row.Value.ToArray();}if(FailAfterCommit){FailAfterCommit=false;throw new IOException("Synthetic session commit acknowledgement lost");}return Task.CompletedTask;}
}
internal sealed class ActionSessionFeature:Microsoft.AspNetCore.Http.Features.ISessionFeature {public ISession Session{get;set;}=null!;}
internal sealed class NeverProvider:IMomoPaymentService
{
    public string PartnerCode=>"synthetic";public bool ValidateCallback(MomoCallbackModel model)=>false;public string? ConfigurationError()=>null;
    public Task<MomoQueryResult?> QueryPaymentAsync(string id,CancellationToken ct=default)=>throw new Exception("No provider calls");
    public Task<MomoPaymentResult> CreatePaymentAsync(MomoPaymentRequest r,CancellationToken ct=default)=>throw new Exception("No provider calls");
}
