using System.Security.Claims;
using System.Text.Json;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.Options;
using KD_Restaurant.ViewModels;
using KD_Restaurant.Utilities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

internal static class StaffAssignedCancellationChecks
{
    public static async Task<int> RunAsync(DbContextOptions<KDContext> options,IConfiguration config,Func<Task<int>> seed)
    {
        var count=0;void Check(bool ok,string name){if(!ok)throw new Exception(name);count++;Console.WriteLine("PASS: staff cancellation "+name);}
        MomoSettlementService Settlement(KDContext db)=>new(db,new NoNetworkMomo(),new NoPoints());
        bool Success(IActionResult r)=>r is JsonResult j&&JsonSerializer.SerializeToElement(j.Value).GetProperty("success").GetBoolean();
        using var services=new ServiceCollection().AddSingleton<IConfiguration>(config).BuildServiceProvider();
        BookingsController Controller(KDContext db,int actor=11)=>new(db,NullLogger<BookingsController>.Instance,new NoNotifications(),Settlement(db))
            {ControllerContext=new(){HttpContext=new DefaultHttpContext{RequestServices=services,User=new ClaimsPrincipal(new ClaimsIdentity(
                [new(ClaimTypes.NameIdentifier,actor.ToString()),new(ClaimTypes.Role,actor==11?"Admin":"Customer")],"isolated-controller"))}}};
        var id=await seed();
        await using(var db=new Fixture(options))
        {
            var order=new tblOrder{IdBooking=id,IdCustomer=1,OrderDate=DateTime.Now,Status=1,TotalAmount=100000,OriginalAmount=100000,PaymentMethod="Chưa xác định"};
            order.tblOrder_detail.Add(new(){Quantity=1,PriceSale=100000,OriginalPrice=100000,Amount=100000});db.Add(order);await db.SaveChangesAsync();
            Check(Success(await Controller(db).AssignTable(new(){BookingId=id,TableId=10},config)),"assign unserved booking with food");
        }
        await using(var db=new Fixture(options))
        {
            var b=await db.tblBooking.Include(b=>b.Branch).SingleAsync(b=>b.IdBooking==id);
            Check(BookingCancellationPolicy.CanRequest(b,false,BookingSchedule.VietnamNow)&&!BookingCancellationPolicy.CanRequest(b,true,BookingSchedule.VietnamNow),
                "staff customer request allowed after assignment; early no-show denied");
            var policy=Options.Create(new BookingWorkflowOptions{SelfCancelEnabled=true,LegacyBookingHighWatermark=1000});
            Check((await new BookingSelfCancellationService(db,Settlement(db),policy).EvaluateAsync(b)).Code=="CONFIRMED","customer still cannot self-cancel");
            Check(await Controller(db,21).Cancel(new(){BookingId=id,Reason="customer request"},config) is ObjectResult {StatusCode:403},"unprivileged caller cannot cancel");
        }
        await using(var db=new Fixture(options))Check(Success(await Controller(db).Cancel(new(){BookingId=id,Reason="customer request"},config)),"authorized staff controller commits cancellation after assignment");
        await using(var db=new Fixture(options))
        {
            var b=await db.tblBooking.FindAsync(id);var o=await db.tblOrder.Include(o=>o.tblOrder_detail).SingleAsync(o=>o.IdBooking==id);
            Check(!b!.isActive&&b.IdStatus==3&&o.HasVoidMarker&&o.PaymentTime==null&&o.tblOrder_detail.Count==1,"fresh SQL: closes booking, voids unpaid order, preserves food");
            Check((await db.tblTables.FindAsync(10))!.IdStatus==1,"unoccupied table released");
            Check(await db.BookingConfirmations.CountAsync(c=>c.BookingId==id)==1&&
                await db.BookingEmailOutbox.CountAsync(e=>e.BookingId==id&&e.EventType==BookingEmailEvent.AssignedConfirmation)==1&&
                await db.BookingEmailOutbox.CountAsync(e=>e.BookingId==id&&e.EventType==BookingEmailEvent.Cancellation)==1&&
                await db.BookingCancellations.CountAsync(c=>c.BookingId==id)==1,"history kept and one cancellation audit/Event2 created");
        }
        await using(var db=new Fixture(options))Check(await Controller(db).Cancel(new(){BookingId=id,Reason="replay"},config) is ConflictObjectResult,"repeat cancellation denied without duplicate audit");
        var pending=await seed();
        await using(var db=new Fixture(options))
        {
            Check(Success(await Controller(db).AssignTable(new(){BookingId=pending,TableId=10},config)),"assign pending-payment fixture");
            var o=new tblOrder{IdBooking=pending,IdCustomer=1,OrderDate=DateTime.Now,Status=1,TotalAmount=100000,OriginalAmount=100000,PaymentMethod="Ví MoMo"};
            o.tblOrder_detail.Add(new(){Quantity=1,PriceSale=100000,OriginalPrice=100000,Amount=100000});db.Add(o);await db.SaveChangesAsync();
            db.Add(new tblMomoPayment{IdOrder=o.IdOrder,Amount=100000,OrderTotal=100000,State=MomoPaymentState.Pending,PaymentMethod=o.PaymentMethod,
                PartnerCode="fixture",RequestId="staff-"+o.IdOrder,MomoOrderId="staff-"+o.IdOrder,OrderInfo="fixture",ExtraData=""});await db.SaveChangesAsync();
        }
        await using(var db=new Fixture(options))Check(await Controller(db).Cancel(new(){BookingId=pending,Reason="customer request"},config) is ConflictObjectResult,"staff cancellation still blocks unresolved Pending payment");
        await using(var db=new Fixture(options))Check((await db.tblBooking.FindAsync(pending))!.isActive&&!await db.BookingCancellations.AnyAsync(c=>c.BookingId==pending),"Pending denial leaves persisted state unchanged");
        var serving=new tblBooking{IdStatus=2,isActive=true,ServiceStartedAtUtc=DateTime.UtcNow};
        Check(!BookingCancellationPolicy.CanRequest(serving,false,BookingSchedule.VietnamNow),"serving booking remains blocked");
        return count;
    }
}
