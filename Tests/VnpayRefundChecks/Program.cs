using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Options;

var count=0;void Check(bool valid,string label){if(!valid)throw new Exception("FAIL: "+label);count++;Console.WriteLine("PASS: "+label);}
const string dbName="KD_VnpaySandbox_P32_Test_45d6f72f971446c6a2f52f34e9d59308";
if(args.SequenceEqual(new[]{"--deploy-approved-proposal"}))
{await SqlRefundAcceptance.DeployAsync();return;}
if(args.SequenceEqual(new[]{"--sql-refund-checks"}))
{await SqlRefundAcceptance.RunAsync();return;}
if(args.SequenceEqual(new[]{"--schema-preflight"}))
{
    var target=new Microsoft.Data.SqlClient.SqlConnectionStringBuilder{DataSource=@"(localdb)\MSSQLLocalDB",InitialCatalog=dbName,IntegratedSecurity=true,TrustServerCertificate=true,Pooling=false};
    await using var sql=new Microsoft.Data.SqlClient.SqlConnection(target.ConnectionString);await sql.OpenAsync();await using var c=sql.CreateCommand();
    c.CommandText="SELECT DB_NAME(),CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status')); SELECT name FROM sys.tables WHERE schema_id=SCHEMA_ID(N'dbo') AND name IN(N'tblVnpayRefund',N'tblVnpayRefundAudit')";
    await using var reader=await c.ExecuteReaderAsync();await reader.ReadAsync();if(reader.GetString(0)!=dbName||!reader.GetString(1).StartsWith("LOCALDB#",StringComparison.OrdinalIgnoreCase)||reader.GetString(2)!="ONLINE")throw new Exception("Wrong target");
    await reader.NextResultAsync();var tables=new List<string>();while(await reader.ReadAsync())tables.Add(reader.GetString(0));Console.WriteLine("READ-ONLY P32 fixture ONLINE; refund tables present: "+tables.Count+"; no DDL/DML");return;
}
if(args.SequenceEqual(new[]{"--write-proposal"}))
{
    // Provider/model SQL generation only: never OpenConnection, migrate or execute SQL.
    using var model=new KDContext(new DbContextOptionsBuilder<KDContext>().UseSqlServer(@"Server=(localdb)\MSSQLLocalDB;Database="+dbName+";Integrated Security=true;TrustServerCertificate=true").Options);
    var sql=model.Database.GenerateCreateScript();var selected=new List<string>();
    foreach(var batch in Regex.Split(sql,@"(?im)^\s*GO\s*$"))
    {
        var t=Regex.Match(batch,@"CREATE TABLE (?:\[dbo\]\.)?\[(tblVnpayRefund(?:Audit)?)\]");var index=Regex.Match(batch,@"CREATE (?:UNIQUE )?INDEX .* ON (?:\[dbo\]\.)?\[(tblVnpayRefund(?:Audit)?)\]");
        if(t.Success||index.Success)selected.Add(batch.Trim());
    }
    if(selected.Count<4)throw new Exception("Missing model DDL");
    var header="""
-- PROPOSAL ONLY: NOT EXECUTED. Add TWO refund tables on the exact P32 LocalDB fixture.
-- No migration/history/seed, no existing-table ALTER, no application or API call.
SET XACT_ABORT ON;
IF @@TRANCOUNT<>0 THROW 51000,'An independent connection without open transaction is required',1;
IF DB_NAME()<>N'KD_VnpaySandbox_P32_Test_45d6f72f971446c6a2f52f34e9d59308'
 OR CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')) NOT LIKE N'LOCALDB#%'
 THROW 51000,'Wrong target: exact P32 LocalDB fixture only',1;
BEGIN TRY
 BEGIN TRANSACTION;
 IF CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status'))<>N'ONLINE' THROW 51000,'Database not ONLINE',1;
 IF OBJECT_ID(N'dbo.tblVnpayRefund') IS NOT NULL OR OBJECT_ID(N'dbo.tblVnpayRefundAudit') IS NOT NULL
  THROW 51000,'Refund objects already exist; stop without overwrite',1;
 IF OBJECT_ID(N'dbo.tblVnpayPayment',N'U') IS NULL OR OBJECT_ID(N'dbo.tblOrderPayment',N'U') IS NULL OR OBJECT_ID(N'dbo.tblUser',N'U') IS NULL
  THROW 51000,'Missing prerequisite',1;
 IF NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.tblVnpayPayment') AND name=N'Id' AND system_type_id=36 AND is_nullable=0)
 OR NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.tblOrderPayment') AND name=N'Id' AND system_type_id=36 AND is_nullable=0)
 OR NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.tblOrderPayment') AND name=N'IdOrder' AND system_type_id=56 AND is_nullable=0)
 OR NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.tblUser') AND name=N'IdUser' AND system_type_id=56 AND is_nullable=0)
  THROW 51000,'Prerequisite key types/nullability mismatch',1;
 IF NOT EXISTS(SELECT 1 FROM sys.indexes i WHERE i.object_id=OBJECT_ID(N'dbo.tblOrderPayment') AND i.is_unique=1 AND i.is_disabled=0 AND i.has_filter=0
   AND (SELECT COUNT(*) FROM sys.index_columns k WHERE k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal>0)=2
   AND EXISTS(SELECT 1 FROM sys.index_columns k JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id WHERE k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal=1 AND c.name=N'Id')
   AND EXISTS(SELECT 1 FROM sys.index_columns k JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id WHERE k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal=2 AND c.name=N'IdOrder'))
  THROW 51000,'Missing exact receipt composite unique key',1;
 IF EXISTS(SELECT 1 FROM (VALUES(OBJECT_ID(N'dbo.tblUser'),N'IdUser'),(OBJECT_ID(N'dbo.tblVnpayPayment'),N'Id')) required(object_id,column_name)
  WHERE NOT EXISTS(SELECT 1 FROM sys.indexes i JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
   WHERE i.object_id=required.object_id AND i.is_primary_key=1 AND i.is_disabled=0 AND k.key_ordinal=1 AND c.name=required.column_name
    AND (SELECT COUNT(*) FROM sys.index_columns n WHERE n.object_id=i.object_id AND n.index_id=i.index_id AND n.key_ordinal>0)=1))
  THROW 51000,'Missing exact prerequisite primary key',1;
""";
    var footer="""
 IF (SELECT COUNT(*) FROM sys.key_constraints WHERE type='PK' AND parent_object_id IN(OBJECT_ID(N'dbo.tblVnpayRefund'),OBJECT_ID(N'dbo.tblVnpayRefundAudit')))<>2 THROW 51000,'PK postcheck failed',1;
 IF (SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id IN(OBJECT_ID(N'dbo.tblVnpayRefund'),OBJECT_ID(N'dbo.tblVnpayRefundAudit')) AND is_disabled=0 AND is_not_trusted=0 AND delete_referential_action=0)<>4 THROW 51000,'FK postcheck failed',1;
 IF (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id IN(OBJECT_ID(N'dbo.tblVnpayRefund'),OBJECT_ID(N'dbo.tblVnpayRefundAudit')) AND is_disabled=0 AND is_not_trusted=0)<>4 THROW 51000,'CHECK postcheck failed',1;
 IF (SELECT COUNT(*) FROM sys.indexes WHERE object_id IN(OBJECT_ID(N'dbo.tblVnpayRefund'),OBJECT_ID(N'dbo.tblVnpayRefundAudit')) AND is_primary_key=0 AND index_id>0 AND is_disabled=0)<>8 THROW 51000,'Index postcheck failed',1;
 COMMIT;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK;
 THROW;
END CATCH;
""";
    var output="docs/sql/KD_Restaurant_VnpayRefund_LocalDb_Proposal.sql";
    var entities=new[]{model.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(VnpayRefund))!,model.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(VnpayRefundAudit))!};
    var names=entities.SelectMany(e=>e.GetKeys().Select(k=>k.GetName()!).Concat(e.GetForeignKeys().Select(f=>f.GetConstraintName()!)).Concat(e.GetCheckConstraints().Select(c=>c.Name!))).Select(n=>"N'"+n.Replace("'","''")+"'");
    var collision="\n IF EXISTS(SELECT 1 FROM sys.objects WHERE schema_id=SCHEMA_ID(N'dbo') AND name IN("+string.Join(",",names)+")) THROW 51000,'Constraint name collision',1;\n";
    await File.WriteAllTextAsync(output,header+collision+"\n"+string.Join("\n\n",selected).Replace("REFERENCES [tblUser]","REFERENCES [dbo].[tblUser]")+"\n"+footer,new UTF8Encoding(false));Console.WriteLine("WROTE PROPOSAL ONLY; no SQL connection or execution: "+output);return;
}
if(args.Length!=0)throw new Exception("Unknown test mode");
const string secret="SYNTHETIC-REFUND-ONLY";
string Hmac(string s)=>Convert.ToHexString(HMACSHA512.HashData(Encoding.UTF8.GetBytes(secret),Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
var now=DateTime.UtcNow;var settings=new VnpayOptions{Enabled=true,RefundEnabled=true,QueryDrEnabled=true,QueryDrServerIp="127.0.0.1",Sandbox=new(){TmnCode="FIXTURE1",HashSecret=secret,PaymentUrl="https://sandbox.vnpaytest.vn/paymentv2/vpcpay.html"}};
var options=Options.Create(settings);var p=new VnpayPayment{Id=Guid.NewGuid(),OrderPaymentId=Guid.NewGuid(),IdOrder=1,Amount=9000,TmnCode="FIXTURE1",TxnRef=new string('a',32),State=VnpayState.Succeeded,Environment="Sandbox",CreatedAtUtc=now.AddMinutes(-1),ExpiresAtUtc=now.AddMinutes(14),ConfirmedAtUtc=now,IpnReceivedAtUtc=now,ResponseCode="00",TransactionStatus="00",TransactionNo="10001",CustomerUserId=20};
var receipt=new OrderPayment{Id=p.OrderPaymentId,IdOrder=1,ActorId=20,Amount=9000,CreatedAtUtc=p.CreatedAtUtc,ConfirmedAtUtc=now,Status=LedgerStatus.Confirmed,PaymentProvider=LedgerProvider.Vnpay,PaymentMethod=LedgerMethod.Vnpay};
var order=new tblOrder{IdOrder=1,TotalAmount=9000,OriginalAmount=9000,PaymentTime=now,Booking=new(){isActive=true,IdStatus=1,Branch=new(){IsActive=true}}};
var r=new VnpayRefund{RequestId=Guid.NewGuid().ToString("N"),Amount=9000,TransactionType="02",ActorId=11,CreatedAtUtc=now};
Dictionary<string,string> Reply(string code="00",string status="00")=>new(){["vnp_ResponseId"]="SYNTHETIC1",["vnp_Command"]="refund",["vnp_ResponseCode"]=code,["vnp_Message"]="synthetic test",["vnp_TmnCode"]=p.TmnCode,["vnp_TxnRef"]=p.TxnRef,["vnp_Amount"]=((long)r.Amount*100).ToString(),["vnp_BankCode"]="NCB",["vnp_PayDate"]=now.AddHours(7).ToString("yyyyMMddHHmmss"),["vnp_TransactionNo"]="20001",["vnp_TransactionType"]=r.TransactionType,["vnp_TransactionStatus"]=status,["vnp_OrderInfo"]="Refund "+r.RequestId};
string Sign(Dictionary<string,string> d)
{var data=$"{d["vnp_ResponseId"]}|{d["vnp_Command"]}|{d["vnp_ResponseCode"]}|{d["vnp_Message"]}|{d["vnp_TmnCode"]}|{d["vnp_TxnRef"]}|{d["vnp_Amount"]}|{d["vnp_BankCode"]}|{d["vnp_PayDate"]}|{d["vnp_TransactionNo"]}|{d["vnp_TransactionType"]}|{d["vnp_TransactionStatus"]}|{d["vnp_OrderInfo"]}";d["vnp_SecureHash"]=Hmac(data);return JsonSerializer.Serialize(d);}
VnpayRefundClient Client(Func<HttpRequestMessage,Task<HttpResponseMessage>> response)=>new(new HttpClient(new FakeHttp(response)),options);
Task<HttpResponseMessage> Body(string body)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(body,Encoding.UTF8,"application/json")});
var captured=false;
var result=await Client(async request=>
{
    var d=JsonSerializer.Deserialize<Dictionary<string,string>>(await request.Content!.ReadAsStringAsync())!;
    var expected=$"{r.RequestId}|2.1.0|refund|FIXTURE1|02|{p.TxnRef}|900000|10001|{p.CreatedAtUtc.AddHours(7):yyyyMMddHHmmss}|11|{now.AddHours(7):yyyyMMddHHmmss}|127.0.0.1|Refund {r.RequestId}";
    captured=request.Method==HttpMethod.Post&&request.RequestUri!.AbsoluteUri==VnpayQueryDrClient.SandboxEndpoint&&d["vnp_SecureHash"]==Hmac(expected);
    return await Body(Sign(Reply()));
}).SendAsync(p,r);
Check(captured&&result?.State==VnpayRefundState.Succeeded,"Refund 02 JSON/checksum/verified success; outbound needs no public Return/IPN");
r.TransactionType="03";r.Amount=1000;Check((await Client(_=>Body(Sign(Reply()))).SendAsync(p,r))?.State==VnpayRefundState.Succeeded,"partial Refund 03 verified");
foreach(var status in new[]{"01","05","06"})Check((await Client(_=>Body(Sign(Reply("00",status)))).SendAsync(p,r))?.State==VnpayRefundState.Pending,"processing status holds money: "+status);
Check((await Client(_=>Body(Sign(Reply("94","05")))).SendAsync(p,r))?.State==VnpayRefundState.Pending,"duplicate provider request remains held");
Check((await Client(_=>Body(Sign(Reply("00","09")))).SendAsync(p,r))?.State==VnpayRefundState.Failed,"verified refund rejection is Failed");
Check((await Client(_=>Body(Sign(Reply("99","00")))).SendAsync(p,r))?.State==VnpayRefundState.Unknown,"ambiguous API error is Unknown, not refunded");
foreach(var field in new[]{"vnp_TmnCode","vnp_TxnRef","vnp_Amount","vnp_TransactionType","vnp_OrderInfo"})
{var d=Reply();d[field]="invalid";Check(await Client(_=>Body(Sign(d))).SendAsync(p,r)==null,"reject signed wrong binding: "+field);}
var bad=Reply();var signed=Sign(bad).Replace(bad["vnp_SecureHash"],new string('0',128));Check(await Client(_=>Body(signed)).SendAsync(p,r)==null,"bad signature rejected");
var timeout=false;try{await Client(_=>throw new TaskCanceledException()).SendAsync(p,r);}catch(TaskCanceledException){timeout=true;}Check(timeout,"transport timeout never manufactures a result or retries");
settings.Environment="Production";var denied=false;try{await Client(_=>throw new Exception("must not send")).SendAsync(p,r);}catch(InvalidOperationException){denied=true;}settings.Environment="Sandbox";Check(denied,"Production blocked before outbound");
var balance=VnpayRefundBalance.Calculate(9000,[new(){Amount=1000,State=VnpayRefundState.Succeeded},new(){Amount=2000,State=VnpayRefundState.Pending},new(){Amount=3000,State=VnpayRefundState.Unknown},new(){Amount=1000,State=VnpayRefundState.Failed}]);
Check(balance.Refunded==1000&&balance.Held==5000&&balance.Available==3000,"successful/held/failed amounts separated");
denied=false;try{VnpayRefundBalance.Calculate(1,[new(){Amount=2,State=VnpayRefundState.Unknown}]);}catch(InvalidOperationException){denied=true;}Check(denied,"over-refund balance fails closed");
VnpayRefundService.AssertEligible(p,receipt,order,new(9000,0,0,9000));Check(true,"verified paid no-points receipt eligible");
foreach(var field in new[]{"earned","redeemed","void","cash","momo","review","closed"})
{
    order.PointsEarned=field=="earned"?1:0;order.PointsRedeemed=field=="redeemed"?1:0;order.VoidedAtUtc=field=="void"?now:null;
    receipt.PaymentMethod=field=="cash"?LedgerMethod.Cash:LedgerMethod.Vnpay;receipt.PaymentProvider=field=="momo"?LedgerProvider.None:LedgerProvider.Vnpay;
    p.ReviewReason=field=="review"?"hold":null;receipt.ClosedAtUtc=field=="closed"?now:null;
    denied=false;try{VnpayRefundService.AssertEligible(p,receipt,order,new(9000,0,0,9000));}catch(KD_Restaurant.Utilities.OrderValueException){denied=true;}Check(denied,"refund policy rejects "+field);
}
Check(PermissionCatalog.Known("booking.manage.refund")&&PermissionCatalog.RoleAllowsPermission("Admin","booking.manage.refund")&&!PermissionCatalog.RoleAllowsPermission("Manager","booking.manage.refund")&&!PermissionCatalog.RoleAllowsPermission("Staff","booking.manage.refund"),"explicit refund permission has Admin ceiling, not automatic role grant");
using(var model=new KDContext(new DbContextOptionsBuilder<KDContext>().UseSqlServer("Server=(localdb)\\MSSQLLocalDB;Database="+dbName+";Integrated Security=true").Options))
{
    var m=model.GetService<IDesignTimeModel>().Model;var req=m.FindEntityType(typeof(VnpayRefund))!;var audit=m.FindEntityType(typeof(VnpayRefundAudit))!;
    Check(req.GetForeignKeys().Count()==3&&audit.GetForeignKeys().Count()==1&&req.GetForeignKeys().All(f=>f.DeleteBehavior==DeleteBehavior.NoAction),"refund links provider/receipt/actor with NO ACTION");
    Check(req.GetCheckConstraints().Count()==3&&audit.GetCheckConstraints().Count()==1&&req.FindProperty("RowVersion")!.IsConcurrencyToken,"checks and RowVersion configured");
    Check(req.GetIndexes().Any(i=>i.IsUnique&&i.Properties.SingleOrDefault()?.Name=="RequestKey")&&audit.GetIndexes().Any(i=>i.IsUnique&&i.GetFilter()!=null),"request idempotency and single contra-entry unique indexes");
    var sql=new RestaurantStatisticsService(model,new RefundStatisticsSchema()).Paid(model.tblBranch).ToQueryString();
    Check(sql.Contains("tblVnpayRefundAudit")&&sql.Contains("AmountDelta"),"refund-adjusted revenue translates to SQL without connection");
}
await HttpChecks.RunAsync(Check);
Console.WriteLine($"PASS: {count} focused mock protocol/policy/model/HTTP checks. No SQL writes, schema, provider network or production. Refund SQL concurrency/end-to-end blocked pending schema approval.");

sealed class FakeHttp(Func<HttpRequestMessage,Task<HttpResponseMessage>> send):HttpMessageHandler
{protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct)=>send(r);}
sealed class RefundStatisticsSchema:IStatisticsPaymentSchema
{public bool HasLedger(KDContext db)=>true;public bool HasDemoTenders(KDContext db)=>false;public bool HasVnpay(KDContext db)=>true;public bool HasVnpayRefunds(KDContext db)=>true;}
