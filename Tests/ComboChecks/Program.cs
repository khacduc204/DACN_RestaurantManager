using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Text.RegularExpressions;
using System.Security.Claims;
using KD_Restaurant.Options;
using KD_Restaurant.Security;
using KD_Restaurant.Services.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

if(args.SequenceEqual(new[]{"--delivery-ddl"}))
{
    await using var model=new KDContext(new DbContextOptionsBuilder<KDContext>().UseSqlServer("Server=never-open.invalid;Database=ModelOnly;Integrated Security=True").Options);
    var batches=Regex.Split(model.Database.GenerateCreateScript(),@"(?im)^\s*GO\s*$").Where(b=>
        Regex.IsMatch(b,@"CREATE TABLE \[dbo\]\.\[tbl(BranchDeliverySetting|OrderDelivery|OrderDeliveryEvent)\]")||
        Regex.IsMatch(b,@"CREATE (UNIQUE )?INDEX .* ON \[dbo\]\.\[tbl(BranchDeliverySetting|OrderDelivery|OrderDeliveryEvent)\]"));
    await File.WriteAllTextAsync(Path.Combine(Path.GetTempPath(),"KD_Delivery_EF_Create.sql"),string.Join(Environment.NewLine,batches));
    Console.WriteLine("Model-only delivery DDL exported; no database connection.");return;
}
if(args.SequenceEqual(new[]{"--delivery"})){await DeliveryFoundationChecks.RunAsync();return;}
if(args.SequenceEqual(new[]{"--cod"})){await DeliveryCodChecks.RunAsync();return;}
var checks=0;
void Check(bool ok,string label){if(!ok)throw new Exception(label);checks++;}
var cart=new[]{new CartItem{IdMenuItem=1,Quantity=1,Price=100000,OriginalPrice=100000},new CartItem{IdCombo=1,Quantity=2,Price=200000,OriginalPrice=200000}};
Check(cart[0].ProductKey!=cart[1].ProductKey,"product namespaces");
Check(OrderMoney.CartTotal(cart)==500000,"mixed cart no component revenue");
var lines=cart.Select(ComboCatalog.Line).ToArray();
Check(OrderMoney.Totals(lines).Sale==500000,"detail total");
Check(PromotionMoney.Eligible(lines,1)==100000&&PromotionMoney.Eligible(lines,2)==400000&&PromotionMoney.Eligible(lines,3)==500000,"three scope subtotals");
Check(PromotionMoney.Discount(100000,PromotionDiscountType.FixedAmount,null,200000,0,null,500000)==100000,"discount capped to eligible portion");
var original=new tblOrder{IdOrder=1,TotalAmount=500000,OriginalAmount=500000,RedeemAmount=10000,PointsRedeemed=10,
    Booking=new tblBooking{IdBranch=1},tblOrder_detail=lines};
original.Promotion=new(){IdOrder=1,IdPromotion=1,IdBranchSnapshot=1,PromotionCodeSnapshot="ITEM",PromotionNameSnapshot="ITEM",ProductScopeSnapshot=1,
    EligibleAmount=100000,DiscountTypeSnapshot=PromotionDiscountType.Percentage,PercentValueSnapshot=10,DiscountAmount=10000,
    AppliedAtUtc=DateTime.UtcNow.AddMinutes(-1),QuoteExpiresAtUtc=DateTime.UtcNow.AddMinutes(20)};
OrderMoney.AssertInvariant(original,lines,1000);Check(original.PayableAmount==480000,"separate promo and point discounts");
original.Promotion.EligibleAmount=500000;
try{OrderMoney.AssertInvariant(original,lines,1000);throw new Exception("invalid scope accepted");}catch(OrderValueException){checks++;}

if(args.SequenceEqual(new[]{"--localization-offline"})){Console.WriteLine($"PASS: {checks} mixed Cart/Combo/Promotion/Points offline checks.");await DeliveryFoundationChecks.RunAsync(true);return;}
var name="KD_Combo_Test_"+Guid.NewGuid().ToString("N");
var cs=new SqlConnectionStringBuilder{DataSource=@"(localdb)\MSSQLLocalDB",InitialCatalog=name,IntegratedSecurity=true,TrustServerCertificate=true,Pooling=false};
if(!Regex.IsMatch(name,"^KD_Combo_Test_[a-f0-9]{32}$"))throw new Exception("Invalid fixture");
await using(var master=new SqlConnection(new SqlConnectionStringBuilder(cs.ConnectionString){InitialCatalog="master"}.ConnectionString))
{await master.OpenAsync();await using var cmd=master.CreateCommand();cmd.CommandText="SELECT COUNT(*) FROM sys.databases WHERE name=@name";cmd.Parameters.AddWithValue("@name",name);
 if(Convert.ToInt32(await cmd.ExecuteScalarAsync())!=0)throw new Exception("Fixture exists; no overwrite");cmd.Parameters.Clear();cmd.CommandText=$"CREATE DATABASE [{name}]";await cmd.ExecuteNonQueryAsync();}
Console.WriteLine("Isolated fixture: "+name+" (retained, never production)");
var options=new DbContextOptionsBuilder<KDContext>().UseSqlServer(cs.ConnectionString).Options;
await using(var db=new KDContext(options))
{
 foreach(var batch in Regex.Split(db.Database.GenerateCreateScript(),@"^GO\s*$",RegexOptions.Multiline|RegexOptions.IgnoreCase).Where(s=>!string.IsNullOrWhiteSpace(s)))
     await db.Database.ExecuteSqlRawAsync(batch);
 var branch=new tblBranch{BranchName="TEST",IsActive=true};var category=new tblMenuCategory{Title="TEST",IsActive=true};
 var item=new tblMenuItem{Title="Dish",Price=100000,PriceCost=25000,IsActive=true,Category=category};
 var unknown=new tblMenuItem{Title="Unknown cost",Price=100000,PriceCost=null,IsActive=true,Category=category};
 db.AddRange(branch,item,unknown);await db.SaveChangesAsync();
 var combo=new tblCombo{Name="Combo snapshot",Price=200000,ApplyToAllBranches=false,Items=new List<tblComboItem>{new(){MenuItem=item,Quantity=2}},Branches=new List<tblComboBranch>{new(){Branch=branch}}};
 db.Combos.Add(combo);await db.SaveChangesAsync();
 Check(await new ComboCatalog(db).ProductAsync(-combo.IdCombo,branch.IdBranch)!=null,"branch allowed");
 Check(await new ComboCatalog(db).ProductAsync(-combo.IdCombo,branch.IdBranch+999)==null,"branch denied");
 var role=new tblRole{IdRole=1,RoleName="Admin"};db.Add(role);await db.SaveChangesAsync();
 var actor=new tblUser{UserName="fixture-admin",Password="synthetic-only",IdRole=1,IsActive=true};db.Add(actor);await db.SaveChangesAsync();
 var customer=new tblCustomer{FullName="Synthetic",IsActive=true,IdUser=actor.IdUser};db.Add(customer);await db.SaveChangesAsync();
 var status=new tblBooking_status{StatusName="Reserved",isActive=true};db.Add(status);await db.SaveChangesAsync();
 var booking=new tblBooking{Branch=branch,Customer=customer,BookingDate=DateTime.Today.AddDays(1),TimeSlot="12:00",IdStatus=status.IdStatus,isActive=true};
 db.Add(booking);await db.SaveChangesAsync();
 int orderId,detailId;
 await using(var tx=await PaymentTransaction.BeginAsync(db))
 {
  var order=new tblOrder{Booking=booking,Customer=customer,OrderDate=DateTime.Now,Status=1,TotalAmount=200000,OriginalAmount=200000};db.Add(order);await db.SaveChangesAsync();
  var line=ComboCatalog.Line(ComboCatalog.AsProduct(combo),1);line.Order=order;db.Add(line);await db.SaveChangesAsync();
  Check(line.UnitCostSnapshot==50000&&line.ComboComponents.Count==1&&line.ComboComponents.Single().QuantityPerCombo==2,"server component/cost snapshot");
  orderId=order.IdOrder;detailId=line.Id;await tx.CommitAsync();
 }
 combo.Name="Changed catalog";combo.Price=250000;combo.Items.Single().Quantity=3;item.PriceCost=50000;await db.SaveChangesAsync();
 await using(var fresh=new KDContext(options))
 {var saved=await fresh.tblOrder_detail.SingleAsync(d=>d.Id==detailId);Check(saved.ComboNameSnapshot=="Combo snapshot"&&saved.PriceSale==200000&&saved.UnitCostSnapshot==50000&&saved.ComboComponents.Single().QuantityPerCombo==2,"history survives catalog edit");}
 await using(var tx=await PaymentTransaction.BeginAsync(db))
 {
  var order=await db.tblOrder.FindAsync(orderId);var line=ComboCatalog.Line(ComboCatalog.AsProduct(combo),1);line.Order=order!;db.Add(line);await db.SaveChangesAsync();await tx.RollbackAsync();
 }
 db.ChangeTracker.Clear();Check(await db.tblOrder_detail.CountAsync(d=>d.IdOrder==orderId)==1,"SQL rollback persisted state");
 var missing=new tblCombo{Name="Cost unknown",Price=150000,Items=new List<tblComboItem>{new(){IdMenuItem=unknown.IdMenuItem,Quantity=1}}};db.Add(missing);await db.SaveChangesAsync();
 await using(var tx=await PaymentTransaction.BeginAsync(db))
 {var line=new tblOrder_detail{IdOrder=orderId,IdCombo=missing.IdCombo,PriceSale=150000,OriginalPrice=150000,Quantity=1,Amount=150000};db.Add(line);await db.SaveChangesAsync();Check(line.UnitCostSnapshot==null&&line.CostSnapshotAtUtc==null,"unknown cost not zero");await tx.RollbackAsync();}
 db.ChangeTracker.Clear();
 var program=new tblPromotion{Code="TESTCOMBO",Name="Combo only",ProductScope=2,DiscountType=PromotionDiscountType.Percentage,PercentValue=10,StartAtUtc=DateTime.UtcNow.AddMinutes(-1),EndAtUtc=DateTime.UtcNow.AddDays(1),ApplyToAllBranches=true};db.Add(program);await db.SaveChangesAsync();
 var quote=await new PromotionCatalogService(db).QuoteAsync(branch.IdBranch,500000,"TESTCOMBO",400000);Check(quote.DiscountAmount==40000,"SQL promo quote combo scope");
 var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{["Security:SuperAdminUserIds:0"]=actor.IdUser.ToString()}).Build();
 var principal=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,actor.IdUser.ToString()),new(ClaimTypes.Role,"Admin")],"fixture"));
 var settlement=new MomoSettlementService(db,new NoNetwork(),new MembershipService(db));
 var payments=new OrderPaymentService(db,new AccessControl(db,config),settlement,Options.Create(new PaymentLedgerOptions{Enabled=true}),TimeProvider.System);
 var promotions=new OrderPromotionService(db,settlement);
 await promotions.ApplyAsync(orderId,"TESTCOMBO");
 Check((await db.tblOrderPromotion.SingleAsync(p=>p.IdOrder==orderId)).EligibleAmount==200000,"persisted Combo promotion snapshot");
 var request=Guid.NewGuid();await payments.ConfirmAsync(principal,orderId,LedgerMethod.Cash,80000,request,true,null);
 Check(!(await db.tblOrder.SingleAsync(o=>o.IdOrder==orderId)).PaymentTime.HasValue,"partial receipt leaves Order open");
 await payments.ConfirmAsync(principal,orderId,LedgerMethod.Cash,80000,request,true,null);
 Check(await db.OrderPayments.CountAsync(p=>p.IdOrder==orderId)==1,"duplicate receipt idempotent");
 await payments.ConfirmAsync(principal,orderId,LedgerMethod.BankTransfer,100000,Guid.NewGuid(),true,"synthetic transfer evidence");
 Check((await db.tblOrder.SingleAsync(o=>o.IdOrder==orderId)).PaymentTime.HasValue,"Combo split fully settles");
 Check(await db.OrderPayments.Where(p=>p.IdOrder==orderId).SumAsync(p=>p.Amount)==180000,"no component double collection");
 await using(var fresh=new KDContext(options))
 {
  var stats=new RestaurantStatisticsService(fresh);
  var paid=stats.Paid(fresh.tblBranch.Where(b=>b.IdBranch==branch.IdBranch)).Where(p=>p.Id==orderId);
  Check(await paid.CountAsync()==1&&(await paid.SingleAsync()).Revenue==180000,"Combo net revenue counted once");
  var report=await stats.Items(paid).SingleAsync();
  Check(report.KnownCost==50000&&report.Amount==180000&&report.Label=="Combo snapshot","Combo cost/name/report snapshot");
 }
 checks+=await ComboScopeChecks.RunAsync(db,combo.IdCombo,branch.IdBranch,orderId);
 item=await db.tblMenuItem.SingleAsync(m=>m.IdMenuItem==item.IdMenuItem);item.IsActive=false;await db.SaveChangesAsync();
 Check(await new ComboCatalog(db).ProductAsync(-combo.IdCombo,branch.IdBranch)==null,"inactive component blocks sale");
}
Console.WriteLine($"PASS {checks} Combo/money/scope/snapshot/SQL checks; fixture retained: {name}");

sealed class NoNetwork:IMomoPaymentService
{
 public string PartnerCode=>"fixture";
 public bool ValidateCallback(MomoCallbackModel c)=>false;
 public string? ConfigurationError()=>null;
 public Task<MomoQueryResult?> QueryPaymentAsync(string id,CancellationToken ct=default)=>throw new Exception("Network forbidden");
 public Task<MomoPaymentResult> CreatePaymentAsync(MomoPaymentRequest r,CancellationToken ct=default)=>throw new Exception("Network forbidden");
}
