using System.Security.Claims;
using System.Text.Json;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

internal static class LedgerIntegrationChecks
{
    public static async Task<int> RunAsync(DbContextOptions<KDContext> options,IConfiguration config,IOptions<PaymentLedgerOptions> enabled,FixtureClock clock,Func<Task<int>> seed)
    {
        var count=0;void Check(bool yes,string message){if(!yes)throw new Exception(message);count++;Console.WriteLine("PASS: integration "+message);}
        var admin=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,"11"),new(ClaimTypes.Role,"Admin")],"isolated-controller"));
        using var provider=new ServiceCollection().AddSingleton<IConfiguration>(config).BuildServiceProvider();
        MomoSettlementService Settlement(KDContext db)=>new(db,new NoNetworkMomo(),new MembershipService(db));
        OrderPaymentService Service(KDContext db)=>new(db,new AccessControl(db,config),Settlement(db),enabled,clock);
        BookingsController Controller(KDContext db)=>new(db,NullLogger<BookingsController>.Instance,new NoNotifications(),Settlement(db))
            {ControllerContext=new(){HttpContext=new DefaultHttpContext{User=admin,RequestServices=provider}},Url=new FixtureUrl()};
        bool Success(IActionResult r)=>r is JsonResult j&&JsonSerializer.SerializeToElement(j.Value).GetProperty("success").GetBoolean();
        async Task Reject(Func<Task> call,string message){try{await call();}catch(Exception ex)when(ex is InvalidOperationException or UnauthorizedAccessException or DbUpdateException){Check(true,message);return;}throw new Exception("Expected deny: "+message);}
        var id=await seed();int bookingId;
        await using(var db=new LedgerFixture(options))
        {
            bookingId=(await db.tblOrder.FindAsync(id))!.IdBooking!.Value;
            // Other independently seeded test Bookings share table 1. Give this lifecycle
            // scenario its own table so FinishBooking can enforce its real occupancy guard.
            var table=new tblTable{IdTable=2,IdArea=1,IdStatus=3,TableName="Ledger lifecycle fixture",isActive=true};
            db.Add(table);await db.SaveChangesAsync();
            (await db.tblBooking.FindAsync(bookingId))!.IdTable=table.IdTable;
            var category=new tblMenuCategory{Title="Fixture",IsActive=true};db.Add(new tblMenuItem{Title="Fixture",Category=category,Price=100000,PriceCost=20000,IsActive=true});await db.SaveChangesAsync();
            await Service(db).ConfirmAsync(admin,id,LedgerMethod.Cash,200000,Guid.NewGuid(),true,null);
        }
        await using(var db=new LedgerFixture(options))
        {
            Check(await Controller(db).FinishBooking(bookingId) is ConflictObjectResult,"FinishBooking blocks partial ledger");
            Check(await Controller(db).CreateAdditionalOrder(new(){BookingId=bookingId,MenuItemId=await db.tblMenuItem.Select(m=>m.IdMenuItem).FirstAsync(),Quantity=1}) is ConflictObjectResult,"AdditionalOrder blocks partial ledger");
            Check(await Controller(db).SettleOrder(new(){BookingId=bookingId,OrderId=id,PaymentMethod="Tiền mặt",AmountGiven=500000}) is ConflictObjectResult,"legacy SettleOrder blocked for ledger");
        }
        await using(var db=new LedgerFixture(options))
        {
            await Reject(async()=>{await using var edit=await OrderItemEditGuard.OpenAsync(db,Settlement(db),bookingId,id);},"partial item edit blocked");
            var order=await db.tblOrder.FindAsync(id);
            await using var tx=await PaymentTransaction.BeginAsync(db);
            await Reject(()=>Settlement(db).MarkOrderPaidAsync(order!,"Tiền mặt"),"legacy direct settlement blocked");
        }
        await using(var db=new LedgerFixture(options))await Reject(()=>new MembershipService(db).AwardPointsAsync((db.tblCustomer.Single(c=>c.IdCustomer==1)),id,200000),"direct partial award blocked");
        await using(var db=new LedgerFixture(options))await Service(db).ConfirmAsync(admin,id,LedgerMethod.BankTransfer,300000,Guid.NewGuid(),true,"verified receipt");
        await using(var db=new LedgerFixture(options))
        {
            Check(Success(await Controller(db).CreateAdditionalOrder(new(){BookingId=bookingId,MenuItemId=await db.tblMenuItem.Select(m=>m.IdMenuItem).FirstAsync(),Quantity=1})),"AdditionalOrder remains available after verified ledger Paid");
        }
        int additional;
        await using(var db=new LedgerFixture(options))additional=await db.tblOrder.Where(o=>o.IdBooking==bookingId&&o.IdOrder!=id).Select(o=>o.IdOrder).SingleAsync();
        await using(var db=new LedgerFixture(options))Check(await Controller(db).FinishBooking(bookingId) is ConflictObjectResult,"additional unpaid order still prevents FinishBooking");
        await using(var db=new LedgerFixture(options))await Service(db).ConfirmAsync(admin,additional,LedgerMethod.Cash,100000,Guid.NewGuid(),true,null);
        await using(var db=new LedgerFixture(options))Check(Success(await Controller(db).FinishBooking(bookingId)),"FinishBooking succeeds when all ledger Orders fully Paid");
        await using(var db=new LedgerFixture(options))Check(!(await db.tblBooking.FindAsync(bookingId))!.isActive&&(await db.tblBooking.FindAsync(bookingId))!.IdStatus==4,"fresh SQL confirms Booking Finished");

        // A false legacy Paid header must not rescue an incomplete ledger.
        var contradiction=await seed();
        await using(var db=new LedgerFixture(options)){var order=await db.tblOrder.FindAsync(contradiction);order!.PaymentTime=DateTime.Now;order.PaymentMethod="Tiền mặt";order.TotalCost=500000;await db.SaveChangesAsync();}
        await using(var db=new LedgerFixture(options)){db.Add(new OrderPayment{IdOrder=contradiction,Amount=100000,GoodsSnapshot=500000,PayableSnapshot=500000,
            RequestIdempotencyKey=Guid.NewGuid(),ActorId=11,CreatedAtUtc=clock.Now.UtcDateTime,Status=LedgerStatus.Pending});await db.SaveChangesAsync();}
        await using(var db=new LedgerFixture(options))
        {
            Check((await Service(db).ReadAsync(admin,contradiction))!.Readiness==OrderReadiness.Unknown,"header Paid cannot override incomplete ledger");
            Check(!await new RestaurantStatisticsService(db).Paid(db.tblBranch).AnyAsync(o=>o.Id==contradiction),"contradictory ledger excluded from revenue");
        }
        var pointGuard=await seed();
        await using(var db=new LedgerFixture(options)){var o=await db.tblOrder.FindAsync(pointGuard);o!.PointsRedeemed=1;o.RedeemAmount=1000;await db.SaveChangesAsync();}
        await using(var db=new LedgerFixture(options))await Reject(()=>Service(db).ConfirmAsync(admin,pointGuard,LedgerMethod.Cash,499000,Guid.NewGuid(),true,null),"manual ledger does not introduce online points redemption policy");
        var zero=await seed();
        await using(var db=new LedgerFixture(options)){var o=await db.tblOrder.FindAsync(zero);var line=await db.tblOrder_detail.SingleAsync(d=>d.IdOrder==zero);o!.TotalAmount=0;o.OriginalAmount=0;line.Amount=0;line.PriceSale=0;line.OriginalPrice=0;await db.SaveChangesAsync();}
        await using(var db=new LedgerFixture(options))await Reject(()=>Service(db).ConfirmAsync(admin,zero,LedgerMethod.Cash,0,Guid.NewGuid(),true,null),"zero payable never produces fake receipt");
        return count;
    }
    private sealed class NoNotifications:IBookingNotificationService
    {
        public Task SendTableAssignmentEmailAsync(tblBooking b,tblTable t,CancellationToken ct=default)=>throw new Exception("Email forbidden");
        public Task SendBookingCancelledEmailAsync(tblBooking b,string? reason,CancellationToken ct=default)=>throw new Exception("Email forbidden");
    }
    private sealed class FixtureUrl:IUrlHelper
    {
        public ActionContext ActionContext{get;}=new();
        public string? Action(Microsoft.AspNetCore.Mvc.Routing.UrlActionContext c)=>"/fixture";
        public string? Content(string? c)=>c;
        public bool IsLocalUrl(string? u)=>true;
        public string? Link(string? name,object? values)=>"/fixture";
        public string? RouteUrl(Microsoft.AspNetCore.Mvc.Routing.UrlRouteContext c)=>"/fixture";
    }
}
