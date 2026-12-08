using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.Services.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;

var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
var configuration = new ConfigurationBuilder().SetBasePath(root).AddJsonFile("appsettings.BranchAccess.json").Build();
if (args.Length == 1 && args[0] is "--execute-authorized" or "--verify-production")
{
    // Only this explicit mode can reach the real database. No application startup/seeding.
    var options = new DbContextOptionsBuilder<KDContext>().UseSqlServer(
        "Server=KHACDUC204\\SQLEXPRESS;Database=KD_Restaurant;Integrated Security=True;TrustServerCertificate=True").Options;
    await using var db = new KDContext(options);
    async Task<string> Snapshot()
    {
        await db.Database.OpenConnectionAsync();
        try
        {
            await using var cmd = db.Database.GetDbConnection().CreateCommand();
            cmd.CommandText = """
IF CONVERT(nvarchar(128),SERVERPROPERTY('ServerName'))<>N'KHACDUC204\SQLEXPRESS' OR DB_NAME()<>N'KD_Restaurant' OR DATABASEPROPERTYEX(DB_NAME(),'Status')<>N'ONLINE' THROW 51500,N'Wrong target',1;
SELECT (SELECT CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')) ServerName,DB_NAME() DatabaseName,
 JSON_QUERY((SELECT IdOrder,IdBooking,IdTable,Status,PaymentTime,TotalCost,TotalAmount,OriginalAmount,RedeemAmount,PointsRedeemed,PointsEarned,TimeIn,TimeOut,VoidedAtUtc,VoidedByUserId,VoidReason FROM dbo.tblOrder WHERE IdOrder IN (3043,4043) ORDER BY IdOrder FOR JSON PATH,INCLUDE_NULL_VALUES)) Orders,
 JSON_QUERY((SELECT IdBooking,IdTable,IdBranch,IdStatus,isActive,ServiceStartedAtUtc,ServiceEndedAtUtc,FinishedByUserId FROM dbo.tblBooking WHERE IdBooking IN (3053,4053) ORDER BY IdBooking FOR JSON PATH,INCLUDE_NULL_VALUES)) Bookings,
 JSON_QUERY((SELECT Id,IdOrder,State,Amount,OrderTotal,RedeemPoints,RedeemAmount,ResultCode,TransId,CreatedAt,CompletedAt FROM dbo.tblMomoPayment WHERE IdOrder IN (3043,4043) ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)) Payments,
 JSON_QUERY((SELECT * FROM dbo.tblTables WHERE IdTable=2 FOR JSON PATH,INCLUDE_NULL_VALUES)) Tables,
 JSON_QUERY((SELECT * FROM dbo.BookingCancellation WHERE BookingId=3053 FOR JSON PATH,INCLUDE_NULL_VALUES)) BookingAudit,
 JSON_QUERY((SELECT * FROM dbo.tblOrder_cancelled WHERE IdOrder=3043 FOR JSON PATH,INCLUDE_NULL_VALUES)) OrderAudit,
 JSON_QUERY((SELECT * FROM dbo.tblPointHistory WHERE ReferenceId=3043 FOR JSON PATH,INCLUDE_NULL_VALUES)) Points,
 JSON_QUERY((SELECT IdOrder,CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT p.* FROM dbo.tblMomoPayment p WHERE p.IdOrder=o.IdOrder ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)),2) PaymentHash,
 CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT d.* FROM dbo.tblOrder_detail d WHERE d.IdOrder=o.IdOrder ORDER BY Id FOR JSON PATH,INCLUDE_NULL_VALUES)),2) DetailHash,
 CASE WHEN IdOrder=4043 THEN CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT o.* FOR JSON PATH,INCLUDE_NULL_VALUES)),2) END ProtectedOrderHash
 FROM dbo.tblOrder o WHERE IdOrder IN (3043,4043) ORDER BY IdOrder FOR JSON PATH,INCLUDE_NULL_VALUES)) Hashes
 FOR JSON PATH,WITHOUT_ARRAY_WRAPPER,INCLUDE_NULL_VALUES)
""";
            return (string)(await cmd.ExecuteScalarAsync())!;
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }
    if (args[0] == "--execute-authorized")
    {
        var before = await Snapshot();
        var beforePath = Path.Combine(root, "docs/Order3043ExceptionBefore.json");
        if (File.Exists(beforePath)) throw new InvalidOperationException("Execution evidence already exists; do not replay.");
        await File.WriteAllTextAsync(beforePath, before);
        await new InternalTestOrder3043Cancellation(db, configuration).CancelAsync(11,3043,3053,InternalTestOrder3043Cancellation.Confirmation);
        await File.WriteAllTextAsync(Path.Combine(root,"docs/Order3043ExceptionAfter.json"),await Snapshot());
        Console.WriteLine("COMMITTED: exact 3043/3053 cancellation; protected-data comparison passed inside transaction.");
    }
    else
    {
        await File.WriteAllTextAsync(Path.Combine(root,"docs/Order3043ExceptionVerification.json"),await Snapshot());
        var booking = await db.tblBooking.AsNoTracking().SingleAsync(b=>b.IdBooking==3053);
        var settlement = new MomoSettlementService(db,new NoNetworkMomo(),new NoPoints());
        var cards = await BookingReadModels.OrdersAsync(db,settlement,[booking]);
        Check(cards.Single(c=>c.Id==3043).Readiness==OrderReadiness.Voided,"SQL read model recognizes audited cancellation with Pending preserved");
        var order = await db.tblOrder.AsNoTracking().Include(o=>o.Booking).SingleAsync(o=>o.IdOrder==3043);
        Check(MomoSettlementService.IsClosed(order),"SQL Order is closed to settlement");
        Check(!booking.isActive && booking.IdStatus==3,"SQL Booking cancelled/inactive");
        Check(!await db.tblBooking.AnyAsync(b=>b.IdBooking==3053 && b.isActive),"SQL excluded from active Booking list");
        Check(await db.tblMomoPayment.AnyAsync(p=>p.Id==1 && p.IdOrder==3043 && p.State==MomoPaymentState.Pending && p.TransId==null),"SQL Payment1 remains Pending");
    }
    return;
}
if (args.Length != 0) throw new ArgumentException("Unknown mode; no database accessed.");
// Isolated memory-only callback checks. No SQL schema creation or provider HTTP calls.
await using var memory = new KDContext(new DbContextOptionsBuilder<KDContext>().UseInMemoryDatabase(Guid.NewGuid().ToString())
    .ConfigureWarnings(w=>w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);
var stamp=DateTime.UtcNow;
var b=new tblBooking {IdBooking=3053,IdBranch=1,IdTable=2,IdCustomer=1,isActive=false,IdStatus=3,ServiceStartedAtUtc=stamp.AddHours(-1),ServiceEndedAtUtc=stamp,FinishedByUserId=11};
var o=new tblOrder {IdOrder=3043,IdBooking=3053,IdCustomer=1,IdTable=2,Booking=b,Status=1,TotalAmount=341000,OriginalAmount=360000,RedeemAmount=38000,PointsRedeemed=38,PointsEarned=0,TimeIn=stamp.AddHours(-1),VoidedAtUtc=stamp,VoidedByUserId=11,VoidReason=InternalTestOrder3043Cancellation.Reason,IsPristineDraft=false,PaymentMethod="Ví MoMo"};
foreach(var (id,price) in new[]{(3058,120000),(3059,111000),(3060,110000)}) o.tblOrder_detail.Add(new tblOrder_detail {Id=id,IdOrder=3043,Quantity=1,PriceSale=price,Amount=price,OriginalPrice=120000});
memory.tblOrder.Add(o);
memory.BookingCancellations.Add(new BookingCancellation {BookingId=3053,CancelledByUserId=11,CancelledAtUtc=stamp,Reason=InternalTestOrder3043Cancellation.Reason});
memory.tblMomoPayment.Add(new tblMomoPayment {Id=1,IdOrder=3043,Order=o,PartnerCode="memory-only",RequestId="memory-request",MomoOrderId="memory-order",OrderInfo="memory",ExtraData="",Amount=303000,OrderTotal=341000,RedeemPoints=38,RedeemAmount=38000,State=MomoPaymentState.Pending,PaymentMethod="Ví MoMo"});
await memory.SaveChangesAsync();
var service=new MomoSettlementService(memory,new NoNetworkMomo(),new NoPoints());
Check(MomoSettlementService.IsClosed(o),"Voided order is closed");
Check((await BookingReadModels.OrdersAsync(memory,service,[b])).Single().Readiness==OrderReadiness.Voided,"Pending preserved; exact audit recognized as Void");
var callback=new MomoCallbackModel {PartnerCode="memory-only",RequestId="memory-request",OrderId="memory-order",OrderInfo="memory",ExtraData="",Amount=303000,OrderType="momo_wallet",ResultCode=0,TransId=90001};
Check(await service.ProcessAsync(callback),"Memory-only late successful receipt ACK");
memory.ChangeTracker.Clear();
var p=await memory.tblMomoPayment.SingleAsync();var closed=await memory.tblOrder.Include(x=>x.Booking).SingleAsync();
Check(p.State==MomoPaymentState.NeedsReview && p.TransId==90001,"Late receipt kept as NeedsReview");
Check(closed.PaymentTime==null && closed.TotalCost==null && closed.HasVoidMarker && !closed.Booking.isActive,"Late receipt never pays or reopens cancelled order");
Check(!await memory.tblPointHistory.AnyAsync(),"Late receipt never changes points");
Check(KD_Restaurant.Utilities.OrderRevenue.RecordedAmount(closed,[p])==null,"Cancelled order has no revenue");
Check((await BookingReadModels.OrdersAsync(memory,service,[closed.Booking])).Single().Readiness==OrderReadiness.Voided,"Late receipt does not erase cancellation status");
foreach(var (actor,order,booking,confirmation) in new[]{(11,4043,4053,InternalTestOrder3043Cancellation.Confirmation),(15,3043,3053,InternalTestOrder3043Cancellation.Confirmation),(11,3043,3053,"wrong")})
{
    var denied=false;try{await new InternalTestOrder3043Cancellation(memory,configuration).CancelAsync(actor,order,booking,confirmation);}catch(InvalidOperationException){denied=true;}
    Check(denied,"Wrong target/actor/missing confirmation denied before SQL");
}
Console.WriteLine("PASS: targeted memory-only checks; no production writes/network.");
static void Check(bool ok,string name){if(!ok)throw new Exception("FAIL: "+name);Console.WriteLine("PASS: "+name);}

sealed class NoNetworkMomo:IMomoPaymentService
{
    public string PartnerCode=>"memory-only";
    public bool ValidateCallback(MomoCallbackModel c)=>c.PartnerCode=="memory-only";
    public string? ConfigurationError()=>null;
    public Task<MomoQueryResult?> QueryPaymentAsync(string id,CancellationToken ct=default)=>throw new Exception("Network forbidden");
    public Task<MomoPaymentResult> CreatePaymentAsync(MomoPaymentRequest r,CancellationToken ct=default)=>throw new Exception("Network forbidden");
}
sealed class NoPoints:IMembershipService
{
    public int EarnUnitVnd=>10000;public int RedeemUnitVnd=>1000;
    public Task<tblMembershipCard?> GetCardByCustomerIdAsync(int id,bool h=false,CancellationToken ct=default)=>throw new Exception("Points forbidden");
    public Task<tblMembershipCard> EnrollCustomerAsync(tblCustomer c,CancellationToken ct=default)=>throw new Exception("Points forbidden");
    public Task<(int redeemedPoints,int redeemAmount,string? error)> RedeemPointsAsync(tblCustomer c,int p,int id,CancellationToken ct=default)=>throw new Exception("Points forbidden");
    public Task<int> AwardPointsAsync(tblCustomer c,int id,int amount,CancellationToken ct=default)=>throw new Exception("Points forbidden");
    public int CalculateEarnablePoints(int amount)=>throw new Exception("Points forbidden");
    public int ConvertPointsToAmount(int p)=>throw new Exception("Points forbidden");
    public int ConvertAmountToPoints(int a)=>throw new Exception("Points forbidden");
}
