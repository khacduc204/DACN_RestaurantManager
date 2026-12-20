using System.Security.Claims;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

internal static class StaffEditChecks
{
    public static async Task RunAsync(DbContextOptions<KDContext> options, IServiceProvider services,
        Func<Task<int>> seed, int paid, int points, int promo, int cancelled, int occupied)
    {
        int count = 0;
        void Check(bool ok, string test)
        {
            if (!ok) throw new Exception("FAIL: " + test);
            Console.WriteLine("PASS: " + test);
            count++;
        }
        BookingsController Controller(Fixture db, int actor)
        {
            var role = actor switch { 11 => "Admin", 30 => "Manager", 31 => "Staff", _ => "Customer" };
            var http = new DefaultHttpContext { RequestServices = services, User = new ClaimsPrincipal(new ClaimsIdentity(
                [new(ClaimTypes.NameIdentifier, actor.ToString()), new(ClaimTypes.Role, role)], "fixture")) };
            var context = new ControllerContext { HttpContext=http, RouteData=new Microsoft.AspNetCore.Routing.RouteData() };
            return new BookingsController(db, NullLogger<BookingsController>.Instance, new NoNotifications(),
                new MomoSettlementService(db,new NoNetworkMomo(),new NoPoints())) {
                ControllerContext=context, Url=new Microsoft.AspNetCore.Mvc.Routing.UrlHelper(context),
                TempData=new TempDataDictionary(http, new EditTestTempData()) };
        }
        async Task<IActionResult> Open(int id, int actor=11)
        {
            await using var db=new Fixture(options);
            return await Controller(db,actor).Edit(id);
        }
        async Task<CustomerBookingEditInput> Form(int id, int actor=11) =>
            (CustomerBookingEditInput)((ViewResult)await Open(id,actor)).Model!;
        async Task<string?> Save(int id, CustomerBookingEditInput input, int actor=11)
        {
            await using var db=new Fixture(options);
            var c=Controller(db,actor);
            var response=await c.Edit(id,input);
            return response switch {
                ForbidResult => "403", NotFoundResult => "404", ViewResult v => v.ViewData["EditError"] as string,
                _ => c.TempData[$"StaffEdit:{id}"] as string };
        }
        await using var setup = new Fixture(options);
        setup.Add(new tblBranch {IdBranch=2,BranchName="Other",IsActive=true});
        foreach (var (role,actor,name) in new[] { (2,30,"Manager"), (3,31,"Staff") })
        {
            setup.AddRange(new tblRole {IdRole=role,RoleName=name},
                new tblUser {IdUser=actor,IdRole=role,UserName="fixture"+actor,Password="fixture-only",IsActive=true},
                new tblUserBranch {IdUser=actor,IdBranch=1,IsActive=true,AssignedAtUtc=DateTime.UtcNow},
                new tblRolePermission {IdRole=role,PermissionKey=PermissionKeys.BookingManagement,IsAllowed=true},
                new tblRolePermission {IdRole=role,PermissionKey=PermissionKeys.BookingManagement+".edit",IsAllowed=true});
        }
        await setup.SaveChangesAsync();
        var booking=await seed();
        var other=await seed();
        await setup.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.tblBooking SET IdBranch=2 WHERE IdBooking={other}");
        var day = BookingSchedule.VietnamNow.Date.AddDays(6);
        var edit=await Form(booking);
        edit.Date=day.ToString("yyyy-MM-dd"); edit.Slot="12:00"; edit.Guests=3; edit.Note="Đổi giờ";
        Check(await Save(booking,edit)=="Reservation.EditSaved","admin reschedules unassigned");
        Check(await Save(booking,edit,20)=="403","customer cannot call staff action");
        foreach(var actor in new[]{30,31})
        {
            var change=await Form(booking,actor);
            change.Note="Updated "+actor;
            Check(await Save(booking,change,actor)=="Reservation.EditSaved","branch edit "+actor);
            Check(await Open(other,actor) is NotFoundResult && await Save(other,change,actor)=="404","cross branch "+actor);
        }
        var stale=await Form(booking,31);
        await setup.Database.ExecuteSqlRawAsync("UPDATE dbo.tblRolePermission SET IsAllowed=0 WHERE IdRole=3 AND PermissionKey='booking.manage.edit'");
        Check(await Save(booking,stale,31)=="403","permission revoked after GET");
        await using(var admin=new Fixture(options))
        {
            var b=await admin.tblBooking.SingleAsync(x=>x.IdBooking==booking);
            var table=await admin.tblTables.Include(t=>t.Area).SingleAsync(t=>t.IdTable==1);
            await using var tx=await PaymentTransaction.BeginAsync(admin);
            b.IdTable=1;
            await new BookingWorkflowJournal(admin).ConfirmAsync(b,table,11,false);
            await admin.SaveChangesAsync();
            await tx.CommitAsync();
        }
        Check(await Save(booking,stale)=="Reservation.EditStale","assignment invalidates form");
        var assigned=await Form(booking);
        assigned.Guests=5;
        Check(await Save(booking,assigned)=="StaffEdit.Table","table capacity");
        assigned.Guests=4;
        var existing=await setup.tblBooking.AsNoTracking().SingleAsync(x=>x.IdBooking==occupied);
        assigned.Date=existing.BookingDate.ToString("yyyy-MM-dd"); assigned.Slot=existing.TimeSlot;
        Check(await Save(booking,assigned)=="StaffEdit.Table","assigned conflict");
        assigned.Date=day.ToString("yyyy-MM-dd"); assigned.Slot="12:30";
        Check(await Save(booking,assigned)=="StaffEdit.SavedEmail","assigned ignores self and warns about email");
        var row=await setup.tblBooking.AsNoTracking().SingleAsync(x=>x.IdBooking==booking);
        Check(row.IdTable==1 && row.IdBranch==1 && row.NumberGuests==4 && row.TimeSlot=="12:30" && row.IdStatus==1 &&
            await setup.BookingEmailOutbox.CountAsync(x=>x.BookingId==booking)==1,"preserve assignment and outbox");
        await setup.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.tblBooking SET IdStatus=2,ServiceStartedAtUtc=SYSUTCDATETIME(),BookingDate={BookingSchedule.VietnamNow.Date} WHERE IdBooking={booking}");
        var serving=await Form(booking);
        Check(await Save(booking,serving)=="StaffEdit.Fixed","serving rejects posted schedule");
        serving.Date=null;serving.Slot=null;serving.Guests=2;serving.Note="Đang phục vụ";
        Check(await Save(booking,serving)=="StaffEdit.SavedEmail","serving guest count and note");
        foreach(var denied in new[]{paid,points,promo,cancelled})
            Check(await Save(denied,edit)=="StaffEdit.Locked","financial/cancellation lock "+denied);
        await setup.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.tblBooking SET IdStatus=4,isActive=0,ServiceEndedAtUtc=SYSUTCDATETIME() WHERE IdBooking={booking}");
        Check(await Save(booking,serving)=="StaffEdit.Locked","completed");
        var noShow=await seed();
        var absent=await setup.tblBooking.SingleAsync(x=>x.IdBooking==noShow);
        absent.IdStatus=3;
        absent.isActive=false;
        setup.BookingCancellations.Add(new BookingCancellation { BookingId=noShow, CancelledByUserId=11,
            CancelledAtUtc=DateTime.UtcNow, Reason=BookingCancellationPolicy.NoShowPrefix+"fixture" });
        await setup.SaveChangesAsync();
        Check(await Save(noShow,edit)=="StaffEdit.Locked","no-show");
        var pending=await setup.tblMomoPayment.Where(x=>x.State==MomoPaymentState.Pending).Select(x=>x.IdOrder).FirstAsync();
        var pendingBooking=await setup.tblOrder.Where(o=>o.IdOrder==pending).Select(o=>o.IdBooking).SingleAsync();
        Check(await Save(pendingBooking!.Value,edit)=="StaffEdit.Locked","pending transaction");
        var race=await seed();
        var raceEdit=await Form(race);
        raceEdit.Date=day.AddDays(1).ToString("yyyy-MM-dd");
        raceEdit.Guests=4;
        var results=await Task.WhenAll(Save(race,raceEdit),Save(race,raceEdit,30));
        Check(results.Count(x=>x=="Reservation.EditSaved")==1 && results.Contains("Reservation.EditStale"),"concurrent admin/manager "+string.Join(", ",results));
        Console.WriteLine($"Staff edit PASS {count}");
    }
}
