using System.Security.Claims;
using System.Text.Json;
using KD_Restaurant.Extensions;
using KD_Restaurant.Models;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.Services.Ai;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.EntityFrameworkCore;

internal static class BookingAiChecks
{
    public static async Task<int> RunAsync(DbContextOptions<KDContext> options,IConfiguration cfg)
    {
        var count=0;void Check(bool ok,string label){if(!ok)throw new Exception(label);count++;Console.WriteLine("PASS AI BOOKING: "+label);}
        var caller=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,"1"),new(ClaimTypes.Role,"Customer")],"synthetic"));
        var fake=new FakeGemini();var gate=new AiRequestGate();
        AiActionService Actions(KDContext db)=>new(db,new AccessControl(db,cfg),new PromotionCatalogService(db),new MomoSettlementService(db,new NeverProvider(),new MembershipService(db)));
        AiChatService Chat(KDContext db,ActionSession session)
        {
            var http=new DefaultHttpContext{User=caller};http.Features.Set<Microsoft.AspNetCore.Http.Features.ISessionFeature>(new ActionSessionFeature{Session=session});
            return new(db,new AccessControl(db,cfg),fake,new RestaurantAiTools(db,new PromotionCatalogService(db)),gate,Actions(db),new HttpContextAccessor{HttpContext=http});
        }
        async Task<Guid> New(ActionSession session){await using var db=new Fixture(options);var c=new tblAiConversation{IdUser=1,CreatedAtUtc=DateTime.UtcNow,UpdatedAtUtc=DateTime.UtcNow};db.Add(c);await db.SaveChangesAsync();return c.Id;}
        async Task<AiReply> Send(ActionSession session,Guid id,string text){await using var db=new Fixture(options);var result=await Chat(db,session).SendAsync(caller,new(){ConversationId=id,RequestId=Guid.NewGuid(),Text=text},default);await session.CommitAsync();return result;}
        async Task<AiActionPreview> Confirm(ActionSession session,AiActionPreview preview){await using var db=new Fixture(options);return await Actions(db).ConfirmAsync(caller,new(preview.Id,preview.Version,preview.RequestId),session,false,default);}
        await using(var db=new Fixture(options))
        {
            db.Add(new tblBooking_status{StatusName="Pending synthetic",isActive=true});
            var contact=await db.tblCustomer.SingleAsync(c=>c.IdUser==1);contact.FullName="Synthetic AI Booking";contact.PhoneNumber="0000000000";contact.Email="synthetic@example.invalid";await db.SaveChangesAsync();
        }
        var session=new ActionSession();var conversation=await New(session);
        var first=await Send(session,conversation,"Đặt bàn cho tôi");Check(first.Actions.Count==0&&first.Text.Contains("số khách"),"incomplete booking asks for required data without a fake confirm prompt: "+first.Text+"; intent="+first.Context?.BookingRequested+"; type="+first.Context?.OrderType+"; normalized="+AiPrivacy.Normalize("Đặt bàn cho tôi"));
        var details=await Send(session,conversation,"Ngày 02/01/2099 lúc 12:00, chi nhánh 1, 4 người");
        Check(details.Actions.Count==1&&!details.Actions[0].DirectBooking,"follow-up creates real Action without repeating booking keywords");
        var payment=await Send(session,conversation,"Thanh toán tại nhà hàng");
        Check(payment.Actions.Count==1&&payment.Actions[0].DirectBooking,"payment follow-up retains date/branch/people and enables direct in-store Booking");
        var affirmation=await Send(session,conversation,"xác nhận");
        Check(affirmation.Actions.Single().Id==payment.Actions[0].Id&&affirmation.Text.Contains("bấm"),"text confirmation points to existing pending Action, never executes or duplicates");
        await using(var db=new Fixture(options))Check(!await db.tblBooking.AnyAsync(),"no Booking before explicit button confirmation");
        var results=await Task.WhenAll(Confirm(session,payment.Actions[0]),Confirm(session,payment.Actions[0]));
        Check(results.All(r=>r.BookingId==results[0].BookingId)&&results[0].BookingId>0,"concurrent confirm creates one Booking with stable ID");
        var repeated=await Send(session,conversation,"chốt");Check(repeated.Actions.Single().BookingId==results[0].BookingId,"text affirmation after successful Booking never proposes another Booking");
        await using(var db=new Fixture(options))
        {
            var booking=await db.tblBooking.SingleAsync();
            Check(booking.IdStatus==1&&booking.IdTable==null&&booking.IdBranch==1&&booking.NumberGuests==4&&!await db.tblOrder.AnyAsync(),"reservation-only Booking persisted pending and unassigned, no fake Order");
            Check(results[0].NextUrl=="/Reservations/Details/"+booking.IdBooking,"success links to customer Booking details");
            Check(!await db.BookingConfirmations.AnyAsync()&&!await db.BookingEmailOutbox.AnyAsync(),"customer creation does not emit restaurant confirmation/email");
        }
        async Task CheckFood(bool combo)
        {
            var food=new ActionSession();food.SetObjectAsJson("Cart",new List<CartItem>{new(){IdMenuItem=combo?0:1,IdCombo=combo?1:null,Price=combo?150000:110000,OriginalPrice=combo?150000:110000,Quantity=2}});
            var id=await New(food);var reply=await Send(food,id,"Đặt bàn ngày 03/01/2099 lúc 12:00 tại chi nhánh 1 cho 4 người, thanh toán tại nhà hàng");
            Check(reply.Actions.Single().DirectBooking,"with "+(combo?"Combo":"food")+" offers direct in-store Booking");
            var done=await Confirm(food,reply.Actions[0]);await Confirm(food,reply.Actions[0]);
            await using var db=new Fixture(options);var order=await db.tblOrder.Include(o=>o.tblOrder_detail).SingleAsync(o=>o.IdBooking==done.BookingId);
            Check(!order.PaymentTime.HasValue&&order.PointsEarned==0&&order.tblOrder_detail.Count==1&&order.TotalAmount==(combo?300000:220000),"unpaid "+(combo?"Combo":"food")+" Order snapshots persist once");
        }
        await CheckFood(false);await CheckFood(true);
        var blocked=new ActionSession();var blockedId=await New(blocked);
        var available=await Send(blocked,blockedId,"Đặt bàn ngày 06/01/2099 lúc 12:00, chi nhánh 1, 4 người, thanh toán tại nhà hàng");
        await using(var db=new Fixture(options)){(await db.tblTables.SingleAsync()).isActive=false;await db.SaveChangesAsync();}
        try{await Confirm(blocked,available.Actions.Single());throw new Exception("Unavailable table was accepted");}
        catch(AiUnavailable){Check(true,"confirm rechecks actual availability and rolls back without Booking");}
        await using(var db=new Fixture(options)){(await db.tblTables.SingleAsync()).isActive=true;await db.SaveChangesAsync();}
        var draftSession=new ActionSession();draftSession.SetObjectAsJson("BookingCheckoutDraft",new BookingCheckoutDraft{UserId="1",IdBranch=1,TimeSlot="12:00",NumberGuests=4});
        var draftId=await New(draftSession);var refusal=await Send(draftSession,draftId,"Đặt bàn ngày 06/01/2099 lúc 14:00, chi nhánh 1, 4 người, thanh toán tại nhà hàng");
        Check(refusal.Actions.Count==0&&draftSession.GetObjectFromJson<BookingCheckoutDraft>("BookingCheckoutDraft").TimeSlot=="12:00","unrelated existing Booking Draft is never overwritten");
        var online=new ActionSession();var onlineId=await New(online);
        var onlineReply=await Send(online,onlineId,"Đặt bàn ngày 04/01/2099 lúc 12:00, chi nhánh 1, 4 người, thanh toán online VNPAY");
        Check(!onlineReply.Actions.Single().DirectBooking,"online choice cannot use direct in-store creation");
        var onlineDone=await Confirm(online,onlineReply.Actions[0]);Check(onlineDone.BookingId==null&&onlineDone.NextUrl=="/Cart/BookingCheckout","online uses existing Booking Draft checkout");
        var missing=new ActionSession();var missingId=await New(missing);
        await using(var db=new Fixture(options)){(await db.tblCustomer.SingleAsync(c=>c.IdUser==1)).Email=null;await db.SaveChangesAsync();}
        var missingReply=await Send(missing,missingId,"Đặt bàn ngày 05/01/2099 lúc 12:00, chi nhánh 1, 4 người, thanh toán tại nhà hàng");
        Check(!missingReply.Actions.Single().DirectBooking,"missing contact routes to checkout, no PII asked in chat");
        var expired=missingReply.Actions.Single();await using(var db=new Fixture(options)){var row=await db.AiActions.SingleAsync(a=>a.Id==expired.Id);row.CreatedAtUtc=DateTime.UtcNow.AddMinutes(-20);row.ExpiresAtUtc=DateTime.UtcNow.AddMinutes(-1);await db.SaveChangesAsync();expired=expired with{Version=Convert.ToBase64String(row.RowVersion)};}
        Check((await Confirm(missing,expired)).Status==3,"expired Booking Action does not create Booking");
        var innocent=new ActionSession();var innocentId=await New(innocent);var harmless=await Send(innocent,innocentId,"đồng ý");
        Check(harmless.Actions.Count==0,"affirmation alone with no prior intent cannot create an Action");
        var declined=await Send(innocent,innocentId,"Tôi không muốn đặt bàn ngày 07/01/2099 lúc 12:00, chi nhánh 1, 4 người");
        Check(declined.Actions.Count==0&&declined.Context?.BookingRequested==false,"negated booking request cannot open an Action");
        await using(var db=new Fixture(options))Check(await db.tblBooking.CountAsync()==3&&await db.tblOrder.CountAsync()==2&&!await db.OrderPayments.AnyAsync(),"only three explicitly confirmed bookings/two unpaid Orders and zero receipts");
        return count;
    }
}
