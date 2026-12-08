using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

// New fixture ONLY: never load application settings or access the accepted older fixtures.
var httpOnly=args.SequenceEqual(new[]{"--http-only"});
var resume=args.SequenceEqual(new[]{"--resume-owned-fixture"})||httpOnly;
if(args.Length>0&&!resume)throw new Exception("Invalid fixture mode");
var name=resume?"KD_PaymentAdjustment_P31_Test_4a15bbf4ccb64a788cc038682d845f86":"KD_PaymentAdjustment_P31_Test_"+Guid.NewGuid().ToString("N");
var target=new SqlConnectionStringBuilder{DataSource=@"(localdb)\MSSQLLocalDB",InitialCatalog=name,IntegratedSecurity=true,TrustServerCertificate=true,Pooling=false,MultipleActiveResultSets=false};
if(target.DataSource!=@"(localdb)\MSSQLLocalDB"||!Regex.IsMatch(name,@"^KD_PaymentAdjustment_P31_Test_[a-f0-9]{32}$"))throw new Exception("Target rejected");
if(!resume)
await using(var master=new SqlConnection(new SqlConnectionStringBuilder(target.ConnectionString){InitialCatalog="master"}.ConnectionString))
{
    await master.OpenAsync();await using var command=master.CreateCommand();command.CommandText="SELECT CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),DB_NAME(),DB_ID(@name)";command.Parameters.AddWithValue("@name",name);
    await using(var reader=await command.ExecuteReaderAsync())
    {await reader.ReadAsync();if(!reader.GetString(0).StartsWith("LOCALDB#",StringComparison.OrdinalIgnoreCase)||reader.GetString(1)!="master"||!reader.IsDBNull(2))throw new Exception("Wrong target or existing database; STOP");Console.WriteLine("PREFLIGHT: "+reader.GetString(0)+"; new database absent: "+name);}
    command.Parameters.Clear();command.CommandText=$"CREATE DATABASE [{name}]";await command.ExecuteNonQueryAsync();
}
var options=new DbContextOptionsBuilder<KDContext>().UseSqlServer(target.ConnectionString).Options;
await using(var db=new LedgerFixture(options))
{
    if(resume)
    {
        await db.Database.OpenConnectionAsync();await using var c=db.Database.GetDbConnection().CreateCommand();
        c.CommandText="SELECT DB_NAME(),CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName'))";await using(var r=await c.ExecuteReaderAsync())
        {await r.ReadAsync();if(r.GetString(0)!=name||!r.GetString(1).StartsWith("LOCALDB#",StringComparison.OrdinalIgnoreCase))throw new Exception("Wrong resume target");}
        if(!await db.tblUser.AnyAsync(u=>u.IdUser==11&&u.UserName=="p31-admin"))throw new Exception("Owned P31 marker missing");
        Console.WriteLine("RESUME TASK-OWNED P31 FIXTURE ONLY: "+name+"; no delete/overwrite");
    }
    // Source-model dependency closure, provider included for actual callback/adjustment races.
    var batches=Regex.Split(db.Database.GenerateCreateScript(),@"(?im)^\s*GO\s*$");
    string? Table(string sql){var m=Regex.Match(sql,@"CREATE TABLE (?:\[dbo\]\.)?\[([^]]+)\]");return m.Success?m.Groups[1].Value:null;}
    var tableSql=batches.Select(b=>(Name:Table(b),Sql:b)).Where(t=>t.Name!=null).ToDictionary(t=>t.Name!,t=>t.Sql);
    var wanted=new HashSet<string>{"tblUserBranch","tblRolePermission","tblOrderPaymentAdjustment","tblVnpayIpnEvent","tblMomoPayment","tblPaymentMethodAdjustment","tblOrderPromotion","tblPromotionBranch","tblPromotionUsage","tblPointHistory","BookingCancellation","tblOrder_cancelled","tblOrder_detail","tblOrderDelivery","tblOrderComboComponent","tblVnpayRefund","tblVnpayRefundAudit"};
    bool changed;do{changed=false;foreach(var table in wanted.ToArray())foreach(Match m in Regex.Matches(tableSql[table],@"REFERENCES (?:\[dbo\]\.)?\[([^]]+)\]"))changed|=wanted.Add(m.Groups[1].Value);}while(changed);
    if(resume)
    {
        await using var c=db.Database.GetDbConnection().CreateCommand();c.CommandText="SELECT name FROM sys.tables WHERE schema_id=SCHEMA_ID(N'dbo')";
        await using var r=await c.ExecuteReaderAsync();while(await r.ReadAsync())wanted.Remove(r.GetString(0));
    }
    foreach(var batch in batches)
    {var t=Table(batch);var i=Regex.Match(batch,@"CREATE (?:UNIQUE )?INDEX .* ON (?:\[dbo\]\.)?\[([^]]+)\]");if(t!=null&&wanted.Contains(t)||i.Success&&wanted.Contains(i.Groups[1].Value))await db.Database.ExecuteSqlRawAsync(batch);}
    Console.WriteLine("SCHEMA: existing model only, no migration, no new application tables/columns. Base tables="+wanted.Count);
    if(!resume){
    db.AddRange(new tblRole{IdRole=1,RoleName="Admin"},new tblRole{IdRole=2,RoleName="Staff"},new tblRole{IdRole=3,RoleName="Customer"},new tblRole{IdRole=4,RoleName="Staff"},
        new tblUser{IdUser=11,IdRole=1,UserName="p31-admin",Password="synthetic",IsActive=true},new tblUser{IdUser=14,IdRole=2,UserName="p31-staff",Password="synthetic",IsActive=true},new tblUser{IdUser=15,IdRole=2,UserName="p31-other-branch",Password="synthetic",IsActive=true},new tblUser{IdUser=16,IdRole=4,UserName="p31-noadjust",Password="synthetic",IsActive=true},new tblUser{IdUser=20,IdRole=3,UserName="p31-customer",Password="synthetic",IsActive=true},
        new tblCustomer{IdCustomer=1,IdUser=20,FullName="Synthetic P31",IsActive=true},new tblMembershipCard{IdCustomer=1,CardNumber="P31CARD",Points=100,Status="Active"},
        new tblBranch{IdBranch=1,BranchName="P31 Branch1",IsActive=true},new tblBranch{IdBranch=2,BranchName="P31 Branch2",IsActive=true},
        new tblBooking_status{IdStatus=1,StatusName="Reserved",isActive=true},new tblBooking_status{IdStatus=3,StatusName="Cancelled",isActive=true},new tblBooking_status{IdStatus=4,StatusName="Finished",isActive=true});
    foreach(var userId in new[]{14,15,16})db.Add(new tblUserBranch{IdUser=userId,IdBranch=userId==15?2:1,IsActive=true,AssignedAtUtc=DateTime.UtcNow});
    foreach(var key in new[]{"booking.manage","booking.manage.settle","booking.manage.adjust"})db.Add(new tblRolePermission{IdRole=2,PermissionKey=key,IsAllowed=true});
    foreach(var key in new[]{"booking.manage","booking.manage.settle"})db.Add(new tblRolePermission{IdRole=4,PermissionKey=key,IsAllowed=true});
    await db.SaveChangesAsync();
    }
}
var clock=new FixtureClock();var flag=Options.Create(new PaymentLedgerOptions{Enabled=true});
var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{["Security:SuperAdminUserIds:0"]="11"}).Build();
MomoSettlementService Settlement(KDContext db)=>new(db,new NoNetworkMomo(),new MembershipService(db));
OrderPaymentService Service(KDContext db)=>new(db,new AccessControl(db,config),Settlement(db),flag,clock);
ClaimsPrincipal User(int id=11)=>new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,id.ToString()),new(ClaimTypes.Role,id==11?"Admin":id==20?"Customer":"Staff")],"P31 fixture"));
var count=0;void Check(bool yes,string label){if(!yes)throw new Exception("FAIL: "+label);count++;Console.WriteLine("PASS: "+label);}
async Task Deny(Func<Task> operation,string label){try{await operation();}catch(Exception ex)when(ex is InvalidOperationException or UnauthorizedAccessException or DbUpdateException){Check(true,label);return;}throw new Exception("Expected deny: "+label);}
async Task<int> Order(bool promotion=false)
{
    await using var db=new LedgerFixture(options);var booking=new tblBooking{IdBranch=1,IdCustomer=1,IdStatus=1,isActive=true,BookingDate=DateTime.Today,TimeSlot="18:00",Email="p31@example.invalid"};
    var order=new tblOrder{Booking=booking,IdCustomer=1,OrderDate=DateTime.Now,Status=1,IsPristineDraft=false,TotalAmount=500000,OriginalAmount=500000,PaymentMethod="Chưa xác định"};order.tblOrder_detail.Add(new(){Quantity=1,PriceSale=500000,OriginalPrice=500000,Amount=500000});db.Add(order);await db.SaveChangesAsync();
    if(promotion){var p=new tblPromotion{Code="P31"+Guid.NewGuid().ToString("N")[..10],Name="P31 synthetic",DiscountType=PromotionDiscountType.FixedAmount,FixedAmount=10000,ApplyToAllBranches=true,StartAtUtc=DateTime.UtcNow.AddDays(-1),EndAtUtc=DateTime.UtcNow.AddDays(1),CreatedAtUtc=DateTime.UtcNow,MaxTotalUses=100,MaxUsesPerCustomer=10};db.Add(p);await db.SaveChangesAsync();await new OrderPromotionService(db,Settlement(db)).ApplyAsync(order.IdOrder,p.Code);}
    clock.Now=DateTimeOffset.UtcNow;return order.IdOrder;
}
async Task<Guid> Collect(int id,int amount,LedgerMethod method=LedgerMethod.Cash){await using var db=new LedgerFixture(options);return await Service(db).ConfirmAsync(User(),id,method,amount,Guid.NewGuid(),true,method==LedgerMethod.BankTransfer?"synthetic bank verified":null);}
async Task<Guid> Adjust(int id,Guid receipt,LedgerMethod method,int revision,Guid? key=null,int actor=11,string reason="Correction after checking receipt",string evidence="synthetic evidence")
{await using var db=new LedgerFixture(options);return await Service(db).AdjustAsync(User(actor),id,receipt,method,revision,key??Guid.NewGuid(),reason,evidence);}
async Task<string> Financial(int id)
{
    await using var db=new LedgerFixture(options);var order=await db.tblOrder.AsNoTracking().SingleAsync(o=>o.IdOrder==id);
    var receipts=await db.OrderPayments.AsNoTracking().Where(p=>p.IdOrder==id).OrderBy(p=>p.Id).ToListAsync();
    var points=await db.tblPointHistory.AsNoTracking().Where(p=>p.ReferenceId==id).OrderBy(p=>p.IdHistory).ToListAsync();
    var promotion=await db.tblPromotionUsage.AsNoTracking().Where(p=>p.IdOrder==id).Select(p=>new{p.IdPromotion,p.State,p.CreatedAtUtc,p.UpdatedAtUtc}).ToListAsync();
    var stats=await new RestaurantStatisticsService(db).Paid(db.tblBranch).Where(p=>p.Id==id).Select(p=>new{p.Id,p.Revenue,p.Payable,p.PointsEarned,p.PointsUsed,p.Promotion}).ToListAsync();
    return JsonSerializer.Serialize(new{order.PaymentTime,order.PaymentMethod,order.TotalAmount,order.TotalCost,order.RedeemAmount,order.PointsEarned,order.PointsRedeemed,order.Status,Receipts=receipts.Select(p=>new{p.Id,p.Amount,p.PaymentMethod,p.Status,p.CreatedAtUtc,p.ConfirmedAtUtc,p.Evidence,p.ActorId}),Points=points.Select(p=>new{p.ReferenceId,p.ChangeType,p.Points}),Promotion=promotion,Stats=stats});
}
if(!httpOnly)
{
var id=await Order(true);var receipt=await Collect(id,490000);var financial=await Financial(id);
var request=Guid.NewGuid();var audit=await Adjust(id,receipt,LedgerMethod.BankTransfer,0,request);
Check(await Financial(id)==financial,"Cash->Bank preserves original receipt, Paid, points, promotion and revenue");
await using(var db=new LedgerFixture(options)){var a=await db.OrderPaymentAdjustments.SingleAsync(a=>a.Id==audit);Check(a.ActorId==11&&a.Amount==490000&&a.BeforeMethod==LedgerMethod.Cash&&a.AfterMethod==LedgerMethod.BankTransfer&&a.Revision==1,"audit authoritative actor, amount and before/after");}
Check(await Adjust(id,receipt,LedgerMethod.BankTransfer,0,request)==audit,"same request replay returns original audit");
await Deny(()=>Adjust(id,receipt,LedgerMethod.Cash,1,request),"request key changed payload rejected");
await Adjust(id,receipt,LedgerMethod.Cash,1);Check(await Financial(id)==financial,"Bank->Cash preserves financial snapshot");
await using(var db=new LedgerFixture(options))Check((await Service(db).ReadAsync(User(),id))!.AdjustmentOptions[receipt].Allowed,"shared GET policy enables valid manual adjustment");
await Deny(()=>Adjust(id,receipt,LedgerMethod.BankTransfer,2,reason:" "),"blank reason rejected");
await Deny(()=>Adjust(id,receipt,LedgerMethod.BankTransfer,2,evidence:" "),"missing evidence rejected");
await Deny(()=>Adjust(id,receipt,LedgerMethod.BankTransfer,2,actor:16),"explicit adjust permission required");
await Deny(()=>Adjust(id,receipt,LedgerMethod.BankTransfer,2,actor:15),"wrong branch denied at server");
await Deny(()=>Adjust(id,receipt,LedgerMethod.BankTransfer,2,actor:20),"Customer denied");
await using(var db=new LedgerFixture(options))Check((await Service(db).ReadAsync(User(16),id))!.AdjustmentOptions[receipt].Code=="PERMISSION_DENIED","GET shows specific missing-permission reason");
DateTime first;await using(var db=new LedgerFixture(options))first=(await db.OrderPayments.FindAsync(receipt))!.ConfirmedAtUtc!.Value;
clock.Now=new DateTimeOffset(first,TimeSpan.Zero).AddMinutes(60);await Adjust(id,receipt,LedgerMethod.BankTransfer,2);Check(await Financial(id)==financial,"exact 60 minute inclusive adjustment");
clock.Now=clock.Now.AddTicks(1);await Deny(()=>Adjust(id,receipt,LedgerMethod.Cash,3),"60 minutes plus tick rejected");
await using(var db=new LedgerFixture(options))Check((await Service(db).ReadAsync(User(),id))!.AdjustmentOptions[receipt].Code=="WINDOW_EXPIRED","GET precise expiry notice shared with POST");
Check(await Adjust(id,receipt,LedgerMethod.BankTransfer,0,request)==audit,"replay after expiry never appends or resets deadline");
clock.Now=DateTimeOffset.UtcNow;
foreach(var state in new[]{"Finished","Cancelled","TimeOut","Void","Pending"})
{
    var order=await Order();var p=await Collect(order,state=="Pending"?200000:500000);
    await using(var db=new LedgerFixture(options))
    {
        var o=await db.tblOrder.Include(o=>o.Booking).SingleAsync(o=>o.IdOrder==order);
        if(state is "Finished" or "Cancelled"){o.Booking.isActive=false;o.Booking.IdStatus=state=="Finished"?4:3;if(state=="Finished")o.Booking.ServiceEndedAtUtc=DateTime.UtcNow;}
        // Money/void guard deliberately prevents ordinary writer mutation; raw fixture SQL below
        // sets the synthetic invalid header only, never changes source policy.
        if(state is "Finished" or "Cancelled")await db.SaveChangesAsync();
        if(state=="TimeOut")await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.tblOrder SET TimeOut={DateTime.Now} WHERE IdOrder={order}");
        if(state=="Void")await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.tblOrder SET VoidedAtUtc={DateTime.UtcNow},VoidedByUserId=11,VoidReason=N'Fixture void' WHERE IdOrder={order}");
    }
    if(state=="Finished"){await Adjust(order,p,LedgerMethod.BankTransfer,0);Check(true,"Finished Booking eligible when Order finance not closed");}
    else await Deny(()=>Adjust(order,p,LedgerMethod.BankTransfer,0),"invalid state denied: "+state);
}
foreach(var flagName in new[]{"Disputed","Refunded","Reconciled","Closed"})
{
    var order=await Order();var p=await Collect(order,500000);await using(var db=new LedgerFixture(options)){var row=await db.OrderPayments.FindAsync(p);if(flagName=="Disputed")row!.IsDisputed=true;if(flagName=="Refunded")row!.RefundedAtUtc=DateTime.UtcNow;if(flagName=="Reconciled")row!.ReconciledAtUtc=DateTime.UtcNow;if(flagName=="Closed")row!.ClosedAtUtc=DateTime.UtcNow;await db.SaveChangesAsync();}
    await Deny(()=>Adjust(order,p,LedgerMethod.BankTransfer,0),"locked receipt denied: "+flagName);
}
var raceOrder=await Order();var raceReceipt=await Collect(raceOrder,500000);
async Task<bool> RaceAdjust(){try{await Adjust(raceOrder,raceReceipt,LedgerMethod.BankTransfer,0);return true;}catch(Exception ex)when(ex is InvalidOperationException or DbUpdateException or SqlException){return false;}}
Check((await Task.WhenAll(RaceAdjust(),RaceAdjust())).Count(x=>x)==1,"concurrent revision writers append once");
var replayOrder=await Order();var replayReceipt=await Collect(replayOrder,500000);var replayKey=Guid.NewGuid();
var repeated=await Task.WhenAll(Adjust(replayOrder,replayReceipt,LedgerMethod.BankTransfer,0,replayKey),Adjust(replayOrder,replayReceipt,LedgerMethod.BankTransfer,0,replayKey));
Check(repeated[0]==repeated[1],"concurrent identical request one audit id");
await using(var db=new LedgerFixture(options)){var a=await db.OrderPaymentAdjustments.FirstAsync();a.Reason="overwrite";await Deny(()=>db.SaveChangesAsync(),"audit UPDATE blocked");}
await using(var db=new LedgerFixture(options)){var a=await db.OrderPaymentAdjustments.FirstAsync();db.Remove(a);await Deny(()=>Task.FromResult(db.SaveChanges()),"audit DELETE blocked sync");}
await ProviderChecks.RunAsync(options,config,flag,clock,Order,Collect,Check);
}
var httpOrder=await Order();var httpReceipt=await Collect(httpOrder,500000);
await HttpChecks.RunAsync(options,config,flag,clock,httpOrder,httpReceipt,Check);
Console.WriteLine($"PASS: {count} focused P3.1 SQL assertions. Fixture retained: {name}. No prior fixture, Production or provider network accessed.");
Directory.CreateDirectory("docs/runtime");await File.WriteAllTextAsync("docs/runtime/PaymentAdjustmentP31Fixture"+(httpOnly?"Http":"")+".json",JsonSerializer.Serialize(new{Database=name,Server=target.DataSource,CompletedUtc=DateTime.UtcNow,Assertions=count},new JsonSerializerOptions{WriteIndented=true}));
