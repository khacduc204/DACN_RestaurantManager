using System.Security.Claims;
using System.Text.RegularExpressions;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

// Explicitly authorized fixture schema only. Never read appsettings, environment connection, or production startup.
var name="KD_LedgerPhase1_Test_"+Guid.NewGuid().ToString("N");
var cs=new SqlConnectionStringBuilder{DataSource=@"(localdb)\MSSQLLocalDB",InitialCatalog=name,IntegratedSecurity=true,TrustServerCertificate=true,Pooling=false};
if(cs.DataSource!=@"(localdb)\MSSQLLocalDB"||!Regex.IsMatch(cs.InitialCatalog,@"^KD_LedgerPhase1_Test_[a-f0-9]{32}$"))throw new Exception("Fixture isolation not proven");
var master=new SqlConnectionStringBuilder(cs.ConnectionString){InitialCatalog="master"};
await using(var c=new SqlConnection(master.ConnectionString)){await c.OpenAsync();await using var cmd=c.CreateCommand();cmd.CommandText=$"CREATE DATABASE [{name}]";await cmd.ExecuteNonQueryAsync();}
Console.WriteLine("ISOLATED LOCALDB ONLY: "+name);
var options=new DbContextOptionsBuilder<KDContext>().UseSqlServer(cs.ConnectionString).Options;
var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{["Security:SuperAdminUserIds:0"]="11"}).Build();
var enabled=Options.Create(new PaymentLedgerOptions{Enabled=true});var clock=new FixtureClock();
ClaimsPrincipal Caller(int id=11,string role="Admin")=>new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,id.ToString()),new(ClaimTypes.Role,role)],"isolated-fixture"));
MomoSettlementService Settlement(KDContext db)=>new(db,new NoNetworkMomo(),new MembershipService(db));
OrderPaymentService Service(KDContext db,IOptions<PaymentLedgerOptions>? flag=null)=>new(db,new AccessControl(db,config),Settlement(db),flag??enabled,clock);
var checks=0;void Check(bool pass,string name){if(!pass)throw new Exception("FAIL: "+name);checks++;Console.WriteLine("PASS: "+name);}
async Task Denied(Func<Task> operation,string description){try{await operation();}catch(Exception e)when(e is InvalidOperationException or UnauthorizedAccessException or DbUpdateException or SqlException){Check(true,description);return;}throw new Exception("Expected denial: "+description);}
await using(var db=new LedgerFixture(options))
{
    foreach(var batch in Regex.Split(db.Database.GenerateCreateScript(),@"(?im)^\s*GO\s*$"))if(!string.IsNullOrWhiteSpace(batch))await db.Database.ExecuteSqlRawAsync(batch);
    db.AddRange(new tblRole{IdRole=1,RoleName="Admin"},new tblRole{IdRole=2,RoleName="Staff"},new tblRole{IdRole=3,RoleName="Customer"},
        new tblUser{IdUser=11,IdRole=1,UserName="fixture-admin",Password="fixture-only",IsActive=true},
        new tblUser{IdUser=14,IdRole=2,UserName="fixture-staff",Password="fixture-only",IsActive=true},
        new tblUser{IdUser=15,IdRole=2,UserName="fixture-otherbranch",Password="fixture-only",IsActive=true},
        new tblUser{IdUser=20,IdRole=3,UserName="fixture-customer",Password="fixture-only",IsActive=true},
        new tblCustomer{IdCustomer=1,IdUser=20,FullName="Fixture",IsActive=true},
        new tblBranch{IdBranch=1,BranchName="Fixture1",IsActive=true},new tblBranch{IdBranch=2,BranchName="Fixture2",IsActive=true},
        new tblArea{IdArea=1,IdBranch=1,AreaName="Fixture",isActive=true},new tblTable{IdTable=1,IdArea=1,IdStatus=3,TableName="Fixture",isActive=true},
        new tblBooking_status{IdStatus=1,StatusName="Chưa nhận bàn",isActive=true},new tblBooking_status{IdStatus=2,StatusName="Đã nhận bàn",isActive=true},
        new tblBooking_status{IdStatus=3,StatusName="Đã hủy",isActive=true},new tblBooking_status{IdStatus=4,StatusName="Hoàn thành",isActive=true},
        new tblTable_status{IdStatus=1,StatusName="Bàn trống",isActive=true},new tblTable_status{IdStatus=2,StatusName="Đã đặt trước",isActive=true},new tblTable_status{IdStatus=3,StatusName="Đang phục vụ",isActive=true});
    db.Add(new tblMembershipCard{IdCustomer=1,CardNumber="FIXTURE",Points=100,Status="Active"});
    db.AddRange(new tblUserBranch{IdUser=14,IdBranch=1,IsActive=true,AssignedAtUtc=clock.Now.UtcDateTime},new tblUserBranch{IdUser=15,IdBranch=2,IsActive=true,AssignedAtUtc=clock.Now.UtcDateTime});
    foreach(var permission in new[]{"booking.manage","booking.manage.settle","booking.manage.adjust"})db.Add(new tblRolePermission{IdRole=2,PermissionKey=permission,IsAllowed=true});
    await db.SaveChangesAsync();
}
async Task<int> Order(int amount=500000,bool promo=false)
{
    await using var db=new LedgerFixture(options);
    var b=new tblBooking{IdCustomer=1,IdBranch=1,IdTable=1,IdStatus=2,isActive=true,BookingDate=DateTime.Today,TimeSlot="18:00",ServiceStartedAtUtc=clock.Now.UtcDateTime,Email="fixture@example.invalid"};
    var o=new tblOrder{Booking=b,IdCustomer=1,OrderDate=DateTime.Now,Status=1,TotalAmount=amount,OriginalAmount=amount,PaymentMethod="Chưa xác định",IsPristineDraft=false};
    o.tblOrder_detail.Add(new(){Quantity=1,PriceSale=amount,OriginalPrice=amount,Amount=amount});db.Add(o);await db.SaveChangesAsync();
    if(promo){var p=new tblPromotion{Code="F"+o.IdOrder,Name="Fixture",DiscountType=PromotionDiscountType.FixedAmount,FixedAmount=10000,ApplyToAllBranches=true,StartAtUtc=DateTime.UtcNow.AddDays(-1),EndAtUtc=DateTime.UtcNow.AddDays(1),CreatedAtUtc=DateTime.UtcNow,IsActive=true,MaxUsesPerCustomer=3,MaxTotalUses=10};db.Add(p);await db.SaveChangesAsync();await new OrderPromotionService(db,Settlement(db)).ApplyAsync(o.IdOrder,p.Code);clock.Now=DateTimeOffset.UtcNow;}
    return o.IdOrder;
}
async Task<Guid> Collect(int id,int amount,LedgerMethod method=LedgerMethod.Cash,Guid? key=null,string? evidence=null,int actor=11)
{await using var db=new LedgerFixture(options);return await Service(db).ConfirmAsync(Caller(actor,actor==11?"Admin":actor==20?"Customer":"Staff"),id,method,amount,key??Guid.NewGuid(),true,evidence);}
async Task<PaymentLedgerSummary> Summary(int id){await using var db=new LedgerFixture(options);return (await Service(db).ReadAsync(Caller(),id))!;}
async Task<tblOrder> Header(int id){await using var db=new LedgerFixture(options);return await db.tblOrder.AsNoTracking().SingleAsync(o=>o.IdOrder==id);}

var split=await Order();var key=Guid.NewGuid();var cash=await Collect(split,200000,key:key);
Check((await Summary(split)) is {Confirmed:200000,Held:0,Available:300000,FullyCollected:false},"partial cash C/H/Available");
Check(!(await Header(split)).PaymentTime.HasValue,"partial is not Paid");
await using(var db=new LedgerFixture(options))Check(!await db.tblPointHistory.AnyAsync(h=>h.ReferenceId==split),"partial has no points");
Check(await Collect(split,200000,key:key)==cash,"request replay returns same payment");
await Denied(()=>Collect(split,199999,key:key),"same key different payload rejected");
await Denied(()=>Collect(split,300001),"cannot collect above Available");
await Denied(()=>Collect(split,300000,LedgerMethod.BankTransfer),"bank requires evidence");
await Denied(()=>Collect(split,300000,LedgerMethod.Vnpay),"Phase1 never confirms VNPAY");
await Denied(()=>Collect(split,300000,actor:20),"Customer cannot confirm transfer/cash");
await Denied(()=>Collect(split,300000,actor:15),"cross-branch denied");
await using(var db=new LedgerFixture(options))await Denied(()=>Service(db,Options.Create(new PaymentLedgerOptions())).ConfirmAsync(Caller(),split,LedgerMethod.Cash,1,Guid.NewGuid(),true,null),"feature disabled by default");
var bank=await Collect(split,300000,LedgerMethod.BankTransfer,evidence:"verified-bank-reference",actor:14);
await using(var db=new LedgerFixture(options))Check(await db.OrderPayments.AnyAsync(p=>p.Id==bank&&p.ActorId==14&&p.ConfirmedAtUtc==clock.Now.UtcDateTime),"bank receipt keeps authorized actor and server time");
Check((await Summary(split)).FullyCollected&&(await Header(split)).PaymentTime.HasValue,"exact full amount sets Paid");
await using(var db=new LedgerFixture(options))Check(await db.tblPointHistory.CountAsync(h=>h.ReferenceId==split&&h.ChangeType=="Earn")==1&&await db.tblPointHistory.Where(h=>h.ReferenceId==split).SumAsync(h=>h.Points)==50,"one Earn on total payable, not each allocation");
await Denied(()=>Collect(split,1),"Paid cannot collect again");
await using(var db=new LedgerFixture(options))await Denied(()=>PaymentLedgerStore.RequireLegacyAsync(db,split),"legacy writer cannot collect ledger order");
await using(var db=new LedgerFixture(options)){var o=await db.tblOrder.FindAsync(split);o!.TotalAmount++;await Denied(()=>db.SaveChangesAsync(),"ledger money immutable to legacy writers");}
await using(var db=new LedgerFixture(options)){var d=await db.tblOrder_detail.SingleAsync(d=>d.IdOrder==split);d.Quantity=2;await Denied(()=>db.SaveChangesAsync(),"Paid order details locked");}
await using(var db=new LedgerFixture(options)){var p=await db.OrderPayments.FindAsync(cash);p!.Amount++;await Denied(()=>db.SaveChangesAsync(),"receipt amount cannot be overwritten");}

async Task<Guid> Adjust(int id,Guid pid,LedgerMethod method,int rev,Guid? req=null,string reason="classification correction",string evidence="checked reference")
{await using var db=new LedgerFixture(options);return await Service(db).AdjustAsync(Caller(),id,pid,method,rev,req??Guid.NewGuid(),reason,evidence);}
var correction=Guid.NewGuid();await Adjust(split,cash,LedgerMethod.BankTransfer,0,correction);
Check((await Summary(split)).Adjustments.Count==1,"append audit only");
await using(var db=new LedgerFixture(options))
{
    var row=await db.OrderPayments.FindAsync(cash);Check(row!.Amount==200000&&row.PaymentMethod==LedgerMethod.Cash&&row.ConfirmedAtUtc==clock.Now.UtcDateTime,"original amount/method/confirmed time preserved");
    var b=await db.tblBooking.SingleAsync(b=>b.IdBooking==(db.tblOrder.Where(o=>o.IdOrder==split).Select(o=>o.IdBooking).First()));b.isActive=false;b.IdStatus=4;b.ServiceEndedAtUtc=clock.Now.UtcDateTime;await db.SaveChangesAsync();
}
var firstTime=(await Summary(split)).Payments.Single(p=>p.Id==cash).ConfirmedAtUtc!.Value;
clock.Now=new DateTimeOffset(firstTime,TimeSpan.Zero).AddMinutes(60);
await Adjust(split,cash,LedgerMethod.Cash,1);
Check((await Summary(split)).Adjustments.Count==2,"inclusive deadline allowed even Booking Finished");
clock.Now=clock.Now.AddTicks(1);await Denied(()=>Adjust(split,cash,LedgerMethod.BankTransfer,2),"deadline+1 tick denied; adjustment does not reset window");
Check(await Adjust(split,cash,LedgerMethod.BankTransfer,0,correction)==(await Summary(split)).Adjustments.First().Id,"same audit key replay outside window does not append");
await Denied(()=>Adjust(split,cash,LedgerMethod.Vnpay,2),"cannot relabel cash as VNPAY");
clock.Now=DateTimeOffset.UtcNow;
var missing=await Order();var missingPayment=await Collect(missing,500000);
await Denied(()=>Adjust(missing,missingPayment,LedgerMethod.BankTransfer,0,reason:" "),"blank reason denied");
await Denied(()=>Adjust(missing,missingPayment,LedgerMethod.BankTransfer,0,evidence:" "),"blank evidence denied");
foreach(var flag in new[]{"Disputed","Refunded","Reconciled","Closed"})
{
    var id=await Order();var pid=await Collect(id,500000);
    await using(var db=new LedgerFixture(options)){var p=await db.OrderPayments.FindAsync(pid);if(flag=="Disputed")p!.IsDisputed=true;if(flag=="Refunded")p!.RefundedAtUtc=clock.Now.UtcDateTime;if(flag=="Reconciled")p!.ReconciledAtUtc=clock.Now.UtcDateTime;if(flag=="Closed")p!.ClosedAtUtc=clock.Now.UtcDateTime;await db.SaveChangesAsync();}
    await Denied(()=>Adjust(id,pid,LedgerMethod.BankTransfer,0),"cannot adjust "+flag);
}
await using(var db=new LedgerFixture(options)){var a=await db.OrderPaymentAdjustments.FirstAsync();a.Reason="overwrite";await Denied(()=>db.SaveChangesAsync(),"audit UPDATE denied");}
await using(var db=new LedgerFixture(options)){var a=await db.OrderPaymentAdjustments.FirstAsync();db.Remove(a);await Denied(()=>db.SaveChangesAsync(),"audit DELETE denied");}

// Fixture-only future states. No production provider API/URL/IPN exists.
foreach(var state in new[]{LedgerStatus.Pending,LedgerStatus.NeedsReview,LedgerStatus.ReceivedUnallocated,LedgerStatus.Failed,LedgerStatus.Cancelled})
{
    var id=await Order();
    await using(var db=new LedgerFixture(options)){var o=await db.tblOrder.FindAsync(id);db.Add(new OrderPayment{IdOrder=id,RequestIdempotencyKey=Guid.NewGuid(),PaymentMethod=LedgerMethod.Cash,Status=state,Amount=200000,GoodsSnapshot=500000,PayableSnapshot=500000,ActorId=11,CreatedAtUtc=clock.Now.UtcDateTime});await db.SaveChangesAsync();}
    var s=await Summary(id);Check(s.Confirmed==0&&!s.FullyCollected&&s.Held==(state is LedgerStatus.Pending or LedgerStatus.NeedsReview or LedgerStatus.ReceivedUnallocated?200000:0),"state not Confirmed: "+state);
    if(s.Held>0)
    {
        var pendingId=s.Payments.Single().Id;
        await Denied(()=>Adjust(id,pendingId,LedgerMethod.BankTransfer,0),"unresolved receipt cannot be adjusted: "+state);
    }
    if(s.Held>0)await Denied(()=>Collect(id,300000),"unresolved holds block collection: "+state);
    await using(var db=new LedgerFixture(options))await Denied(()=>PaymentLedgerStore.RequireLegacyAsync(db,id),"no legacy fallback including Failed/Cancelled: "+state);
}
var legacy=await Order();
await using(var db=new LedgerFixture(options)){db.Add(new tblMomoPayment{IdOrder=legacy,PartnerCode="fixture",RequestId="legacy",MomoOrderId="legacy",Amount=500000,OrderTotal=500000,State=MomoPaymentState.Pending,PaymentMethod="Ví MoMo",OrderInfo="fixture",ExtraData=""});await db.SaveChangesAsync();}
await Denied(()=>Collect(legacy,500000),"any MoMo legacy attempt blocks migration to ledger");
var failedMomo=await Order();
await using(var db=new LedgerFixture(options)){db.Add(new tblMomoPayment{IdOrder=failedMomo,PartnerCode="fixture",RequestId="failed-legacy",MomoOrderId="failed-legacy",Amount=500000,OrderTotal=500000,State=MomoPaymentState.Failed,PaymentMethod="MoMo",OrderInfo="fixture",ExtraData="",ResultCode=1006,CompletedAt=DateTime.UtcNow});await db.SaveChangesAsync();}
await Denied(()=>Collect(failedMomo,500000),"even Failed MoMo history prevents switching to ledger");
var bankVerification=await Order();
await using(var db=new LedgerFixture(options))await Denied(()=>Service(db).ConfirmAsync(Caller(),bankVerification,LedgerMethod.BankTransfer,500000,Guid.NewGuid(),false,"customer screenshot"),"bank evidence without staff received verification is insufficient");
await using(var db=new LedgerFixture(options))Check(await Service(db).ReadAsync(Caller(),bankVerification)==null&&!await db.OrderPayments.AnyAsync(p=>p.IdOrder==bankVerification),"reading legacy Order never backfills ledger");
// Future-provider shape only in the authorized fixture. No provider/IPN is invoked,
// and the Order is deliberately NOT marked Paid by this unsupported receipt.
var providerOrder=await Order();var providerPayment=Guid.NewGuid();
await using(var db=new LedgerFixture(options)){db.Add(new OrderPayment{Id=providerPayment,IdOrder=providerOrder,RequestIdempotencyKey=Guid.NewGuid(),PaymentMethod=LedgerMethod.Vnpay,PaymentProvider=LedgerProvider.Vnpay,Status=LedgerStatus.Confirmed,Amount=500000,GoodsSnapshot=500000,PayableSnapshot=500000,ActorId=11,CreatedAtUtc=clock.Now.UtcDateTime,ConfirmedAtUtc=clock.Now.UtcDateTime});await db.SaveChangesAsync();}
await Denied(()=>Adjust(providerOrder,providerPayment,LedgerMethod.Cash,0),"future provider receipt cannot be relabelled Cash");
await Denied(()=>Adjust(providerOrder,providerPayment,LedgerMethod.BankTransfer,0),"future provider receipt cannot be relabelled BankTransfer");
Check(!(await Header(providerOrder)).PaymentTime.HasValue&&(await Summary(providerOrder)).Readiness==OrderReadiness.Unknown,"unsupported provider fixture never marks Order Paid");
var rollback=await Order();
await using(var db=new LedgerFixture(options){FailAfterReceipt=true})await Denied(()=>Service(db).ConfirmAsync(Caller(),rollback,LedgerMethod.Cash,500000,Guid.NewGuid(),true,null),"injected SQL failure rolls back receipt before settlement");
await using(var db=new LedgerFixture(options))Check(!await db.OrderPayments.AnyAsync(p=>p.IdOrder==rollback)&&!(await db.tblOrder.FindAsync(rollback))!.PaymentTime.HasValue&&!await db.tblPointHistory.AnyAsync(h=>h.ReferenceId==rollback),"fresh context: no receipt/header/points after rollback");

var race=await Order();async Task<bool> RaceCollect(){try{await Collect(race,300000);return true;}catch(Exception e)when(e is InvalidOperationException or DbUpdateException or SqlException){return false;}}
var raceResult=await Task.WhenAll(RaceCollect(),RaceCollect());Check(raceResult.Count(x=>x)==1&&(await Summary(race)).Confirmed==300000,"SQL concurrent collectors never overcollect");
var replayRace=await Order();var replayKey=Guid.NewGuid();
var replayIds=await Task.WhenAll(Collect(replayRace,200000,key:replayKey),Collect(replayRace,200000,key:replayKey));
Check(replayIds.Distinct().Count()==1&&(await Summary(replayRace)).Confirmed==200000,"SQL concurrent identical request produces one receipt");
var raceAdjust=await Order();var racePid=await Collect(raceAdjust,500000);async Task<bool> RaceAudit(){try{await Adjust(raceAdjust,racePid,LedgerMethod.BankTransfer,0);return true;}catch(Exception e)when(e is InvalidOperationException or DbUpdateException or SqlException){return false;}}
Check((await Task.WhenAll(RaceAudit(),RaceAudit())).Count(x=>x)==1&&(await Summary(raceAdjust)).Adjustments.Count==1,"SQL concurrent adjustment preserves revision");

var promoOrder=await Order(promo:true);await Collect(promoOrder,200000);
await using(var db=new LedgerFixture(options))Check((await db.tblPromotionUsage.SingleAsync(u=>u.IdOrder==promoOrder)).State==PromotionUsageState.Reserved,"partial retains promotion reserve");
await Collect(promoOrder,290000,LedgerMethod.BankTransfer,evidence:"verified promo bank");
await using(var db=new LedgerFixture(options))
{
    Check((await db.tblPromotionUsage.SingleAsync(u=>u.IdOrder==promoOrder)).State==PromotionUsageState.Redeemed,"full settlement consumes promotion once");
    Check(await db.tblPointHistory.CountAsync(h=>h.ReferenceId==promoOrder&&h.ChangeType=="Earn")==1&&await db.tblPointHistory.Where(h=>h.ReferenceId==promoOrder).SumAsync(h=>h.Points)==49,"points on total after promotion once");
}
await Denied(()=>Collect(promoOrder,1),"no second promotion consume/earn");

await using(var db=new LedgerFixture(options))
{
    var stats=new RestaurantStatisticsService(db);var paid=stats.Paid(db.tblBranch.Where(b=>b.IdBranch==1));
    Check(await paid.CountAsync(p=>p.Id==split)==1&&(await paid.SingleAsync(p=>p.Id==split)).Revenue==500000,"SQL revenue counts split Order once");
    var methodRows=await stats.Methods(paid.Where(p=>p.Id==split)).ToListAsync();Check(methodRows.Sum(r=>r.Amount)==500000,"method correction changes classification, not total revenue");
    var money=await OrderMoneyDisplay.BuildAsync(db,Settlement(db),await db.tblOrder.Include(o=>o.Booking).SingleAsync(o=>o.IdOrder==split));Check(money.IsPaid&&money.Ledger?.Payments.Count==2&&money.RecordedAmount==500000,"invoice read model includes ledger and audit");
}
checks+=await LedgerIntegrationChecks.RunAsync(options,config,enabled,clock,()=>Order());
checks+=await LedgerHttpChecks.RunAsync(options,config,enabled,clock,()=>Order());
checks+=await LedgerSchemaChecks.RunAsync();
Console.WriteLine($"PASS: {checks} Payment Ledger Phase1 checks. Fixture retained: {name}. No production database, worker, SMTP or provider access.");
