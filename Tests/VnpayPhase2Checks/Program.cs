using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using KD_Restaurant.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Options;

if(args.SequenceEqual(new[]{"--checkout-final-sql"})){await BookingCheckoutLifecycleSqlChecks.RunAsync(true);return;}
if(args.SequenceEqual(new[]{"--checkout-lifecycle-sql"})){await BookingCheckoutLifecycleSqlChecks.RunAsync();return;}
await BookingCheckoutReturnChecks.RunAsync();
var count=0;void Check(bool yes,string message){if(!yes)throw new Exception("FAIL: "+message);count++;Console.WriteLine("PASS: "+message);}
if(args.SequenceEqual(new[]{"--fixture-preflight"}))
{
    const string fixture="KD_LedgerPhase1_Test_f6804b8b13ab47b996671509a19a7b26";
    var target=new Microsoft.Data.SqlClient.SqlConnectionStringBuilder{DataSource=@"(localdb)\MSSQLLocalDB",InitialCatalog=fixture,IntegratedSecurity=true,TrustServerCertificate=true,Pooling=false};
    await using var connection=new Microsoft.Data.SqlClient.SqlConnection(target.ConnectionString);await connection.OpenAsync();
    await using var command=connection.CreateCommand();command.CommandTimeout=10;
    command.CommandText="SELECT DB_NAME(),CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status')),OBJECT_ID(N'dbo.tblOrderPayment',N'U'),OBJECT_ID(N'dbo.tblOrderPaymentAdjustment',N'U'),OBJECT_ID(N'dbo.tblVnpayPayment',N'U'),OBJECT_ID(N'dbo.tblVnpayIpnEvent',N'U')";
    await using var reader=await command.ExecuteReaderAsync();await reader.ReadAsync();
    if(reader.GetString(0)!=fixture||!reader.GetString(1).StartsWith("LOCALDB#",StringComparison.OrdinalIgnoreCase)||reader.GetString(2)!="ONLINE"||reader.IsDBNull(3)||reader.IsDBNull(4))throw new Exception("Wrong/incomplete fixture; stop");
    Console.WriteLine("READ-ONLY FIXTURE: "+reader.GetString(0)+"; "+reader.GetString(1)+"; "+reader.GetString(2));
    Console.WriteLine("Existing ledger tables present. tblVnpayPayment="+(reader.IsDBNull(5)?"ABSENT":"PRESENT")+"; tblVnpayIpnEvent="+(reader.IsDBNull(6)?"ABSENT":"PRESENT"));
    Console.WriteLine("NO DDL/DML executed. SQL VNPAY transaction tests require separately approved fixture schema.");return;
}
if(args.SequenceEqual(new[]{"--write-ddl-proposal"}))
{
    await using var context=new KDContext(new DbContextOptionsBuilder<KDContext>().UseSqlServer("Server=never-open.invalid;Database=NeverOpen;Integrated Security=True").Options);
    var script=context.Database.GenerateCreateScript(); // Model only, never opens the connection.
    var selected=Regex.Split(script,@"(?im)^\s*GO\s*$").Where(batch=>
        Regex.IsMatch(batch,@"CREATE TABLE \[dbo\]\.\[tblVnpay(Payment|IpnEvent)\]")||
        Regex.IsMatch(batch,@"CREATE (UNIQUE )?INDEX .* ON \[dbo\]\.\[tblVnpay(Payment|IpnEvent)\]")).ToArray();
    if(selected.Count(b=>b.Contains("CREATE TABLE"))!=2||selected.Any(b=>Regex.IsMatch(b,@"(?i)\b(DROP|ALTER|INSERT|UPDATE|DELETE|MERGE)\b")&& !b.Contains("ON DELETE NO ACTION")))throw new Exception("Unexpected proposal scope");
    var body=string.Join(Environment.NewLine,selected);
    var header="""
-- PROPOSAL ONLY: NOT EXECUTED. Exact existing LocalDB fixture only; never Production.
-- Generated from current EF model, not an EF migration. No old tables/history are changed.
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF DB_NAME()<>N'KD_LedgerPhase1_Test_f6804b8b13ab47b996671509a19a7b26'
 OR ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),N'') NOT LIKE N'LOCALDB#%'
 THROW 51000, 'Wrong target; LocalDB fixture required', 1;
IF @@TRANCOUNT<>0 THROW 51001, 'Open transaction; stop', 1;
BEGIN TRY
 BEGIN TRANSACTION;
 IF ISNULL(CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status')),N'')<>N'ONLINE'
  THROW 51002, 'Database not online', 1;
 IF OBJECT_ID(N'dbo.tblVnpayPayment',N'U') IS NOT NULL OR OBJECT_ID(N'dbo.tblVnpayIpnEvent',N'U') IS NOT NULL
  THROW 51003, 'Provider objects already exist; inspect without overwriting', 1;
 IF NOT EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.tblUser') AND name=N'IdUser' AND system_type_id=56 AND is_nullable=0)
  THROW 51004, 'User key type mismatch', 1;
 IF NOT EXISTS(SELECT 1 FROM sys.key_constraints WHERE parent_object_id=OBJECT_ID(N'dbo.tblOrderPayment') AND name=N'AK_tblOrderPayment_Id_IdOrder')
  THROW 51005, 'Ledger composite key missing', 1;

""";
    var footer="""

 IF OBJECT_ID(N'dbo.tblVnpayPayment',N'U') IS NULL OR OBJECT_ID(N'dbo.tblVnpayIpnEvent',N'U') IS NULL
  THROW 51006, 'Post-create verification failed', 1;
 IF (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id IN(OBJECT_ID(N'dbo.tblVnpayPayment'),OBJECT_ID(N'dbo.tblVnpayIpnEvent')) AND is_disabled=0 AND is_not_trusted=0)<>4
  THROW 51007, 'Provider CHECK verification failed', 1;
 IF (SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id IN(OBJECT_ID(N'dbo.tblVnpayPayment'),OBJECT_ID(N'dbo.tblVnpayIpnEvent')) AND is_disabled=0 AND is_not_trusted=0 AND delete_referential_action=0)<>3
  THROW 51008, 'Provider FK verification failed', 1;
 COMMIT TRANSACTION;
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
 THROW;
END CATCH;
""";
    var output="docs/sql/KD_Restaurant_VnpayPhase2_LocalDb_Proposal.sql";
    await File.WriteAllTextAsync(output,header+body+footer,new UTF8Encoding(false));
    Console.WriteLine("WROTE PROPOSAL ONLY: "+output+"; 2 provider tables, no connection, no execution.");return;
}
async Task Deny(Func<Task> action,string label){try{await action();}catch(Exception e)when(e is InvalidOperationException or UnauthorizedAccessException){Check(true,label);return;}throw new Exception("Expected deny: "+label);}
// Synthetic protocol credentials only. No appsettings/environment/real DB/client/provider network.
var config=new VnpayOptions{Enabled=true,Sandbox=new(){TmnCode="FIXTURE1",HashSecret="fixture-protocol-secret-only",PaymentUrl="https://sandbox.vnpayment.vn/paymentv2/vpcpay.html",ReturnUrl="https://merchant.example/Vnpay/Return",IpnUrl="https://merchant.example/Vnpay/Ipn"}};
var options=Options.Create(config);var gateway=new VnpayProtocol(options);
var fixedTime=new DateTime(2026,11,30,10,0,0,DateTimeKind.Utc);var txn=new string('a',32);
var request=new VnpayRequest(txn,500000,"Thanh toan Order 1",fixedTime,fixedTime.AddMinutes(15),"127.0.0.1");
var url=gateway.BuildUrl(request);
config.Sandbox.PaymentUrl="https://sandbox.vnpaytest.vn/paymentv2/vpcpay.html";
Check(gateway.BuildUrl(request).StartsWith(config.Sandbox.PaymentUrl+"?"),"registered Sandbox test endpoint accepted");
config.Sandbox.PaymentUrl="https://sandbox.vnpaytest.vn.attacker.example/paymentv2/vpcpay.html";
await Deny(()=>Task.FromResult(gateway.BuildUrl(request)),"lookalike Sandbox host rejected");
config.Sandbox.PaymentUrl="https://sandbox.vnpayment.vn/paymentv2/vpcpay.html";
Check(url.StartsWith("https://sandbox.vnpayment.vn/paymentv2/vpcpay.html?"),"only Sandbox redirect host");
Check(url.Contains("vnp_Amount=50000000")&&url.Contains("vnp_CreateDate=20261130170000")&&url.Contains("vnp_ExpireDate=20261130171500"),"amount x100 and explicit UTC+7 dates");
Check(url.Contains("vnp_OrderInfo=Thanh+toan+Order+1")&&!url.Contains(config.Sandbox.HashSecret),"form encoding and no secret in redirect");
Check(VnpayProtocol.Canonical(new Dictionary<string,string>{{"vnp_Z","a+b c/đ"},{"vnp_A","x&y"},{"vnp_SecureHash","omit"},{"other","omit"},{"vnp_Empty",""}})=="vnp_A=x%26y&vnp_Z=a%2Bb+c%2F%C4%91","ordinal sorting, UTF8, escaping, hash exclusion");
Check(VnpayProtocol.Signature("Hi There",new string('\v',20))=="87aa7cdea5ef619d4ff0b4241a1d6cb02379f4e2ce4ec2787ad0b30545e17cde"+
    "daa833b7d6b8a702038b274eaea3f4e4be9d914eeb61f1702e696c203a126854","independent RFC4231 HMAC-SHA512 golden vector");
Dictionary<string,string[]> Callback(string amount="50000000",string code="00",string status="00",string reference="")=>new()
{
    ["vnp_TmnCode"]=["FIXTURE1"],["vnp_TxnRef"]=[reference==""?txn:reference],["vnp_Amount"]=[amount],
    ["vnp_OrderInfo"]=["Thanh toan Order 1"],["vnp_TransactionNo"]=["123456789"],["vnp_ResponseCode"]=[code],
    ["vnp_TransactionStatus"]=[status],["vnp_PayDate"]=["20261130170100"],["vnp_BankCode"]=["NCB"]
};
// Independent reference signer, using FormUrlEncodedContent rather than the production Canonical/Signature helpers.
async Task<Dictionary<string,string[]>> Sign(Dictionary<string,string[]> data)
{
    data.Remove("vnp_SecureHash");
    using var encoded=new FormUrlEncodedContent(data.OrderBy(p=>p.Key,StringComparer.Ordinal).Where(p=>p.Value[0]!="").Select(p=>new KeyValuePair<string,string>(p.Key,p.Value[0])));
    var canonical=await encoded.ReadAsStringAsync();
    data["vnp_SecureHash"]=[Convert.ToHexString(HMACSHA512.HashData(Encoding.UTF8.GetBytes(config.Sandbox.HashSecret),Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant()];return data;
}
var callback=await Sign(Callback());var verified=gateway.Verify(callback);
Check(verified is{Success:true,AmountMinor:50000000}&&verified.PayDateUtc==fixedTime.AddMinutes(1),"valid signed callback decoded");
Check(gateway.Verify(callback)?.Fingerprint==verified!.Fingerprint,"duplicate callback stable fingerprint");
callback["vnp_Amount"]=["49999900"];Check(gateway.Verify(callback)==null,"modified amount without resigning rejected");
callback=await Sign(Callback());callback["vnp_TxnRef"]=[new string('b',32)];Check(gateway.Verify(callback)==null,"modified reference without resigning rejected");
callback=await Sign(Callback());callback["vnp_SecureHash"]=[new string('z',128)];Check(gateway.Verify(callback)==null,"malformed hexadecimal signature rejected");
callback=await Sign(Callback());callback["vnp_Amount"]=["50000000","1"];Check(gateway.Verify(callback)==null,"duplicate query values rejected");
callback=await Sign(Callback());callback["vnp_TmnCode"]=["OTHER123"];callback=await Sign(callback);Check(gateway.Verify(callback)==null,"wrong merchant rejected even with synthetic valid signature");
callback=await Sign(Callback("5x"));Check(gateway.Verify(callback)==null,"nonnumeric amount rejected");
callback=await Sign(Callback(code:"24",status:"02"));Check(gateway.Verify(callback) is{Success:false},"signed failure not success");
callback=await Sign(Callback(code:"11",status:"02"));Check(gateway.Verify(callback) is{Success:false,ResponseCode:"11"},"signed expiry classified not success");
callback=await Sign(Callback(code:"00",status:"01"));Check(gateway.Verify(callback) is{Success:false},"both success codes required");
await Deny(()=>Task.FromResult(gateway.BuildUrl(request with{Amount=0})),"zero payment request rejected");
await Deny(()=>Task.FromResult(gateway.BuildUrl(request with{Amount=-1})),"negative payment request rejected");
config.Environment="Production";await Deny(()=>Task.FromResult(gateway.BuildUrl(request)),"Production redirect disabled");config.Environment="Sandbox";
config.Enabled=false;await Deny(()=>Task.FromResult(gateway.BuildUrl(request)),"options default/disabled gate");config.Enabled=true;
var endpoint=config.Sandbox.PaymentUrl;config.Sandbox.PaymentUrl="https://example.invalid/pay";await Deny(()=>Task.FromResult(gateway.BuildUrl(request)),"unreviewed payment endpoint rejected");config.Sandbox.PaymentUrl=endpoint;

var dbOptions=new DbContextOptionsBuilder<KDContext>().UseInMemoryDatabase("VnpayOffline_"+Guid.NewGuid()).Options;
await using var db=new KDContext(dbOptions);
db.AddRange(new tblRole{IdRole=1,RoleName="Customer"},new tblRole{IdRole=2,RoleName="Staff"},new tblUser{IdUser=1,IdRole=1,UserName="fake-customer",Password="fixture",IsActive=true},
    new tblUser{IdUser=2,IdRole=2,UserName="fake-staff",Password="fixture",IsActive=true},new tblCustomer{IdCustomer=1,IdUser=1,IsActive=true},new tblBranch{IdBranch=1,BranchName="Fake",IsActive=true});
var order=new tblOrder{IdOrder=1,IdCustomer=1,IdBooking=1,TotalAmount=500000,OriginalAmount=500000,Status=1,
    Booking=new(){IdBooking=1,IdCustomer=1,IdBranch=1,isActive=true,IdStatus=1},tblOrder_detail=[new(){Id=1,IdOrder=1,Quantity=1,PriceSale=500000,OriginalPrice=500000,Amount=500000}]};
db.Add(order);await db.SaveChangesAsync();
var ledger=Options.Create(new PaymentLedgerOptions{Enabled=true});var settlement=new MomoSettlementService(db,new NoNetworkMomo(),new MembershipService(db));
var service=new VnpayPaymentService(db,settlement,gateway,options,ledger,TimeProvider.System);
ClaimsPrincipal User(int id,string role)=>new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,id.ToString()),new(ClaimTypes.Role,role)],"fixture"));
Check((await service.ReadAsync(User(1,"Customer"),1)).CanStart,"eligible owner preview computes whole payable");
await Deny(()=>service.ReadAsync(new ClaimsPrincipal(),1),"anonymous rejected");
await Deny(()=>service.ReadAsync(User(2,"Staff"),1),"Staff cannot start customer online flow");
await Deny(()=>service.ReadAsync(User(999,"Customer"),1),"nonexistent/inactive account rejected");
await Deny(()=>service.ReadAsync(User(1,"Customer"),999),"missing Order not revealed");
Check((await service.IpnAsync(new Dictionary<string,string[]>())).RspCode=="97","invalid IPN signature causes no write");
Check((await service.IpnAsync(await Sign(Callback()))).RspCode=="01","unknown signed transaction is not credited");
count+=await VnpayHttpChecks.RunAsync(dbOptions,config,gateway,await Sign(Callback()));
db.Add(new tblMomoPayment{IdOrder=1,RequestId="offline",MomoOrderId="offline",PartnerCode="fixture",Amount=500000,State=MomoPaymentState.Failed});await db.SaveChangesAsync();
Check(!(await service.ReadAsync(User(1,"Customer"),1)).CanStart,"any MoMo attempt including Failed blocks VNPAY preview");

var receipt=new OrderPayment{IdOrder=1,ActorId=1,CreatedAtUtc=fixedTime,Amount=500000,GoodsSnapshot=500000,PayableSnapshot=500000,PaymentProvider=LedgerProvider.Vnpay,PaymentMethod=LedgerMethod.Vnpay,Status=LedgerStatus.Pending};
var provider=new VnpayPayment{OrderPaymentId=receipt.Id,IdOrder=1,CustomerUserId=1,CreatedAtUtc=fixedTime,ExpiresAtUtc=fixedTime.AddMinutes(15),Amount=500000,TmnCode="FIXTURE1",TxnRef=txn,State=VnpayState.Pending};
Check(!PaymentLedgerSummary.Calculate(order,[receipt]).Verified,"provider receipt alone is never payment proof");
Check(PaymentLedgerSummary.Calculate(order,[receipt],providerEvidence:[provider]) is{Verified:true,Confirmed:0,Held:500000,FullyCollected:false},"Pending provider evidence holds full amount, not income");
provider.State=VnpayState.Succeeded;provider.IpnReceivedAtUtc=fixedTime.AddMinutes(1);provider.ConfirmedAtUtc=provider.IpnReceivedAtUtc;provider.TransactionNo="123";provider.ResponseCode="00";provider.TransactionStatus="00";
receipt.Status=LedgerStatus.Confirmed;receipt.ConfirmedAtUtc=provider.ConfirmedAtUtc;
Check(PaymentLedgerSummary.Calculate(order,[receipt],providerEvidence:[provider]).FullyCollected,"matching successful provider evidence satisfies aggregate");
provider.Amount=1;Check(!PaymentLedgerSummary.Calculate(order,[receipt],providerEvidence:[provider]).Verified,"wrong provider amount cannot rescue header");provider.Amount=500000;
provider.State=VnpayState.NeedsReview;provider.ConfirmedAtUtc=null;receipt.Status=LedgerStatus.NeedsReview;receipt.ConfirmedAtUtc=null;
Check(PaymentLedgerSummary.Calculate(order,[receipt],providerEvidence:[provider]) is{Confirmed:0,Held:500000,FullyCollected:false},"NeedsReview remains held not Paid");
var sqlModel=new KDContext(new DbContextOptionsBuilder<KDContext>().UseSqlServer("Server=never-open.invalid;Database=NeverOpen;Integrated Security=True").Options);
var model=sqlModel.GetService<IDesignTimeModel>().Model;
Check(model.FindEntityType(typeof(VnpayPayment))!.GetIndexes().Any(i=>i.IsUnique&&i.Properties.Any(p=>p.Name=="TxnRef")),"unique transaction reference model");
Check(model.FindEntityType(typeof(VnpayPayment))!.GetIndexes().Any(i=>i.IsUnique&&i.GetFilter()!=null),"unique filtered provider transaction number model");
Check(model.FindEntityType(typeof(VnpayIpnEvent))!.GetIndexes().Any(i=>i.IsUnique&&i.Properties.Any(p=>p.Name=="Fingerprint")),"callback fingerprint unique model");
Check(model.FindEntityType(typeof(VnpayPayment))!.GetForeignKeys().All(f=>f.DeleteBehavior==DeleteBehavior.NoAction),"NO ACTION provider foreign keys");
var sqlStatistics=new RestaurantStatisticsService(sqlModel,new OfflineStatisticsSchema());
Check(sqlStatistics.Paid(sqlModel.tblBranch).ToQueryString().Contains("tblVnpayPayment"),"provider-proof revenue query translates SQL without connection");
Check(sqlStatistics.Methods(sqlStatistics.Paid(sqlModel.tblBranch)).ToQueryString().Contains("VNPAY"),"VNPAY method allocation query translates SQL without connection");
var controller=new VnpayController(service,gateway,options,ledger){ControllerContext=new(){HttpContext=new DefaultHttpContext()}};
var before=await db.OrderPayments.CountAsync();await controller.Return();Check(await db.OrderPayments.CountAsync()==before&&order.PaymentTime==null,"Return never invokes settlement or inserts receipts");
var immutable=new OrderPayment{IdOrder=1,RequestIdempotencyKey=Guid.NewGuid(),ActorId=2,CreatedAtUtc=fixedTime,ConfirmedAtUtc=fixedTime,Amount=500000,GoodsSnapshot=500000,PayableSnapshot=500000,PaymentMethod=LedgerMethod.Cash,Status=LedgerStatus.Confirmed};
db.Add(immutable);await db.SaveChangesAsync();immutable.Status=LedgerStatus.Failed;
await Deny(()=>db.SaveChangesAsync(),"manual Cash receipt status remains immutable outside provider scope");db.Entry(immutable).State=EntityState.Detached;
var providerReceipt=new OrderPayment{IdOrder=1,RequestIdempotencyKey=Guid.NewGuid(),ActorId=1,CreatedAtUtc=fixedTime,Amount=500000,GoodsSnapshot=500000,PayableSnapshot=500000,PaymentMethod=LedgerMethod.Vnpay,PaymentProvider=LedgerProvider.Vnpay,Status=LedgerStatus.Pending};
db.Add(providerReceipt);await db.SaveChangesAsync();providerReceipt.Status=LedgerStatus.Confirmed;providerReceipt.ConfirmedAtUtc=fixedTime;
await Deny(()=>db.SaveChangesAsync(),"provider status cannot be changed by ordinary writers");db.Entry(providerReceipt).State=EntityState.Detached;
// Focused extensions for the newly approved counter Cash + VNPAY flow; same offline fixture.
var counterOrder=new tblOrder{IdOrder=2,IdCustomer=1,IdBooking=2,TotalAmount=500000,OriginalAmount=500000,Status=1,
    Booking=new(){IdBooking=2,IdCustomer=1,IdBranch=1,isActive=true,IdStatus=1},tblOrder_detail=[new(){Id=2,IdOrder=2,Quantity=1,PriceSale=500000,OriginalPrice=500000,Amount=500000}]};
db.Add(counterOrder);await db.SaveChangesAsync();
db.Add(new OrderPayment{IdOrder=2,ActorId=2,CreatedAtUtc=fixedTime,ConfirmedAtUtc=fixedTime,Amount=200000,GoodsSnapshot=500000,PayableSnapshot=500000,PaymentMethod=LedgerMethod.Cash,PaymentProvider=LedgerProvider.None,Status=LedgerStatus.Confirmed});await db.SaveChangesAsync();
var counterGuard=typeof(VnpayPaymentService).GetMethod("AssertCanStartAsync",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
var available=await (Task<int>)counterGuard.Invoke(service,[counterOrder,true])!;
Check(available==300000,"counter VNPAY uses remaining amount after confirmed Cash, never gross total");
await Deny(async()=>{await (Task<int>)counterGuard.Invoke(service,[counterOrder,false])!;},"customer online cannot bypass split restriction");
await Deny(()=>service.StartCounterAsync(User(2,"Staff"),2,Guid.NewGuid(),"127.0.0.1"),"counter start requires real server permission/branch access");
counterOrder.PaymentTime=fixedTime;
await Deny(async()=>{await (Task<int>)counterGuard.Invoke(service,[counterOrder,true])!;},"paid legacy/header remains protected from collecting again");
counterOrder.PaymentTime=null;
var savedReturn=config.Sandbox.ReturnUrl;var savedIpn=config.Sandbox.IpnUrl;
config.AllowLocalhostSandboxReturn=true;config.Sandbox.ReturnUrl="https://localhost:7069/Vnpay/Return";config.Sandbox.IpnUrl="";
Check(gateway.BuildUrl(request).Contains("localhost%3A7069"),"explicit Sandbox localhost Return works without public IPN");
config.AllowLocalhostSandboxReturn=false;
await Deny(()=>Task.FromResult(gateway.BuildUrl(request)),"localhost Return rejected unless explicitly enabled for Sandbox");
config.Sandbox.ReturnUrl=savedReturn;config.Sandbox.IpnUrl=savedIpn;
using(var qrData=QRCoder.QRCodeGenerator.GenerateQrCode(url,QRCoder.QRCodeGenerator.ECCLevel.M))
using(var qr=new QRCoder.SvgQRCode(qrData))Check(qr.GetGraphic(4).Contains("<svg"),"counter QR generated locally with no remote QR service");
Console.WriteLine($"PASS: {count} offline protocol/model/preview checks. No database connections, DDL, production config or provider network. SQL persistence/concurrency tests NOT RUN.");

sealed class OfflineStatisticsSchema:IStatisticsPaymentSchema
{
    public bool HasLedger(KDContext db)=>true;public bool HasDemoTenders(KDContext db)=>false;public bool HasVnpay(KDContext db)=>true;
}

sealed class NoNetworkMomo:IMomoPaymentService
{
    public string PartnerCode=>"fixture";public string? ConfigurationError()=>null;public bool ValidateCallback(KD_Restaurant.Services.Models.MomoCallbackModel c)=>false;
    public Task<KD_Restaurant.Services.Models.MomoQueryResult?> QueryPaymentAsync(string id,CancellationToken ct=default)=>throw new Exception("Network forbidden");
    public Task<KD_Restaurant.Services.Models.MomoPaymentResult> CreatePaymentAsync(KD_Restaurant.Services.Models.MomoPaymentRequest r,CancellationToken ct=default)=>throw new Exception("Network forbidden");
}
