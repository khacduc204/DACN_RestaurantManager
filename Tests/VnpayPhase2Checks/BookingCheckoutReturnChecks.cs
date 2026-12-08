using System.Net;
using System.Security.Claims;
using KD_Restaurant.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Services;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

internal static class BookingCheckoutReturnChecks
{
    public static async Task<int> RunAsync()
    {
        var count=0;
        void Check(bool ok,string label){if(!ok)throw new Exception("Booking Checkout return: "+label);count++;}
        var settings=Options.Create(new VnpayOptions{Enabled=true,Sandbox=new(){TmnCode="FIXTURE1",HashSecret="synthetic-return-secret",PaymentUrl="https://sandbox.vnpayment.vn/paymentv2/vpcpay.html",ReturnUrl="https://merchant.example/Vnpay/Return"}});
        var ledger=Options.Create(new PaymentLedgerOptions{Enabled=true});var gateway=new VnpayProtocol(settings);
        var owner=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,"1"),new(ClaimTypes.Role,"Customer")],"Fixture"));
        foreach(var state in new[]{VnpayState.Failed,VnpayState.Pending,VnpayState.NeedsReview,VnpayState.Succeeded})
        {
            await using var db=new KDContext(new DbContextOptionsBuilder<KDContext>().UseInMemoryDatabase("BookingReturn_"+Guid.NewGuid()).Options);
            var now=DateTime.UtcNow.AddMinutes(-2);
            var booking=new tblBooking{IdBooking=1,IdBranch=1,IdCustomer=1,isActive=true,IdStatus=1,BookingDate=DateTime.Today.AddDays(2),TimeSlot="18:00",NumberGuests=4,Note="Preserve note",Email="fixture@example.invalid"};
            var order=new tblOrder{IdOrder=1,IdBooking=1,IdCustomer=1,Booking=booking,TotalAmount=500000,OriginalAmount=500000,Status=1,
                tblOrder_detail=[new(){Id=1,IdOrder=1,Quantity=1,PriceSale=500000,OriginalPrice=500000,Amount=500000}]};
            var receipt=new OrderPayment{IdOrder=1,ActorId=1,Amount=500000,GoodsSnapshot=500000,PayableSnapshot=500000,CreatedAtUtc=now,
                RequestIdempotencyKey=Guid.NewGuid(),PaymentMethod=LedgerMethod.Vnpay,PaymentProvider=LedgerProvider.Vnpay,
                Status=state==VnpayState.Failed?LedgerStatus.Failed:state==VnpayState.Succeeded?LedgerStatus.Confirmed:state==VnpayState.NeedsReview?LedgerStatus.NeedsReview:LedgerStatus.Pending};
            var attempt=new VnpayPayment{IdOrder=1,OrderPaymentId=receipt.Id,CustomerUserId=1,Amount=500000,CreatedAtUtc=now,ExpiresAtUtc=now.AddMinutes(15),TmnCode="FIXTURE1",TxnRef=new string('a',32),State=state};
            if(state==VnpayState.Failed){attempt.IpnReceivedAtUtc=now.AddMinutes(1);attempt.ResponseCode="24";attempt.TransactionStatus="02";}
            if(state==VnpayState.Succeeded){attempt.IpnReceivedAtUtc=now.AddMinutes(1);attempt.ConfirmedAtUtc=attempt.IpnReceivedAtUtc;attempt.TransactionNo="123456";attempt.ResponseCode="00";attempt.TransactionStatus="00";receipt.ConfirmedAtUtc=attempt.ConfirmedAtUtc;order.PaymentTime=now.AddMinutes(1);order.TotalCost=500000;order.PaymentMethod="VNPAY";}
            Check(BookingLedgerCancellation.TerminalUnpaid(order,[receipt],[attempt])==(state==VnpayState.Failed),"only verified terminal unpaid evidence permits Ledger self-cancellation");
            if(state==VnpayState.Failed)
            {
                attempt.IpnReceivedAtUtc=null;Check(!BookingLedgerCancellation.TerminalUnpaid(order,[receipt],[attempt]),"missing authenticated provider evidence denies cancellation");attempt.IpnReceivedAtUtc=now.AddMinutes(1);
                attempt.Amount++;Check(!BookingLedgerCancellation.TerminalUnpaid(order,[receipt],[attempt]),"mismatched provider amount denies cancellation");attempt.Amount--;
                attempt.ResponseCode="unknown";Check(!BookingLedgerCancellation.TerminalUnpaid(order,[receipt],[attempt]),"unrecognized terminal code denies cancellation");attempt.ResponseCode="24";
                attempt.ReviewReason="review";Check(!BookingLedgerCancellation.TerminalUnpaid(order,[receipt],[attempt]),"unresolved provider review denies cancellation");attempt.ReviewReason=null;
                receipt.IsDisputed=true;Check(!BookingLedgerCancellation.TerminalUnpaid(order,[receipt],[attempt]),"disputed payment denies cancellation");receipt.IsDisputed=false;
                receipt.RefundedAtUtc=now;Check(!BookingLedgerCancellation.TerminalUnpaid(order,[receipt],[attempt]),"refund evidence denies unpaid cancellation");receipt.RefundedAtUtc=null;
                receipt.Status=LedgerStatus.Cancelled;Check(!BookingLedgerCancellation.TerminalUnpaid(order,[receipt],[attempt]),"unverified Cancelled label is insufficient provider evidence");receipt.Status=LedgerStatus.Failed;
            }
            db.AddRange(new tblRole{IdRole=1,RoleName="Customer"},new tblUser{IdUser=1,IdRole=1,UserName="fixture-owner",Password="synthetic",IsActive=true},new tblCustomer{IdCustomer=1,IdUser=1,IsActive=true},new tblBranch{IdBranch=1,BranchName="Fixture",IsActive=true},order,receipt,attempt);
            await db.SaveChangesAsync();
            var membership=new MembershipService(db);var settlement=new MomoSettlementService(db,new NoNetworkMomo(),membership);
            var payments=new VnpayPaymentService(db,settlement,gateway,settings,ledger,TimeProvider.System);
            var query=new Dictionary<string,string>{["vnp_TmnCode"]="FIXTURE1",["vnp_TxnRef"]=attempt.TxnRef,["vnp_Amount"]="50000000",["vnp_ResponseCode"]=state==VnpayState.Succeeded?"00":"24",["vnp_TransactionStatus"]=state==VnpayState.Succeeded?"00":"02",["vnp_TransactionNo"]="123456",["vnp_OrderInfo"]="Order 1"};
            query["vnp_SecureHash"]=VnpayProtocol.Signature(VnpayProtocol.Canonical(query),settings.Value.Sandbox.HashSecret);
            var http=new DefaultHttpContext{User=owner};http.Request.QueryString=new QueryString("?"+string.Join("&",query.Select(p=>WebUtility.UrlEncode(p.Key)+"="+WebUtility.UrlEncode(p.Value))));
            var temp=new TempDataDictionary(http,new NoTempData());
            var controller=new VnpayController(payments,gateway,settings,ledger){ControllerContext=new(){HttpContext=http},TempData=temp};
            var response=await controller.Return();
            if(state==VnpayState.Succeeded)Check(response is ViewResult,"verified success still shows existing success result");
            else
            {
                Check(response is RedirectToActionResult{ControllerName:"Cart",ActionName:"BookingCheckout"} redirect&&Convert.ToInt32(redirect.RouteValues!["id"])==1,"non-success returns directly to original Booking Checkout");
                Check((string?)temp[BookingVnpayNotice.Key(1)]==(state==VnpayState.Failed?"Booking.VnpayCancelled":"Booking.VnpayUnverified"),"verified failure and unresolved result have distinct scoped resource keys");
            }
            Check(await db.tblBooking.CountAsync()==1&&await db.tblOrder.CountAsync()==1&&await db.OrderPayments.CountAsync()==1,"return never creates duplicate Booking/Order/receipt");
            Check(receipt.Status==(state==VnpayState.Failed?LedgerStatus.Failed:state==VnpayState.Succeeded?LedgerStatus.Confirmed:state==VnpayState.NeedsReview?LedgerStatus.NeedsReview:LedgerStatus.Pending),"navigation never changes receipt evidence");
            Check(!order.PaymentTime.HasValue||state==VnpayState.Succeeded,"cancellation/pending never records payment");
            Check(booking.NumberGuests==4&&booking.Note=="Preserve note"&&booking.IdTable==null&&booking.ServiceStartedAtUtc==null,"booking snapshot and assignment untouched");
            var cartHttp=new DefaultHttpContext{User=owner};cartHttp.Features.Set<Microsoft.AspNetCore.Http.Features.ISessionFeature>(new SessionFeature{Session=new MemorySession()});
            var cart=new CartController(db,new NoNetworkMomo(),membership,NullLogger<CartController>.Instance,settlement){ControllerContext=new(){HttpContext=cartHttp},TempData=new TempDataDictionary(cartHttp,new NoTempData())};
            var checkout=await cart.BookingCheckout(1);
            Check(checkout is ViewResult{ViewName:"Checkout"},"existing Order reuses original Checkout view");
            var money=(OrderMoneySummaryViewModel)cart.ViewData["Money"]!;
            if(state!=VnpayState.Succeeded)
                Check((bool)cart.ViewData["CanConfirmPayment"]! == (state==VnpayState.Failed)&&money.HasOutstanding==(state!=VnpayState.Failed),"only verified terminal failure unlocks Checkout; Pending/NeedsReview stays blocked");
            Check(ReferenceEquals(cart.ViewData["Order"],order),"Checkout reuses persisted Order rather than Draft creation");
            Check((await payments.ReadAsync(owner,1)).CanStart==(state==VnpayState.Failed),"VNPAY retry allowed only after verified failure; success/pending/review cannot collect again");
            var countBefore=await db.OrderPayments.CountAsync();
            await controller.Return();
            Check(await db.OrderPayments.CountAsync()==countBefore&&await db.tblBooking.CountAsync()==1,"refresh Return remains read-only and idempotent");
            http.Request.QueryString=new QueryString("?vnp_TxnRef="+attempt.TxnRef+"&vnp_SecureHash=invalid");
            Check(await controller.Return() is ViewResult&&receipt.Status==(state==VnpayState.Failed?LedgerStatus.Failed:state==VnpayState.Succeeded?LedgerStatus.Confirmed:state==VnpayState.NeedsReview?LedgerStatus.NeedsReview:LedgerStatus.Pending),"invalid Return cannot identify/unlock Checkout or change provider state");
            var stranger=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,"999"),new(ClaimTypes.Role,"Customer")],"Fixture"));
            cart.HttpContext.User=stranger;Check(await cart.BookingCheckout(1) is NotFoundResult,"Checkout owner check enforced");
        }
        var noticeHttp=new DefaultHttpContext();var notices=new TempDataDictionary(noticeHttp,new NoTempData());
        notices["PaymentError"]="The VNPAY transaction was verified as unsuccessful. Please choose a payment method and confirm.";
        BookingVnpayNotice.ClearLegacy(notices);Check(notices.Peek("PaymentError")==null,"discard legacy unscoped translated notice");
        notices["PaymentError"]="Financial reconciliation required";BookingVnpayNotice.ClearLegacy(notices);Check(notices.Peek("PaymentError") is string,"preserve unrelated financial errors");
        BookingVnpayNotice.Set(notices,41,true);Check(BookingVnpayNotice.Take(notices,42,false)==null,"notice cannot cross Order checkout boundary");
        Check(BookingVnpayNotice.Take(notices,41,true)==null,"completed checkout cannot display prior notice");
        var unpaid=new tblOrder{IdOrder=7,TotalAmount=100000,OriginalAmount=100000};var closed=DateTime.UtcNow;
        var cancelledManual=new OrderPayment{IdOrder=7,Amount=100000,GoodsSnapshot=100000,PayableSnapshot=100000,ActorId=1,PaymentMethod=LedgerMethod.Cash,PaymentProvider=LedgerProvider.None,Status=LedgerStatus.Cancelled,CreatedAtUtc=closed.AddMinutes(-1),ClosedAtUtc=closed,ReconciledAtUtc=closed};
        Check(BookingLedgerCancellation.TerminalUnpaid(unpaid,[cancelledManual],[]),"verified cancelled manual attempt with no receipt allows cancellation");
        cancelledManual.ReconciledAtUtc=null;Check(!BookingLedgerCancellation.TerminalUnpaid(unpaid,[cancelledManual],[]),"Cancelled without reconciliation evidence remains blocked");
        Console.WriteLine($"PASS: {count} Booking Return/Checkout controller/evidence/ownership/idempotency assertions. InMemory only; no provider or SQL.");return count;
    }
    private sealed class NoTempData:ITempDataProvider
    {
        public IDictionary<string,object> LoadTempData(HttpContext c)=>new Dictionary<string,object>();
        public void SaveTempData(HttpContext c,IDictionary<string,object> v){}
    }
    private sealed class SessionFeature:Microsoft.AspNetCore.Http.Features.ISessionFeature{public ISession Session{get;set;}=null!;}
    private sealed class MemorySession:ISession
    {
        private readonly Dictionary<string,byte[]> data=[];public bool IsAvailable=>true;public string Id=>"fixture";public IEnumerable<string> Keys=>data.Keys;
        public void Clear()=>data.Clear();public void Remove(string key)=>data.Remove(key);public void Set(string key,byte[] value)=>data[key]=value;public bool TryGetValue(string key,out byte[] value)=>data.TryGetValue(key,out value!);
        public Task LoadAsync(CancellationToken ct=default)=>Task.CompletedTask;public Task CommitAsync(CancellationToken ct=default)=>Task.CompletedTask;
    }
}
