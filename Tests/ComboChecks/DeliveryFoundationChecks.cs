using System.Security.Claims;
using System.Text.RegularExpressions;
using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.Security;
using KD_Restaurant.Utilities;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

internal static class DeliveryFoundationChecks
{
    public static async Task RunAsync(bool offlineOnly=false)
    {
        var count=0;void Check(bool ok,string label){if(!ok)throw new Exception(label);count++;Console.WriteLine("PASS: "+label);}
        void Deny(Action action,string label){try{action();}catch(OrderValueException){Check(true,label);return;}throw new Exception("Expected denial: "+label);}
        Check(DeliveryMoney.Fee(30000,200000,200000)==0,"free threshold inclusive");
        Check(DeliveryMoney.Fee(30000,200000,199999)==30000,"threshold after promotion, before points");
        Check(DeliveryMoney.Fee(30000,null,500000)==30000,"null threshold never implies free shipping");
        var sample=new tblOrder{IdOrder=1,OrderType=OrderType.Delivery,IdCustomer=1,TotalAmount=200000,OriginalAmount=200000,RedeemAmount=50000,PointsRedeemed=50,DeliveryFeeAmount=30000};
        sample.Delivery=new(){IdOrder=1,IdBranch=1,RecipientName="Synthetic",Phone="000",Address="Fixture",PaymentChoice=DeliveryPaymentChoice.Cod,FlatFeeSnapshot=30000,FreeShippingThresholdSnapshot=300000,FeeBasisSnapshot=200000};
        sample.tblOrder_detail.Add(new(){IdMenuItem=1,Quantity=1,PriceSale=200000,OriginalPrice=200000,Amount=200000});
        OrderMoney.AssertInvariant(sample,sample.tblOrder_detail,1000);
        Check(sample.PayableAmount==180000&&DeliveryMoney.EarnBase(sample)==150000,"fee increases payable but never earns points");
        sample.RedeemAmount=201000;sample.PointsRedeemed=201;Deny(()=>OrderMoney.AssertInvariant(sample,sample.tblOrder_detail,1000),"points cannot consume delivery fee");
        sample.RedeemAmount=50000;sample.PointsRedeemed=50;
        var now=DateTime.UtcNow;
        sample.Promotion=new(){IdOrder=1,IdPromotion=1,IdBranchSnapshot=1,PromotionCodeSnapshot="TEST",PromotionNameSnapshot="TEST",ProductScopeSnapshot=3,
            DiscountTypeSnapshot=PromotionDiscountType.FixedAmount,FixedAmountSnapshot=20000,EligibleAmount=200000,DiscountAmount=20000,AppliedAtUtc=now,QuoteExpiresAtUtc=now.AddMinutes(30)};
        sample.Delivery.FeeBasisSnapshot=180000;
        Deny(()=>OrderMoney.AssertInvariant(sample,sample.tblOrder_detail,1000),"legacy restaurant-only promotion rejected for delivery");
        sample.Promotion.OrderTypeScopeSnapshot=2;OrderMoney.AssertInvariant(sample,sample.tblOrder_detail,1000);
        Check(sample.PayableAmount==160000&&DeliveryMoney.EarnBase(sample)==130000,"channel scope independent of product scope");
        sample.IdBooking=1;Deny(()=>OrderBusinessContext.Resolve(sample),"delivery cannot use fake Booking");sample.IdBooking=null;
        sample.Delivery.PaymentChoice=(DeliveryPaymentChoice)3;Deny(()=>DeliveryMoney.AssertSnapshot(sample),"MoMo not a delivery option");sample.Delivery.PaymentChoice=DeliveryPaymentChoice.Cod;
        var row=new OrderPayment{IdOrder=1,Amount=50000,GoodsSnapshot=200000,PromotionSnapshot=20000,RedeemSnapshot=50000,PointsSnapshot=50,DeliveryFeeSnapshot=30000,PayableSnapshot=160000,ActorId=1,Status=LedgerStatus.Confirmed,CreatedAtUtc=now,ConfirmedAtUtc=now};
        Check(PaymentLedgerSummary.Calculate(sample,[row]) is {Verified:true,FullyCollected:false,Confirmed:50000,Remaining:110000},"partial receipt includes frozen fee");
        row.DeliveryFeeSnapshot=0;Check(!PaymentLedgerSummary.Calculate(sample,[row]).Verified,"receipt with wrong fee rejected");
        Deny(()=>OrderMoney.Payable(int.MaxValue,0,0,1),"payable overflow rejected");

        if(offlineOnly){Console.WriteLine($"PASS: {count} Delivery financial/context/Ledger offline checks. SQL fixture checks NOT RUN.");return;}
        var name="KD_DeliveryFoundation_Test_"+Guid.NewGuid().ToString("N");
        var cs=new SqlConnectionStringBuilder{DataSource=@"(localdb)\MSSQLLocalDB",InitialCatalog="master",IntegratedSecurity=true,TrustServerCertificate=true,Pooling=false};
        await using(var c=new SqlConnection(cs.ConnectionString))
        {
            await c.OpenAsync();await using var q=c.CreateCommand();q.CommandText="SELECT COUNT(*) FROM sys.databases WHERE name=@name";q.Parameters.AddWithValue("@name",name);
            if(Convert.ToInt32(await q.ExecuteScalarAsync())!=0)throw new Exception("Fixture exists; do not overwrite");
            q.Parameters.Clear();q.CommandText=$"CREATE DATABASE [{name}]";await q.ExecuteNonQueryAsync();
        }
        cs.InitialCatalog=name;var options=new DbContextOptionsBuilder<KDContext>().UseSqlServer(cs.ConnectionString).Options;
        int id,ownerId,staffId,branchId;
        await using(var db=new KDContext(options))
        {
            foreach(var batch in Regex.Split(db.Database.GenerateCreateScript(),@"(?im)^\s*GO\s*$").Where(b=>!string.IsNullOrWhiteSpace(b)))await db.Database.ExecuteSqlRawAsync(batch);
            var branch=new tblBranch{BranchName="Synthetic delivery",IsActive=true};var other=new tblBranch{BranchName="Other",IsActive=true};
            db.AddRange(new tblRole{IdRole=1,RoleName="Customer"},new tblRole{IdRole=2,RoleName="Staff"},branch,other);await db.SaveChangesAsync();branchId=branch.IdBranch;
            var owner=new tblUser{UserName="delivery-owner",Password="fixture-only",IdRole=1,IsActive=true};var staff=new tblUser{UserName="other-branch",Password="fixture-only",IdRole=2,IsActive=true};db.AddRange(owner,staff);await db.SaveChangesAsync();ownerId=owner.IdUser;staffId=staff.IdUser;
            var customer=new tblCustomer{IdUser=ownerId,FullName="Synthetic",IsActive=true};var category=new tblMenuCategory{Title="Fixture",IsActive=true};
            var dish=new tblMenuItem{Title="Component",Category=category,Price=60000,PriceCost=25000,IsActive=true};
            db.AddRange(customer,dish,new tblBranchDeliverySetting{IdBranch=branchId,IsEnabled=true,FlatFee=30000,FreeShippingThreshold=300000},new tblUserBranch{IdUser=staffId,IdBranch=other.IdBranch,IsActive=true,AssignedAtUtc=now},new tblRolePermission{IdRole=2,PermissionKey="booking.manage",IsAllowed=true});await db.SaveChangesAsync();
            var combo=new tblCombo{Name="Delivery combo",Price=120000,Items=[new(){IdMenuItem=dish.IdMenuItem,Quantity=2}]};db.Combos.Add(combo);await db.SaveChangesAsync();
            await using(var tx=await PaymentTransaction.BeginAsync(db))
            {
                var order=new tblOrder{OrderType=OrderType.Delivery,IdCustomer=customer.IdCustomer,Customer=customer,OrderDate=DateTime.Now,Status=1,TotalAmount=120000,OriginalAmount=120000,DeliveryFeeAmount=30000};
                order.Delivery=new(){IdBranch=branchId,Branch=branch,RecipientName="Synthetic",Phone="000",Address="Fixture only",PaymentChoice=DeliveryPaymentChoice.Cod,FlatFeeSnapshot=30000,FreeShippingThresholdSnapshot=300000,FeeBasisSnapshot=120000,CreatedAtUtc=now};
                order.tblOrder_detail.Add(new(){IdCombo=combo.IdCombo,Quantity=1,PriceSale=120000,OriginalPrice=120000,Amount=120000});db.Add(order);
                db.OrderDeliveryEvents.Add(new(){Delivery=order.Delivery,RequestKey=Guid.NewGuid(),ToState=DeliveryState.AwaitingAcceptance,ActorUserId=ownerId,OccurredAtUtc=now});
                await db.SaveChangesAsync();id=order.IdOrder;await tx.CommitAsync();
            }
            Check(await db.tblBooking.CountAsync()==0&&!await db.OrderPayments.AnyAsync()&&!(await db.tblOrder.FindAsync(id))!.PaymentTime.HasValue,"COD foundation creates no fake Booking or receipt");
            var saved=await db.tblOrder_detail.SingleAsync(d=>d.IdOrder==id);Check(saved.UnitCostSnapshot==50000&&saved.ComboComponents.Count==1,"delivery Combo component/cost snapshot");
        }
        var cfg=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>()).Build();
        ClaimsPrincipal Caller(int user)=>new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,user.ToString()),new(ClaimTypes.Role,user==ownerId?"Customer":"Staff")],"fixture"));
        await using(var db=new KDContext(options))
        {
            var access=new AccessControl(db,cfg);
            Check((await OrderBusinessContext.RequireAccessAsync(db,access,Caller(ownerId),id)).BranchId==branchId,"active owner can read delivery without Booking");
            try{await OrderBusinessContext.RequireAccessAsync(db,access,Caller(staffId),id,"booking.manage");throw new Exception("Cross branch allowed");}catch(UnauthorizedAccessException){Check(true,"cross-branch staff denied");}
            var user=(await db.tblUser.FindAsync(ownerId))!;user.IsActive=false;await db.SaveChangesAsync();
            try{await OrderBusinessContext.RequireAccessAsync(db,access,Caller(ownerId),id);throw new Exception("Inactive owner allowed");}catch(UnauthorizedAccessException){Check(true,"inactive owner denied");}
            var audit=await db.OrderDeliveryEvents.SingleAsync(a=>a.IdOrder==id);audit.Reason="overwrite";
            try{await db.SaveChangesAsync();throw new Exception("Audit overwritten");}catch(InvalidOperationException){Check(true,"delivery audit immutable");}db.ChangeTracker.Clear();
            await using(var tx=await PaymentTransaction.BeginAsync(db))
            {
                var header=await db.tblOrder.FindAsync(id);header!.Notes="rolled back";await db.SaveChangesAsync();await tx.RollbackAsync();
            }
        }
        await using(var db=new KDContext(options))
        {
            Check((await db.tblOrder.FindAsync(id))!.Notes==null,"SQL rollback verified with fresh context");
            var receipt=new OrderPayment{IdOrder=id,ActorId=ownerId,Amount=150000,GoodsSnapshot=120000,DeliveryFeeSnapshot=30000,PayableSnapshot=150000,CreatedAtUtc=now,ConfirmedAtUtc=now,Status=LedgerStatus.Confirmed,RequestIdempotencyKey=Guid.NewGuid()};
            db.OrderPayments.Add(receipt);await db.SaveChangesAsync();
            Check(await PaymentLedgerStore.AvailableAsync(db),"extended ledger model/schema verified on SQL Server");
            var header=(await db.tblOrder.FindAsync(id))!;header.DeliveryFeeAmount=0;
            try{await db.SaveChangesAsync();throw new Exception("Frozen fee edited");}catch(InvalidOperationException){Check(true,"ledger fee cannot be changed");}
        }
        Console.WriteLine($"PASS {count} delivery foundation checks. Fixture retained: {name}; no Production, SMTP or provider access.");
    }
}
