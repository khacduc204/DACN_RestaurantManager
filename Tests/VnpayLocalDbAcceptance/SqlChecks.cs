using KD_Restaurant.Models;
using Microsoft.EntityFrameworkCore;
using KD_Restaurant.Services;
using KD_Restaurant.Options;
using KD_Restaurant.Security;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Data.SqlClient;
using System.Security.Claims;

internal static class SqlChecks
{
    public static async Task RunAsync(DbContextOptions<KDContext> options,string connection,bool remaining=false,bool extrasOnly=false)
    {
        var count=0;
        void Check(bool yes,string message){if(!yes)throw new Exception("FAIL: "+message);count++;Console.WriteLine("PASS: "+message);}
        async Task Deny(Func<Task> action,string label){try{await action();}catch(Exception e)when(e is InvalidOperationException or UnauthorizedAccessException or DbUpdateException){Check(true,label);return;}throw new Exception("Expected deny "+label);}
        var settings=new VnpayOptions{Enabled=true,Sandbox=new(){TmnCode="FIXTURE1",HashSecret="SYNTHETIC-LOCALDB-ONLY",PaymentUrl="https://sandbox.vnpayment.vn/paymentv2/vpcpay.html",ReturnUrl="https://fixture.example/Vnpay/Return",IpnUrl="https://fixture.example/Vnpay/Ipn"}};
        var gateway=new VnpayProtocol(Options.Create(settings));var enabled=Options.Create(new PaymentLedgerOptions{Enabled=true});
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{["Security:SuperAdminUserIds:0"]="11"}).Build();
        MomoSettlementService Settlement(KDContext db)=>new(db,new NoNetworkMomo(),new MembershipService(db));
        VnpayPaymentService Service(KDContext db)=>new(db,Settlement(db),gateway,Options.Create(settings),enabled,TimeProvider.System);
        OrderPaymentService Manual(KDContext db)=>new(db,new AccessControl(db,config),Settlement(db),enabled,TimeProvider.System);
        ClaimsPrincipal User(int id=20,string role="Customer")=>new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,id.ToString()),new(ClaimTypes.Role,role)],"sql-fixture"));
        await using(var db=new LedgerFixture(options))
        {
            Check(await VnpayStore.AvailableAsync(db)&&await PaymentLedgerStore.AvailableAsync(db),"runtime metadata validates SQL schema/mapping");
            if(!await db.tblUser.AnyAsync(u=>u.IdUser==11))
            {
                db.AddRange(new tblRole{IdRole=1,RoleName="Admin"},new tblRole{IdRole=2,RoleName="Customer"},new tblRole{IdRole=3,RoleName="Staff"},
                new tblUser{IdUser=11,IdRole=1,UserName="fixture-admin",Password="synthetic",IsActive=true},new tblUser{IdUser=20,IdRole=2,UserName="fixture-customer",Password="synthetic",IsActive=true},new tblUser{IdUser=21,IdRole=3,UserName="fixture-staff",Password="synthetic",IsActive=true},
                new tblBranch{IdBranch=1,BranchName="Synthetic",IsActive=true},new tblBooking_status{IdStatus=1,StatusName="Reserved",isActive=true},new tblBooking_status{IdStatus=3,StatusName="Cancelled",isActive=true});await db.SaveChangesAsync();
            }
        }
        async Task<int> Seed(bool promo=false,int redeem=0)
        {
            await using var db=new LedgerFixture(options);var customerId=await db.tblCustomer.Where(c=>c.IdUser==20).Select(c=>(int?)c.IdCustomer).SingleOrDefaultAsync();
            if(!customerId.HasValue)
            {
                customerId=(await db.tblCustomer.Select(c=>(int?)c.IdCustomer).MaxAsync()??0)+1;
                db.Add(new tblCustomer{IdCustomer=customerId.Value,IdUser=20,FullName="Synthetic SQL customer",IsActive=true});db.Add(new tblMembershipCard{IdCustomer=customerId.Value,CardNumber="SQL"+Guid.NewGuid().ToString("N")[..12],Points=100,Status="Active"});
            }
            var booking=new tblBooking{IdBranch=1,IdCustomer=customerId,IdStatus=1,isActive=true,BookingDate=DateTime.Today,TimeSlot="18:00",Email="no-network@example.invalid"};
            var order=new tblOrder{Booking=booking,IdCustomer=customerId,OrderDate=DateTime.Now,Status=1,IsPristineDraft=false,TotalAmount=500000,OriginalAmount=500000,PointsRedeemed=redeem,RedeemAmount=redeem*1000,PaymentMethod="Chưa xác định"};
            order.tblOrder_detail.Add(new(){Quantity=1,PriceSale=500000,OriginalPrice=500000,Amount=500000});db.Add(order);await db.SaveChangesAsync();
            if(promo){var p=new tblPromotion{Code="SQL"+Guid.NewGuid().ToString("N")[..12],Name="Synthetic",DiscountType=PromotionDiscountType.FixedAmount,FixedAmount=10000,ApplyToAllBranches=true,StartAtUtc=DateTime.UtcNow.AddDays(-1),EndAtUtc=DateTime.UtcNow.AddDays(1),CreatedAtUtc=DateTime.UtcNow,MaxTotalUses=100,MaxUsesPerCustomer=10,IsActive=true};db.Add(p);await db.SaveChangesAsync();await new OrderPromotionService(db,Settlement(db)).ApplyAsync(order.IdOrder,p.Code);}
            // Applying a promotion deliberately resets a customer's redemption preview.
            // Set the synthetic finalized redemption snapshot AFTER Apply, before any receipt.
            if(redeem>0){order.PointsRedeemed=redeem;order.RedeemAmount=redeem*1000;await db.SaveChangesAsync();}
            return order.IdOrder;
        }
        async Task<VnpayPayment> Start(int id,Guid? key=null)
        {await using var db=new LedgerFixture(options);var result=await Service(db).StartAsync(User(),id,key??Guid.NewGuid(),"127.0.0.1");return await db.VnpayPayments.AsNoTracking().SingleAsync(v=>v.Id==result.Id);}
        var sequence=100000000L+DateTime.UtcNow.Ticks%100000000;
        Dictionary<string,string[]> Callback(VnpayPayment v,string code="00",string status="00",long? amount=null,string? info=null,string? transaction=null)
        {
            var d=new Dictionary<string,string>{["vnp_TmnCode"]=v.TmnCode,["vnp_TxnRef"]=v.TxnRef,["vnp_Amount"]=(amount??(long)v.Amount*100).ToString(),["vnp_OrderInfo"]=info??v.OrderInfo,["vnp_TransactionNo"]=transaction??Interlocked.Increment(ref sequence).ToString(),["vnp_ResponseCode"]=code,["vnp_TransactionStatus"]=status,["vnp_PayDate"]=DateTime.UtcNow.AddHours(7).ToString("yyyyMMddHHmmss")};
            d["vnp_SecureHash"]=VnpayProtocol.Signature(VnpayProtocol.Canonical(d),settings.Sandbox.HashSecret);return d.ToDictionary(p=>p.Key,p=>new[]{p.Value});
        }
        async Task<VnpayIpnResult> Ipn(Dictionary<string,string[]> query){await using var db=new LedgerFixture(options);return await Service(db).IpnAsync(query);}
        async Task State(int id,VnpayState state,LedgerStatus ledger,bool paid,string label)
        {await using var db=new LedgerFixture(options);var v=await db.VnpayPayments.SingleAsync(v=>v.IdOrder==id);var p=await db.OrderPayments.FindAsync(v.OrderPaymentId);var o=await db.tblOrder.FindAsync(id);Check(v.State==state&&p!.Status==ledger&&o!.PaymentTime.HasValue==paid,label);}
        async Task Constraint(string sql,int id,string label,int error=547)
        {
            await using var c=new SqlConnection(connection);await c.OpenAsync();await using var tx=await c.BeginTransactionAsync();await using var cmd=c.CreateCommand();cmd.Transaction=(SqlTransaction)tx;cmd.CommandText=sql;cmd.Parameters.AddWithValue("@order",id);
            try{await cmd.ExecuteNonQueryAsync();throw new Exception("SQL accepted invalid data: "+label);}catch(SqlException e)when(e.Number==error){Check(true,label);}finally{await tx.RollbackAsync();}
        }
        await using(var c=new SqlConnection(connection))
        {
            await c.OpenAsync();await using var cmd=c.CreateCommand();cmd.CommandText="SELECT (SELECT COUNT(*) FROM sys.tables WHERE object_id IN(OBJECT_ID('dbo.tblVnpayPayment'),OBJECT_ID('dbo.tblVnpayIpnEvent'))),(SELECT COUNT(*) FROM sys.key_constraints WHERE parent_object_id IN(OBJECT_ID('dbo.tblVnpayPayment'),OBJECT_ID('dbo.tblVnpayIpnEvent')) AND type='PK'),(SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id IN(OBJECT_ID('dbo.tblVnpayPayment'),OBJECT_ID('dbo.tblVnpayIpnEvent'))),(SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id IN(OBJECT_ID('dbo.tblVnpayPayment'),OBJECT_ID('dbo.tblVnpayIpnEvent'))),(SELECT COUNT(*) FROM sys.indexes WHERE object_id IN(OBJECT_ID('dbo.tblVnpayPayment'),OBJECT_ID('dbo.tblVnpayIpnEvent')) AND index_id>0 AND is_primary_key=0)";
            await using var r=await cmd.ExecuteReaderAsync();await r.ReadAsync();Check(Enumerable.Range(0,5).Select(r.GetInt32).SequenceEqual(new[]{2,2,3,4,7}),"2 provider tables, 2 PK, 3 FK, 4 CHECK, 7 secondary indexes");
        }
        async Task<(int,VnpayPayment)> Pending(){var order=await Seed();return(order,await Start(order));}
        if(!remaining)
        {
        var id=await Seed(true);var key=Guid.NewGuid();var attempt=await Start(id,key);Check((await Start(id,key)).Id==attempt.Id,"SQL Start idempotency");
        await State(id,VnpayState.Pending,LedgerStatus.Pending,false,"Pending never Paid");Check(attempt.RowVersion.Length==8,"SQL RowVersion generated");
        await using(var db=new LedgerFixture(options))await Deny(()=>Service(db).StartAsync(User(),id,Guid.NewGuid(),"127.0.0.1"),"double Start denied");
        foreach(var codes in new[]{"ResponseCode=NULL,TransactionStatus='00'","ResponseCode='00',TransactionStatus=NULL","ResponseCode=NULL,TransactionStatus=NULL","ResponseCode='01',TransactionStatus='00'"})
            await Constraint("UPDATE dbo.tblVnpayPayment SET State=2,ConfirmedAtUtc=SYSUTCDATETIME(),IpnReceivedAtUtc=SYSUTCDATETIME(),TransactionNo='999111',"+codes+" WHERE IdOrder=@order",id,"success CHECK rejects "+codes);
        foreach(var assignment in new[]{"State=6","Amount=0","ExpiresAtUtc=CreatedAtUtc","CustomerUserId=-999","IdOrder=-999"})await Constraint("UPDATE dbo.tblVnpayPayment SET "+assignment+" WHERE IdOrder=@order",id,"CHECK/FK rejects "+assignment);
        var second=await Seed();var secondAttempt=await Start(second);
        await Constraint($"UPDATE dbo.tblVnpayPayment SET TxnRef='{attempt.TxnRef}' WHERE IdOrder=@order",second,"unique reference enforced",2601);
        await using(var db=new LedgerFixture(options))Check(await db.VnpayPayments.CountAsync(v=>v.TransactionNo==null)>=2,"multiple null transaction numbers allowed");
        var signed=Callback(attempt);var tampered=signed.ToDictionary(p=>p.Key,p=>p.Value.ToArray());tampered["vnp_Amount"]=["1"];
        Check((await Ipn(tampered)).RspCode=="97","bad signature rejected on SQL path");
        await using(var db=new LedgerFixture(options))Check(!await db.VnpayIpnEvents.AnyAsync(e=>e.VnpayPaymentId==attempt.Id),"bad signature no persisted event");
        Check((await Ipn(signed)).RspCode=="00","valid IPN success commits");await State(id,VnpayState.Succeeded,LedgerStatus.Confirmed,true,"success state persisted fresh context");
        Check((await Ipn(signed)).RspCode=="02","duplicate callback acknowledged");
        await using(var db=new LedgerFixture(options))
        {
            Check(await db.tblPointHistory.CountAsync(h=>h.ReferenceId==id&&h.ChangeType=="Earn")==1&&await db.tblPointHistory.Where(h=>h.ReferenceId==id).SumAsync(h=>h.Points)==49,"promotion payable earns 49 points once");
            Check(await db.tblPromotionUsage.CountAsync(u=>u.IdOrder==id&&u.State==PromotionUsageState.Redeemed)==1,"promotion redeemed once");
            Check(await db.VnpayIpnEvents.CountAsync(e=>e.VnpayPaymentId==attempt.Id)==1,"one event per fingerprint");
            var stats=new RestaurantStatisticsService(db);Check(await stats.Paid(db.tblBranch).CountAsync(o=>o.Id==id)==1&&(await stats.Paid(db.tblBranch).SingleAsync(o=>o.Id==id)).Revenue==490000,"SQL report revenue one Order once");
            Check((await stats.Methods(stats.Paid(db.tblBranch).Where(o=>o.Id==id)).SingleAsync()).Label=="VNPAY","SQL VNPAY allocation translates and executes");
            Check(!(await db.VnpayPayments.FindAsync(attempt.Id))!.RowVersion.SequenceEqual(attempt.RowVersion),"RowVersion changes after success");
            await Deny(()=>Manual(db).AdjustAsync(User(11,"Admin"),id,attempt.OrderPaymentId,LedgerMethod.Cash,0,Guid.NewGuid(),"synthetic correction","synthetic evidence"),"VNPAY cannot be relabelled Cash");
        }
        await Constraint($"INSERT dbo.tblVnpayIpnEvent(Id,VnpayPaymentId,Fingerprint,AmountMinor,ResponseCode,TransactionStatus,ReceivedAtUtc,Outcome) SELECT NEWID(),VnpayPaymentId,Fingerprint,AmountMinor,ResponseCode,TransactionStatus,ReceivedAtUtc,Outcome FROM dbo.tblVnpayIpnEvent WHERE VnpayPaymentId='{attempt.Id}'",id,"unique fingerprint enforced",2601);
        await Constraint($"UPDATE dbo.tblVnpayIpnEvent SET AmountMinor=-1 WHERE VnpayPaymentId='{attempt.Id}'",id,"negative minor rejected");
        await Constraint($"UPDATE dbo.tblVnpayIpnEvent SET VnpayPaymentId='00000000-0000-0000-0000-000000000001' WHERE VnpayPaymentId='{attempt.Id}'",id,"orphan event rejected");
        await Constraint($"DELETE dbo.tblVnpayPayment WHERE Id='{attempt.Id}'",id,"NO ACTION protects provider audit parent");
        await using(var db=new LedgerFixture(options)){var e=await db.VnpayIpnEvents.FirstAsync(e=>e.VnpayPaymentId==attempt.Id);e.Outcome="overwrite";await Deny(()=>db.SaveChangesAsync(),"EF async audit UPDATE blocked");}
        await using(var db=new LedgerFixture(options)){var e=await db.VnpayIpnEvents.FirstAsync(e=>e.VnpayPaymentId==attempt.Id);db.Remove(e);await Deny(()=>Task.FromResult(db.SaveChanges()),"EF sync audit DELETE blocked");}
        var (wrongAmount,wa)=await Pending();Check((await Ipn(Callback(wa,amount:1))).RspCode=="04","signed wrong amount returns 04");await State(wrongAmount,VnpayState.NeedsReview,LedgerStatus.NeedsReview,false,"wrong amount review no Paid");
        var (wrongOrder,wo)=await Pending();Check((await Ipn(Callback(wo,info:"Order 999"))).RspCode=="01","wrong signed OrderInfo returns 01");await State(wrongOrder,VnpayState.NeedsReview,LedgerStatus.NeedsReview,false,"wrong Order review no Paid");
        foreach(var code in new[]{"24","11"}){var (failure,v)=await Pending();Check((await Ipn(Callback(v,code,"02"))).RspCode=="00","terminal IPN result "+code);await State(failure,code=="11"?VnpayState.Expired:VnpayState.Failed,LedgerStatus.Failed,false,"failure/expiry persists "+code);}
        var (raceOrder,race)=await Pending();var concurrent=Callback(race);var results=await Task.WhenAll(Ipn(concurrent),Ipn(concurrent));Check(results.Count(r=>r.RspCode=="00")==1&&results.Count(r=>r.RspCode=="02")==1,"concurrent duplicate IPN one settlement");
        await using(var db=new LedgerFixture(options))Check(await db.tblPointHistory.CountAsync(h=>h.ReferenceId==raceOrder&&h.ChangeType=="Earn")==1&&await db.VnpayIpnEvents.CountAsync(e=>e.VnpayPaymentId==race.Id)==1,"race one Earn/event in fresh context");
        }
        if(!extrasOnly)
        {
        var rollback=await Seed(true,10);var rv=await Start(rollback);
        await using(var db=new LedgerFixture(options)){var customer=await db.tblOrder.Where(o=>o.IdOrder==rollback).Select(o=>o.IdCustomer).SingleAsync();var card=await db.tblMembershipCard.SingleAsync(c=>c.IdCustomer==customer);card.Points=0;await db.SaveChangesAsync();}
        Check((await Ipn(Callback(rv))).RspCode=="00","settlement rejection retains received evidence");await State(rollback,VnpayState.NeedsReview,LedgerStatus.ReceivedUnallocated,false,"savepoint rollback SQL retains receipt but not Paid");
        await using(var db=new LedgerFixture(options))Check(!await db.tblPointHistory.AnyAsync(h=>h.ReferenceId==rollback)&&await db.tblPromotionUsage.AnyAsync(u=>u.IdOrder==rollback&&u.State==PromotionUsageState.Reserved),"fresh context points/promo/header reverted by savepoint");
        var cash=await Seed();await using(var db=new LedgerFixture(options))await Manual(db).ConfirmAsync(User(11,"Admin"),cash,LedgerMethod.Cash,200000,Guid.NewGuid(),true,null);
        await using(var db=new LedgerFixture(options))await Deny(()=>Service(db).StartAsync(User(),cash,Guid.NewGuid(),"127.0.0.1"),"customer cannot split VNPAY after Cash");
        await using(var db=new LedgerFixture(options))await Manual(db).ConfirmAsync(User(11,"Admin"),cash,LedgerMethod.BankTransfer,300000,Guid.NewGuid(),true,"synthetic verified bank");
        await using(var db=new LedgerFixture(options))Check((await Manual(db).ReadAsync(User(11,"Admin"),cash))!.FullyCollected&&await db.tblPointHistory.CountAsync(h=>h.ReferenceId==cash&&h.ChangeType=="Earn")==1,"Cash/BankTransfer regression settles once");
        var (lateOrder,late)=await Pending();await Ipn(Callback(late,"24","02"));
        await using(var db=new LedgerFixture(options))await Manual(db).ConfirmAsync(User(11,"Admin"),lateOrder,LedgerMethod.Cash,500000,Guid.NewGuid(),true,null);
        await Ipn(Callback(late));await State(lateOrder,VnpayState.NeedsReview,LedgerStatus.NeedsReview,true,"late success after Cash kept for review without reopening");
        await using(var db=new LedgerFixture(options))Check(await db.tblPointHistory.CountAsync(h=>h.ReferenceId==lateOrder&&h.ChangeType=="Earn")==1,"late callback no double points");
        var closed=await Seed();var cv=await Start(closed);await using(var db=new LedgerFixture(options)){var booking=await db.tblBooking.SingleAsync(b=>b.IdBooking==db.tblOrder.Where(o=>o.IdOrder==closed).Select(o=>o.IdBooking).First());booking.isActive=false;booking.IdStatus=3;await db.SaveChangesAsync();}
        await Ipn(Callback(cv));await State(closed,VnpayState.NeedsReview,LedgerStatus.NeedsReview,false,"cancelled Booking remains closed after callback");
        var momo=await Seed();await using(var db=new LedgerFixture(options)){db.Add(new tblMomoPayment{IdOrder=momo,PartnerCode="fixture",RequestId="m"+momo,MomoOrderId="m"+momo,Amount=500000,State=MomoPaymentState.Failed,OrderInfo="synthetic",ExtraData=""});await db.SaveChangesAsync();}
        await using(var db=new LedgerFixture(options))await Deny(()=>Service(db).StartAsync(User(),momo,Guid.NewGuid(),"127.0.0.1"),"MoMo failed attempt excludes VNPAY");
        }
        if(extrasOnly)
        {
            var redeemOrder=await Seed(redeem:10);
            await using(var db=new LedgerFixture(options)){var customer=await db.tblOrder.Where(o=>o.IdOrder==redeemOrder).Select(o=>o.IdCustomer).SingleAsync();var card=await db.tblMembershipCard.SingleAsync(c=>c.IdCustomer==customer);card.Points=100;await db.SaveChangesAsync();}
            var redeemAttempt=await Start(redeemOrder);var redeemIpn=Callback(redeemAttempt);await Ipn(redeemIpn);await Ipn(redeemIpn);
            await State(redeemOrder,VnpayState.Succeeded,LedgerStatus.Confirmed,true,"online redemption valid settlement SQL");
            await using(var db=new LedgerFixture(options))Check(await db.tblPointHistory.CountAsync(h=>h.ReferenceId==redeemOrder&&h.ChangeType=="Use")==1&&await db.tblPointHistory.CountAsync(h=>h.ReferenceId==redeemOrder&&h.ChangeType=="Earn")==1&&await db.tblPointHistory.Where(h=>h.ReferenceId==redeemOrder&&h.ChangeType=="Use").SumAsync(h=>h.Points)==10,"duplicate IPN never uses/earns points twice");
            var (rvOrder,rvAttempt)=await Pending();
            await using(var a=new LedgerFixture(options))await using(var b=new LedgerFixture(options))
            {
                var first=await a.OrderPayments.FindAsync(rvAttempt.OrderPaymentId);var stale=await b.OrderPayments.FindAsync(rvAttempt.OrderPaymentId);
                first!.ClosedAtUtc=DateTime.UtcNow;await a.SaveChangesAsync();stale!.IsDisputed=true;
                try{await b.SaveChangesAsync();throw new Exception("Expected stale RowVersion rejection");}catch(DbUpdateConcurrencyException){Check(true,"SQL RowVersion rejects stale concurrent writer");}
            }
            // Metadata returned by Start is Pending; read confirmed TransactionNo in a fresh context.
            string confirmedTxn;
            await using(var db=new LedgerFixture(options))confirmedTxn=(await db.VnpayPayments.AsNoTracking().SingleAsync(v=>v.Id==redeemAttempt.Id)).TransactionNo!;
            await Constraint($"UPDATE dbo.tblVnpayPayment SET TransactionNo='{confirmedTxn}' WHERE IdOrder=@order",rvOrder,"unique nonnull provider transaction enforced",2601);
            await Constraint($"UPDATE dbo.tblVnpayPayment SET OrderPaymentId='{redeemAttempt.OrderPaymentId}',IdOrder={redeemOrder} WHERE IdOrder=@order",rvOrder,"unique provider-per-ledger receipt enforced",2601);
            var untouched=await Seed();
            await using(var db=new LedgerFixture(options))
            {
                var context=new Microsoft.AspNetCore.Http.DefaultHttpContext();
                var controller=new KD_Restaurant.Controllers.VnpayController(Service(db),gateway,Options.Create(settings),enabled){ControllerContext=new Microsoft.AspNetCore.Mvc.ControllerContext{HttpContext=context}};
                var receiptCount=await db.OrderPayments.CountAsync();var pointCount=await db.tblPointHistory.CountAsync();controller.Return();
                Check(receiptCount==await db.OrderPayments.CountAsync()&&pointCount==await db.tblPointHistory.CountAsync()&&!(await db.tblOrder.FindAsync(untouched))!.PaymentTime.HasValue,"Return controller read-only against SQL state");
                await Deny(()=>Service(db).StartAsync(User(21,"Staff"),untouched,Guid.NewGuid(),"127.0.0.1"),"SQL account role guard denies staff online payment");
                await Deny(()=>Service(db).StartAsync(new ClaimsPrincipal(),untouched,Guid.NewGuid(),"127.0.0.1"),"SQL service denies anonymous");
                await Deny(()=>Service(db).StartAsync(User(),-999,Guid.NewGuid(),"127.0.0.1"),"SQL service denies unknown Order");
            }
            var probe="VnpayRollbackProbe_"+Guid.NewGuid().ToString("N");
            await using(var c=new SqlConnection(connection))
            {
                await c.OpenAsync();await using(var cmd=c.CreateCommand())
                {
                    cmd.CommandText=$"SET XACT_ABORT ON; BEGIN TRY BEGIN TRANSACTION; CREATE TABLE dbo.[{probe}] (Id int NOT NULL PRIMARY KEY); INSERT dbo.[{probe}](Id) VALUES(1); THROW 51200, 'Synthetic failure after DDL/DML', 1; COMMIT; END TRY BEGIN CATCH IF XACT_STATE()<>0 ROLLBACK; THROW; END CATCH;";
                    try{await cmd.ExecuteNonQueryAsync();throw new Exception("Expected injected rollback");}catch(SqlException e)when(e.Number==51200){Check(true,"SQL TRY/CATCH handles injected failure after DDL and DML");}
                    cmd.CommandText=$"SELECT @@TRANCOUNT,OBJECT_ID(N'dbo.{probe}',N'U')";await using var r=await cmd.ExecuteReaderAsync();await r.ReadAsync();Check(Convert.ToInt32(r.GetValue(0))==0&&r.IsDBNull(1),"DDL/DML rolled back; no probe table survives and no open transaction");
                }
            }
        }
        Console.WriteLine($"PASS: {count} SQL constraint/settlement/concurrency checks on new LocalDB only; no provider network or Production.");
    }
}
