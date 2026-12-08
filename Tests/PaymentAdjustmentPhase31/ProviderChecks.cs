using System.Security.Claims;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

internal static class ProviderChecks
{
    public static async Task RunAsync(DbContextOptions<KDContext> options,IConfiguration config,IOptions<PaymentLedgerOptions> enabled,FixtureClock clock,
        Func<bool,Task<int>> seed,Func<int,int,LedgerMethod,Task<Guid>> collect,Action<bool,string> check)
    {
        ClaimsPrincipal User(int id=11,string role="Admin")=>new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,id.ToString()),new(ClaimTypes.Role,role)],"p31-provider-fixture"));
        var settings=Options.Create(new VnpayOptions{Enabled=true,Sandbox=new(){TmnCode="FIXTURE1",HashSecret="P31-SYNTHETIC-ONLY",PaymentUrl="https://sandbox.vnpayment.vn/paymentv2/vpcpay.html",ReturnUrl="https://fixture.example/Vnpay/Return",IpnUrl="https://fixture.example/Vnpay/Ipn"}});
        var gateway=new VnpayProtocol(settings);
        MomoSettlementService Settlement(KDContext db)=>new(db,new NoNetworkMomo(),new MembershipService(db));
        OrderPaymentService Manual(KDContext db)=>new(db,new AccessControl(db,config),Settlement(db),enabled,clock);
        VnpayPaymentService Vnpay(KDContext db)=>new(db,Settlement(db),gateway,settings,enabled,clock);
        var sequence=100000000L+DateTime.UtcNow.Ticks%100000000;
        Dictionary<string,string[]> Callback(VnpayPayment v,bool success)
        {
            var d=new Dictionary<string,string>{["vnp_TmnCode"]=v.TmnCode,["vnp_TxnRef"]=v.TxnRef,["vnp_Amount"]=((long)v.Amount*100).ToString(),["vnp_OrderInfo"]=v.OrderInfo,["vnp_TransactionNo"]=(++sequence).ToString(),["vnp_ResponseCode"]=success?"00":"24",["vnp_TransactionStatus"]=success?"00":"02",["vnp_PayDate"]=DateTime.UtcNow.AddHours(7).ToString("yyyyMMddHHmmss")};
            d["vnp_SecureHash"]=VnpayProtocol.Signature(VnpayProtocol.Canonical(d),settings.Value.Sandbox.HashSecret);return d.ToDictionary(p=>p.Key,p=>new[]{p.Value});
        }
        async Task<VnpayPayment> Start(int id){await using var db=new LedgerFixture(options);var result=await Vnpay(db).StartAsync(User(20,"Customer"),id,Guid.NewGuid(),"127.0.0.1");return await db.VnpayPayments.AsNoTracking().SingleAsync(v=>v.Id==result.Id);}
        async Task<VnpayIpnResult> Ipn(Dictionary<string,string[]> q){await using var db=new LedgerFixture(options);return await Vnpay(db).IpnAsync(q);}
        async Task Denied(int id,Guid receipt,string label)
        {
            await using var db=new LedgerFixture(options);
            try{await Manual(db).AdjustAsync(User(),id,receipt,LedgerMethod.BankTransfer,0,Guid.NewGuid(),"Synthetic reason","Synthetic evidence");}
            catch(InvalidOperationException){check(true,label);return;}
            throw new Exception("Expected rejection "+label);
        }
        var providerOrder=await seed(false);var provider=await Start(providerOrder);
        await Denied(providerOrder,provider.OrderPaymentId,"Pending VNPAY receipt not adjustable");
        await Ipn(Callback(provider,true));
        await Denied(providerOrder,provider.OrderPaymentId,"successful VNPAY cannot relabel to BankTransfer");
        await using(var db=new LedgerFixture(options))check((await Manual(db).ReadAsync(User(),providerOrder))!.AdjustmentOptions[provider.OrderPaymentId].Code=="METHOD_NOT_ALLOWED","GET VNPAY method-specific denial");
        foreach(var momoState in new[]{MomoPaymentState.Pending,MomoPaymentState.NeedsReview})
        {
            var id=await seed(false);var receipt=await collect(id,500000,LedgerMethod.Cash);
            await using(var db=new LedgerFixture(options)){db.Add(new tblMomoPayment{IdOrder=id,RequestId="p31"+id,MomoOrderId="p31"+id,PartnerCode="synthetic",Amount=500000,State=momoState,OrderInfo="synthetic",ExtraData=""});await db.SaveChangesAsync();}
            await Denied(id,receipt,"MoMo unresolved blocks manual correction: "+momoState);
            await Denied(id,Guid.NewGuid(),"MoMo/nonledger receipt id cannot become manual receipt");
        }
        foreach(var state in new[]{VnpayState.Pending,VnpayState.NeedsReview})
        {
            var id=await seed(false);var receipt=await collect(id,500000,LedgerMethod.Cash);
            // Inconsistent provider association is deliberate negative SQL-fixture evidence:
            // even if legacy/manual summary looks paid, an unresolved provider row must block.
            await using(var db=new LedgerFixture(options)){var p=await db.OrderPayments.FindAsync(receipt);db.Add(new VnpayPayment{OrderPaymentId=receipt,IdOrder=id,CustomerUserId=20,TxnRef=Guid.NewGuid().ToString("N"),TmnCode="FIXTURE1",OrderInfo="Synthetic inconsistent evidence",Amount=500000,CreatedAtUtc=p!.CreatedAtUtc,ExpiresAtUtc=p.CreatedAtUtc.AddMinutes(15),State=state});await db.SaveChangesAsync();}
            await Denied(id,receipt,"Order-level VNPAY unresolved blocks manual correction: "+state);
            await using(var db=new LedgerFixture(options))check((await Manual(db).ReadAsync(User(),id))!.AdjustmentOptions[receipt].Code=="EXTERNAL_PAYMENT_HOLD","GET mirrors external provider hold: "+state);
        }
        var raceOrder=await seed(false);var old=await Start(raceOrder);await Ipn(Callback(old,false));var cash=await collect(raceOrder,500000,LedgerMethod.Cash);
        var success=Callback(old,true);
        async Task<bool> Correction()
        {
            try{await using var db=new LedgerFixture(options);await Manual(db).AdjustAsync(User(),raceOrder,cash,LedgerMethod.BankTransfer,0,Guid.NewGuid(),"Before late callback","Checked synthetic evidence");return true;}
            catch(Exception e)when(e is InvalidOperationException or DbUpdateException or SqlException){return false;}
        }
        var correction=Correction();var ipn=Ipn(success);await Task.WhenAll((Task)correction,ipn);
        await using(var db=new LedgerFixture(options))
        {
            var o=await db.tblOrder.FindAsync(raceOrder);var receipt=await db.OrderPayments.FindAsync(cash);var audits=await db.OrderPaymentAdjustments.CountAsync(a=>a.IdOrder==raceOrder);
            check(o!.PaymentTime.HasValue&&receipt!.Amount==500000&&receipt.PaymentMethod==LedgerMethod.Cash&&await db.tblPointHistory.CountAsync(h=>h.ReferenceId==raceOrder&&h.ChangeType=="Earn")==1,"late IPN/adjustment race preserves cash receipt, header and one Earn");
            check(audits==((await correction)?1:0)&&(await ipn).RspCode=="00"&&await db.VnpayPayments.AnyAsync(v=>v.Id==old.Id&&v.State==VnpayState.NeedsReview),"callback/correction serialized; review retained and at most one audit");
        }
        await Denied(raceOrder,cash,"manual correction denied after late IPN review");
    }
}
