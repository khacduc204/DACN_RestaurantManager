using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

// Reuse an authorized Phase 1 fixture: no CREATE/ALTER/DROP, migration or initializer.
// Only new, uniquely identified fake UI scenario rows are written. Main Program never runs.
if(args.Length!=1||!Regex.IsMatch(args[0],@"^KD_LedgerPhase1_Test_[a-f0-9]{32}$"))throw new Exception("Supply an existing isolated Phase 1 fixture name");
var cs=new SqlConnectionStringBuilder{DataSource=@"(localdb)\MSSQLLocalDB",InitialCatalog=args[0],IntegratedSecurity=true,TrustServerCertificate=true,Pooling=false};
await using(var c=new SqlConnection(cs.ConnectionString))
{
    await c.OpenAsync();await using var cmd=c.CreateCommand();cmd.CommandText="SELECT DB_NAME(),CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName'))";
    await using var r=await cmd.ExecuteReaderAsync();await r.ReadAsync();
    if(r.GetString(0)!=args[0]||!r.GetString(1).StartsWith("LOCALDB",StringComparison.OrdinalIgnoreCase))throw new Exception("Wrong test target");
}
Console.WriteLine("EXISTING LOCALDB FIXTURE ONLY: "+args[0]+"; no DDL");
var options=new DbContextOptionsBuilder<KDContext>().UseSqlServer(cs.ConnectionString).Options;
var clock=new FixtureClock();var enabled=new PaymentLedgerOptions{Enabled=true};
int owner,staff,other;var suffix=Guid.NewGuid().ToString("N")[..12];
await using(var db=new LedgerFixture(options))
{
    if(!await PaymentLedgerStore.AvailableAsync(db)||!await db.tblUser.AnyAsync(u=>u.IdUser==11&&u.UserName=="fixture-admin"))throw new Exception("Not the authorized fixture schema/data");
    var start=Math.Max(10000,await db.tblUser.MaxAsync(u=>u.IdUser)+10);owner=start;staff=start+1;other=start+2;
    db.AddRange(new tblUser{IdUser=owner,IdRole=3,UserName="ui-owner-"+suffix,Password="fixture-only",IsActive=true},
        new tblUser{IdUser=staff,IdRole=2,UserName="ui-staff-"+suffix,Password="fixture-only",FirstName="UI staff",IsActive=true},
        new tblUser{IdUser=other,IdRole=2,UserName="ui-other-"+suffix,Password="fixture-only",IsActive=true});
    db.Add(new tblCustomer{IdCustomer=owner,IdUser=owner,FullName="UI fixture",IsActive=true});
    db.Add(new tblMembershipCard{IdCustomer=owner,CardNumber="UI"+suffix,Points=0,Status="Active"});
    db.AddRange(new tblUserBranch{IdUser=staff,IdBranch=1,IsActive=true,AssignedAtUtc=clock.Now.UtcDateTime},new tblUserBranch{IdUser=other,IdBranch=2,IsActive=true,AssignedAtUtc=clock.Now.UtcDateTime});
    await db.SaveChangesAsync();
}
async Task<int> Seed()
{
    await using var db=new LedgerFixture(options);
    var booking=new tblBooking{IdCustomer=owner,IdBranch=1,IdTable=1,IdStatus=2,isActive=true,BookingDate=DateTime.Today,TimeSlot="18:00",ServiceStartedAtUtc=clock.Now.UtcDateTime,Email="ui@example.invalid"};
    var order=new tblOrder{Booking=booking,IdCustomer=owner,OrderDate=DateTime.Now,TotalAmount=500000,OriginalAmount=500000,PaymentMethod="Chưa xác định",Status=1,IsPristineDraft=false};
    order.tblOrder_detail.Add(new(){Quantity=1,PriceSale=500000,OriginalPrice=500000,Amount=500000});db.Add(order);await db.SaveChangesAsync();return order.IdOrder;
}
var b=WebApplication.CreateBuilder(new WebApplicationOptions{ApplicationName=typeof(PaymentLedgerController).Assembly.GetName().Name,EnvironmentName="LedgerUiFixture",ContentRootPath=Directory.GetCurrentDirectory()});
b.Logging.ClearProviders();b.Configuration.Sources.Clear();b.Configuration.AddInMemoryCollection(new Dictionary<string,string?>{["Security:SuperAdminUserIds:0"]="11"});
b.WebHost.UseUrls("http://127.0.0.1:0");b.Services.AddScoped<KDContext>(_=>new LedgerFixture(options));
b.Services.AddSingleton<IOptions<PaymentLedgerOptions>>(Microsoft.Extensions.Options.Options.Create(enabled));b.Services.AddSingleton<TimeProvider>(clock);
b.Services.AddHttpContextAccessor();b.Services.AddScoped<AccessControl>();b.Services.AddScoped<IMembershipService,MembershipService>();
b.Services.AddSingleton<IMomoPaymentService,NoNetworkMomo>();b.Services.AddScoped<MomoSettlementService>();b.Services.AddScoped<OrderPaymentService>();
b.Services.AddAuthentication("Fixture").AddScheme<AuthenticationSchemeOptions,UiAuth>("Fixture",_=>{});
b.Services.AddAuthorization();b.Services.AddScoped<IAuthorizationHandler,PermissionHandler>();
b.Services.AddControllersWithViews(o=>o.Filters.Add<AdminAccessFilter>()).AddApplicationPart(typeof(PaymentLedgerController).Assembly);
await using var app=b.Build();app.UseStaticFiles();app.UseRouting();app.UseAuthentication();app.UseAuthorization();
app.MapControllerRoute("areas","{area:exists}/{controller=Home}/{action=Index}/{id?}");await app.StartAsync();
var checks=0;void Check(bool yes,string label){if(!yes)throw new Exception("FAIL: "+label);checks++;Console.WriteLine("PASS: "+label);}
var address=app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
using var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){BaseAddress=new Uri(address)};
void User(int? id){client.DefaultRequestHeaders.Remove("X-Fixture-User");client.DefaultRequestHeaders.Remove("X-Fixture-Role");if(id.HasValue){client.DefaultRequestHeaders.Add("X-Fixture-User",id.ToString());client.DefaultRequestHeaders.Add("X-Fixture-Role",id==11?"Admin":id==owner?"Customer":"Staff");}}
string Field(string html,string name)=>WebUtility.HtmlDecode(Regex.Match(html,"name=\""+Regex.Escape(name)+"\"[^>]*value=\"([^\"]*)\"").Groups[1].Value);
string Text(string html)=>WebUtility.HtmlDecode(html);
async Task<string> Page(int id){var r=await client.GetAsync("/Admin/PaymentLedger?orderId="+id);var html=await r.Content.ReadAsStringAsync();if(r.StatusCode!=HttpStatusCode.OK)throw new Exception("Page "+r.StatusCode+": "+html);return html;}
async Task<HttpResponseMessage> Post(string action,Dictionary<string,string> values,bool json=true)
{
    using var request=new HttpRequestMessage(HttpMethod.Post,"/Admin/PaymentLedger/"+action){Content=new FormUrlEncodedContent(values)};
    if(json)request.Headers.Accept.ParseAdd("application/json");return await client.SendAsync(request);
}
Dictionary<string,string> Collect(int id,string html,int amount,int method=0,string evidence="")=>new(){["orderId"]=id.ToString(),["amount"]=amount.ToString(),["method"]=method.ToString(),["receivedVerified"]="true",["evidence"]=evidence,["requestKey"]=Field(html,"requestKey"),["__RequestVerificationToken"]=Field(html,"__RequestVerificationToken"),["ui"]="true"};
try
{
    var id=await Seed();Check((await client.GetAsync("/Admin/PaymentLedger?orderId="+id)).StatusCode==HttpStatusCode.Unauthorized,"anonymous page denied");
    User(owner);Check((await client.GetAsync("/Admin/PaymentLedger?orderId="+id)).StatusCode==HttpStatusCode.Forbidden,"Customer cannot access internal UI");
    User(other);Check((await client.GetAsync("/Admin/PaymentLedger?orderId="+id)).StatusCode==HttpStatusCode.Forbidden,"cross-branch page denied");
    User(staff);var html=await Page(id);
    Check(Text(html).Contains("Quản lý thanh toán")&&html.Contains("data-ledger-collect"),"Razor page and first collection form render");
    Check(html.Contains("max=\"500000\"")&&Field(html,"__RequestVerificationToken")!="","amount max and antiforgery rendered");
    Check(!html.Contains("<option value=\"2\">"),"no provider option in UI");
    var form=Collect(id,html,200000);var invalid=new Dictionary<string,string>(form);invalid.Remove("__RequestVerificationToken");
    Check((await Post("Confirm",invalid)).StatusCode==HttpStatusCode.BadRequest,"POST missing antiforgery denied");
    Check((await client.GetAsync("/Admin/PaymentLedger/Confirm?orderId="+id)).StatusCode==HttpStatusCode.MethodNotAllowed,"GET cannot collect");
    invalid=new(form){["amount"]="500001"};Check((await Post("Confirm",invalid)).StatusCode==HttpStatusCode.Conflict,"forged amount above available denied");
    invalid=new(form){["method"]="1",["receivedVerified"]="false",["evidence"]="customer claim"};Check((await Post("Confirm",invalid)).StatusCode==HttpStatusCode.Conflict,"bank claim without staff verification denied");
    invalid=new(form){["method"]="1",["evidence"]=""};Check((await Post("Confirm",invalid)).StatusCode==HttpStatusCode.Conflict,"bank missing evidence denied");
    Check((await Post("Confirm",form)).StatusCode==HttpStatusCode.OK,"UI cash POST uses Phase 1 service");
    Check((await Post("Confirm",form)).StatusCode==HttpStatusCode.OK,"same UI request replay idempotent");
    html=await Page(id);Check(html.Contains("max=\"300000\"")&&Text(html).Contains("UI staff"),"partial amount and safe actor display refreshed");
    await using(var db=new LedgerFixture(options))Check(await db.OrderPayments.CountAsync(p=>p.IdOrder==id)==1&&!(await db.tblOrder.FindAsync(id))!.PaymentTime.HasValue,"fresh context: one partial receipt, not Paid");
    Check((await Post("Confirm",Collect(id,html,300000,1,"UI bank "+suffix))).StatusCode==HttpStatusCode.OK,"UI verified BankTransfer completes split payment");
    html=await Page(id);Check(!html.Contains("data-ledger-collect")&&Text(html).Contains("Đã thanh toán"),"full payment UI no longer offers collection");
    Check(html.Contains("Điều chỉnh phân loại")&&html.Contains("name=\"revision\""),"eligible adjustment form rendered");
    var paymentId=Guid.Parse(Field(html,"paymentId"));
    string targetMethod;await using(var db=new LedgerFixture(options))targetMethod=(await db.OrderPayments.FindAsync(paymentId))!.PaymentMethod==LedgerMethod.Cash?"1":"0";
    var adjust=new Dictionary<string,string>{["orderId"]=id.ToString(),["paymentId"]=paymentId.ToString(),["method"]=targetMethod,["revision"]=Field(html,"revision"),["requestKey"]=Field(html,"requestKey"),["reason"]="<script>fixture reason</script>",["evidence"]="checked UI bank",["ui"]="true",["__RequestVerificationToken"]=Field(html,"__RequestVerificationToken")};
    invalid=new(adjust){["reason"]=" "};Check((await Post("Adjust",invalid)).StatusCode==HttpStatusCode.BadRequest,"blank adjustment reason rejected by MVC validation");
    invalid=new(adjust);invalid.Remove("__RequestVerificationToken");Check((await Post("Adjust",invalid)).StatusCode==HttpStatusCode.BadRequest,"adjustment requires antiforgery");
    Check((await Post("Adjust",adjust)).StatusCode==HttpStatusCode.OK,"UI adjustment appends through service");
    html=await Page(id);Check(html.Contains("&lt;script&gt;")&&!html.Contains("<script>fixture reason</script>"),"audit reason HTML encoded");
    await using(var db=new LedgerFixture(options))Check(await db.OrderPayments.CountAsync(p=>p.IdOrder==id)==2&&await db.OrderPaymentAdjustments.CountAsync(a=>a.IdOrder==id)==1&&await db.tblPointHistory.CountAsync(h=>h.ReferenceId==id&&h.ChangeType=="Earn")==1,"fresh context: split + audit, settlement points once");
    DateTime first;
    await using(var db=new LedgerFixture(options))
    {
        first=(await db.OrderPayments.FindAsync(paymentId))!.ConfirmedAtUtc!.Value;
        var booking=await db.tblBooking.SingleAsync(x=>x.IdBooking==db.tblOrder.Where(o=>o.IdOrder==id).Select(o=>o.IdBooking).First());booking.isActive=false;booking.IdStatus=4;booking.ServiceEndedAtUtc=clock.Now.UtcDateTime;await db.SaveChangesAsync();
    }
    clock.Now=new DateTimeOffset(first,TimeSpan.Zero).AddMinutes(60);html=await Page(id);Check(html.Contains("Điều chỉnh phân loại"),"Finished Booking and inclusive 60 minute UI remain eligible");
    clock.Now=clock.Now.AddTicks(1);html=await Page(id);Check(!html.Contains("name=\"revision\""),"expired adjustment form hidden by server");
    clock.Now=DateTimeOffset.UtcNow;
    var pending=await Seed();
    await using(var db=new LedgerFixture(options)){db.Add(new OrderPayment{IdOrder=pending,RequestIdempotencyKey=Guid.NewGuid(),Status=LedgerStatus.NeedsReview,Amount=200000,GoodsSnapshot=500000,PayableSnapshot=500000,ActorId=11,CreatedAtUtc=clock.Now.UtcDateTime});await db.SaveChangesAsync();}
    html=await Page(pending);Check(Text(html).Contains("Cần xem xét")&&!html.Contains("data-ledger-collect")&&!html.Contains("name=\"revision\""),"NeedsReview is not Paid and has no mutation forms");
    foreach(var (state,label) in new[]{(LedgerStatus.Pending,"Đang chờ"),(LedgerStatus.Failed,"Thất bại"),(LedgerStatus.Cancelled,"Đã hủy"),(LedgerStatus.ReceivedUnallocated,"Đã nhận, chưa phân bổ")})
    {
        var stateOrder=await Seed();
        await using(var db=new LedgerFixture(options)){db.Add(new OrderPayment{IdOrder=stateOrder,RequestIdempotencyKey=Guid.NewGuid(),Status=state,Amount=200000,GoodsSnapshot=500000,PayableSnapshot=500000,ActorId=11,CreatedAtUtc=clock.Now.UtcDateTime});await db.SaveChangesAsync();}
        var stateHtml=await Page(stateOrder);Check(Text(stateHtml).Contains(label)&&!stateHtml.Contains("text-bg-success"),"receipt state label does not claim success: "+state);
    }
    var noJs=await Seed();html=await Page(noJs);var redirect=await Post("Confirm",Collect(noJs,html,500000),json:false);
    Check(redirect.StatusCode==HttpStatusCode.Redirect&&redirect.Headers.Location?.OriginalString.Contains("PaymentLedger")==true,"native form uses post/redirect/get");
    html=await Page(noJs);Check(Text(html).Contains("Đã ghi nhận thao tác"),"successful native form notice rendered");
    using(var jsonRequest=new HttpRequestMessage(HttpMethod.Get,"/Admin/PaymentLedger?orderId="+id))
    {jsonRequest.Headers.Accept.ParseAdd("application/json");var json=await client.SendAsync(jsonRequest);Check(json.IsSuccessStatusCode&&json.Content.Headers.ContentType?.MediaType=="application/json","explicit JSON reader contract preserved");}
    User(other);Check((await client.GetAsync("/Admin/PaymentLedger?orderId="+pending)).StatusCode==HttpStatusCode.Forbidden,"changing OrderId cannot cross scope");
    User(staff);html=await Page(pending);
    await using(var db=new LedgerFixture(options)){var assignment=await db.tblUserBranch.SingleAsync(x=>x.IdUser==staff);assignment.IsActive=false;await db.SaveChangesAsync();}
    Check((await client.GetAsync("/Admin/PaymentLedger?orderId="+pending)).StatusCode==HttpStatusCode.Forbidden,"old fixture principal denied after revocation");
    User(11);enabled.Enabled=false;Check((await client.GetAsync("/Admin/PaymentLedger?orderId="+id)).StatusCode==HttpStatusCode.NotFound,"feature disabled page stays inaccessible");enabled.Enabled=true;
    var js=await client.GetStringAsync("/admin/assets/js/payment-ledger.js");Check(js.Contains("window.confirm")&&!js.Contains("setInterval")&&js.Contains("lock(true)"),"confirmation and submit lock served; no client deadline policy");
    var css=await client.GetStringAsync("/admin/assets/css/payment-ledger.css");Check(css.Contains("479.98px")&&css.Contains("991.98px"),"scoped mobile/tablet styles served");
    Console.WriteLine($"PASS: {checks} focused UI/HTTP checks; existing LocalDB fixture only; no DDL, production, worker, SMTP or provider network. New scenario Order #{id}, review Order #{pending} retained.");
}
finally{await app.StopAsync();}

sealed class UiAuth(IOptionsMonitor<AuthenticationSchemeOptions> o,ILoggerFactory l,UrlEncoder e):AuthenticationHandler<AuthenticationSchemeOptions>(o,l,e)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var id=Request.Headers["X-Fixture-User"].ToString();if(!int.TryParse(id,out _))return Task.FromResult(AuthenticateResult.NoResult());
        var role=Request.Headers["X-Fixture-Role"].ToString();return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,id),new(ClaimTypes.Role,role)],Scheme.Name)),Scheme.Name)));
    }
}
