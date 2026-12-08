using System.Security.Claims;
using System.Text.RegularExpressions;
using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.Security;
using KD_Restaurant.Options;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using KD_Restaurant.Tests;

internal static class DeliveryCodChecks
{
    public static async Task RunAsync()
    {
        var checks=0;void Check(bool ok,string label){if(!ok)throw new Exception(label);Console.WriteLine("PASS: "+label);checks++;}
        async Task Deny(Func<Task> work,string label){try{await work();}catch(Exception e) when(e is OrderValueException or UnauthorizedAccessException){Check(true,label);return;}throw new Exception("Expected denial: "+label);}
        var name="KD_DeliveryCod_Test_"+Guid.NewGuid().ToString("N");
        var cs=new SqlConnectionStringBuilder{DataSource=@"(localdb)\MSSQLLocalDB",InitialCatalog="master",IntegratedSecurity=true,TrustServerCertificate=true,Pooling=false};
        await using(var c=new SqlConnection(cs.ConnectionString))
        {await c.OpenAsync();await using var cmd=c.CreateCommand();cmd.CommandText="SELECT COUNT(*) FROM sys.databases WHERE name=@n";cmd.Parameters.AddWithValue("@n",name);if(Convert.ToInt32(await cmd.ExecuteScalarAsync())!=0)throw new Exception("Fixture exists");cmd.Parameters.Clear();cmd.CommandText=$"CREATE DATABASE [{name}]";await cmd.ExecuteNonQueryAsync();}
        cs.InitialCatalog=name;var opts=new DbContextOptionsBuilder<KDContext>().UseSqlServer(cs.ConnectionString).Options;
        int ownerId,managerId,staffId,otherCustomerId,customerId,branchId,dishId,comboId;
        var cfg=new ConfigurationBuilder().AddInMemoryCollection().Build();
        DeliveryOrderService Service(KDContext db)=>new(db,new AccessControl(db,cfg),new MembershipService(db),new MomoSettlementService(db,new NoNetwork(),new MembershipService(db)),Options.Create(new PaymentLedgerOptions{Enabled=true}),TimeProvider.System);
        ClaimsPrincipal Caller(int id,string role)=>new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,id.ToString()),new(ClaimTypes.Role,role)],"fixture"));
        await using(var db=new KDContext(opts))
        {
            await using var fixtureModel=new DeliveryCodFixtureModel(opts);
            foreach(var b in Regex.Split(fixtureModel.Database.GenerateCreateScript(),@"(?im)^\s*GO\s*$").Where(b=>!string.IsNullOrWhiteSpace(b)))await db.Database.ExecuteSqlRawAsync(b);
            db.AddRange(new tblRole{IdRole=1,RoleName="Customer"},new tblRole{IdRole=2,RoleName="Manager"},new tblRole{IdRole=3,RoleName="Staff"});
            var branch=new tblBranch{BranchName="COD synthetic",IsActive=true};var other=new tblBranch{BranchName="Other synthetic",IsActive=true};db.AddRange(branch,other);await db.SaveChangesAsync();branchId=branch.IdBranch;
            var owner=new tblUser{UserName="cod-customer",Password="not-a-real-account",IdRole=1,IsActive=true};var manager=new tblUser{UserName="cod-manager",Password="not-a-real-account",IdRole=2,IsActive=true};
            var staff=new tblUser{UserName="cod-staff",Password="not-a-real-account",IdRole=3,IsActive=true};var outsider=new tblUser{UserName="cod-other-customer",Password="not-a-real-account",IdRole=1,IsActive=true};db.AddRange(owner,manager,staff,outsider);await db.SaveChangesAsync();
            ownerId=owner.IdUser;managerId=manager.IdUser;staffId=staff.IdUser;otherCustomerId=outsider.IdUser;
            var customer=new tblCustomer{IdUser=ownerId,FullName="Synthetic COD",IsActive=true};db.AddRange(customer,new tblCustomer{IdUser=otherCustomerId,FullName="Synthetic other",IsActive=true});
            var dish=new tblMenuItem{Title="Synthetic food",Price=100000,PriceCost=40000,IsActive=true,Category=new tblMenuCategory{Title="Synthetic",IsActive=true}};db.Add(dish);
            db.AddRange(new tblBranchDeliverySetting{IdBranch=branchId,IsEnabled=true,FlatFee=30000,FreeShippingThreshold=300000},
                new tblRestaurantInfo{ResName="Synthetic",OpenTime=TimeSpan.Zero,CloseTime=new TimeSpan(23,59,59)},
                new tblUserBranch{IdUser=managerId,IdBranch=branchId,IsActive=true},new tblUserBranch{IdUser=staffId,IdBranch=other.IdBranch,IsActive=true});
            foreach(var p in new[]{"booking.manage","booking.manage.confirm","booking.manage.cancel","booking.manage.settle","booking.manage.invoice"})db.Add(new tblRolePermission{IdRole=2,PermissionKey=p,IsAllowed=true});
            db.Add(new tblRolePermission{IdRole=3,PermissionKey="booking.manage",IsAllowed=true});await db.SaveChangesAsync();customerId=customer.IdCustomer;dishId=dish.IdMenuItem;
            db.Add(new tblMembershipCard{IdCustomer=customerId,CardNumber="SYNTHETIC-COD",Points=100,Status="Active"});
            var combo=new tblCombo{Name="Synthetic combo",Price=200000,OrderTypeScope=2,IsActive=true,ApplyToAllBranches=true,Items=[new(){IdMenuItem=dishId,Quantity=2}]};db.Add(combo);
            db.Add(new tblPromotion{Code="CODTEST",Name="Synthetic delivery code",OrderTypeScope=2,ProductScope=3,IsActive=true,DiscountType=PromotionDiscountType.FixedAmount,FixedAmount=10000,StartAtUtc=DateTime.UtcNow.AddDays(-1),EndAtUtc=DateTime.UtcNow.AddDays(2),ApplyToAllBranches=true,MaxUsesPerCustomer=5,MaxTotalUses=10});await db.SaveChangesAsync();comboId=combo.IdCombo;
        }
        var ownerClaim=Caller(ownerId,"Customer");var managerClaim=Caller(managerId,"Manager");
        List<CartItem> Cart()=>[new(){IdMenuItem=dishId,Quantity=1,Price=1,OriginalPrice=1},new(){IdCombo=comboId,Quantity=1,Price=1,OriginalPrice=1}];
        DeliveryCheckoutForm Form()=>new(){BranchId=branchId,RecipientName="Synthetic receiver",Phone="0000000000",Address="LocalDB only",Points=20,PromotionCode="CODTEST",RequestKey=Guid.NewGuid()};
        async Task<T> With<T>(Func<KDContext,DeliveryOrderService,Task<T>> action){await using var db=new KDContext(opts);return await action(db,Service(db));}
        async Task<string> Version(int id)=>await With(async(db,s)=>Convert.ToBase64String((await db.OrderDeliveries.SingleAsync(d=>d.IdOrder==id)).RowVersion));
        var form=Form();var cart=Cart();var quote=await With((db,s)=>s.QuoteAsync(ownerClaim,form,cart));
        Check(quote.Goods==300000&&quote.Promotion==10000&&quote.Redeem==20000&&quote.Fee==30000&&quote.Payable==300000,"server ignores forged cart prices; food-only reductions and fee threshold");
        var id=await With((db,s)=>s.CreateAsync(ownerClaim,form,cart,quote));
        await With(async(db,s)=>{
            var controller=new KD_Restaurant.Areas.Admin.Controllers.DeliveryController(db,new AccessControl(db,cfg),s)
                {ControllerContext=new ControllerContext{HttpContext=new DefaultHttpContext{User=managerClaim}}};
            var result=(ViewResult)await controller.Index("Synthetic receiver",branchId,DeliveryState.AwaitingAcceptance,1);
            var deliveries=(List<tblOrderDelivery>)result.Model!;
            Check(deliveries.Count==1&&deliveries[0].IdOrder==id,"Admin Delivery Index executes filtered no-tracking SQL without Include cycle");
            Check(deliveries[0].Order.PromotionDiscountAmount==10000&&deliveries[0].Order.PayableAmount==300000&&deliveries[0].Branch.IdBranch==branchId,
                "Admin list loads promotion and delivery fee without financial drift");
            Check(!db.ChangeTracker.Entries<tblOrderDelivery>().Any()&&!db.ChangeTracker.Entries<tblOrder>().Any()&&!db.ChangeTracker.Entries<tblOrderPromotion>().Any(),
                "Admin delivery/order/promotion graph remains no-tracking");
            var nextPage=(ViewResult)await controller.Index("Synthetic receiver",branchId,DeliveryState.AwaitingAcceptance,2);
            Check(((List<tblOrderDelivery>)nextPage.Model!).Count==0,"Admin Delivery pagination remains effective");
            var filtered=(ViewResult)await controller.Index(null,branchId,DeliveryState.Accepted,1);
            Check(((List<tblOrderDelivery>)filtered.Model!).Count==0,"Admin Delivery state filter remains effective");
            return 0;});
        await With(async(db,s)=>{
            var controller=new KD_Restaurant.Areas.Admin.Controllers.DeliveryController(db,new AccessControl(db,cfg),s)
                {ControllerContext=new ControllerContext{HttpContext=new DefaultHttpContext{User=Caller(staffId,"Staff")}}};
            var result=(ViewResult)await controller.Index(null,null,null);
            Check(((List<tblOrderDelivery>)result.Model!).Count==0,"Admin list preserves branch scope for other-branch staff");
            return 0;});
        await With(async(db,s)=>{
            var access=new AccessControl(db,cfg);
            var controller=new KD_Restaurant.Controllers.DeliveryController(db,s,access,new PromotionCatalogService(db,new MomoSettlementService(db,new NoNetwork(),new MembershipService(db))))
                {ControllerContext=new ControllerContext{HttpContext=new DefaultHttpContext{User=ownerClaim}}};
            var result=(ViewResult)await controller.Index();
            var orders=(List<tblOrder>)result.Model!;
            Check(orders.Count==1&&orders[0].IdOrder==id&&orders[0].Delivery!.Branch.IdBranch==branchId&&orders[0].PayableAmount==300000,
                "Customer delivery history executes SQL with correct ownership and money");
            Check(!db.ChangeTracker.Entries().Any(),"Customer delivery history remains no-tracking");
            var details=(ViewResult)await controller.Details(id);
            Check(((DeliveryDetailsPage)details.Model!).Order.IdOrder==id,"Customer delivery Details loads order, components and audit without cycle");
            return 0;});
        Check(await With((db,s)=>s.CreateAsync(ownerClaim,form,cart,quote))==id,"durable checkout replay uses one Order");
        var altered=Form();altered.RequestKey=form.RequestKey;altered.Address="Changed address";
        await Deny(()=>With((db,s)=>s.CreateAsync(ownerClaim,altered,cart,quote)),"reused checkout key with changed payload rejected");
        await With(async(db,s)=>{var o=await s.ReadAsync(ownerClaim,id);Check(o.IdBooking==null&&o.IdTable==null&&!await db.tblBooking.AnyAsync()&&!await db.OrderPayments.AnyAsync()&&!o.PaymentTime.HasValue,"COD creation has no Booking, receipt or Paid");Check(o.tblOrder_detail.Count==2&&o.tblOrder_detail.Single(d=>d.IdCombo!=null).UnitCostSnapshot==80000,"mixed Combo snapshots preserved");Check(await DeliveryOrderService.HeldPointsAsync(db,customerId)==20&&(await db.tblMembershipCard.SingleAsync()).Points==100,"points held without early debit");return 0;});
        var tooMany=Form();tooMany.Points=90;await Deny(()=>With((db,s)=>s.CreateAsync(ownerClaim,tooMany,cart)),"cannot overcommit held points");
        await Deny(()=>With((db,s)=>s.ReadAsync(Caller(otherCustomerId,"Customer"),id)),"other customer cannot read Order");
        await Deny(()=>With((db,s)=>s.ReadAsync(Caller(staffId,"Staff"),id,true)),"cross branch denied");
        await With(async(db,s)=>{var u=(await db.tblUser.FindAsync(ownerId))!;u.IsActive=false;await db.SaveChangesAsync();return 0;});
        await Deny(()=>With((db,s)=>s.ReadAsync(ownerClaim,id)),"inactive owner denied with old claims");
        await With(async(db,s)=>{var u=(await db.tblUser.FindAsync(ownerId))!;u.IsActive=true;await db.SaveChangesAsync();return 0;});
        await Deny(()=>With(async(db,s)=>{await s.CollectAsync(ownerClaim,id,Guid.NewGuid(),await Version(id),true);return 0;}),"customer cannot collect COD");
        await Deny(()=>With(async(db,s)=>{await s.CollectAsync(managerClaim,id,Guid.NewGuid(),await Version(id),true);return 0;}),"cannot collect before dispatch");
        async Task Move(int orderId,DeliveryState to){var version=await Version(orderId);await With(async(db,s)=>{await s.TransitionAsync(managerClaim,orderId,to,Guid.NewGuid(),version,null,true);return 0;});}
        var acceptedKey=Guid.NewGuid();var firstVersion=await Version(id);
        async Task<bool> Accept(){try{return await With(async(db,s)=>{await s.TransitionAsync(managerClaim,id,DeliveryState.Accepted,Guid.NewGuid(),firstVersion,null,true);return true;});}catch(OrderValueException){return false;}}
        var races=await Task.WhenAll(Accept(),Accept());Check(races.Count(x=>x)==1,"concurrent status transitions commit once");
        await Deny(()=>With(async(db,s)=>{await s.TransitionAsync(ownerClaim,id,DeliveryState.Cancelled,Guid.NewGuid(),await Version(id),"customer request",false);return 0;}),"customer cannot cancel accepted Order");
        await Move(id,DeliveryState.Preparing);await Move(id,DeliveryState.OutForDelivery);await Move(id,DeliveryState.Delivered);
        Check(await With(async(db,s)=>!(await db.tblOrder.FindAsync(id))!.PaymentTime.HasValue),"delivered does not settle COD");
        var collectKey=Guid.NewGuid();var collectVersion=await Version(id);
        async Task Collect()=>await With(async(db,s)=>{await s.CollectAsync(managerClaim,id,collectKey,collectVersion,true);return 0;});
        await Task.WhenAll(Collect(),Collect());
        await Deny(()=>With(async(db,s)=>{await s.TransitionAsync(managerClaim,id,DeliveryState.Cancelled,Guid.NewGuid(),await Version(id),"Paid cancellation",true);return 0;}),"paid delivered Order cannot be cancelled or auto refunded");
        await With(async(db,s)=>{
            var o=await s.ReadAsync(ownerClaim,id);Check(o.PaymentTime.HasValue&&o.TimeOut.HasValue&&o.Delivery!.State==DeliveryState.Delivered,"completed only after delivery plus settlement");
            Check(await db.OrderPayments.CountAsync(p=>p.IdOrder==id)==1&&await db.OrderPayments.Where(p=>p.IdOrder==id).SumAsync(p=>p.Amount)==300000,"concurrent COD replay posts one Cash receipt");
            Check(o.PointsEarned==27&&(await db.tblMembershipCard.SingleAsync()).Points==107&&await db.tblPointHistory.CountAsync()==2,"points debit once; earn excludes fee");
            Check((await db.tblPromotionUsage.SingleAsync(u=>u.IdOrder==id)).State==PromotionUsageState.Redeemed,"promotion redeemed once at settlement");
            var controller=new KD_Restaurant.Areas.Admin.Controllers.DeliveryController(db,new AccessControl(db,cfg),s)
                {ControllerContext=new ControllerContext{HttpContext=new DefaultHttpContext{User=managerClaim}}};
            Check(await controller.Details(id) is ViewResult,"Admin delivery Details executes SQL without cycle");
            var invoice=(ViewResult)await controller.Invoice(id);
            Check(((DeliveryDetailsPage)invoice.Model!).Ledger?.FullyCollected==true,"Delivery Invoice retains verified Ledger evidence");
            var stats=new RestaurantStatisticsService(db);var paid=stats.Paid(db.tblBranch.Where(b=>b.IdBranch==branchId)).Where(p=>p.Id==id);
            var row=await paid.SingleAsync();Check(row.Revenue==300000&&row.DeliveryFee==30000&&row.Goods==300000,"report verifies COD and separates shipping revenue");
            var items=await stats.Items(paid).ToListAsync();Check(items.Sum(i=>i.Amount)==270000&&items.Sum(i=>i.KnownCost)==120000,"item/Combo allocation excludes delivery fee and keeps cost snapshots");
            return 0;});
        var cancelledForm=Form();var cancelId=await With((db,s)=>s.CreateAsync(ownerClaim,cancelledForm,cart));
        await With(async(db,s)=>{await s.TransitionAsync(ownerClaim,cancelId,DeliveryState.Cancelled,Guid.NewGuid(),await Version(cancelId),"Synthetic cancellation",false);return 0;});
        await With(async(db,s)=>{Check((await db.tblPromotionUsage.SingleAsync(u=>u.IdOrder==cancelId)).State==PromotionUsageState.Released&&await DeliveryOrderService.HeldPointsAsync(db,customerId)==0,"unpaid cancellation releases quota and points holds");Check(!await db.OrderPayments.AnyAsync(p=>p.IdOrder==cancelId)&&await db.tblPointHistory.CountAsync()==2,"cancellation fabricates no receipt, refund or points entry");return 0;});
        var failedId=await With((db,s)=>s.CreateAsync(ownerClaim,Form(),cart));await Move(failedId,DeliveryState.Accepted);await Move(failedId,DeliveryState.Preparing);await Move(failedId,DeliveryState.OutForDelivery);
        await With(async(db,s)=>{await s.TransitionAsync(managerClaim,failedId,DeliveryState.Failed,Guid.NewGuid(),await Version(failedId),"Synthetic failed delivery",true);return 0;});
        Check(await With(async(db,s)=>(await db.tblPromotionUsage.SingleAsync(u=>u.IdOrder==failedId)).State==PromotionUsageState.Released),"unpaid failed delivery releases quota");
        checks+=await DeliveryVnpayChecks.RunAsync(opts,ownerId,managerId,branchId,dishId,comboId);
        var zeroForm=Form();zeroForm.Points=100;zeroForm.PromotionCode=null;
        List<CartItem> single=[new(){IdMenuItem=dishId,Quantity=1}];
        var zeroId=await With(async(db,s)=>{var setting=await db.BranchDeliverySettings.SingleAsync();setting.FreeShippingThreshold=0;await db.SaveChangesAsync();return await s.CreateAsync(ownerClaim,zeroForm,single);});
        await Move(zeroId,DeliveryState.Accepted);await Move(zeroId,DeliveryState.Preparing);await Move(zeroId,DeliveryState.OutForDelivery);
        await With(async(db,s)=>{await s.CollectAsync(managerClaim,zeroId,Guid.NewGuid(),await Version(zeroId),true);return 0;});
        Check(await With(async(db,s)=>(await db.tblOrder.FindAsync(zeroId))!.PaymentTime.HasValue&&!await db.OrderPayments.AnyAsync(p=>p.IdOrder==zeroId)),"zero payable settles points without fake zero Cash receipt");
        await With(async(db,s)=>{var setting=await db.BranchDeliverySettings.SingleAsync();setting.IsEnabled=false;await db.SaveChangesAsync();return 0;});
        await Deny(()=>With((db,s)=>s.CreateAsync(ownerClaim,Form(),cart)),"disabled delivery branch rejects new COD Order");
        var hours=new tblRestaurantInfo{OpenTime=new TimeSpan(9,0,0),CloseTime=new TimeSpan(23,0,0)};
        try{DeliveryPolicy.Schedule(DeliveryMode.Scheduled,new DateTime(2026,12,5,8,30,0),hours,new DateTime(2026,12,4,0,0,0));throw new Exception("Outside hours allowed");}catch(OrderValueException){Check(true,"delivery schedule rejects outside hours");}
        Console.WriteLine($"PASS {checks} COD SQL/financial/authorization/concurrency checks. LocalDB retained: {name}. No production/provider/SMTP access.");
    }
}
internal sealed class DeliveryCodFixtureModel(DbContextOptions<KDContext> options):KDContext(options)
{
    protected override void OnModelCreating(ModelBuilder model)
    {base.OnModelCreating(model);model.Entity<tblRestaurantInfo>().ToTable("tblRestaurant_info",t=>t.ExcludeFromMigrations(false));}
}
