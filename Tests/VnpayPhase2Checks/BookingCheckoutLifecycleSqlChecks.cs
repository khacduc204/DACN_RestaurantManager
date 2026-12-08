using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using KD_Restaurant.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

internal static class BookingCheckoutLifecycleSqlChecks
{
    public static async Task RunAsync(bool finalCancellation=false)
    {
        var name="KD_CheckoutLifecycle_Test_"+Guid.NewGuid().ToString("N");
        var cs=new SqlConnectionStringBuilder{DataSource=@"(localdb)\MSSQLLocalDB",InitialCatalog="master",IntegratedSecurity=true,TrustServerCertificate=true,Pooling=false,MultipleActiveResultSets=false};
        await using(var c=new SqlConnection(cs.ConnectionString))
        {
            await c.OpenAsync();await using var cmd=c.CreateCommand();cmd.CommandText="SELECT CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),DB_ID(@n)";cmd.Parameters.AddWithValue("@n",name);
            await using(var r=await cmd.ExecuteReaderAsync()){await r.ReadAsync();if(!r.GetString(0).StartsWith("LOCALDB#")||!r.IsDBNull(1))throw new Exception("Unsafe fixture target");}
            cmd.Parameters.Clear();cmd.CommandText=$"CREATE DATABASE [{name}]";await cmd.ExecuteNonQueryAsync();
        }
        cs.InitialCatalog=name;var dbOptions=new DbContextOptionsBuilder<KDContext>().UseSqlServer(cs.ConnectionString).Options;
        var checks=0;void Check(bool ok,string label){if(!ok)throw new Exception(label);checks++;Console.WriteLine("PASS: "+label);}
        Console.WriteLine("Isolated SQL fixture: "+name);
        await using(var db=new Fixture(dbOptions))
        {
            foreach(var batch in Regex.Split(db.Database.GenerateCreateScript(),@"(?im)^\s*GO\s*$"))if(!string.IsNullOrWhiteSpace(batch))await db.Database.ExecuteSqlRawAsync(batch);
            db.AddRange(new tblRole{IdRole=1,RoleName="Customer"},new tblRole{IdRole=2,RoleName="Admin"},new tblUser{IdUser=1,IdRole=1,UserName="fixture-customer",Password="synthetic",IsActive=true},new tblUser{IdUser=2,IdRole=2,UserName="fixture-admin",Password="synthetic",IsActive=true},new tblBranch{IdBranch=1,BranchName="Fixture",IsActive=true},new tblArea{IdArea=1,IdBranch=1,AreaName="Fixture",isActive=true},new tblTable_status{IdStatus=1,StatusName="Bàn trống",isActive=true},new tblTable{IdTable=1,IdArea=1,IdStatus=1,isActive=true,TableName="Fixture table"},new tblBooking_status{IdStatus=1,StatusName="Chưa nhận bàn",isActive=true},new tblBooking_status{IdStatus=3,StatusName="Đã hủy",isActive=true},new tblMenuCategory{IdCategory=1,Title="Fixture",IsActive=true},new tblMenuItem{IdMenuItem=1,IdCategory=1,Title="Fixture dish",Price=150000,PriceCost=50000,IsActive=true});
            await db.SaveChangesAsync();
        }
        var vnpay=new VnpayOptions{Enabled=true,SandboxDemo=true,AllowLocalhostSandboxReturn=true,Sandbox=new(){TmnCode="FIXTURE1",HashSecret="synthetic-lifecycle-test-key",PaymentUrl="https://sandbox.vnpayment.vn/paymentv2/vpcpay.html",ReturnUrl="https://localhost:7069/Vnpay/Return"}};
        async Task<WebApplication> Host(string? address=null)
        {
            var b=WebApplication.CreateBuilder(new WebApplicationOptions{ApplicationName=typeof(CartController).Assembly.GetName().Name,ContentRootPath=Directory.GetCurrentDirectory(),EnvironmentName="Development"});
            b.Configuration.Sources.Clear();b.Configuration.AddInMemoryCollection(new Dictionary<string,string?>{["Security:SuperAdminUserIds:0"]="2"});b.Logging.ClearProviders();b.WebHost.UseUrls(address??"http://127.0.0.1:0");
            b.Services.AddScoped<KDContext>(_=>new Fixture(dbOptions));b.Services.AddSingleton<IOptions<VnpayOptions>>(Options.Create(vnpay));b.Services.AddSingleton<IOptions<PaymentLedgerOptions>>(Options.Create(new PaymentLedgerOptions{Enabled=true}));b.Services.AddSingleton<TimeProvider>(TimeProvider.System);
            b.Services.AddHttpContextAccessor();b.Services.AddDistributedMemoryCache();b.Services.AddSession();b.Services.AddScoped<IMembershipService,MembershipService>();b.Services.AddSingleton<IMomoPaymentService,NoNetworkMomo>();b.Services.AddScoped<MomoSettlementService>();b.Services.Configure<BookingWorkflowOptions>(o=>{o.SelfCancelEnabled=finalCancellation;o.LegacyBookingHighWatermark=0;});b.Services.AddScoped<BookingSelfCancellationService>();b.Services.AddSingleton<IVnpayGateway,VnpayProtocol>();b.Services.AddScoped<VnpayPaymentService>();b.Services.AddScoped<AccessControl>();b.Services.AddScoped<CustomerPresentationService>();b.Services.AddScoped<IBookingNotificationService,NoMail>();
            b.Services.AddLocalization(o=>o.ResourcesPath="Resources");b.Services.AddScoped<KD_Restaurant.Localization.CustomerText>();b.Services.AddControllersWithViews(o=>o.Filters.Add<KD_Restaurant.Localization.CustomerPresentationFilter>()).AddApplicationPart(typeof(CartController).Assembly);
            b.Services.AddAuthentication("Fixture").AddScheme<AuthenticationSchemeOptions,Auth>("Fixture",_=>{});b.Services.AddAuthorization();b.Services.AddScoped<Microsoft.AspNetCore.Authorization.IAuthorizationHandler,PermissionHandler>();
            var app=b.Build();app.UseRouting();app.UseMiddleware<KD_Restaurant.Localization.CustomerUiCultureMiddleware>();app.UseSession();app.UseAuthentication();app.UseAuthorization();
            app.MapGet("/fixture/draft",(HttpContext h,IAntiforgery anti)=>
            {
                var key=Guid.NewGuid();var draft=new BookingCheckoutDraft{RequestKey=key,UserId="1",IdBranch=1,BookingDate=DateTime.Today.AddDays(3),TimeSlot="18:00",NumberGuests=2,FullName="Fixture Customer",PhoneNumber="0900000000",Email="fixture@example.invalid",Cart=[new(){IdMenuItem=1,Quantity=1,Price=150000,OriginalPrice=150000,Title="Fixture dish"}]};
                if(h.Request.Query.ContainsKey("empty")){draft.Cart=[];draft.ReservationOnly=true;}
                KD_Restaurant.Extensions.SessionExtensions.SetObjectAsJson(h.Session,"BookingCheckoutDraft",draft);
                return Results.Json(new{key,token=anti.GetAndStoreTokens(h).RequestToken});
            });
            app.MapGet("/fixture/csrf",(HttpContext h,IAntiforgery a)=>a.GetAndStoreTokens(h).RequestToken);
            app.MapControllerRoute("areas","{area:exists}/{controller=Bookings}/{action=Index}/{id?}");app.MapControllerRoute("default","{controller=Home}/{action=Index}/{id?}");await app.StartAsync();return app;
        }
        static string Address(WebApplication app)=>app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        var app=await Host();using var handler=new HttpClientHandler{AllowAutoRedirect=false,CookieContainer=new CookieContainer()};using var client=new HttpClient(handler){BaseAddress=new Uri(Address(app))};client.DefaultRequestHeaders.Add("X-Lifecycle-Actor","1");
        async Task<HttpResponseMessage> Post(string url,Dictionary<string,string> values){values["__RequestVerificationToken"]=await client.GetStringAsync("/fixture/csrf");return await client.PostAsync(url,new FormUrlEncodedContent(values));}
        async Task<HttpResponseMessage> Callback(string txn,string code)
        {
            await using var callbackDb=new Fixture(dbOptions);var stored=await callbackDb.VnpayPayments.SingleAsync(v=>v.TxnRef==txn);
            var now=KD_Restaurant.Utilities.BookingSchedule.VietnamTime(DateTime.UtcNow).ToString("yyyyMMddHHmmss");
            var q=new Dictionary<string,string>{["vnp_TmnCode"]="FIXTURE1",["vnp_TxnRef"]=txn,["vnp_Amount"]="15000000",["vnp_ResponseCode"]=code,["vnp_TransactionStatus"]=code=="00"?"00":"02",["vnp_TransactionNo"]=code=="00"?stored.IdOrder.ToString()+stored.CreatedAtUtc.Ticks.ToString():"0",["vnp_PayDate"]=now,["vnp_OrderInfo"]=stored.OrderInfo};
            q["vnp_SecureHash"]=VnpayProtocol.Signature(VnpayProtocol.Canonical(q),vnpay.Sandbox.HashSecret);
            return await client.GetAsync("/Vnpay/Return?"+string.Join("&",q.Select(p=>WebUtility.UrlEncode(p.Key)+"="+WebUtility.UrlEncode(p.Value))));
        }
        try
        {
            for(var scenario=0;scenario<4;scenario++)
            {
                var prime=System.Text.Json.JsonDocument.Parse(await client.GetStringAsync("/fixture/draft"));var key=prime.RootElement.GetProperty("key").GetGuid();
                var draftPage=await client.GetAsync("/Cart/BookingCheckout");Check(draftPage.IsSuccessStatusCode,"HTTP draft Checkout renders before persistence");
                var starts=await Task.WhenAll(Post("/Cart/SubmitBooking",new(){["requestKey"]=key.ToString(),["paymentMethod"]="VNPAY",["redeemPoints"]="0"}),Post("/Cart/SubmitBooking",new(){["requestKey"]=key.ToString(),["paymentMethod"]="VNPAY",["redeemPoints"]="0"}));
                var start=starts.FirstOrDefault(r=>r.Headers.Location is {IsAbsoluteUri:true} u&&u.Host=="sandbox.vnpayment.vn")??starts[0];
                Check(starts.All(r=>r.StatusCode==HttpStatusCode.Redirect),"concurrent double click safely reuses one SQL Checkout");
                Check(start.StatusCode==HttpStatusCode.Redirect&&start.Headers.Location is {IsAbsoluteUri:true} location&&location.Host=="sandbox.vnpayment.vn","HTTP submit creates signed Sandbox redirect without calling provider");
                int oid,bid;string txn;
                await using(var db=new Fixture(dbOptions))
                {
                    var b=await db.tblBooking.Include(b=>b.tblOrder).SingleAsync(b=>b.CheckoutRequestKey==key);oid=b.tblOrder.Single().IdOrder;bid=b.IdBooking;txn=(await db.VnpayPayments.SingleAsync(v=>v.IdOrder==oid)).TxnRef;
                    Check(!b.CheckoutCompleted&&b.IdTable==null&&b.ServiceStartedAtUtc==null,"SQL technical Booking remains incomplete/unassigned");
                    Check(!await db.BookingEmailOutbox.AnyAsync(e=>e.BookingId==bid),"no email before checkout completion");
                    Check((await TableAvailability.ReadAsync(db,[1])).All(b=>b.IdBooking!=bid),"technical Booking never holds table");
                }
                var pendingPos=await Post("/Cart/ConfirmPayment",new(){["id"]=oid.ToString(),["paymentMethod"]="IN_STORE",["redeemPoints"]="0"});
                Check(pendingPos.StatusCode==HttpStatusCode.Redirect&&!pendingPos.Headers.Location!.OriginalString.Contains("BookingConfirmation"),"Pending evidence blocks switching to POS");
                var repeatedStart=await Post("/Cart/SubmitBooking",new(){["requestKey"]=key.ToString(),["paymentMethod"]="VNPAY",["redeemPoints"]="0"});
                await using(var db=new Fixture(dbOptions)){Check(await db.VnpayPayments.CountAsync(v=>v.IdOrder==oid)==1&&! (await db.tblBooking.FindAsync(bid))!.CheckoutCompleted,"duplicate submit reuses intent and never completes Booking");}
                var historyResponse=await client.GetAsync("/Reservations");var history=WebUtility.HtmlDecode(await historyResponse.Content.ReadAsStringAsync());if(!historyResponse.IsSuccessStatusCode)throw new Exception(history[..Math.Min(history.Length,1600)]);Check(!history.Contains("/Reservations/Details/"+bid+"\""),"HTTP customer history excludes technical Booking");
                client.DefaultRequestHeaders.Remove("X-Lifecycle-Actor");client.DefaultRequestHeaders.Add("X-Lifecycle-Actor","2");var admin=await client.GetAsync("/Admin/Bookings");var adminHtml=await admin.Content.ReadAsStringAsync();if(!admin.IsSuccessStatusCode)Console.WriteLine("Admin HTTP "+admin.StatusCode+" "+adminHtml[..Math.Min(adminHtml.Length,1800)]);Check(admin.IsSuccessStatusCode&&!adminHtml.Contains("/Admin/Bookings/Details/"+bid+"\""),"HTTP Admin operations exclude technical Booking");client.DefaultRequestHeaders.Remove("X-Lifecycle-Actor");client.DefaultRequestHeaders.Add("X-Lifecycle-Actor","1");
                if(finalCancellation)handler.CookieContainer.Add(client.BaseAddress!,new Cookie("KD.UiLanguage","en-US"));
                var cancelled=await Callback(txn,"24");Check(cancelled.StatusCode==HttpStatusCode.Redirect&&cancelled.Headers.Location!.OriginalString.Contains("BookingCheckout"),"signed 24/02 returns directly to Checkout");
                await using(var db=new Fixture(dbOptions)){Check(!(await db.tblBooking.FindAsync(bid))!.CheckoutCompleted&&(await db.VnpayPayments.SingleAsync(v=>v.IdOrder==oid)).State==VnpayState.Failed,"SQL verified cancellation never completes Booking");}
                if(finalCancellation)
                {
                    var nextDraft=await client.GetStringAsync("/fixture/draft");
                    var other=WebUtility.HtmlDecode(await client.GetStringAsync("/Cart/BookingCheckout"));
                    Check(!other.Contains("data-booking-vnpay-notice"),"Checkout A cancellation notice never appears in new Checkout B");
                    handler.CookieContainer.Add(client.BaseAddress!,new Cookie("KD.UiLanguage","vi-VN"));
                    var vietnamese=WebUtility.HtmlDecode(await client.GetStringAsync("/Cart/BookingCheckout?id="+oid));
                    Check(vietnamese.Contains("Thanh toán VNPAY chưa thành công. Vui lòng chọn lại phương thức thanh toán và xác nhận.")&&!vietnamese.Contains("data-booking-vnpay-notice>VNPAY payment"),"notice stored from EN Return renders in current VI resource");
                    Check(vietnamese.Contains("Bản nháp · chưa hoàn tất đặt bàn"),"technical Booking badge describes unfinished reservation");
                    var once=await client.GetStringAsync("/Cart/BookingCheckout?id="+oid);Check(!once.Contains("data-booking-vnpay-notice"),"cancellation notice consumed once for its Checkout");
                    await Callback(txn,"24");handler.CookieContainer.Add(client.BaseAddress!,new Cookie("KD.UiLanguage","en-US"));
                    var english=await client.GetStringAsync("/Cart/BookingCheckout?id="+oid);
                    Check(english.Contains("VNPAY payment was unsuccessful. Please select a payment method and confirm."),"same notice uses English resource when requested");
                    await Callback(txn,"24"); // Leave a scoped notice pending; completion must discard it.
                    handler.CookieContainer.Add(client.BaseAddress!,new Cookie("KD.UiLanguage","vi-VN"));
                }
                if(scenario==0)
                {
                    var address=Address(app);await app.StopAsync();await app.DisposeAsync();
                    var field=typeof(CartController).GetField("CheckoutSubmissions",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!;
                    field.FieldType.GetMethod("Clear")!.Invoke(field.GetValue(null),null);
                    app=await Host(address);
                    var resume=await client.GetAsync("/Cart/BookingCheckout?requestKey="+key);
                    Check(resume.StatusCode==HttpStatusCode.Redirect&&(resume.Headers.Location!.OriginalString.Contains("id="+oid)||resume.Headers.Location.OriginalString.EndsWith("/"+oid)),"fresh host/session and empty RAM dictionary restore Checkout from SQL owner/key");
                }
                if(scenario==3)
                {
                    var retry=await Post("/Cart/ConfirmPayment",new(){["id"]=oid.ToString(),["paymentMethod"]="VNPAY",["redeemPoints"]="0"});
                    Check(retry.StatusCode==HttpStatusCode.Redirect&&retry.Headers.Location!.IsAbsoluteUri,"new intent created before completion revalidation failure");
                    await using(var db=new Fixture(dbOptions)){txn=await db.VnpayPayments.Where(v=>v.IdOrder==oid&&v.State==VnpayState.Pending).Select(v=>v.TxnRef).SingleAsync();(await db.tblMenuItem.FindAsync(1))!.Price=170000;await db.SaveChangesAsync();}
                    await Callback(txn,"00");
                    await using(var db=new Fixture(dbOptions)){Check(!(await db.tblBooking.FindAsync(bid))!.CheckoutCompleted&&!(await db.tblOrder.FindAsync(oid))!.PaymentTime.HasValue,"verified payment cannot silently complete Booking after price change");Check((await db.VnpayPayments.SingleAsync(v=>v.TxnRef==txn)).State==VnpayState.NeedsReview&&await db.OrderPayments.AnyAsync(p=>p.IdOrder==oid&&p.Status==LedgerStatus.ReceivedUnallocated),"money retained as received-unallocated/NeedsReview; no receipt is lost");(await db.tblMenuItem.FindAsync(1))!.Price=150000;await db.SaveChangesAsync();}
                }
                else if(scenario==1)
                {
                    var retry=await Post("/Cart/ConfirmPayment",new(){["id"]=oid.ToString(),["paymentMethod"]="VNPAY",["redeemPoints"]="0"});Check(retry.StatusCode==HttpStatusCode.Redirect&&retry.Headers.Location!.IsAbsoluteUri,"verified failure permits VNPAY retry");
                    await using(var db=new Fixture(dbOptions))txn=await db.VnpayPayments.Where(v=>v.IdOrder==oid&&v.State==VnpayState.Pending).Select(v=>v.TxnRef).SingleAsync();
                    var paid=await Callback(txn,"00");Check(paid.StatusCode==HttpStatusCode.OK,"successful Return displays existing result page");
                    await using(var db=new Fixture(dbOptions)){var b=await db.tblBooking.FindAsync(bid);var o=await db.tblOrder.FindAsync(oid);Check(b!.CheckoutCompleted&&o!.PaymentTime.HasValue,"verified success completes Booking and Paid atomically");}
                    await Callback(txn,"00");
                }
                else
                {
                    var pos=await Post("/Cart/ConfirmPayment",new(){["id"]=oid.ToString(),["paymentMethod"]=scenario==2?"BANK_TRANSFER":"IN_STORE",["redeemPoints"]="0"});
                    Check(pos.StatusCode==HttpStatusCode.Redirect&&pos.Headers.Location!.OriginalString.Contains("BookingConfirmation"),"explicit restaurant/bank confirmation completes checkout");
                    await using(var db=new Fixture(dbOptions)){var b=await db.tblBooking.FindAsync(bid);var o=await db.tblOrder.FindAsync(oid);Check(b!.CheckoutCompleted&&!o!.PaymentTime.HasValue&&!o.TotalCost.HasValue,"POS/bank completion is not a receipt or Paid");Check((await db.OrderPayments.SingleAsync(p=>p.IdOrder==oid)).Status==LedgerStatus.Failed,"failed receipt remains immutable after POS");}
                }
                if(finalCancellation&&scenario is 0 or 2)
                {
                    var completedPage=await client.GetStringAsync("/Cart/BookingCheckout?id="+oid);Check(!completedPage.Contains("data-booking-vnpay-notice"),"completed Booking discards prior VNPAY navigation notice");
                    var details=await client.GetStringAsync("/Reservations/Details/"+bid);
                    Check(details.Contains("/Reservations/Cancel")&&!details.Contains("LEDGER_REQUIRES_REVIEW"),"Reservations GET exposes the same allowed cancellation as POST");
                    await using(var db=new Fixture(dbOptions))
                    {
                        await using var tx=await db.Database.BeginTransactionAsync();
                        var refundId=Guid.NewGuid();var request=Guid.NewGuid();var attempt=await db.VnpayPayments.SingleAsync(v=>v.TxnRef==txn);
                        // Conflicting synthetic refund evidence must fail closed, even beside a Failed receipt.
                        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.tblVnpayRefund (Id,RequestKey,RequestId,VnpayPaymentId,OrderPaymentId,IdOrder,Amount,CapturedSnapshot,TransactionType,Reason,ActorId,CreatedAtUtc,State) VALUES ({refundId},{request},{request.ToString("N")},{attempt.Id},{attempt.OrderPaymentId},{oid},1,150000,'03',N'Isolated refund guard regression',1,{DateTime.UtcNow},0)");
                        var booking=await db.tblBooking.Include(b=>b.Branch).SingleAsync(b=>b.IdBooking==bid);
                        var membership=new MembershipService(db);var settlement=new MomoSettlementService(db,new NoNetworkMomo(),membership);
                        var policy=new BookingSelfCancellationService(db,settlement,Options.Create(new BookingWorkflowOptions{SelfCancelEnabled=true,LegacyBookingHighWatermark=0}));
                        Check(!(await policy.EvaluateAsync(booking)).Allowed,"Pending refund obligation blocks cancellation despite failed original attempt");
                        await tx.RollbackAsync();
                    }
                    var cancelResults=await Task.WhenAll(Post("/Reservations/Cancel",new(){["id"]=bid.ToString()}),Post("/Reservations/Cancel",new(){["id"]=bid.ToString()}));
                    Check(cancelResults.All(r=>r.StatusCode==HttpStatusCode.Redirect),"concurrent self-cancellation succeeds idempotently after verified failure/POS");
                    await using(var db=new Fixture(dbOptions))
                    {
                        var b=await db.tblBooking.FindAsync(bid);var o=await db.tblOrder.FindAsync(oid);
                        Check(b is {isActive:false,IdStatus:3}&&o!.HasVoidMarker&&o.PaymentTime==null,"SQL cancellation voids Order and cancels unpaid Booking");
                        Check(await db.BookingCancellations.CountAsync(a=>a.BookingId==bid)==1&&await db.tblOrder_cancelled.CountAsync(a=>a.IdOrder==oid)==1,"cancellation audit is written exactly once");
                        Check((await db.OrderPayments.SingleAsync(p=>p.IdOrder==oid)).Status==LedgerStatus.Failed&&(await db.VnpayPayments.SingleAsync(v=>v.TxnRef==txn)).State==VnpayState.Failed,"cancellation retains immutable failed receipt/provider history");
                        Check(await db.BookingEmailOutbox.CountAsync(e=>e.BookingId==bid&&e.EventType==BookingEmailEvent.Cancellation)==1,"exactly one cancellation Outbox event; SMTP never runs");
                    }
                    var cancelledPage=await client.GetAsync("/Reservations/Details/"+bid);Check(cancelledPage.IsSuccessStatusCode,"audited Ledger cancellation remains readable after commit");
                }
                if(finalCancellation&&scenario is 1 or 3)
                {
                    var denied=await Post("/Reservations/Cancel",new(){["id"]=bid.ToString()});Check(denied.StatusCode==HttpStatusCode.Conflict,"Paid or NeedsReview money remains ineligible for self-cancellation");
                }
                if(scenario==0)
                {
                    await Post("/Cart/ConfirmPayment",new(){["id"]=oid.ToString(),["paymentMethod"]="IN_STORE",["redeemPoints"]="0"});
                    await Callback(txn,"00");
                    await using(var db=new Fixture(dbOptions)){Check((await db.tblBooking.FindAsync(bid))!.CheckoutCompleted&&!(await db.tblOrder.FindAsync(oid))!.PaymentTime.HasValue,"late success after failed intent/POS does not auto-pay or reopen Booking");Check(await db.OrderPayments.AnyAsync(p=>p.IdOrder==oid&&p.Status==LedgerStatus.NeedsReview)&&await db.VnpayIpnEvents.AnyAsync(e=>e.Outcome.Contains("SUCCESS_NOT_ALLOCATABLE")),"late verified money remains visible for review");}
                }
                if(scenario!=3)
                {
                    var visible=await client.GetStringAsync("/Reservations");Check(visible.Contains("/Reservations/Details/"+bid),"completed Booking becomes visible in official HTTP customer history");
                }
                await using(var db=new Fixture(dbOptions)){Check(await db.tblBooking.CountAsync(b=>b.CheckoutRequestKey==key)==1&&await db.tblOrder.CountAsync(o=>o.IdBooking==bid)==1,"SQL contains exactly one Booking/Order per request key");Check(!await db.BookingEmailOutbox.AnyAsync(e=>e.BookingId==bid&&e.EventType==BookingEmailEvent.AssignedConfirmation),"completion itself never sends assignment email");}
            }
            if(finalCancellation)
            {
                var prime=System.Text.Json.JsonDocument.Parse(await client.GetStringAsync("/fixture/draft"));var key=prime.RootElement.GetProperty("key").GetGuid();
                await Post("/Cart/SubmitBooking",new(){["requestKey"]=key.ToString(),["paymentMethod"]="VNPAY",["redeemPoints"]="0"});
                int oid,bid;string txn;
                await using(var db=new Fixture(dbOptions))
                {
                    var b=await db.tblBooking.Include(b=>b.tblOrder).SingleAsync(b=>b.CheckoutRequestKey==key);bid=b.IdBooking;oid=b.tblOrder.Single().IdOrder;txn=await db.VnpayPayments.Where(v=>v.IdOrder==oid).Select(v=>v.TxnRef).SingleAsync();
                }
                await Callback(txn,"24");await Post("/Cart/ConfirmPayment",new(){["id"]=oid.ToString(),["paymentMethod"]="IN_STORE",["redeemPoints"]="0"});
                // Ordinary writers must still fail: only CancelAsync's transaction may write Void audit fields.
                await using(var db=new Fixture(dbOptions))
                {
                    (await db.tblOrder.FindAsync(oid))!.VoidReason="unauthorized legacy writer";
                    var rejected=false;try{await db.SaveChangesAsync();}catch(InvalidOperationException){rejected=true;}
                    Check(rejected,"PaymentLedgerProtection still rejects unscoped legacy Void writes");
                }
                var race=await Task.WhenAll(Post("/Reservations/Cancel",new(){["id"]=bid.ToString()}),Callback(txn,"00"));
                Check(race[0].StatusCode is HttpStatusCode.Redirect or HttpStatusCode.Conflict,"concurrent verified late success/cancel either serializes or safely denies cancellation");
                await using(var db=new Fixture(dbOptions))
                {
                    var b=await db.tblBooking.FindAsync(bid);var o=await db.tblOrder.FindAsync(oid);
                    Check(o!.PaymentTime==null&&o.TotalCost==null&&(await db.VnpayPayments.SingleAsync(v=>v.TxnRef==txn)).State==VnpayState.NeedsReview,"late callback never auto-pays cancelled/failed intent; verified money preserved for review");
                    Check(await db.BookingCancellations.CountAsync(c=>c.BookingId==bid)==(b!.isActive?0:1)&&await db.OrderPayments.CountAsync(p=>p.IdOrder==oid)==1,"callback/cancellation race keeps one receipt and at most one cancellation audit");
                    Check(await db.OrderPayments.AnyAsync(p=>p.IdOrder==oid&&p.Status==LedgerStatus.NeedsReview),"late money obligation stays visible after concurrent cancellation");
                }
            }
            foreach(var empty in new[]{false,true})
            {
                var prime=System.Text.Json.JsonDocument.Parse(await client.GetStringAsync("/fixture/draft"+(empty?"?empty=1":"")));var key=prime.RootElement.GetProperty("key").GetGuid();
                var confirmed=await Post("/Cart/SubmitBooking",new(){["requestKey"]=key.ToString(),["paymentMethod"]="IN_STORE",["redeemPoints"]="0"});
                Check(confirmed.StatusCode==HttpStatusCode.Redirect&&confirmed.Headers.Location!.OriginalString.Contains("BookingConfirmation"),"initial POS explicitly completes Booking with/without dishes");
                await using(var db=new Fixture(dbOptions))
                {
                    var booking=await db.tblBooking.Include(b=>b.tblOrder).SingleAsync(b=>b.CheckoutRequestKey==key);
                    Check(booking.CheckoutCompleted&&booking.tblOrder.Count==(empty?0:1)&&booking.tblOrder.All(o=>o.PaymentTime==null),"POS has no fake receipt, no fake Order for reservation-only");
                    Check(!await db.BookingEmailOutbox.AnyAsync(e=>e.BookingId==booking.IdBooking),"POS confirmation does not send assignment email");
                }
                await Post("/Cart/SubmitBooking",new(){["requestKey"]=key.ToString(),["paymentMethod"]="IN_STORE",["redeemPoints"]="0"});
                await using(var db=new Fixture(dbOptions))Check(await db.tblBooking.CountAsync(b=>b.CheckoutRequestKey==key)==1,"duplicate POS confirmation is idempotent");
                if(finalCancellation)
                {
                    int bid;await using(var db=new Fixture(dbOptions))bid=await db.tblBooking.Where(b=>b.CheckoutRequestKey==key).Select(b=>b.IdBooking).SingleAsync();
                    var cancel=await Post("/Reservations/Cancel",new(){["id"]=bid.ToString()});Check(cancel.StatusCode==HttpStatusCode.Redirect,"ordinary POS self-cancellation still works with/without dishes");
                }
            }
            await using(var db=new Fixture(dbOptions))
            {
                var completed=await db.tblBooking.Where(b=>b.CheckoutCompleted&&b.isActive&&b.tblOrder.Any()).OrderBy(b=>b.IdBooking).FirstAsync();
                var key=completed.CheckoutRequestKey;
                db.tblOrder.Add(new tblOrder{IdBooking=completed.IdBooking,IdCustomer=completed.IdCustomer,OrderDate=DateTime.Now,Status=1,TotalAmount=0,OriginalAmount=0,IsPristineDraft=true});await db.SaveChangesAsync();
                var resumed=await client.GetAsync("/Cart/BookingCheckout?requestKey="+key);
                Check(resumed.StatusCode==HttpStatusCode.Redirect,"completed Booking with multiple Orders still restores without Single() exception");
            }
        }
        finally{await app.StopAsync();await app.DisposeAsync();}
        Console.WriteLine($"PASS: {checks} real HTTP/SQL lifecycle assertions; fixture retained: {name}. No real provider/SMTP/Production data.");
    }
    private sealed class Fixture(DbContextOptions<KDContext> options):KDContext(options)
    {
        protected override void OnModelCreating(ModelBuilder m){base.OnModelCreating(m);m.Entity<tblOrder_cancelled>().ToTable("tblOrder_cancelled",t=>t.ExcludeFromMigrations(false));m.Entity<tblRestaurantInfo>().ToTable("tblRestaurant_info",t=>t.ExcludeFromMigrations(false));foreach(var type in new[]{typeof(tblRole),typeof(tblUser),typeof(tblBranch),typeof(tblMenuCategory),typeof(tblMenuItem),typeof(tblArea),typeof(tblTable),typeof(tblBooking_status),typeof(tblTable_status)})foreach(var k in m.Entity(type).Metadata.FindPrimaryKey()!.Properties){k.ValueGenerated=ValueGenerated.Never;k.SetValueGenerationStrategy(SqlServerValueGenerationStrategy.None);}}
    }
    private sealed class Auth(IOptionsMonitor<AuthenticationSchemeOptions> o,ILoggerFactory l,UrlEncoder e):AuthenticationHandler<AuthenticationSchemeOptions>(o,l,e)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync(){var id=Request.Headers["X-Lifecycle-Actor"].ToString();return Task.FromResult(id is "1" or "2"?AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,id),new(ClaimTypes.Role,id=="1"?"Customer":"Admin")],Scheme.Name)),Scheme.Name)):AuthenticateResult.NoResult());}
    }
    private sealed class NoMail:IBookingNotificationService
    {
        public Task SendTableAssignmentEmailAsync(tblBooking b,tblTable t,CancellationToken ct=default)=>throw new Exception("Mail forbidden");public Task SendBookingCancelledEmailAsync(tblBooking b,string? r,CancellationToken ct=default)=>throw new Exception("Mail forbidden");
    }
}
