using System.Security.Claims;
using System.Text.Json;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Services;
using KD_Restaurant.Services.Models;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

// This executable never reads the production connection string or starts the main application.
if(args.SequenceEqual(new[]{"--table-policy"})){TableTimePolicyChecks.Run();return;}
if(args.SequenceEqual(new[]{"--table-expiry-sql"})){await TableExpirySqlChecks.RunAsync();return;}
if(args.SequenceEqual(new[]{"--smtp-test-once"})){await SmtpProductionCheck.RunAsync();return;}
if(args.SequenceEqual(new[]{"--recipient-routing"})){await RecipientChecks.RunAsync();return;}
if(args.SequenceEqual(new[]{"--model-only"}))
{
    await using var db=new Fixture(new DbContextOptionsBuilder<KDContext>().UseSqlServer("Server=(localdb)\\MSSQLLocalDB;Database=NeverOpen_ModelCheck;Integrated Security=True").Options);
    var types=new[]{typeof(tblBookingConfirmation),typeof(tblBookingRefundRequest),typeof(tblBookingEmailOutbox)};
    var indexes=types.SelectMany(t=>db.Model.FindEntityType(t)!.GetIndexes()).ToArray();
    Console.WriteLine("Model indexes: "+string.Join(", ",indexes.Select(i=>i.GetDatabaseName())));
    if(indexes.Length!=5)throw new Exception("Unexpected convention indexes");
    Console.WriteLine("PASS: model-only mappings/index count; no database connection.");return;
}
var database=(args.SequenceEqual(new[]{"--ledger-regression"})?"KD_LedgerPhase1_Test_":"KD_BookingWorkflow_Test_")+Guid.NewGuid().ToString("N");
var target=new SqlConnectionStringBuilder{DataSource=@"(localdb)\MSSQLLocalDB",InitialCatalog="master",IntegratedSecurity=true,TrustServerCertificate=true,Pooling=false};
await using(var master=new SqlConnection(target.ConnectionString)){await master.OpenAsync();await using var command=master.CreateCommand();command.CommandText=$"CREATE DATABASE [{database}]";await command.ExecuteNonQueryAsync();}
target.InitialCatalog=database;
Console.WriteLine("Isolated SQL fixture: "+database);
var options=new DbContextOptionsBuilder<KDContext>().UseSqlServer(target.ConnectionString).Options;
var policy=Microsoft.Extensions.Options.Options.Create(new BookingWorkflowOptions{SelfCancelEnabled=true,LegacyBookingHighWatermark=1000,MaxEmailAttempts=3,EmailTimeoutSeconds=5});
var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{["Security:SuperAdminUserIds:0"]="11"}).Build();
var provider=new ServiceCollection().AddSingleton<IConfiguration>(config).BuildServiceProvider();
var checks=0;void Check(bool ok,string label){if(!ok)throw new Exception("FAIL: "+label);checks++;Console.WriteLine("PASS: "+label);}
ClaimsPrincipal Caller(int id=20,string role="Customer")=>new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,id.ToString()),new(ClaimTypes.Role,role)],"isolated-sql-fixture"));
MomoSettlementService Settlement(KDContext db)=>new(db,new NoNetworkMomo(),new NoPoints());
BookingSelfCancellationService Cancellation(KDContext db)=>new(db,Settlement(db),policy);
BookingsController Controller(KDContext db)=>new(db,NullLogger<BookingsController>.Instance,new NoNotifications(),Settlement(db))
 {ControllerContext=new(){HttpContext=new DefaultHttpContext{User=Caller(11,"Admin"),RequestServices=provider}}};
bool Assigned(IActionResult result){var ok=result is JsonResult j&&JsonSerializer.SerializeToElement(j.Value).TryGetProperty("success",out var s)&&s.GetBoolean();if(!ok)Console.WriteLine("Assignment denied: "+JsonSerializer.Serialize(result));return ok;}
async Task<int> Seed(bool withOrder=false,MomoPaymentState? state=null,int? forceId=null)
{
    await using var db=new Fixture(options);
    var b=new tblBooking{IdCustomer=1,IdBranch=1,IdStatus=1,isActive=true,BookingDate=BookingSchedule.VietnamNow.Date.AddDays(1),TimeSlot="18:30",NumberGuests=2,Email="capture@example.invalid",Note="<script>fixture</script>"};
    if(forceId.HasValue)b.IdBooking=forceId.Value;
    db.Add(b);await db.SaveChangesAsync();
    if(withOrder)
    {
        var o=new tblOrder{IdBooking=b.IdBooking,IdCustomer=1,OrderDate=b.BookingDate,Status=1,IsPristineDraft=false,TotalAmount=100000,OriginalAmount=100000,
            RedeemAmount=0,PointsRedeemed=0,PointsEarned=0,PaymentMethod=state.HasValue?"Ví MoMo":"Chưa xác định"};
        o.tblOrder_detail.Add(new(){Quantity=1,PriceSale=100000,OriginalPrice=100000,Amount=100000});db.Add(o);await db.SaveChangesAsync();
        if(state.HasValue){var p=new tblMomoPayment{IdOrder=o.IdOrder,Amount=100000,OrderTotal=100000,PaymentMethod=o.PaymentMethod,State=state.Value,
            PartnerCode="fixture",RequestId="r"+o.IdOrder,MomoOrderId="m"+o.IdOrder,OrderInfo="fixture",ExtraData=""};
            if(state==MomoPaymentState.Succeeded){p.TransId=1000000+o.IdOrder;p.ResultCode=0;p.CompletedAt=DateTime.UtcNow;o.PaymentTime=b.BookingDate.AddHours(12);}
            if(state==MomoPaymentState.Failed){p.ResultCode=1006;p.CompletedAt=DateTime.UtcNow;}
            if(state==MomoPaymentState.NeedsReview){p.TransId=1000000+o.IdOrder;p.ResultCode=0;p.CompletedAt=DateTime.UtcNow;p.Amount=999;}
            db.Add(p);await db.SaveChangesAsync();}
    }
    return b.IdBooking;
}
async Task<bool> Cancel(int id,ClaimsPrincipal? caller=null)
{await using var db=new Fixture(options);try{await Cancellation(db).CancelAsync(caller??Caller(),id);return true;}catch(Exception e)when(e is InvalidOperationException or UnauthorizedAccessException or DbUpdateException or SqlException){Console.WriteLine("Expected/actual cancellation denial: "+e.Message+(e.InnerException==null?"":" / "+e.InnerException.Message));return false;}}
await using(var db=new Fixture(options))
{
    foreach(var batch in System.Text.RegularExpressions.Regex.Split(db.Database.GenerateCreateScript(),@"(?im)^\s*GO\s*$"))if(!string.IsNullOrWhiteSpace(batch))await db.Database.ExecuteSqlRawAsync(batch);
    db.AddRange(new tblRole{IdRole=1,RoleName="Admin"},new tblRole{IdRole=4,RoleName="Customer"},
      new tblUser{IdUser=11,IdRole=1,UserName="fixture-admin",Password="fixture-only",IsActive=true},new tblUser{IdUser=20,IdRole=4,UserName="fixture-customer",Password="fixture-only",IsActive=true},
      new tblUser{IdUser=21,IdRole=4,UserName="fixture-other",Password="fixture-only",IsActive=true},
      new tblCustomer{IdCustomer=1,IdUser=20,IsActive=true,FullName="<b>Customer</b>"},new tblBranch{IdBranch=1,BranchName="Fixture",IsActive=true},
      new tblBooking_status{IdStatus=1,StatusName="Chưa nhận bàn",isActive=true},new tblBooking_status{IdStatus=2,StatusName="Đã nhận bàn",isActive=true},
      new tblBooking_status{IdStatus=3,StatusName="Đã hủy",isActive=true},new tblBooking_status{IdStatus=4,StatusName="Hoàn thành",isActive=true},
      new tblTable_status{IdStatus=1,StatusName="Bàn trống",isActive=true},new tblTable_status{IdStatus=2,StatusName="Đã đặt trước",isActive=true},new tblTable_status{IdStatus=3,StatusName="Đang phục vụ",isActive=true},
      new tblArea{IdArea=1,IdBranch=1,AreaName="Fixture",isActive=true},new tblTable{IdTable=1,IdArea=1,IdStatus=1,TableName="T-test",isActive=true});
    await db.SaveChangesAsync();await db.Database.ExecuteSqlRawAsync("DBCC CHECKIDENT ('dbo.tblBooking', RESEED, 1001)");
}
if (args.SequenceEqual(new[] { "--customer-edit" }) || args.SequenceEqual(new[] { "--staff-edit" }))
{
    ReservationsController EditController(Fixture db, int user = 20)
    {
        var http = new DefaultHttpContext { User = Caller(user), RequestServices = provider };
        var context = new ControllerContext { HttpContext = http, RouteData = new Microsoft.AspNetCore.Routing.RouteData() };
        return new ReservationsController(db, Settlement(db)) {
            ControllerContext = context, Url = new Microsoft.AspNetCore.Mvc.Routing.UrlHelper(context),
            TempData = new Microsoft.AspNetCore.Mvc.ViewFeatures.TempDataDictionary(http, new EditTestTempData())
        };
    }
    var id = await Seed();
    var future = BookingSchedule.VietnamNow.Date.AddDays(3);
    await using var first = new Fixture(options);
    var model = (CustomerBookingEditInput)((ViewResult)await EditController(first).Edit(id)).Model!;
    Check(model.Guests == 2 && model.Slot == "18:30", "prefilled");
    model.Date = future.ToString("yyyy-MM-dd"); model.Guests = 4; model.Note = "Cần phòng riêng";
    async Task<string?> Submit(int key, CustomerBookingEditInput input, int user = 20)
    {
        await using var ctx = new Fixture(options);
        var c = EditController(ctx, user);
        var result = await c.Edit(key, input);
        return result is NotFoundResult ? "404" : result is ViewResult v ? v.ViewData["EditError"] as string : c.TempData[$"ReservationEdit:{key}"] as string;
    }
    model.Slot = "08:30";
    Check(await Submit(id, model) == "Reservation.EditTime", "outside hours");
    model.Slot = "11:30";
    model.Date = BookingSchedule.VietnamNow.Date.AddDays(-1).ToString("yyyy-MM-dd");
    Check(await Submit(id, model) == "Reservation.EditTime", "past appointment");
    model.Date = future.ToString("yyyy-MM-dd");
    var testTable = await first.tblTables.SingleAsync(t => t.IdTable == 1);
    testTable.Type = new tblTable_type { TypeName = "Fixture four seats", MaxSeats = 4, isActive = true };
    await first.SaveChangesAsync();
    model.Guests = 5;
    Check(await Submit(id, model) == "Reservation.EditUnavailable", "insufficient seating capacity");
    model.Guests = 4;
    Check(await Submit(id, model, 21) == "404", "owner");
    var edits = await Task.WhenAll(Submit(id, model), Submit(id, model));
    Check(edits.Count(x=>x=="Reservation.EditSaved")==1 && edits.Contains("Reservation.EditStale"), "concurrent edit");
    var stored = await first.tblBooking.AsNoTracking().SingleAsync(b=>b.IdBooking==id);
    Check(stored.BookingDate==future && stored.NumberGuests==4 && stored.TimeSlot=="11:30" && stored.Note==model.Note && stored.IdBranch==1 && stored.IdStatus==1, "same booking and Unicode");
    var assignedId = await Seed();
    var assignedInput = (CustomerBookingEditInput)((ViewResult)await EditController(first).Edit(assignedId)).Model!;
    assignedInput.Guests = 5;
    await using (var admin = new Fixture(options))
    {
        await using var tx = await PaymentTransaction.BeginAsync(admin);
        await admin.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.tblBooking SET IdTable=1 WHERE IdBooking={assignedId}");
        var attempt = Submit(assignedId, assignedInput);
        await tx.CommitAsync();
        Check(await attempt=="Reservation.EditLocked","assignment wins");
    }
    model.Date = BookingSchedule.VietnamNow.Date.AddDays(1).ToString("yyyy-MM-dd"); model.Slot="18:30";
    var busy = await Seed();
    model.Version = ((CustomerBookingEditInput)((ViewResult)await EditController(first).Edit(busy)).Model!).Version;
    Check(await Submit(busy,model)=="Reservation.EditUnavailable","occupied table");
    var paidId=await Seed(true);
    await first.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.tblOrder SET PaymentMethod=N'Thanh toán tại nhà hàng' WHERE IdBooking={paidId}");
    var paidInput=(CustomerBookingEditInput)((ViewResult)await EditController(first).Edit(paidId)).Model!;
    await using (var cashier=new Fixture(options))
    {
        await using var tx=await PaymentTransaction.BeginAsync(cashier);
        await cashier.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.tblOrder SET PaymentTime=GETDATE() WHERE IdBooking={paidId}");
        var attempt=Submit(paidId,paidInput);
        await tx.CommitAsync();
        Check(await attempt=="Reservation.EditLocked","payment wins");
    }
    var pointsId=await Seed(true);
    await first.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.tblOrder SET PaymentMethod=N'Thanh toán tại nhà hàng',PointsRedeemed=1 WHERE IdBooking={pointsId}");
    Check(await Submit(pointsId,model)=="Reservation.EditLocked","points");
    var promoId = await Seed(true);
    await first.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.tblOrder SET PaymentMethod=N'Thanh toán tại nhà hàng' WHERE IdBooking={promoId}");
    var promo = new tblPromotion { Code="EDIT", Name="Edit fixture", DiscountType=PromotionDiscountType.FixedAmount,
        FixedAmount=1000, StartAtUtc=DateTime.UtcNow.AddDays(-1), EndAtUtc=DateTime.UtcNow.AddDays(1), CreatedAtUtc=DateTime.UtcNow };
    first.Add(promo);
    await first.SaveChangesAsync();
    first.Add(new tblPromotionUsage { IdPromotion=promo.IdPromotion, IdCustomer=1,
        IdOrder=await first.tblOrder.Where(o=>o.IdBooking==promoId).Select(o=>o.IdOrder).SingleAsync(),
        CreatedAtUtc=DateTime.UtcNow, UpdatedAtUtc=DateTime.UtcNow });
    await first.SaveChangesAsync();
    Check(await Submit(promoId,model)=="Reservation.EditLocked","promotion");
    var expired = await Seed();
    await first.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.tblBooking SET BookingDate=DATEADD(day,-3,BookingDate) WHERE IdBooking={expired}");
    Check(await Submit(expired,model)=="Reservation.EditLocked","expired");
    Check(await Submit(await Seed(true,MomoPaymentState.Pending),model)=="Reservation.EditLocked","pending");
    Check(await Cancel(id) && await Submit(id,model)=="Reservation.EditLocked","cancel still works");
    Console.WriteLine($"Customer edit PASS {checks}");
    if (args.SequenceEqual(new[] { "--staff-edit" }))
        await StaffEditChecks.RunAsync(options, provider, () => Seed(), paidId, pointsId, promoId, id, assignedId);
    return;
}
var noPay=await Seed();Check(await Cancel(noPay),"owner cancels unassigned booking");Check(await Cancel(noPay),"repeated cancellation is idempotent");
var repeatRace=await Seed();var repeatOutcomes=await Task.WhenAll(Cancel(repeatRace),Cancel(repeatRace));await using(var db=new Fixture(options)){Check(repeatOutcomes.All(x=>x)&&await db.BookingCancellations.CountAsync(x=>x.BookingId==repeatRace)==1&&await db.BookingEmailOutbox.CountAsync(x=>x.BookingId==repeatRace)==1,"simultaneous customer requests share one cancellation audit/email");}
var deniedOwner=await Seed();Check(!await Cancel(deniedOwner,Caller(21)),"different owner denied");Check(!await Cancel(deniedOwner,new ClaimsPrincipal(new ClaimsIdentity())),"anonymous denied");
var legacy=await Seed();await using(var db=new Fixture(options)){var oldPolicy=Microsoft.Extensions.Options.Options.Create(new BookingWorkflowOptions{SelfCancelEnabled=true,LegacyBookingHighWatermark=legacy});var b=await db.tblBooking.Include(x=>x.Branch).SingleAsync(x=>x.IdBooking==legacy);Check(await new BookingSelfCancellationService(db,Settlement(db),oldPolicy).DenialAsync(b)!=null,"legacy below rollout boundary denied");}
foreach(var state in new[]{2,4,3}){var id=await Seed();await using(var db=new Fixture(options)){var b=await db.tblBooking.FindAsync(id);b!.IdStatus=state;b.isActive=state==2;await db.SaveChangesAsync();}Check(!await Cancel(id),"serving/finished/cancelled without matching self audit denied "+state);}
var tableOnly=await Seed();await using(var db=new Fixture(options)){(await db.tblBooking.FindAsync(tableOnly))!.IdTable=1;await db.SaveChangesAsync();}Check(!await Cancel(tableOnly),"IdTable with missing journal denied");
await using(var db=new Fixture(options)){var b=await db.tblBooking.FindAsync(tableOnly);b!.isActive=false;b.IdStatus=3;await db.SaveChangesAsync();}
var pending=await Seed(true,MomoPaymentState.Pending);Check(await Cancel(pending),"pure Pending cancellation allowed");
await using(var db=new Fixture(options))
{
 var o=await db.tblOrder.Include(x=>x.Booking).SingleAsync(x=>x.IdBooking==pending);var p=await db.tblMomoPayment.SingleAsync(p=>p.IdOrder==o.IdOrder);
 Check(o.HasVoidMarker&&!o.PaymentTime.HasValue&&p.State==MomoPaymentState.Pending&&!await db.BookingRefundRequests.AnyAsync(r=>r.BookingId==pending),"Pending preserved, no refund and unpaid Order audited Void");
 var callback=new MomoCallbackModel{PartnerCode=p.PartnerCode,RequestId=p.RequestId,OrderId=p.MomoOrderId,OrderInfo=p.OrderInfo,ExtraData=p.ExtraData,OrderType="momo_wallet",Amount=p.Amount,ResultCode=0,TransId=2000000+o.IdOrder};
 Check(await Settlement(db).ProcessAsync(callback),"late verified memory-provider receipt accepted in isolated SQL");
 db.ChangeTracker.Clear();Check((await db.tblMomoPayment.FindAsync(p.Id))!.State==MomoPaymentState.NeedsReview,"late receipt NeedsReview, never Paid");
 Check(await db.BookingRefundRequests.CountAsync(r=>r.BookingId==pending&&r.RequestSource==3)==1,"one LateReceipt demo request");
 Check(await Settlement(db).ProcessAsync(callback)&&await db.BookingRefundRequests.CountAsync(r=>r.BookingId==pending)==1,"repeated verified IPN no duplicate refund");
 Check(!await db.tblPointHistory.AnyAsync()&&!(await db.tblBooking.FindAsync(pending))!.isActive,"no points or reopening after late receipt");
}
var failed=await Seed(true,MomoPaymentState.Failed);Check(await Cancel(failed),"final failed receipt allows cancellation");
var paid=await Seed(true,MomoPaymentState.Succeeded);Check(await Cancel(paid),"verified successful receipt creates refund demo");Check(await Cancel(paid),"paid cancellation replay idempotent");
await using(var db=new Fixture(options)){var r=await db.BookingRefundRequests.SingleAsync(r=>r.BookingId==paid);var p=await db.tblMomoPayment.FindAsync(r.MomoPaymentId);Check(r.Status==RefundDemoState.PendingDemo&&r.RequestedAmount==p!.Amount&&r.RequestedAmount<=r.CapturedAmountSnapshot&&p.State==MomoPaymentState.Succeeded,"amount bounded and original successful Payment preserved");Check((await db.tblOrder.SingleAsync(o=>o.IdBooking==paid)).PaymentTime!=null,"paid Order settlement unchanged");}
var inconsistent=await Seed(true,MomoPaymentState.NeedsReview);Check(!await Cancel(inconsistent),"mismatched NeedsReview denied");
var openOrder=await Seed(true);Check(await Cancel(openOrder),"unpaid item Order cancels with audit");
var assign=await Seed();await using(var db=new Fixture(options)){Check(Assigned(await Controller(db).AssignTable(new(){BookingId=assign,TableId=1},config)),"AssignTable commits confirmation and outbox");Check(Assigned(await Controller(db).AssignTable(new(){BookingId=assign,TableId=1},config)),"repeated assignment accepted without duplicate event");}
Check(!await Cancel(assign),"confirmed booking cannot self-cancel");
await using(var db=new Fixture(options)){Check(await db.BookingConfirmations.CountAsync(c=>c.BookingId==assign)==1&&await db.BookingEmailOutbox.CountAsync(e=>e.BookingId==assign&&e.EventType==BookingEmailEvent.AssignedConfirmation)==1,"one confirmation and one email event");var e=await db.BookingEmailOutbox.SingleAsync(e=>e.BookingId==assign);Check(e.HtmlBody.Contains("&lt;script&gt;")&&!e.HtmlBody.Contains("<script>"),"email user data HTML encoded");}
// New table for a genuinely competing assignment/cancellation pair.
await using(var db=new Fixture(options)){db.Add(new tblTable{IdTable=2,IdArea=1,IdStatus=1,TableName="Race",isActive=true});await db.SaveChangesAsync();}
var race=await Seed();var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
async Task<bool> RaceCancel(){await gate.Task;return await Cancel(race);}
async Task<bool> RaceAssign(){await gate.Task;await using var db=new Fixture(options);return Assigned(await Controller(db).AssignTable(new(){BookingId=race,TableId=2},config));}
var competing=new[]{RaceCancel(),RaceAssign()};gate.SetResult();var outcomes=await Task.WhenAll(competing);Check(outcomes.Count(x=>x)==1,"SQL concurrent AssignTable vs Cancel: exactly one wins");
// Rollback checks run on SQL Server, never asserted from EF InMemory.
var rollback=await Seed();await using(var db=new Fixture(options)){await using(var tx=await db.Database.BeginTransactionAsync()){var b=await db.tblBooking.Include(b=>b.Branch).Include(b=>b.Customer).SingleAsync(b=>b.IdBooking==rollback);var table=await db.tblTables.Include(t=>t.Area).SingleAsync(t=>t.IdTable==2);b.IdTable=2;await new BookingWorkflowJournal(db).ConfirmAsync(b,table,11);await db.SaveChangesAsync();await tx.RollbackAsync();}}
await using(var db=new Fixture(options)){Check(!await db.BookingConfirmations.AnyAsync(c=>c.BookingId==rollback)&&!await db.BookingEmailOutbox.AnyAsync(c=>c.BookingId==rollback)&&(await db.tblBooking.FindAsync(rollback))!.IdTable==null,"SQL rollback removes confirmation/outbox and assignment together");}
// Dispatch only with an in-process fake sender. Do not instantiate SMTP.
var fake=new CaptureSender();
for(var i=0;i<40;i++){await using var db=new Fixture(options);if(!await new BookingEmailDispatcher(db,fake,policy).DispatchOneAsync())break;}
await using(var db=new Fixture(options)){Check(await db.BookingEmailOutbox.AnyAsync(e=>e.BookingId==assign&&e.Status==OutboxState.Sent),"fake SMTP Sent only after confirmed send");Check(!fake.Bodies.Any(b=>b.Contains("<script>")),"capture sender received encoded payload only");var sent=await db.BookingEmailOutbox.FirstAsync(e=>e.Status==OutboxState.Sent);var denied=false;try{await new BookingEmailDispatcher(db,fake,policy).RetryAsync(sent.Id,true);}catch(InvalidOperationException){denied=true;}Check(denied,"Sent resend denied");}
foreach(var outcome in new[]{EmailDeliveryState.Failed,EmailDeliveryState.NeedsReview})
{
 var id=await Seed();Check(await Cancel(id),"prepare cancellation with outbox for delivery outcome "+outcome);
 await using(var db=new Fixture(options)){var mail=await db.BookingEmailOutbox.SingleAsync(e=>e.BookingId==id);fake.Next=outcome;await new BookingEmailDispatcher(db,fake,policy).DispatchOneAsync();await db.Entry(mail).ReloadAsync();Check(mail.Status==(outcome==EmailDeliveryState.Failed?OutboxState.Failed:OutboxState.NeedsReview),"sender outcome persisted "+outcome);Check(!(await db.tblBooking.FindAsync(id))!.isActive,"SMTP result never undoes cancellation");}
}
Check(typeof(ReservationsController).GetMethod("Cancel")!.GetCustomAttributes(typeof(HttpPostAttribute),true).Length==1&&typeof(ReservationsController).GetMethod("Cancel")!.GetCustomAttributes(typeof(ValidateAntiForgeryTokenAttribute),true).Length==1,"customer endpoint POST + antiforgery metadata");
// Refund + cancellation Outbox must share the business transaction, including rollback.
var refundRollback=await Seed(true,MomoPaymentState.Succeeded);
await using(var db=new Fixture(options))
{
 await using var tx=await db.Database.BeginTransactionAsync();
 var o=await db.tblOrder.Include(x=>x.Booking).ThenInclude(b=>b.Customer).Include(x=>x.Booking).ThenInclude(b=>b.Branch).SingleAsync(x=>x.IdBooking==refundRollback);
 var p=await db.tblMomoPayment.SingleAsync(x=>x.IdOrder==o.IdOrder);o.Booking.isActive=false;o.Booking.IdStatus=3;
 var journal=new BookingWorkflowJournal(db);await journal.EnsureRefundAsync(o.Booking,o,p,20);await journal.EnqueueAsync(o.Booking,BookingEmailEvent.Cancellation,null,true);
 await db.SaveChangesAsync();await tx.RollbackAsync();
}
await using(var db=new Fixture(options)){Check(!await db.BookingRefundRequests.AnyAsync(x=>x.BookingId==refundRollback)&&!await db.BookingEmailOutbox.AnyAsync(x=>x.BookingId==refundRollback)&&(await db.tblBooking.FindAsync(refundRollback))!.isActive,"SQL rollback removes refund and email event without changing paid Booking");}
await using(var db=new Fixture(options))
{
 var unknown=await db.BookingEmailOutbox.FirstAsync(e=>e.Status==OutboxState.NeedsReview);var dispatcher=new BookingEmailDispatcher(db,fake,policy);
 var denied=false;try{await dispatcher.RetryAsync(unknown.Id,false);}catch(InvalidOperationException){denied=true;}Check(denied,"unknown delivery requires explicit acknowledgement before resend");
 await dispatcher.RetryAsync(unknown.Id,true);await db.Entry(unknown).ReloadAsync();Check(unknown.Status==OutboxState.Pending,"acknowledged retry reuses same outbox ID");
 unknown.Status=OutboxState.Failed;unknown.AttemptCount=3;await db.SaveChangesAsync();denied=false;try{await dispatcher.RetryAsync(unknown.Id,true);}catch(InvalidOperationException){denied=true;}Check(denied,"retry bound prevents infinite resend");
 var count=db.Model.FindEntityType(typeof(tblBookingConfirmation))!.GetIndexes().Count()+db.Model.FindEntityType(typeof(tblBookingRefundRequest))!.GetIndexes().Count()+db.Model.FindEntityType(typeof(tblBookingEmailOutbox))!.GetIndexes().Count();
 Check(count==5,"model has exactly approved five secondary indexes");
}
checks+=await SelfCancelPolicyChecks.RunAsync(options,config,()=>Seed());
checks+=await HttpChecks.RunAsync(options,config,policy,()=>Seed());
checks+=await AssignTableEmailChecks.RunAsync(options,config,()=>Seed());
checks+=await StaffAssignedCancellationChecks.RunAsync(options,config,()=>Seed());
Console.WriteLine($"PASS: {checks} focused SQL/callback/email checks. Fixture retained: {database}. No production access, SMTP or provider network.");

sealed class EditTestTempData : Microsoft.AspNetCore.Mvc.ViewFeatures.ITempDataProvider
{
    public IDictionary<string,object> LoadTempData(HttpContext context) => new Dictionary<string,object>();
    public void SaveTempData(HttpContext context, IDictionary<string,object> values) { }
}
sealed class Fixture(DbContextOptions<KDContext> options):KDContext(options)
{
 public bool FailAssignmentAfterSave { get; init; }
 public bool AssignmentFailureInjected { get; private set; }
 public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess,CancellationToken cancellationToken=default)
 {
  var fail=FailAssignmentAfterSave&&ChangeTracker.Entries<tblBookingConfirmation>().Any(e=>e.State==EntityState.Added);
  var result=await base.SaveChangesAsync(acceptAllChangesOnSuccess,cancellationToken);
  if(fail){AssignmentFailureInjected=true;throw new InvalidOperationException("Injected isolated assignment failure after SQL SaveChanges");}
  return result;
 }
 protected override void OnModelCreating(ModelBuilder m){base.OnModelCreating(m);m.Entity<tblOrder_cancelled>().ToTable("tblOrder_cancelled",t=>t.ExcludeFromMigrations(false));m.Entity<tblRestaurantInfo>().ToTable("tblRestaurant_info",t=>t.ExcludeFromMigrations(false));
  foreach(var type in new[]{typeof(tblRole),typeof(tblUser),typeof(tblCustomer),typeof(tblBranch),typeof(tblArea),typeof(tblTable),typeof(tblBooking_status),typeof(tblTable_status)})foreach(var key in m.Entity(type).Metadata.FindPrimaryKey()!.Properties){key.ValueGenerated=ValueGenerated.Never;key.SetValueGenerationStrategy(SqlServerValueGenerationStrategy.None);}}
}
sealed class CaptureSender:IEmailSender
{
 public List<string>Bodies{get;}=[];
 public List<(Guid Id,string Recipient,string Subject,string Body)> Messages{get;}=[];
 public Action<Guid>? OnSend {get;set;}
 public EmailDeliveryState Next=EmailDeliveryState.Sent;
 public Task SendEmailAsync(string a,string b,string c,CancellationToken ct=default)=>throw new Exception("Direct SMTP forbidden");
 public Task<EmailDeliveryResult> SendOutboxAsync(Guid id,string to,string subject,string body,CancellationToken ct=default)
 {Bodies.Add(body);Messages.Add((id,to,subject,body));OnSend?.Invoke(id);return Task.FromResult(new EmailDeliveryResult(Next,Next==EmailDeliveryState.Sent?null:"FIXTURE_OUTCOME"));}
}
sealed class NoNetworkMomo:IMomoPaymentService
{public string PartnerCode=>"fixture";public bool ValidateCallback(MomoCallbackModel c)=>c.PartnerCode=="fixture";public string? ConfigurationError()=>null;public Task<MomoQueryResult?> QueryPaymentAsync(string id,CancellationToken ct=default)=>throw new Exception("Network forbidden");public Task<MomoPaymentResult>CreatePaymentAsync(MomoPaymentRequest r,CancellationToken ct=default)=>throw new Exception("Network forbidden");}
sealed class NoNotifications:IBookingNotificationService
{public Task SendTableAssignmentEmailAsync(tblBooking b,tblTable t,CancellationToken ct=default)=>throw new Exception("Direct email forbidden");public Task SendBookingCancelledEmailAsync(tblBooking b,string? reason,CancellationToken ct=default)=>throw new Exception("Direct email forbidden");}
sealed class NoPoints:IMembershipService
{public int EarnUnitVnd=>10000;public int RedeemUnitVnd=>1000;public Task<tblMembershipCard?>GetCardByCustomerIdAsync(int i,bool h=false,CancellationToken ct=default)=>throw new Exception("Points forbidden");public Task<tblMembershipCard>EnrollCustomerAsync(tblCustomer c,CancellationToken ct=default)=>throw new Exception("Points forbidden");public Task<(int redeemedPoints,int redeemAmount,string? error)>RedeemPointsAsync(tblCustomer c,int p,int id,CancellationToken ct=default)=>throw new Exception("Points forbidden");public Task<int>AwardPointsAsync(tblCustomer c,int id,int a,CancellationToken ct=default)=>throw new Exception("Points forbidden");public int CalculateEarnablePoints(int a)=>throw new Exception("Points forbidden");public int ConvertPointsToAmount(int p)=>throw new Exception("Points forbidden");public int ConvertAmountToPoints(int a)=>throw new Exception("Points forbidden");}


