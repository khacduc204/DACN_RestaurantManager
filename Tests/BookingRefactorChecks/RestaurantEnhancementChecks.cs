using System.Security.Claims;
using System.Text.Json;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using System.Net;
using System.Text.RegularExpressions;

internal static class RestaurantEnhancementChecks
{
    private static int count;
    private static void Check(bool value, string name) { if (!value) throw new Exception("Enhancement: " + name); count++; }
    private static async Task Reject(Func<Task> action, string name)
    { try { await action(); } catch (Exception ex) when (ex is OrderValueException or UnauthorizedAccessException or PromotionSchemaUnavailableException) { count++; return; } throw new Exception("Expected rejection: " + name); }
    private static ClaimsPrincipal Caller(int id = 1, string role = "Admin") => new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,id.ToString()), new(ClaimTypes.Role,role)],"fixture"));
    private static IConfigurationRoot Config(string? database = null) => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> {
        ["Security:SuperAdminUserIds:0"]="1", ["PaymentDemo:Enabled"]="true", ["PaymentDemo:IsolatedFixture"]="true",
        ["PaymentDemo:Outcome"]="Success", ["PaymentDemo:Database"]=database, ["PaymentDemo:Server"]=@"(localdb)\MSSQLLocalDB" }).Build();
    private static TenderPaymentService Service(KDContext db, IConfiguration config, FakeClock clock, string environment = "Demo") =>
        new(db, new AccessControl(db,config),new PaymentDemoGate(config,new FixtureEnvironment {EnvironmentName=environment}),
            PromotionCustomerUsageChecks.Settlement(db),clock,NullLogger<TenderPaymentService>.Instance);
    private static async Task Seed(KDContext db)
    {
        await PromotionCustomerUsageChecks.Fixtures(db);
        (await db.tblRole.SingleAsync()).RoleName="Admin";
        (await db.tblPromotion.SingleAsync()).MaxUsesPerCustomer=100;
        db.AddRange(new tblRole {IdRole=2,RoleName="Staff"},new tblRole {IdRole=3,RoleName="Manager"},
            new tblBooking_status {IdStatus=2,StatusName="Đang phục vụ",isActive=true},new tblBooking_status {IdStatus=3,StatusName="Đã hủy",isActive=true},
            new tblMenuCategory {IdCategory=1,Title="Fixture",IsActive=true},new tblMenuItem {IdMenuItem=1,IdCategory=1,Title="Fixture meal",Price=100000,IsActive=true});
        (await db.tblUser.FindAsync(2))!.IdRole=2; (await db.tblUser.FindAsync(3))!.IdRole=3;
        db.AddRange(new tblUserBranch {IdUser=2,IdBranch=1,IsActive=true},new tblUserBranch {IdUser=3,IdBranch=1,IsActive=true});
        foreach (var role in new[] {2,3}) foreach (var key in new[] {PermissionKeys.BookingManagement,PermissionKeys.BookingManagement+".settle"})
            db.Add(new tblRolePermission {IdRole=role,PermissionKey=key,IsAllowed=true});
        await db.SaveChangesAsync();
    }
    public static async Task RunAsync()
    {
        var options=new DbContextOptionsBuilder<KDContext>().UseInMemoryDatabase("Enhancement-"+Guid.NewGuid()).ReplaceService<IDbContextTransactionManager,MemoryTransactions>().Options;
        await using var db=new MemoryDb(options);await Seed(db);var config=Config();var clock=new FakeClock();var service=Service(db,config,clock);
        async Task<tblOrder> Order()=>await PromotionCustomerUsageChecks.Order(db);
        var cash=await Order();var cashKey=Guid.NewGuid();await service.CollectAsync(Caller(),cash.IdOrder,100000,0,cashKey);
        Check(cash.PaymentTime.HasValue && await db.PaymentTenders.CountAsync(p=>p.IdOrder==cash.IdOrder)==1,"full demo Cash through settlement");
        var paidTime=cash.PaymentTime;await service.CollectAsync(Caller(),cash.IdOrder,100000,0,cashKey);
        Check(await db.PaymentTenders.CountAsync(p=>p.IdOrder==cash.IdOrder)==1 && cash.PaymentTime==paidTime,"repeated payment key idempotent, original paid clock unchanged");
        await Reject(()=>service.CollectAsync(Caller(),cash.IdOrder,100000,0,Guid.NewGuid()),"cannot pay Paid twice");
        var receipt=await db.PaymentTenders.SingleAsync(p=>p.IdOrder==cash.IdOrder);var originalMethod=receipt.Method;
        var adjustKey=Guid.NewGuid();await service.AdjustAsync(Caller(),cash.IdOrder,receipt.Id,TenderMethod.AtmTest,0,adjustKey,"Sửa phân loại demo",null);
        await service.AdjustAsync(Caller(),cash.IdOrder,receipt.Id,TenderMethod.AtmTest,0,adjustKey,"Sửa phân loại demo",null);
        Check(await db.PaymentMethodAdjustments.CountAsync(p=>p.PaymentId==receipt.Id)==1 && receipt.Method==originalMethod && receipt.Amount==100000 && cash.PaymentTime==paidTime,"audit append, immutable receipt/amount/time, repeat idempotent");
        await Reject(()=>service.AdjustAsync(Caller(),cash.IdOrder,receipt.Id,TenderMethod.Cash,0,Guid.NewGuid(),"stale revision",null),"stale revision rejected");
        await service.AdjustAsync(Caller(),cash.IdOrder,receipt.Id,TenderMethod.Cash,1,Guid.NewGuid(),"lần 2",null);
        Check(await db.PaymentMethodAdjustments.CountAsync(p=>p.PaymentId==receipt.Id)==2,"all adjustment revisions retained");
        clock.Advance(TimeSpan.FromMinutes(61));await Reject(()=>service.AdjustAsync(Caller(),cash.IdOrder,receipt.Id,TenderMethod.AtmTest,2,Guid.NewGuid(),"late",null),"server 60-minute deadline");clock.Reset();
        receipt.RefundedAtUtc=clock.GetUtcNow().UtcDateTime;await db.SaveChangesAsync();
        await Reject(()=>service.AdjustAsync(Caller(),cash.IdOrder,receipt.Id,TenderMethod.AtmTest,2,Guid.NewGuid(),"refund",null),"refunded receipt cannot adjust");receipt.RefundedAtUtc=null;receipt.IsDisputed=true;await db.SaveChangesAsync();
        await Reject(()=>service.AdjustAsync(Caller(),cash.IdOrder,receipt.Id,TenderMethod.AtmTest,2,Guid.NewGuid(),"dispute",null),"disputed receipt cannot adjust");receipt.IsDisputed=false;await db.SaveChangesAsync();
        await Reject(()=>service.AdjustAsync(Caller(2,"Staff"),cash.IdOrder,receipt.Id,TenderMethod.AtmTest,2,Guid.NewGuid(),"no grant",null),"settlement grant does not grant adjustment");
        db.Add(new tblRolePermission {IdRole=3,PermissionKey=PermissionKeys.BookingManagement+".adjust",IsAllowed=true});await db.SaveChangesAsync();
        var branchTwo=await PromotionCustomerUsageChecks.Order(db,branch:2);
        await Reject(()=>service.CollectAsync(Caller(3,"Manager"),branchTwo.IdOrder,100000,0,Guid.NewGuid()),"Manager cannot collect other branch");
        await Reject(()=>service.AdjustAsync(Caller(3,"Manager"),branchTwo.IdOrder,receipt.Id,TenderMethod.AtmTest,0,Guid.NewGuid(),"foreign",null),"Payment/Order substitution cannot cross branch");
        await Reject(()=>Service(db,config,clock,"Production").CollectAsync(Caller(),branchTwo.IdOrder,100000,0,Guid.NewGuid()),"Production rejects even Enabled true");
        config["PaymentDemo:Enabled"]="false";await Reject(()=>service.CollectAsync(Caller(),branchTwo.IdOrder,100000,0,Guid.NewGuid()),"disabled configuration rejected server-side");config["PaymentDemo:Enabled"]="true";
        foreach(var (outcome,state) in new[]{("Failure",TenderState.Failed),("Cancel",TenderState.Cancelled),("Pending",TenderState.Pending)})
        {
            config["PaymentDemo:Outcome"]=outcome;var order=await Order();await service.CollectAsync(Caller(),order.IdOrder,0,100000,Guid.NewGuid());
            var part=await db.PaymentTenders.SingleAsync(p=>p.IdOrder==order.IdOrder);
            Check(part.State==state && !order.PaymentTime.HasValue && OrderRevenue.RecordedAmount(order,[])==null,outcome+" does not mark Paid or revenue");
            await Reject(()=>service.AdjustAsync(Caller(),order.IdOrder,part.Id,TenderMethod.Cash,0,Guid.NewGuid(),"invalid state",null),outcome+" cannot adjust");
            if(state==TenderState.Pending)
            {
                await Reject(()=>service.CollectAsync(Caller(),order.IdOrder,100000,0,Guid.NewGuid()),"Pending blocks second collection");
                config["PaymentDemo:Outcome"]="Success";await service.ResolveAsync(Caller(),order.IdOrder,part.Id);await service.ResolveAsync(Caller(),order.IdOrder,part.Id);
                Check(order.PaymentTime.HasValue && await db.PaymentTenders.CountAsync(p=>p.IdOrder==order.IdOrder)==1,"server-resolved Pending successful exactly once");
            }
        }
        config["PaymentDemo:Outcome"]="Failure";var mixed=await Order();await service.CollectAsync(Caller(),mixed.IdOrder,40000,60000,Guid.NewGuid());
        Check(!mixed.PaymentTime.HasValue && await db.PaymentTenders.Where(p=>p.IdOrder==mixed.IdOrder&&p.State==TenderState.Succeeded).SumAsync(p=>p.Amount)==40000,"mixed ATM failure preserves earlier Cash and leaves debt");
        await Reject(()=>service.CollectAsync(Caller(),mixed.IdOrder,60001,0,Guid.NewGuid()),"over remaining debt rejected");
        var proof=(await BookingReadModels.OrdersAsync(db,PromotionCustomerUsageChecks.Settlement(db),[mixed.Booking])).Single(p=>p.Id==mixed.IdOrder);
        Check(proof.Readiness==OrderReadiness.Pending,"partial success locks items/cancel/legacy payment");
        config["PaymentDemo:Outcome"]="Success";await service.CollectAsync(Caller(),mixed.IdOrder,0,60000,Guid.NewGuid());
        Check(mixed.PaymentTime.HasValue&&await db.PaymentTenders.CountAsync(p=>p.IdOrder==mixed.IdOrder)==3,"mixed final collection settles only when success sum equals payable");
        var mixedRow=await db.PaymentTenders.SingleAsync(p=>p.IdOrder==mixed.IdOrder&&p.Method==TenderMethod.AtmTest&&p.State==TenderState.Succeeded);
        await service.AdjustAsync(Caller(),mixed.IdOrder,mixedRow.Id,TenderMethod.Cash,0,Guid.NewGuid(),"một khoản",null);
        Check(await db.PaymentMethodAdjustments.CountAsync(p=>p.IdOrder==mixed.IdOrder)==1 && await db.PaymentTenders.Where(p=>p.IdOrder==mixed.IdOrder&&p.State==TenderState.Succeeded).SumAsync(p=>p.Amount)==100000,"adjust one split tender only; sum unchanged");
        Check(OrderRevenue.RecordedAmount(mixed,[])==null && !await new RestaurantStatisticsService(db).Paid(db.tblBranch).AnyAsync(p=>p.Id==mixed.IdOrder),"demo success excluded from real revenue");
        var promotionOrder=await Order();await new OrderPromotionService(db,PromotionCustomerUsageChecks.Settlement(db)).ApplyAsync(promotionOrder.IdOrder,"LIMIT");clock.Reset();
        config["PaymentDemo:Outcome"]="Failure";await service.CollectAsync(Caller(),promotionOrder.IdOrder,0,90000,Guid.NewGuid());
        Check((await db.tblPromotionUsage.SingleAsync(p=>p.IdOrder==promotionOrder.IdOrder)).State==PromotionUsageState.Released,"failed only promotion attempt releases hold, not redeemed");
        config["PaymentDemo:Outcome"]="Success";await service.CollectAsync(Caller(),promotionOrder.IdOrder,0,90000,Guid.NewGuid());
        Check(promotionOrder.TotalAmount==100000&&promotionOrder.PromotionDiscountAmount==10000&&promotionOrder.PayableAmount==90000&&(await db.tblPromotionUsage.SingleAsync(p=>p.IdOrder==promotionOrder.IdOrder)).State==PromotionUsageState.Redeemed,"promo redeemed only on successful final settlement, formula unchanged");
        db.Add(new tblMembershipCard {IdCustomer=1,CardNumber="DEMO-ONLY",Status="Active",Points=100,CreatedDate=DateTime.Now});await db.SaveChangesAsync();
        var pointsOrder=await Order();await new OrderPromotionService(db,PromotionCustomerUsageChecks.Settlement(db)).ApplyAsync(pointsOrder.IdOrder,"LIMIT");
        pointsOrder.PointsRedeemed=20;pointsOrder.RedeemAmount=20000;await db.SaveChangesAsync();clock.Reset();
        await service.CollectAsync(Caller(),pointsOrder.IdOrder,0,70000,Guid.NewGuid());
        Check(pointsOrder.PayableAmount==70000&&pointsOrder.PointsEarned==7&&await db.tblPointHistory.CountAsync(h=>h.ReferenceId==pointsOrder.IdOrder&&h.ChangeType=="Use")==1,"promotion before redemption; earn seven points on actual 70000, spend once");
        await BookingCases(db,config);
        await TotalQuotaCases(db);
        var httpOrder=await Order();
        await HttpCases(options,config,httpOrder.IdOrder);
        Console.WriteLine($"PASS: {count} enhancement/payment/correction/cancellation/counter assertions, InMemory fixture only.");
    }
    private static async Task TotalQuotaCases(KDContext db)
    {
        var program=new tblPromotion {Code="TOTAL",Name="Total cap",DiscountType=PromotionDiscountType.Percentage,PercentValue=10,
            MaxTotalUses=1,ApplyToAllBranches=true,IsActive=true,StartAtUtc=DateTime.UtcNow.AddDays(-1),EndAtUtc=DateTime.UtcNow.AddDays(1),CreatedAtUtc=DateTime.UtcNow};
        db.Add(program);await db.SaveChangesAsync();
        var settlement=PromotionCustomerUsageChecks.Settlement(db);var service=new OrderPromotionService(db,settlement);var usage=new PromotionUsageService(db,settlement);
        var first=await PromotionCustomerUsageChecks.Order(db);var second=await PromotionCustomerUsageChecks.Order(db,customer:2);
        await service.ApplyAsync(first.IdOrder,"TOTAL");await service.ApplyAsync(second.IdOrder,"TOTAL");
        await using(var tx=await PaymentTransaction.BeginAsync(db)){await usage.ReserveAsync(first);await tx.CommitAsync();}
        await Reject(()=>usage.CheckAvailableAsync(program.IdPromotion,2),"program-wide limit blocks another customer, per-customer unlimited");
        var summary=await usage.SummaryAsync(program.IdPromotion);Check(summary.Occupied==1&&summary.Remaining==0&&summary.Redeemed==0,"hold consumes total quota but not Redeemed");
        await using(var tx=await PaymentTransaction.BeginAsync(db)){await usage.ReleaseAsync(first.IdOrder);await tx.CommitAsync();}
        await usage.CheckAvailableAsync(program.IdPromotion,2);
        Check((await usage.SummaryAsync(program.IdPromotion)).Remaining==1,"verified release restores total availability");
        await using(var tx=await PaymentTransaction.BeginAsync(db)){await usage.ReserveAsync(second);second.TotalCost=second.PayableAmount;await settlement.MarkOrderPaidAsync(second,"Tiền mặt");await tx.CommitAsync();}
        await Reject(()=>usage.CheckAvailableAsync(program.IdPromotion,1),"Redeemed consumes total cap once across customers");
        Check((await usage.SummaryAsync(program.IdPromotion)).Redeemed==1,"only success Redeemed");
    }
    private static async Task BookingCases(KDContext db,IConfiguration config)
    {
        using var services=new ServiceCollection().AddSingleton(config).BuildServiceProvider();
        BookingsController Controller()=>new(db,NullLogger<BookingsController>.Instance,new SilentNotifications(),PromotionCustomerUsageChecks.Settlement(db)) {
            Url=new FixtureUrl(),ControllerContext=new ControllerContext {HttpContext=new DefaultHttpContext {RequestServices=services,User=Caller()}} };
        bool Success(IActionResult value)=>value is JsonResult j&&JsonSerializer.SerializeToElement(j.Value).TryGetProperty("success",out var flag)&&flag.GetBoolean();
        var noOrder=new tblBooking {IdBranch=1,IdCustomer=1,IdStatus=1,isActive=true,BookingDate=BookingSchedule.VietnamNow.Date.AddDays(1),TimeSlot="18:00"};db.Add(noOrder);await db.SaveChangesAsync();
        Check(Success(await Controller().Cancel(new BookingCancelRequest {BookingId=noOrder.IdBooking,Reason="khách nhờ hủy"},config)),"unassigned no-Order cancellation audited");
        var meal=await PromotionCustomerUsageChecks.Order(db);var lines=meal.tblOrder_detail.Count;
        Check(Success(await Controller().Cancel(new BookingCancelRequest {BookingId=meal.IdBooking!.Value,Reason="khách nhờ hủy"},config)),"unassigned meal Booking can cancel with permissions");
        Check(meal.HasVoidMarker&&meal.tblOrder_detail.Count==lines&&await db.tblOrder_cancelled.AnyAsync(c=>c.IdOrder==meal.IdOrder),"void keeps Order/items and writes Order audit");
        var evidence=(await BookingReadModels.OrdersAsync(db,PromotionCustomerUsageChecks.Settlement(db),[meal.Booking])).Single(p=>p.Id==meal.IdOrder);
        Check(evidence.Readiness==OrderReadiness.Voided,"new unserved void has matching Booking/Order audit proof");
        var assigned=new tblBooking {IdBranch=1,IdStatus=1,isActive=true,IdTable=99,BookingDate=BookingSchedule.VietnamNow.Date.AddDays(1),TimeSlot="18:00"};
        Check(BookingCancellationPolicy.CanRequest(assigned,false,BookingSchedule.VietnamNow)&&!BookingCancellationPolicy.CanRequest(assigned,true,BookingSchedule.VietnamNow),"staff can accept customer cancellation before check-in but cannot forge early no-show");
        assigned.BookingDate=BookingSchedule.VietnamNow.Date.AddDays(-1);
        Check(BookingCancellationPolicy.CanRequest(assigned,true,BookingSchedule.VietnamNow)&&BookingCancellationPolicy.CanRequest(assigned,false,BookingSchedule.VietnamNow),"overdue permits no-show or explicit customer request before service");
        var noShowConfig=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{["BookingCancellation:NoShowEnabled"]="false"}).Build();
        Check(!BookingCancellationPolicy.CanRequest(assigned,true,BookingSchedule.VietnamNow,noShowConfig),"configured no-show disable is enforced");
        assigned.IdStatus=2;assigned.ServiceStartedAtUtc=DateTime.UtcNow;
        Check(!BookingCancellationPolicy.CanRequest(assigned,true,BookingSchedule.VietnamNow),"Serving never cancelled as no-show");
        var paid=await PromotionCustomerUsageChecks.Order(db);paid.PaymentMethod="Tiền mặt";paid.PaymentTime=DateTime.Now;paid.TotalCost=100000;await db.SaveChangesAsync();var paidTime=paid.PaymentTime;
        Check(Success(await Controller().Cancel(new BookingCancelRequest {BookingId=paid.IdBooking!.Value,Reason="hủy phần đặt bàn, cần đối soát hoàn tiền riêng"},config))&&paid.PaymentTime==paidTime&&!paid.HasVoidMarker,"Paid Booking cancellation keeps paid Order, never refunds");
        var serving=await PromotionCustomerUsageChecks.Order(db);serving.Booking.IdStatus=2;serving.Booking.ServiceStartedAtUtc=DateTime.UtcNow;await db.SaveChangesAsync();
        Check(await Controller().Cancel(new BookingCancelRequest {BookingId=serving.IdBooking!.Value,Reason="không hợp lệ"},config) is ConflictObjectResult,"Serving cancellation POST rejected");
        var before=await db.tblOrder.CountAsync();
        Check(Success(await Controller().Create(new BookingCreateRequest {BranchId=1,CustomerId=1,BookingDate=BookingSchedule.VietnamNow.Date.AddDays(1),TimeSlot="18:30",NumberGuests=2})),"counter reservation-only saves");
        Check(await db.tblOrder.CountAsync()==before,"counter no dishes creates no Order");
        Check(Success(await Controller().Create(new BookingCreateRequest {BranchId=1,CustomerId=1,BookingDate=BookingSchedule.VietnamNow.Date.AddDays(1),TimeSlot="19:00",NumberGuests=2,Items=[new(){MenuItemId=1,Quantity=2}],PromotionCode="LIMIT"})),"counter with dishes applies shared promotion rules");
        var last=await db.tblOrder.OrderByDescending(o=>o.IdOrder).FirstAsync();Check(last.TotalAmount==200000&&last.PromotionDiscountAmount==20000&&last.PayableAmount==180000,"counter totals use snapshots, no duplicate formula");
    }
    public static async Task RunSqlAsync()
    {
        var database="KD_Demo_Isolated_"+Guid.NewGuid().ToString("N");Console.WriteLine("Confirmed isolated SQL fixture: "+database);
        var builder=new SqlConnectionStringBuilder {DataSource=@"(localdb)\MSSQLLocalDB",InitialCatalog="master",IntegratedSecurity=true,TrustServerCertificate=true,Pooling=false};
        await using(var master=new SqlConnection(builder.ConnectionString)){await master.OpenAsync();await using var cmd=master.CreateCommand();cmd.CommandText=$"CREATE DATABASE [{database}]";await cmd.ExecuteNonQueryAsync();}
        builder.InitialCatalog=database;var options=new DbContextOptionsBuilder<KDContext>().UseSqlServer(builder.ConnectionString).Options;int id;
        await using(var db=new SqlFixture(options))
        {
            foreach(var batch in System.Text.RegularExpressions.Regex.Split(db.Database.GenerateCreateScript(),@"(?im)^\s*GO\s*$"))if(!string.IsNullOrWhiteSpace(batch))await db.Database.ExecuteSqlRawAsync(batch);
            await Seed(db);id=(await PromotionCustomerUsageChecks.Order(db)).IdOrder;
        }
        var config=Config(database);var barrier=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var request=Guid.NewGuid();
        async Task<bool> Collect(Guid key){await barrier.Task;await using var db=new SqlFixture(options);try{await Service(db,config,new FakeClock()).CollectAsync(Caller(),id,40000,60000,key);return true;}catch(OrderValueException){return false;}}
        var tasks=new[]{Collect(request),Collect(request)};barrier.SetResult();var repeated=await Task.WhenAll(tasks);
        Check(repeated.All(x=>x),"SQL repeated simultaneous payment requests return one committed result");
        Guid paymentId;
        await using(var db=new SqlFixture(options)){Check(await db.PaymentTenders.CountAsync(p=>p.IdOrder==id)==2&&await db.tblOrder.AnyAsync(o=>o.IdOrder==id&&o.PaymentTime!=null),"SQL exactly two split receipts, one Paid transition");paymentId=await db.PaymentTenders.Where(p=>p.IdOrder==id&&p.Method==TenderMethod.AtmTest).Select(p=>p.Id).SingleAsync();}
        async Task<bool> Adjust(){await using var db=new SqlFixture(options);try{await Service(db,config,new FakeClock()).AdjustAsync(Caller(),id,paymentId,TenderMethod.Cash,0,Guid.NewGuid(),"concurrent correction",null);return true;}catch(OrderValueException){return false;}}
        var corrected=await Task.WhenAll(Adjust(),Adjust());Check(corrected.Count(x=>x)==1,"SQL concurrent stale-revision correction has one winner");
        await using(var db=new SqlFixture(options)) Check(await db.PaymentMethodAdjustments.CountAsync(p=>p.PaymentId==paymentId)==1&&await db.PaymentTenders.Where(p=>p.IdOrder==id&&p.State==TenderState.Succeeded).SumAsync(p=>p.Amount)==100000,"SQL audit append and money unchanged under contention");
        int competingId;await using(var db=new SqlFixture(options))competingId=(await PromotionCustomerUsageChecks.Order(db)).IdOrder;
        async Task<bool> Compete(){await using var db=new SqlFixture(options);try{await Service(db,config,new FakeClock()).CollectAsync(Caller(),competingId,100000,0,Guid.NewGuid());return true;}catch(OrderValueException){return false;}}
        var competing=await Task.WhenAll(Compete(),Compete());Check(competing.Count(x=>x)==1,"SQL distinct simultaneous collection requests cannot overpay or pay twice");
        await using(var db=new SqlFixture(options))
        {
            var mismatch=new tblPaymentMethodAdjustment {Id=Guid.NewGuid(),PaymentId=paymentId,IdOrder=competingId,RequestKey=Guid.NewGuid(),Revision=2,
                BeforeMethod=TenderMethod.Cash,AfterMethod=TenderMethod.AtmTest,Amount=60000,ActorId=1,CreatedAtUtc=DateTime.UtcNow,Reason="fixture mismatched Order",BeforeState=TenderState.Succeeded,AfterState=TenderState.Succeeded};
            db.Add(mismatch);
            try { await db.SaveChangesAsync();throw new Exception("Composite FK accepted foreign Order"); }
            catch(DbUpdateException e) when(e.InnerException is SqlException {Number:547}) {Check(true,"SQL composite FK rejects audit PaymentId from different Order");db.ChangeTracker.Clear();}
        }
        int quotaFirst,quotaSecond;
        await using(var db=new SqlFixture(options))
        {
            db.Add(new tblPromotion {Code="SQLTOTAL",Name="Global concurrency fixture",DiscountType=PromotionDiscountType.Percentage,PercentValue=10,MaxTotalUses=1,ApplyToAllBranches=true,IsActive=true,StartAtUtc=DateTime.UtcNow.AddDays(-1),EndAtUtc=DateTime.UtcNow.AddDays(1),CreatedAtUtc=DateTime.UtcNow});await db.SaveChangesAsync();
            var first=await PromotionCustomerUsageChecks.Order(db);var second=await PromotionCustomerUsageChecks.Order(db,customer:2);
            var service=new OrderPromotionService(db,PromotionCustomerUsageChecks.Settlement(db));await service.ApplyAsync(first.IdOrder,"SQLTOTAL");await service.ApplyAsync(second.IdOrder,"SQLTOTAL");quotaFirst=first.IdOrder;quotaSecond=second.IdOrder;
        }
        async Task<bool> Reserve(int orderId){await using var db=new SqlFixture(options);try{await using var tx=await PaymentTransaction.BeginAsync(db);await PaymentTransaction.LockOrderAsync(db,orderId);var order=await db.tblOrder.Include(o=>o.Booking).SingleAsync(o=>o.IdOrder==orderId);await new PromotionUsageService(db,PromotionCustomerUsageChecks.Settlement(db)).ReserveAsync(order);await tx.CommitAsync();return true;}catch(OrderValueException){return false;}catch(SqlException e)when(e.Number==1205){return false;}}
        var globalQuota=await Task.WhenAll(Reserve(quotaFirst),Reserve(quotaSecond));Check(globalQuota.Count(x=>x)==1,"SQL program-wide last use across two customers exactly one commit");
        await using(var db=new SqlFixture(options))
        {
            var area=new tblArea {IdBranch=1,AreaName="Fixture area",isActive=true};var status=new tblTable_status {StatusName="Bàn trống",isActive=true};db.AddRange(area,status);await db.SaveChangesAsync();
            var table=new tblTable {IdArea=area.IdArea,IdStatus=status.IdStatus,TableName="Fixture table",isActive=true};db.Add(table);await db.SaveChangesAsync();
            var missed=await PromotionCustomerUsageChecks.Order(db);missed.Booking.IdTable=table.IdTable;missed.IdTable=table.IdTable;missed.Booking.BookingDate=BookingSchedule.VietnamNow.Date.AddDays(-1);missed.Booking.TimeSlot="18:00";await db.SaveChangesAsync();
            using var provider=new ServiceCollection().AddSingleton<IConfiguration>(config).BuildServiceProvider();
            var controller=new BookingsController(db,new FixtureLogger(),new SilentNotifications(),PromotionCustomerUsageChecks.Settlement(db)) {Url=new FixtureUrl(),ControllerContext=new ControllerContext{HttpContext=new DefaultHttpContext{RequestServices=provider,User=Caller()}}};
            var result=await controller.Cancel(new BookingCancelRequest {BookingId=missed.IdBooking!.Value,NoShow=true,Reason="quá giờ, đã gọi xác minh khách không đến"},config);
            Check(result is JsonResult j&&JsonSerializer.SerializeToElement(j.Value).GetProperty("success").GetBoolean()&&missed.HasVoidMarker&&await db.tblOrder_detail.AnyAsync(d=>d.IdOrder==missed.IdOrder),"SQL overdue assigned no-show cancellation retains items and atomically audits Void: "+(result is ObjectResult error?JsonSerializer.Serialize(error.Value):result.GetType().Name));
            var audit=await db.BookingCancellations.SingleAsync(c=>c.BookingId==missed.IdBooking);
            Check(audit.CancelledAtUtc==missed.VoidedAtUtc&&audit.Reason!.StartsWith(BookingCancellationPolicy.NoShowPrefix,StringComparison.Ordinal),"SQL exact UTC Booking/Order audit link and boom marker");
        }
        File.WriteAllText("docs/RestaurantEnhancementSqlEvidence.json",JsonSerializer.Serialize(new{Database=database,Server=builder.DataSource,ProductionAccess=false,RepeatedRequests=repeated,DistinctCollectionRequests=competing,ConcurrentCorrections=corrected,GlobalQuota=globalQuota,CompositeAuditFk="PASS",NoShowAssignedCancellation="PASS",Schema="Generated model on new LocalDB fixture only",MigrationsExecuted=false,EnsureCreated=false,Seeder=false,FixtureRetained=true},new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine("PASS: isolated SQL split-payment idempotency and concurrent correction; fixture retained.");
    }
    private static async Task HttpCases(DbContextOptions<KDContext> options,IConfigurationRoot config,int orderId)
    {
        async Task RunHost(string environment)
        {
            var builder=WebApplication.CreateBuilder(new WebApplicationOptions {ApplicationName=typeof(BookingsController).Assembly.FullName,ContentRootPath=Directory.GetCurrentDirectory(),EnvironmentName=environment});
            builder.Configuration.Sources.Clear();builder.Configuration.AddConfiguration(config);builder.Logging.ClearProviders();builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();builder.Services.AddHttpContextAccessor();builder.Services.AddScoped<AccessControl>();
            builder.Services.AddScoped<Microsoft.AspNetCore.Authorization.IAuthorizationHandler,PermissionHandler>();builder.Services.AddScoped<KDContext>(_=>new MemoryDb(options));
            builder.Services.AddScoped<IMembershipService,MembershipService>();builder.Services.AddSingleton<IMomoPaymentService,LocalGateway>();builder.Services.AddSingleton<IBookingNotificationService,SilentNotifications>();
            builder.Services.AddScoped<MomoSettlementService>();builder.Services.AddScoped<PromotionCatalogService>();builder.Services.AddScoped<OrderPromotionService>();builder.Services.AddScoped<PaymentDemoGate>();builder.Services.AddScoped<TenderPaymentService>();
            var clock=new FakeClock();builder.Services.AddSingleton<TimeProvider>(clock);
            builder.Services.AddControllersWithViews(o=>o.Filters.Add<AdminAccessFilter>()).AddApplicationPart(typeof(BookingsController).Assembly);
            builder.Services.AddDistributedMemoryCache();builder.Services.AddSession();builder.Services.AddAuthentication("Offline").AddScheme<AuthenticationSchemeOptions,HeaderAuthentication>("Offline",_=>{});builder.Services.AddAuthorization();
            await using var app=builder.Build();app.UseSession();app.UseRouting();app.UseAuthentication();app.UseAuthorization();app.MapControllerRoute("areas","{area:exists}/{controller=Home}/{action=Index}/{id?}");app.MapControllerRoute("default","{controller=Home}/{action=Index}/{id?}");await app.StartAsync();
            var address=new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
            using var admin=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,CookieContainer=new CookieContainer()}){BaseAddress=address};admin.DefaultRequestHeaders.Add("X-Test-Role","Admin");
            using var guest=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){BaseAddress=address};
            using var staff=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,CookieContainer=new CookieContainer()}){BaseAddress=address};staff.DefaultRequestHeaders.Add("X-Test-Role","Staff");staff.DefaultRequestHeaders.Add("X-Test-User","2");
            async Task<(string Html,string Token)> Page(HttpClient client,string path)
            {var response=await client.GetAsync(path);var html=WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());Check(response.StatusCode==HttpStatusCode.OK,"HTTP render "+path+" "+response.StatusCode);return(html,Regex.Match(html,"name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);}
            async Task<HttpResponseMessage> Post(HttpClient client,string path,string token,Dictionary<string,string> data)
            {data["__RequestVerificationToken"]=token;return await client.PostAsync(path,new FormUrlEncodedContent(data));}
            try
            {
                Check((await guest.GetAsync("/Admin/PaymentDesk?orderId="+orderId)).StatusCode!=HttpStatusCode.OK,"anonymous payment desk denied");
                if(environment=="Production")
                {
                    Check((await admin.GetAsync("/Admin/PaymentDesk?orderId="+orderId)).StatusCode==HttpStatusCode.NotFound,"Production GET disabled");
                    var cart=await Page(admin,"/Cart");var denied=await Post(admin,"/Admin/PaymentDesk/Collect",cart.Token,new(){["orderId"]=orderId.ToString(),["cash"]="1",["atm"]="0",["requestKey"]=Guid.NewGuid().ToString()});
                    Check(denied.StatusCode==HttpStatusCode.NotFound,"Production POST disabled with valid antiforgery");return;
                }
                var page=await Page(admin,"/Admin/PaymentDesk?orderId="+orderId);Check(page.Html.Contains("MÔ PHỎNG")&&page.Html.Contains("ATM TEST"),"payment UI explicitly test only");
                var staffPage=await Page(staff,"/Admin/PaymentDesk?orderId="+orderId);
                Check((await Post(staff,"/Admin/PaymentDesk/Adjust",staffPage.Token,new(){["orderId"]=orderId.ToString(),["paymentId"]=Guid.NewGuid().ToString(),["requestKey"]=Guid.NewGuid().ToString(),["method"]="1",["revision"]="0",["reason"]="forged"})).StatusCode==HttpStatusCode.Forbidden,"HTTP Staff without adjustment grant denied");
                config["PaymentDemo:Outcome"]="Pending";
                var requested=await Post(admin,"/Admin/PaymentDesk/Collect",page.Token,new(){["orderId"]=orderId.ToString(),["cash"]="0",["atm"]="100000",["requestKey"]=Guid.NewGuid().ToString(),["result"]="Success",["State"]="1"});
                Check(requested.StatusCode==HttpStatusCode.Redirect,"HTTP collection routed through service");Guid paymentId;
                await using(var db=new MemoryDb(options)){var payment=await db.PaymentTenders.SingleAsync(p=>p.IdOrder==orderId);paymentId=payment.Id;Check(payment.State==TenderState.Pending&&!await db.tblOrder.AnyAsync(o=>o.IdOrder==orderId&&o.PaymentTime!=null),"client Success field cannot override server Pending");}
                config["PaymentDemo:Outcome"]="Success";
                await Post(admin,"/Admin/PaymentDesk/Resolve",page.Token,new(){["orderId"]=orderId.ToString(),["paymentId"]=paymentId.ToString()});
                var paid=await Page(admin,"/Admin/PaymentDesk?orderId="+orderId);Check(paid.Html.Contains("Điều chỉnh phương thức kế toán"),"paid tender exposes audited correction UI");
                var current=await Page(admin,"/Admin/Bookings/CurrentOrder?orderId="+orderId);
                Check(current.Html.Contains("Lịch sử từng khoản thu · MÔ PHỎNG"),"Order detail embeds branch-scoped tender history");
                var invoiceBefore=await Page(admin,"/Admin/Bookings/Invoice?orderId="+orderId);
                await Post(admin,"/Admin/PaymentDesk/Adjust",paid.Token,new(){["orderId"]=orderId.ToString(),["paymentId"]=paymentId.ToString(),["requestKey"]=Guid.NewGuid().ToString(),["method"]="0",["revision"]="0",["reason"]="Sửa phân loại kế toán demo"});
                var invoiceAfter=await Page(admin,"/Admin/Bookings/Invoice?orderId="+orderId);
                Check(invoiceBefore.Html.Contains("DEMO / ATM TEST")&&invoiceAfter.Html.Contains("DEMO / ATM TEST")&&invoiceAfter.Html.Contains("HÓA ĐƠN MÔ PHỎNG"),"correction leaves original invoice method intact and explicitly simulated");
                clock.Advance(TimeSpan.FromMinutes(61));
                await Post(admin,"/Admin/PaymentDesk/Adjust",paid.Token,new(){["orderId"]=orderId.ToString(),["paymentId"]=paymentId.ToString(),["requestKey"]=Guid.NewGuid().ToString(),["method"]="1",["revision"]="1",["reason"]="spoof clock",["nowUtc"]=DateTime.UtcNow.ToString("O"),["SucceededAtUtc"]=DateTime.UtcNow.ToString("O")});
                await using(var db=new MemoryDb(options))Check(await db.PaymentMethodAdjustments.CountAsync(a=>a.PaymentId==paymentId)==1,"HTTP spoofed clock cannot bypass 60 minutes");
                var expired=await Page(admin,"/Admin/PaymentDesk?orderId="+orderId);Check(!expired.Html.Contains("<summary>Điều chỉnh phương thức kế toán"),"expired UI hides correction form");
                var counter=await Page(admin,"/Admin/Bookings/Counter");
                int promotionId;await using(var db=new MemoryDb(options))promotionId=await db.tblPromotion.Where(p=>p.Code=="LIMIT").Select(p=>p.IdPromotion).SingleAsync();
                var promotion=await Page(admin,"/Admin/Promotion/Details/"+promotionId);
                Check(promotion.Html.Contains("Lượt đã ghi nhận sau thanh toán"),"full-schema promotion detail shows ledger states separately");
                var quote=await Post(admin,"/Admin/Bookings/CounterQuote",counter.Token,new(){["BranchId"]="1",["CustomerId"]="1",["BookingDate"]=BookingSchedule.VietnamNow.Date.AddDays(1).ToString("yyyy-MM-dd"),["TimeSlot"]="18:30",["NumberGuests"]="2",["Items[0].MenuItemId"]="1",["Items[0].Quantity"]="1",["PromotionCode"]="LIMIT"});
                var body=await quote.Content.ReadAsStringAsync();Check(quote.StatusCode==HttpStatusCode.OK&&JsonDocument.Parse(body).RootElement.GetProperty("payable").GetInt32()==90000,"counter quote POST prices and validates promotion at server: "+body);
            }
            finally{await app.StopAsync();}
        }
        await RunHost("Demo");await RunHost("Production");
    }
    private sealed class SqlFixture(DbContextOptions<KDContext> options):KDContext(options)
    {protected override void OnModelCreating(ModelBuilder m){base.OnModelCreating(m);
        // This legacy table already exists in production and is intentionally excluded from
        // migrations there. Include it ONLY when generating this new isolated fixture schema.
        m.Entity<tblOrder_cancelled>().ToTable("tblOrder_cancelled",t=>t.ExcludeFromMigrations(false));
        foreach(var t in new[]{typeof(tblRole),typeof(tblUser),typeof(tblCustomer),typeof(tblBranch),typeof(tblBooking_status),typeof(tblMenuCategory),typeof(tblMenuItem)})foreach(var p in m.Entity(t).Metadata.FindPrimaryKey()!.Properties){p.ValueGenerated=ValueGenerated.Never;p.SetValueGenerationStrategy(SqlServerValueGenerationStrategy.None);}}}
    private sealed class FakeClock:TimeProvider {private DateTimeOffset now=DateTimeOffset.UtcNow;public override DateTimeOffset GetUtcNow()=>now;public void Advance(TimeSpan by)=>now+=by;public void Reset()=>now=DateTimeOffset.UtcNow;}
    private sealed class FixtureLogger:ILogger<BookingsController> {public IDisposable? BeginScope<TState>(TState state) where TState:notnull=>null;public bool IsEnabled(LogLevel level)=>true;public void Log<TState>(LogLevel level,EventId id,TState state,Exception? exception,Func<TState,Exception?,string> formatter){if(exception!=null)Console.Error.WriteLine(exception);}}
    private sealed class FixtureEnvironment:IHostEnvironment {public string EnvironmentName{get;set;}="Demo";public string ApplicationName{get;set;}="Fixture";public string ContentRootPath{get;set;}="";public IFileProvider ContentRootFileProvider{get;set;}=new NullFileProvider();}
    private sealed class FixtureUrl:IUrlHelper {public ActionContext ActionContext{get;}=new();public string? Action(Microsoft.AspNetCore.Mvc.Routing.UrlActionContext a)=>"/fixture";public string? Content(string? p)=>p;public bool IsLocalUrl(string? u)=>u?.StartsWith('/')==true;public string? Link(string? r,object? v)=>"/fixture";public string? RouteUrl(Microsoft.AspNetCore.Mvc.Routing.UrlRouteContext r)=>"/fixture";}
}
