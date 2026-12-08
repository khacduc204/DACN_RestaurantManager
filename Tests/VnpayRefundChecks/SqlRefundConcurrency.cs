using System.Data;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

internal static partial class SqlRefundAcceptance
{
    // SQL transaction/lock integration harness, NOT an authorization bypass in application source.
    // No Admin fixture account exists, so RefundAsync/Admin HTTP end-to-end remains BLOCKED.
    private sealed record CaseData(string Case,int OrderId,int BookingId,Guid Receipt,Guid Provider,string TxnRef);
    private const string Secret="SYNTHETIC-SQL-CONCURRENCY-ONLY";
    private static string Sign(string s)=>Convert.ToHexString(HMACSHA512.HashData(Encoding.UTF8.GetBytes(Secret),Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
    public static async Task RunAsync()
    {
        await using var connection=await OpenAsync();await using(var verify=new KDContext(DbOptions))await VnpayRefundStore.RequireAsync(verify);
        var run="RFSQL_"+Guid.NewGuid().ToString("N")[..12];var cases=new List<CaseData>();
        var existing=await ExistingSnapshotAsync();
        var options=Options.Create(new VnpayOptions{Enabled=true,QueryDrEnabled=true,RefundEnabled=true,QueryDrServerIp="127.0.0.1",Sandbox=new(){TmnCode="FIXTURE1",HashSecret=Secret,PaymentUrl="https://sandbox.vnpaytest.vn/paymentv2/vpcpay.html",ReturnUrl="https://fixture.example/Vnpay/Return",IpnUrl="https://fixture.example/Vnpay/Ipn"}});
        var testFlag=Options.Create(new PaymentLedgerOptions{Enabled=true});
        VnpayPaymentService Service(KDContext db)=>new(db,new MomoSettlementService(db,new DisabledMomo(),new MembershipService(db)),new VnpayProtocol(options),options,testFlag,TimeProvider.System);
        foreach(var label in new[]{"Refund-Refund","Refund-IPN","Refund-QueryDR","Refund-Adjustment"})
        {
            await using var db=new KDContext(DbOptions);var now=DateTime.UtcNow;
            var o=new tblOrder{Booking=new(){IdCustomer=1,IdBranch=1,IdStatus=1,isActive=true,BookingDate=DateTime.Today,TimeSlot="18:00",Email="refund-sql@example.invalid",Note=run+" "+label},IdCustomer=1,OrderDate=DateTime.Now,TotalAmount=9000,OriginalAmount=9000,Status=1,PaymentTime=now,PaymentMethod="Ledger / VNPAY",IsPristineDraft=false};
            o.tblOrder_detail.Add(new(){Quantity=1,PriceSale=9000,OriginalPrice=9000,Amount=9000});db.Add(o);await db.SaveChangesAsync();
            var receipt=new OrderPayment{IdOrder=o.IdOrder,RequestIdempotencyKey=Guid.NewGuid(),ActorId=20,Amount=9000,GoodsSnapshot=9000,PayableSnapshot=9000,CreatedAtUtc=now.AddMinutes(-1),ConfirmedAtUtc=now,Status=LedgerStatus.Confirmed,PaymentMethod=LedgerMethod.Vnpay,PaymentProvider=LedgerProvider.Vnpay};
            var provider=new VnpayPayment{IdOrder=o.IdOrder,OrderPaymentId=receipt.Id,CustomerUserId=20,Amount=9000,CreatedAtUtc=receipt.CreatedAtUtc,ConfirmedAtUtc=now,IpnReceivedAtUtc=now,ExpiresAtUtc=now.AddMinutes(14),State=VnpayState.Succeeded,TmnCode="FIXTURE1",TxnRef=Guid.NewGuid().ToString("N"),TransactionNo=(DateTime.UtcNow.Ticks%90000000000000+10000000000000).ToString(),OrderInfo=run+" "+label,ResponseCode="00",TransactionStatus="00"};
            db.Add(receipt);db.Add(provider);await db.SaveChangesAsync();var data=new CaseData(label,o.IdOrder,o.IdBooking!.Value,receipt.Id,provider.Id,provider.TxnRef);cases.Add(data);
            Console.WriteLine("CREATED SYNTHETIC CASE: "+JsonSerializer.Serialize(new{Run=run,Data=data}));
            // Persist a manifest immediately; never delete old or failed test rows.
            await File.WriteAllTextAsync("docs/VnpayRefundSqlConcurrencyData.json",JsonSerializer.Serialize(new{Run=run,Database,Cases=cases},new JsonSerializerOptions{WriteIndented=true}));
        }
        foreach(var data in cases)
        {
            var inserted=Guid.NewGuid();var requestKey=Guid.NewGuid();
            await using var a=await OpenAsync();await using var tx=(SqlTransaction)await a.BeginTransactionAsync(IsolationLevel.Serializable);
            await LockAsync(a,tx,data);await InsertAsync(a,tx,data,inserted,requestKey,6000,run);
            var otherSession=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<string> concurrent;
            if(data.Case=="Refund-Refund")concurrent=Task.Run(async()=>
            {
                await using var b=await OpenAsync();otherSession.SetResult(b.ServerProcessId);await using var btx=(SqlTransaction)await b.BeginTransactionAsync(IsolationLevel.Serializable);
                await LockAsync(b,btx,data);
                await using var sum=b.CreateCommand();sum.Transaction=btx;sum.CommandText="SELECT COALESCE(SUM(CONVERT(bigint,Amount)),0) FROM dbo.tblVnpayRefund WHERE VnpayPaymentId=@v AND State IN(0,1,2)";sum.Parameters.AddWithValue("@v",data.Provider);
                var used=Convert.ToInt64(await sum.ExecuteScalarAsync());if(used+6000<=9000)throw new Exception("Over-refund was not blocked");await btx.RollbackAsync();return "second refund denied by locked balance";
            });
            else if(data.Case=="Refund-IPN")concurrent=Task.Run(async()=>
            {
                await using var db=new KDContext(DbOptions);await db.Database.OpenConnectionAsync();otherSession.SetResult(((SqlConnection)db.Database.GetDbConnection()).ServerProcessId);
                var result=await Service(db).IpnAsync(Ipn(provider:await db.VnpayPayments.AsNoTracking().SingleAsync(v=>v.Id==data.Provider)));
                if(result.RspCode!="02")throw new Exception("Duplicate IPN did not retain successful receipt");return "real IPN handler retained receipt";
            });
            else if(data.Case=="Refund-QueryDR")concurrent=Task.Run(async()=>
            {
                await using var db=new KDContext(DbOptions);await db.Database.OpenConnectionAsync();otherSession.SetResult(((SqlConnection)db.Database.GetDbConnection()).ServerProcessId);
                var p=await db.VnpayPayments.AsNoTracking().SingleAsync(v=>v.Id==data.Provider);
                var verified=await new VnpayQueryDrClient(new HttpClient(new SyntheticQueryHandler(p)),options).QueryAsync(p,DateTime.UtcNow);
                if(verified?.Success!=true)throw new Exception("Synthetic QueryDR response verification failed");
                // Public Admin route is blocked without an Admin account. Invoke the same internal
                // evidence engine after real QueryDR checksum verification; never fake an IPN signature.
                var method=typeof(VnpayPaymentService).GetMethod("AcceptVerifiedAsync",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!;
                var outcome=await (Task<VnpayIpnResult>)method.Invoke(Service(db),[verified,true])!;
                if(outcome.RspCode!="02")throw new Exception("QueryDR duplicate did not retain receipt");return "verified QueryDR shared settlement retained receipt (test-only engine invocation)";
            });
            else concurrent=Task.Run(async()=>
            {
                await using var db=new KDContext(DbOptions);await db.Database.OpenConnectionAsync();otherSession.SetResult(((SqlConnection)db.Database.GetDbConnection()).ServerProcessId);
                await using var btx=await PaymentTransaction.BeginAsync(db);
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT [IdBooking] FROM [tblBooking] WITH (UPDLOCK,HOLDLOCK) WHERE [IdBooking]={data.BookingId}");await PaymentTransaction.LockOrderAsync(db,data.OrderId);
                var o=await db.tblOrder.Include(o=>o.Booking).ThenInclude(b=>b.Branch).SingleAsync(o=>o.IdOrder==data.OrderId);var p=await db.OrderPayments.SingleAsync(p=>p.Id==data.Receipt);
                var held=await db.VnpayRefunds.AnyAsync(r=>r.IdOrder==data.OrderId&&r.State!=VnpayRefundState.Failed);
                var decision=PaymentAdjustmentPolicy.Evaluate(o,p,DateTime.UtcNow,true,true,held);
                if(decision.Allowed||!held)throw new Exception("VNPAY adjustment was allowed during refund");await btx.RollbackAsync();return "SQL locked read + actual adjustment policy rejected provider receipt; no audit";
            });
            var sid=await otherSession.Task.WaitAsync(TimeSpan.FromSeconds(10));
            try
            {
                await WaitForSqlBlockAsync(connection,sid,a.ServerProcessId);
                await tx.CommitAsync();var outcome=await concurrent.WaitAsync(TimeSpan.FromSeconds(30));
                await using var fresh=new KDContext(DbOptions);var requests=await fresh.VnpayRefunds.AsNoTracking().Where(r=>r.IdOrder==data.OrderId).ToListAsync();
                var receipt=await fresh.OrderPayments.AsNoTracking().SingleAsync(p=>p.Id==data.Receipt);var o=await fresh.tblOrder.AsNoTracking().SingleAsync(o=>o.IdOrder==data.OrderId);
                if(requests.Count!=1||requests.Single().Amount!=6000||requests.Single().State!=VnpayRefundState.Pending||receipt.Amount!=9000||receipt.Status!=LedgerStatus.Confirmed||!o.PaymentTime.HasValue||
                    await fresh.tblPointHistory.AnyAsync(h=>h.ReferenceId==data.OrderId)||await fresh.tblPromotionUsage.AnyAsync(u=>u.IdOrder==data.OrderId)||await fresh.OrderPaymentAdjustments.AnyAsync(x=>x.IdOrder==data.OrderId))throw new Exception("Financial invariant changed");
                Console.WriteLine("PASS SQL CONCURRENCY "+data.Case+": real SQL blocking observed, "+outcome+"; 6000 held / 0 refunded / 3000 available; receipt/Paid/points/promotion preserved.");
            }
            catch{try{await tx.RollbackAsync();}catch(InvalidOperationException){}throw;}
        }
        var after=await ExistingSnapshotAsync(existing);
        if(after.Hash!=existing.Hash)throw new Exception("Pre-existing business data changed; STOP");
        Console.WriteLine("PASS: exactly 4 SQL concurrency scenarios; pre-existing rows/account/role/assignment/card/history fingerprints unchanged. Raw SQL reservation harness + actual IPN/QueryDR engine/policy, NOT Admin RefundAsync end-to-end acceptance. No provider network.");
    }
    private static async Task LockAsync(SqlConnection c,SqlTransaction tx,CaseData d)
    {await using var cmd=c.CreateCommand();cmd.Transaction=tx;cmd.CommandTimeout=15;cmd.CommandText="SELECT IdBooking FROM dbo.tblBooking WITH(UPDLOCK,HOLDLOCK) WHERE IdBooking=@b; SELECT IdOrder FROM dbo.tblOrder WITH(UPDLOCK,HOLDLOCK) WHERE IdOrder=@o";cmd.Parameters.AddWithValue("@b",d.BookingId);cmd.Parameters.AddWithValue("@o",d.OrderId);await cmd.ExecuteNonQueryAsync();}
    private static async Task InsertAsync(SqlConnection c,SqlTransaction tx,CaseData d,Guid id,Guid key,int amount,string run)
    {
        await using var cmd=c.CreateCommand();cmd.Transaction=tx;cmd.CommandText="""
INSERT dbo.tblVnpayRefund(Id,RequestKey,RequestId,VnpayPaymentId,OrderPaymentId,IdOrder,Amount,CapturedSnapshot,TransactionType,Reason,ActorId,CreatedAtUtc,State)
VALUES(@id,@key,@rid,@v,@p,@o,@amount,9000,'03',@reason,20,SYSUTCDATETIME(),0);
INSERT dbo.tblVnpayRefundAudit(Id,RefundId,Fingerprint,Outcome,AmountDelta,RecordedAtUtc) VALUES(NEWID(),@id,@fp,N'RESERVED',0,SYSUTCDATETIME());
""";
        cmd.Parameters.AddWithValue("@id",id);cmd.Parameters.AddWithValue("@key",key);cmd.Parameters.AddWithValue("@rid",Guid.NewGuid().ToString("N"));cmd.Parameters.AddWithValue("@v",d.Provider);cmd.Parameters.AddWithValue("@p",d.Receipt);cmd.Parameters.AddWithValue("@o",d.OrderId);cmd.Parameters.AddWithValue("@amount",amount);cmd.Parameters.AddWithValue("@reason",run+" "+d.Case);cmd.Parameters.AddWithValue("@fp",Convert.ToHexString(SHA256.HashData(id.ToByteArray())));await cmd.ExecuteNonQueryAsync();
    }
    private static async Task WaitForSqlBlockAsync(SqlConnection observer,int sid,int blocker)
    {
        for(var i=0;i<100;i++)
        {
            await using var cmd=observer.CreateCommand();cmd.CommandText="SELECT COUNT(*) FROM sys.dm_exec_requests WHERE session_id=@sid AND blocking_session_id=@blocker AND wait_type LIKE N'LCK_M_%' AND database_id=DB_ID()";cmd.Parameters.AddWithValue("@sid",sid);cmd.Parameters.AddWithValue("@blocker",blocker);
            if(Convert.ToInt32(await cmd.ExecuteScalarAsync())==1)return;await Task.Delay(100);
        }
        throw new Exception("No real SQL lock wait observed; do not claim concurrency PASS");
    }
    private static IEnumerable<KeyValuePair<string,string[]>> Ipn(VnpayPayment provider)
    {
        var d=new Dictionary<string,string>{["vnp_TmnCode"]=provider.TmnCode,["vnp_TxnRef"]=provider.TxnRef,["vnp_Amount"]="900000",["vnp_TransactionNo"]=provider.TransactionNo!,["vnp_OrderInfo"]=provider.OrderInfo,["vnp_PayDate"]=provider.ConfirmedAtUtc!.Value.AddHours(7).ToString("yyyyMMddHHmmss"),["vnp_ResponseCode"]="00",["vnp_TransactionStatus"]="00"};
        d["vnp_SecureHash"]=Sign(string.Join("&",d.OrderBy(p=>p.Key,StringComparer.Ordinal).Select(p=>WebUtility.UrlEncode(p.Key)+"="+WebUtility.UrlEncode(p.Value))));return d.Select(p=>new KeyValuePair<string,string[]>(p.Key,[p.Value])).ToArray();
    }
    private sealed record Snapshot(Dictionary<string,string[]> Keys,string Hash);
    private static async Task<Snapshot> ExistingSnapshotAsync(Snapshot? before=null)
    {
        await using var c=await OpenAsync();var keys=before?.Keys??new Dictionary<string,string[]>();var all=new StringBuilder();
        // All older business rows, including accounts/branch grants and shared card balances.
        foreach(var (table,key) in new[]{("tblOrder","IdOrder"),("tblBooking","IdBooking"),("tblOrder_detail","Id"),("tblOrderPayment","Id"),("tblVnpayPayment","Id"),("tblVnpayIpnEvent","Id"),("tblVnpayRefund","Id"),("tblVnpayRefundAudit","Id"),("tblUser","IdUser"),("tblRole","IdRole"),("tblMembershipCard","IdCard"),("tblPointHistory","IdHistory")})
        {
            if(before==null){await using var cmd=c.CreateCommand();cmd.CommandText=$"SELECT CONVERT(nvarchar(100),[{key}]) FROM dbo.[{table}] ORDER BY [{key}]";await using var r=await cmd.ExecuteReaderAsync();var ids=new List<string>();while(await r.ReadAsync())ids.Add(r.GetString(0));keys[table]=ids.ToArray();}
            await using var query=c.CreateCommand();var idsBefore=keys[table];query.CommandText=$"SELECT * FROM dbo.[{table}] WHERE CONVERT(nvarchar(100),[{key}]) IN (SELECT [value] FROM OPENJSON(@ids)) ORDER BY [{key}] FOR JSON PATH,INCLUDE_NULL_VALUES";query.Parameters.AddWithValue("@ids",JsonSerializer.Serialize(idsBefore));
            await using var rows=await query.ExecuteReaderAsync();all.Append(table);while(await rows.ReadAsync())all.Append(rows.GetString(0));
        }
        foreach(var table in new[]{"tblUserBranch","tblRolePermission"})
        {await using var cmd=c.CreateCommand();cmd.CommandText=$"SELECT * FROM dbo.[{table}] ORDER BY 1,2 FOR JSON PATH,INCLUDE_NULL_VALUES";await using var r=await cmd.ExecuteReaderAsync();all.Append(table);while(await r.ReadAsync())all.Append(r.GetString(0));}
        return new(keys,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(all.ToString()))));
    }
    private sealed class SyntheticQueryHandler(VnpayPayment p):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            if(request.RequestUri!.AbsoluteUri!=VnpayQueryDrClient.SandboxEndpoint)throw new Exception("Unexpected destination");
            var d=new Dictionary<string,string>{["vnp_ResponseId"]=Guid.NewGuid().ToString("N"),["vnp_Command"]="querydr",["vnp_ResponseCode"]="00",["vnp_Message"]="synthetic concurrency",["vnp_TmnCode"]=p.TmnCode,["vnp_TxnRef"]=p.TxnRef,["vnp_Amount"]="900000",["vnp_BankCode"]="NCB",["vnp_PayDate"]=p.ConfirmedAtUtc!.Value.AddHours(7).ToString("yyyyMMddHHmmss"),["vnp_TransactionNo"]=p.TransactionNo!,["vnp_TransactionType"]="01",["vnp_TransactionStatus"]="00",["vnp_OrderInfo"]=p.OrderInfo,["vnp_PromotionCode"]="",["vnp_PromotionAmount"]=""};
            d["vnp_SecureHash"]=Sign(string.Join("|",new[]{"vnp_ResponseId","vnp_Command","vnp_ResponseCode","vnp_Message","vnp_TmnCode","vnp_TxnRef","vnp_Amount","vnp_BankCode","vnp_PayDate","vnp_TransactionNo","vnp_TransactionType","vnp_TransactionStatus","vnp_OrderInfo","vnp_PromotionCode","vnp_PromotionAmount"}.Select(k=>d[k])));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(d),Encoding.UTF8,"application/json")});
        }
    }
    private sealed class DisabledMomo:IMomoPaymentService
    {
        public string PartnerCode=>"synthetic";public string? ConfigurationError()=>"No network";public bool ValidateCallback(KD_Restaurant.Services.Models.MomoCallbackModel c)=>false;
        public Task<KD_Restaurant.Services.Models.MomoQueryResult?> QueryPaymentAsync(string id,CancellationToken ct=default)=>throw new Exception("No network");
        public Task<KD_Restaurant.Services.Models.MomoPaymentResult> CreatePaymentAsync(KD_Restaurant.Services.Models.MomoPaymentRequest r,CancellationToken ct=default)=>throw new Exception("No network");
    }
}
