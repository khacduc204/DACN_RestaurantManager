using System.Security.Claims;
using KD_Restaurant.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using KD_Restaurant.Options;

internal static class BookingDomainChecks
{
    public static async Task RunAsync()
    {
        var checks=0;
        void Check(bool value,string label) { if(!value) throw new Exception("Booking domain: "+label); checks++; }
        void Reject(Action action,string label) { try { action(); } catch(OrderValueException) { checks++; return; } throw new Exception("Expected booking rejection: "+label); }
        var now = new DateTime(2026,11,28,12,0,0);
        Check(BookingSchedule.VietnamTime(new DateTime(2026,11,27,17,0,0,DateTimeKind.Utc)) == new DateTime(2026,11,28,0,0,0), "UTC midnight crosses day exactly once");
        Check(BookingSchedule.VietnamTime(new DateTime(2026,11,28,0,0,0,DateTimeKind.Utc)).Kind == DateTimeKind.Unspecified,"display clock is not mislabelled UTC for a second conversion");
        var slots=BookingTimeSlotProvider.GetDefaultSlots();
        Check(slots.Count==29 && slots.Distinct().Count()==29,"29 unique times");
        for(int i=0;i<slots.Count;i++)
        {
            Check(slots[i]==new TimeOnly(9,0).AddMinutes(i*30).ToString("HH:mm"),"exact half-hour option "+i);
            Check(BookingSchedule.RequireFuture(now.AddDays(1),slots[i],now)==slots[i],"round-trip exact time "+slots[i]);
        }
        foreach(var value in new[]{"08:30","23:30","18:15","24:00","9:00","18:00 - 20:00","", "12:60", "09:01"})
            Reject(()=>BookingSchedule.RequireFuture(now.AddDays(1),value,now),"invalid/legacy value is not silently normalized");
        Reject(()=>BookingSchedule.RequireFuture(now,"11:30",now),"past today");
        Reject(()=>BookingSchedule.RequireFuture(now.AddDays(-1),"23:00",now),"yesterday");
        Check(BookingSchedule.RequireFuture(now,"12:00",now)=="12:00","exact current minute boundary");
        Check(BookingSchedule.Appointment(now,"Tối 17:00 - 19:00")==now.Date.AddHours(17),"legacy range start read without rewrite");
        Check(BookingSchedule.Appointment(now,"unknown")==null,"unknown legacy clock not invented");
        Check(BookingSchedule.Overlaps("18:30","Tối 17:00 - 19:00"),"new point conflicts with legacy interval");
        Check(!BookingSchedule.Overlaps("19:00","Tối 17:00 - 19:00"),"legacy end-exclusive boundary");
        Check(BookingSchedule.Overlaps("18:00","18:30"),"approved 120-minute stays overlap");
        Check(!BookingSchedule.Overlaps("12:00","14:00"),"adjacent 120-minute stays have no cleaning buffer");
        Check(BookingSchedule.Overlaps("unknown","18:30"),"unknown occupancy needs review");
        var rows = new List<tblBooking>();
        void Booking(int id,DateTime date,string slot,int status,bool active,int? table=null) => rows.Add(new() {IdBooking=id,IdCustomer=1,IdBranch=1,BookingDate=date,TimeSlot=slot,IdStatus=status,isActive=active,IdTable=table});
        Booking(1,now.AddDays(-1),"18:30",1,true); Booking(2,now.AddDays(-1),"18:30",1,true,1);
        Booking(3,now.AddDays(-1),"18:30",2,true); Booking(4,now.AddDays(-1),"18:30",4,false); Booking(5,now.AddDays(-1),"18:30",3,false);
        Booking(6,now,"18:30",1,true); Booking(7,now,"09:00",1,true); Booking(8,now,"Tối 09:00 - 11:00",1,true);
        Booking(9,now.AddDays(1),"09:00",1,true); Booking(10,now,"12:00",1,true);
        var overdue=BookingOperations.Filter(rows.AsQueryable(),"overdue",now).Select(b=>b.IdBooking).ToHashSet();
        Check(overdue.SetEquals(new[]{1,2,7,8}),"yesterday/today/legacy overdue only, never Serving/Finished/Cancelled");
        Check(BookingOperations.Filter(rows.AsQueryable(),"upcoming",now).Select(b=>b.IdBooking).ToHashSet().SetEquals(new[]{6,9,10}),"future and current appointment");
        Check(BookingOperations.Filter(rows.AsQueryable(),"serving",now).Single().IdBooking==3,"serving across day");
        Check(BookingOperations.Filter(rows.AsQueryable(),"finished",now).Single().IdBooking==4,"finished remains historical");
        Check(BookingOperations.Filter(rows.AsQueryable(),"cancelled",now).Single().IdBooking==5,"cancelled remains historical");
        Check(BookingOperations.Filter(rows.AsQueryable(),"today",now).Count()==4,"half-open today");
        Check(BookingOperations.Filter(rows.AsQueryable(),"overdue",now.Date).Select(b=>b.IdBooking).ToHashSet().SetEquals(new[]{1,2}),"midnight classification");
        Check(BookingOperations.Prioritize(rows.AsQueryable(),now).Take(4).All(b=>overdue.Contains(b.IdBooking)),"overdue sorts before waiting/serving");
        Check(rows.Single(b=>b.IdBooking==1).IdStatus==1 && rows.Single(b=>b.IdBooking==3).isActive,"classification never mutates state");
        using(var translation=new KDContext(new DbContextOptionsBuilder<KDContext>().UseSqlServer("Server=never-connect.invalid;Database=NoConnection;Integrated Security=True").Options))
        {
            foreach(var filter in BookingOperations.Filters.Keys) Check(BookingOperations.Filter(translation.tblBooking,filter,now).ToQueryString().Contains("SELECT"),"SQL translation "+filter);
            Check(BookingOperations.Prioritize(translation.tblBooking,now).Skip(20).Take(20).ToQueryString().Contains("OFFSET"),"server pagination translation");
        }
        var options=new DbContextOptionsBuilder<KDContext>().UseInMemoryDatabase("BookingDomain-"+Guid.NewGuid()).ReplaceService<IDbContextTransactionManager,MemoryTransactions>().Options;
        await using var db=new MemoryDb(options);
        db.AddRange(new tblRole {IdRole=1,RoleName="Customer"},new tblUser {IdUser=1,IdRole=1,UserName="fixture-one",Password="fixture",IsActive=true},
            new tblUser {IdUser=2,IdRole=1,UserName="fixture-two",Password="fixture",IsActive=true},new tblCustomer {IdCustomer=1,IdUser=1,IsActive=true},new tblCustomer {IdCustomer=2,IdUser=2,IsActive=true},
            new tblBranch {IdBranch=1,BranchName="Fixture",IsActive=true});
        foreach(var row in rows) db.Add(row); db.Add(new tblBooking {IdBooking=20,IdCustomer=2,IdBranch=1,BookingDate=now,TimeSlot="18:30",IdStatus=1,isActive=true});
        await db.SaveChangesAsync();
        ClaimsPrincipal Principal(int id)=>new(new ClaimsIdentity(new[]{new Claim(ClaimTypes.NameIdentifier,id.ToString())},"fixture"));
        Check(await BookingAccess.Own(db,Principal(1)).CountAsync()==10,"own bookings, including zero Order");
        Check(!await BookingAccess.Own(db,Principal(1)).AnyAsync(b=>b.IdBooking==20),"other customer ID blocked");
        var settlement=new MomoSettlementService(db,new LocalGateway(),new MembershipService(db));
        using var services=new ServiceCollection().AddSingleton(new BookingSelfCancellationService(db,settlement,Options.Create(new BookingWorkflowOptions()))).BuildServiceProvider();
        var http=new DefaultHttpContext {User=Principal(1),RequestServices=services};
        var controller=new ReservationsController(db,settlement) {ControllerContext=new ControllerContext {HttpContext=http},
            TempData=new Microsoft.AspNetCore.Mvc.ViewFeatures.TempDataDictionary(http,new FixtureTempData()),
            ViewData=new Microsoft.AspNetCore.Mvc.ViewFeatures.ViewDataDictionary(new Microsoft.AspNetCore.Mvc.ModelBinding.EmptyModelMetadataProvider(),new Microsoft.AspNetCore.Mvc.ModelBinding.ModelStateDictionary())};
        Check(await controller.Details(20) is NotFoundResult,"direct foreign Booking URL denied");
        Check(await controller.Details(1,99) is NotFoundResult,"foreign Order request denied");
        var details=(CustomerBookingReadViewModel)((ViewResult)await controller.Details(1)).Model!;
        Check(details.OrderCount==0 && details.Orders.Count==0,"zero Order is a valid history entry");
        var history=(CustomerBookingHistoryViewModel)((ViewResult)await controller.Index()).Model!;
        Check(history.Bookings.Count==10 && history.TotalPages==1,"history paginates on server");
        var inactive=await db.tblUser.FindAsync(1);inactive!.IsActive=false;await db.SaveChangesAsync();
        Check(await controller.Details(1) is NotFoundResult,"revoked user denied even with old principal");
        Check(await db.tblOrder.CountAsync()==0 && await db.tblOrder_detail.CountAsync()==0 && await db.tblMomoPayment.CountAsync()==0,"all read operations leave zero Order/Payment");
        db.Add(new tblOrder {IdOrder=200,IdBooking=3,IdCustomer=1,OrderDate=now,Status=1,TotalAmount=100000,OriginalAmount=100000,
            PaymentMethod="Tiền mặt",PaymentTime=now,TotalCost=100000});
        db.Add(new tblOrder_detail {Id=200,IdOrder=200,IdMenuItem=1,Quantity=1,PriceSale=100000,OriginalPrice=100000,Amount=100000});
        await db.SaveChangesAsync();db.ChangeTracker.Clear();
        var headerOnly=await db.tblOrder.AsNoTracking().SingleAsync(o=>o.IdOrder==200);
        var display=await OrderMoneyDisplay.BuildAsync(db,settlement,headerOnly);
        Check(display.IsPaid && display.RecordedAmount==100000,"verified cash receipt works with header-only caller");
        Check(headerOnly.tblOrder_detail.Count==0,"read projection does not mutate caller navigation");
        var invalidCash=await db.tblOrder.FindAsync(200);invalidCash!.TotalCost=99999;await db.SaveChangesAsync();
        var unsafeDisplay=await OrderMoneyDisplay.BuildAsync(db,settlement,await db.tblOrder.AsNoTracking().SingleAsync(o=>o.IdOrder==200));
        Check(!unsafeDisplay.IsPaid && unsafeDisplay.RecordedAmount==null && unsafeDisplay.ConsistencyError!=null,"PaymentTime alone never manufactures verified cash receipt");
        Console.WriteLine($"PASS: {checks} Booking time/lifecycle/query/ownership assertions; InMemory plus SQL translation, no production access.");
    }
    private sealed class FixtureTempData:Microsoft.AspNetCore.Mvc.ViewFeatures.ITempDataProvider
    {
        public IDictionary<string,object> LoadTempData(HttpContext context)=>new Dictionary<string,object>();
        public void SaveTempData(HttpContext context,IDictionary<string,object> values){}
    }
}
