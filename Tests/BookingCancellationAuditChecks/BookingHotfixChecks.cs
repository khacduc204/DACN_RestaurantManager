using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.Services.Models;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

internal static class BookingHotfixChecks
{
    private const string Note = "Cần phòng riêng sinh nhật – ghi chú thu ngân: đã nhận yêu cầu.";
    private static int count;
    private static void Check(bool pass,string label)
    { if(!pass)throw new Exception("Hotfix: "+label);count++;Console.WriteLine("PASS: "+label); }
    private static MomoSettlementService Settlement(KDContext db)=>new(db,new NoGateway(),new MembershipService(db));
    public static async Task RunAsync()
    {
        var b=new tblBooking{CheckoutCompleted=true,isActive=true,IdStatus=1,IdTable=1,
            BookingDate=BookingSchedule.VietnamNow.Date.AddDays(2),TimeSlot="12:00"};
        Check(BookingCancellationPolicy.CanRequest(b,false,BookingSchedule.VietnamNow),"assigned future Booking can be cancelled before arrival");
        Check(!BookingCancellationPolicy.CanRequest(b,true,BookingSchedule.VietnamNow),"future Booking cannot be marked no-show");
        b.BookingDate=BookingSchedule.VietnamNow.Date.AddDays(-1);
        Check(BookingCancellationPolicy.CanRequest(b,true,BookingSchedule.VietnamNow),"no-show retains independent late-arrival condition");
        b.ServiceStartedAtUtc=DateTime.UtcNow;
        Check(!BookingCancellationPolicy.CanRequest(b,false,BookingSchedule.VietnamNow),"service-start evidence blocks cancellation");
        b.ServiceStartedAtUtc=null;
        foreach(var state in new[]{2,3,4}){b.IdStatus=state;Check(!BookingCancellationPolicy.CanRequest(b,false,BookingSchedule.VietnamNow),"non-reserved Booking blocked: "+state);}

        foreach(var state in new[]{VnpayState.Failed,VnpayState.Pending,VnpayState.NeedsReview,VnpayState.Succeeded})
        {
            var options=new DbContextOptionsBuilder<KDContext>().UseInMemoryDatabase("Hotfix-"+Guid.NewGuid())
                .ReplaceService<IDbContextTransactionManager,MemoryTransactions>().Options;
            await using var db=new MemoryDb(options);
            var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{{"Security:SuperAdminUserIds:0","11"}}).Build();
            db.AddRange(new tblRole{IdRole=1,RoleName="Admin"},new tblRole{IdRole=2,RoleName="Customer"},
                new tblUser{IdUser=11,IdRole=1,UserName="hotfix-admin",IsActive=true},new tblUser{IdUser=20,IdRole=2,UserName="hotfix-customer",IsActive=true},
                new tblBranch{IdBranch=1,BranchName="Fixture",IsActive=true},new tblCustomer{IdCustomer=1,IdUser=20,FullName="Fixture"},
                new tblArea{IdArea=1,IdBranch=1,AreaName="Fixture"},new tblTable{IdTable=1,IdArea=1,IdStatus=2,TableName="Fixture",isActive=true});
            var booking=new tblBooking{IdBooking=1,IdBranch=1,IdCustomer=1,IdTable=1,IdStatus=1,isActive=true,CheckoutCompleted=true,
                BookingDate=BookingSchedule.VietnamNow.Date.AddDays(2),TimeSlot="12:00",NumberGuests=2,Email="capture@example.invalid",Note=Note};
            var order=new tblOrder{IdOrder=1,IdBooking=1,IdCustomer=1,TotalAmount=150000,OriginalAmount=150000,PaymentMethod="Thanh toán tại nhà hàng",Notes=Note,
                tblOrder_detail=[new(){Id=1,IdOrder=1,Quantity=1,OriginalPrice=150000,PriceSale=150000,Amount=150000}]};
            db.AddRange(booking,order);await db.SaveChangesAsync();
            var now=DateTime.UtcNow;
            var row=new OrderPayment{IdOrder=1,ActorId=20,Amount=150000,GoodsSnapshot=150000,PayableSnapshot=150000,CreatedAtUtc=now,
                PaymentProvider=LedgerProvider.Vnpay,PaymentMethod=LedgerMethod.Vnpay,
                Status=state==VnpayState.Failed?LedgerStatus.Failed:state==VnpayState.Pending?LedgerStatus.Pending:state==VnpayState.Succeeded?LedgerStatus.Confirmed:LedgerStatus.NeedsReview,
                ConfirmedAtUtc=state==VnpayState.Succeeded?now:null};
            var provider=new VnpayPayment{IdOrder=1,OrderPaymentId=row.Id,CustomerUserId=20,Amount=150000,TxnRef=Guid.NewGuid().ToString("N"),TmnCode="FIXTURE1",
                CreatedAtUtc=now,ExpiresAtUtc=now.AddMinutes(15),State=state,IpnReceivedAtUtc=state is VnpayState.Failed or VnpayState.Succeeded?now:null,
                ConfirmedAtUtc=state==VnpayState.Succeeded?now:null,TransactionNo=state==VnpayState.Succeeded?"TEST-ONLY":null,
                ResponseCode=state==VnpayState.Failed?"24":state==VnpayState.Succeeded?"00":null,TransactionStatus=state==VnpayState.Failed?"02":state==VnpayState.Succeeded?"00":null};
            db.AddRange(row,provider);await db.SaveChangesAsync();
            var money=await OrderMoneyDisplay.BuildAsync(db,Settlement(db),order);
            Check(!money.HasUnresolvedMomo,"VNPAY evidence never rendered as pending MoMo: "+state);
            Check(money.HasOutstanding==(state!=VnpayState.Failed),"only unresolved VNPAY holds processing warning: "+state);
            Check(!money.IsPaid,"POS/failed intent never implies Paid");
            Check(await BookingCancellationPolicy.FinanciallyAllowedAsync(db,booking.IdBooking)==(state==VnpayState.Failed),"GET reads real Order history even without loaded navigation: "+state);
            using var services=new ServiceCollection().AddSingleton<IConfiguration>(config).BuildServiceProvider();
            var controller=new BookingsController(db,NullLogger<BookingsController>.Instance,new SilentMail(),Settlement(db))
            {ControllerContext=new(){HttpContext=new DefaultHttpContext{RequestServices=services,
                User=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,"11"),new(ClaimTypes.Role,"Admin")],"fixture"))}}};
            Check(await controller.Cancel(new(){BookingId=1,Reason=" "},config) is BadRequestObjectResult,"blank cancellation reason rejected");
            var response=await controller.Cancel(new(){BookingId=1,Reason="Khách yêu cầu hủy trước giờ hẹn"},config);
            if(state==VnpayState.Failed)
            {
                Check(response is JsonResult j&&JsonSerializer.SerializeToElement(j.Value).GetProperty("success").GetBoolean(),"verified VNPAY Failed -> POS permits staff cancellation");
                await using var fresh=new MemoryDb(options);
                Check((await fresh.tblBooking.SingleAsync()).IdStatus==3&&(await fresh.tblOrder.SingleAsync()).HasVoidMarker,"Booking and Order cancelled with audit");
                Check(await fresh.BookingCancellations.CountAsync()==1&&await fresh.BookingEmailOutbox.CountAsync()==1,"one cancellation audit and one queued email, no SMTP");
                Check((await fresh.tblTables.SingleAsync()).IdStatus==1,"cancelled reservation releases table immediately");
                Check((await fresh.OrderPayments.SingleAsync()).Status==LedgerStatus.Failed&&!await fresh.tblPointHistory.AnyAsync(),"failed receipt retained and no loyalty mutation");
                var cards=await BookingReadModels.OrdersAsync(fresh,Settlement(fresh),[await fresh.tblBooking.SingleAsync()]);
                Check(cards.Single().Readiness==OrderReadiness.Voided,"post-cancel classifier recognizes staff audit with failed ledger");
            }
            else Check(response is ConflictObjectResult&&booking.isActive&&!order.HasVoidMarker,"unresolved provider evidence blocks staff cancellation: "+state);
        }
        var modal=File.ReadAllText("Areas/Admin/Views/Bookings/_BookingActionModals.cshtml");
        Check(!modal.Contains("chỉ hủy khi quá giờ hẹn") && modal.Contains("alert alert-warning"),"cancellation modal no longer imposes a false appointment-time condition");
        Console.WriteLine($"PASS: {count} focused hotfix assertions (InMemory only; no SQL locking claim).");
    }

    public static async Task UnicodeSqlAsync()
    {
        var name="KD_BookingNotes_Hotfix_Test_"+Guid.NewGuid().ToString("N");
        var cs=new SqlConnectionStringBuilder{DataSource=@"(localdb)\MSSQLLocalDB",InitialCatalog="master",IntegratedSecurity=true,TrustServerCertificate=true,Pooling=false};
        if(cs.DataSource!=@"(localdb)\MSSQLLocalDB"||!Regex.IsMatch(name,@"^KD_BookingNotes_Hotfix_Test_[a-f0-9]{32}$"))throw new Exception("Invalid fixture target");
        await using(var master=new SqlConnection(cs.ConnectionString))
        {
            await master.OpenAsync();await using var command=master.CreateCommand();command.CommandText="SELECT DB_ID(@name)";command.Parameters.AddWithValue("@name",name);
            if(await command.ExecuteScalarAsync() is not DBNull)throw new Exception("Fixture already exists");
            command.CommandText=$"CREATE DATABASE [{name}]";await command.ExecuteNonQueryAsync();
        }
        cs.InitialCatalog=name;
        var options=new DbContextOptionsBuilder<KDContext>().UseSqlServer(cs.ConnectionString).Options;
        int bookingId,orderId;
        await using(var db=new KDContext(options))
        {
            foreach(var batch in Regex.Split(db.Database.GenerateCreateScript(),@"(?im)^\s*GO\s*$"))
                if(!string.IsNullOrWhiteSpace(batch))await db.Database.ExecuteSqlRawAsync(batch);
            var booking=new tblBooking{BookingDate=DateTime.Today,Note=Note,CheckoutCompleted=true};
            db.Add(booking);await db.SaveChangesAsync();bookingId=booking.IdBooking;
            var order=new tblOrder{IdBooking=bookingId,OrderDate=DateTime.Now,Notes=Note};
            db.Add(order);await db.SaveChangesAsync();orderId=order.IdOrder;
        }
        await using(var fresh=new KDContext(options))
        {
            Check(await fresh.tblBooking.Where(b=>b.IdBooking==bookingId).Select(b=>b.Note).SingleAsync()==Note,"SQL/EF customer note round-trip Unicode");
            Check(await fresh.tblOrder.Where(o=>o.IdOrder==orderId).Select(o=>o.Notes).SingleAsync()==Note,"SQL/EF cashier note round-trip Unicode");
            await using(var tx=await fresh.Database.BeginTransactionAsync())
            {
                var b=await fresh.tblBooking.SingleAsync(b=>b.IdBooking==bookingId);b.Note="Ghi chú thay đổi phải rollback";await fresh.SaveChangesAsync();await tx.RollbackAsync();
            }
        }
        await using(var fresh=new KDContext(options))
            Check(await fresh.tblBooking.Where(b=>b.IdBooking==bookingId).Select(b=>b.Note).SingleAsync()==Note,"SQL rollback preserves original Unicode note");
        Console.WriteLine($"Fixture retained: {name}; Booking={bookingId}; Order={orderId}. No production data or provider access.");
    }
    private sealed class NoGateway:IMomoPaymentService
    {
        public bool NewPaymentsAllowed=>false;public string PartnerCode=>"fixture";public string? ConfigurationError()=>null;
        public bool ValidateCallback(MomoCallbackModel callback)=>false;
        public Task<MomoPaymentResult> CreatePaymentAsync(MomoPaymentRequest r,CancellationToken ct=default)=>throw new Exception("Provider forbidden");
        public Task<MomoQueryResult?> QueryPaymentAsync(string id,CancellationToken ct=default)=>throw new Exception("Provider forbidden");
    }
    private sealed class SilentMail:IBookingNotificationService
    {
        public Task SendTableAssignmentEmailAsync(tblBooking b,tblTable t,CancellationToken ct=default)=>throw new Exception("SMTP forbidden");
        public Task SendBookingCancelledEmailAsync(tblBooking b,string? reason,CancellationToken ct=default)=>throw new Exception("SMTP forbidden");
    }
}
