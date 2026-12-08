using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using KD_Restaurant.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

// Pure policy test mode: exits before SQL, configuration, Kestrel or provider initialization.
if(args.SequenceEqual(new[]{"--secret-consent-checks"}))
{
    if(SandboxSecretConsent.Validate(true,false)!=null)throw new Exception("Rotated mode should not warn");
    if(SandboxSecretConsent.Validate(false,true) is not {} warning||!warning.Contains("NEVER use it for Production"))throw new Exception("Sandbox exception warning missing");
    foreach(var pair in new[]{(false,false),(true,true)})
    {
        var denied=false;try{SandboxSecretConsent.Validate(pair.Item1,pair.Item2);}catch(InvalidOperationException){denied=true;}
        if(!denied)throw new Exception("Missing/ambiguous consent must be rejected");
    }
    Console.WriteLine("PASS: 4 pure Sandbox secret-consent cases. No SQL, host, credentials or network.");return;
}
// Deliberately separate executable: no main Program, shared appsettings, Worker or Seeder.
const string server = @"(localdb)\MSSQLLocalDB";
const string database = "KD_VnpaySandbox_P32_Test_45d6f72f971446c6a2f52f34e9d59308";
const string local = "http://127.0.0.1:5192";
const string scheme = "P32FixtureCookie";
const string customerName = "p32-synthetic-customer";
var prepare = args.SequenceEqual(new[]{"--prepare"});
var probe = args.SequenceEqual(new[]{"--local-probe"});
var queryChecks=args.SequenceEqual(new[]{"--querydr-checks"})||args.SequenceEqual(new[]{"--querydr-http-checks"});
if (!prepare && !probe && !queryChecks && !args.SequenceEqual(new[]{"--serve"})) throw new Exception("Use --prepare / --local-probe / --querydr-checks / --serve only");
var root = Directory.GetCurrentDirectory();
if (!File.Exists(Path.Combine(root,"KD_Restaurant.csproj"))) throw new Exception("Run from repository root");
var target = new SqlConnectionStringBuilder { DataSource=server, InitialCatalog=database, IntegratedSecurity=true, TrustServerCertificate=true, Pooling=false, MultipleActiveResultSets=false };
void AssertTarget(string? value)
{
    var c = new SqlConnectionStringBuilder(value ?? "");
    if(c.DataSource!=server || c.InitialCatalog!=database || !c.IntegratedSecurity || c.AttachDBFilename.Length!=0 || c.MultipleActiveResultSets)
        throw new Exception("P32 target rejected; no fallback");
}
AssertTarget(target.ConnectionString);
async Task Identity(SqlConnection connection, bool master)
{
    await using var cmd=connection.CreateCommand();
    cmd.CommandText="SELECT DB_NAME(),CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status'))";
    await using var r=await cmd.ExecuteReaderAsync(); await r.ReadAsync();
    if(r.GetString(0)!=(master?"master":database) || !r.GetString(1).StartsWith("LOCALDB#",StringComparison.OrdinalIgnoreCase) || r.GetString(2)!="ONLINE")
        throw new Exception("SQL identity/offline mismatch; STOP");
}
var dbOptions = new DbContextOptionsBuilder<KDContext>().UseSqlServer(target.ConnectionString).Options;
if(prepare)
{
    await using(var master=new SqlConnection(new SqlConnectionStringBuilder(target.ConnectionString){InitialCatalog="master"}.ConnectionString))
    {
        await master.OpenAsync(); await Identity(master,true);
        await using var cmd=master.CreateCommand();cmd.CommandText="SELECT DB_ID(@db)";cmd.Parameters.AddWithValue("@db",database);
        if(await cmd.ExecuteScalarAsync() is not DBNull) throw new Exception("Fixture already exists; STOP without changes");
        cmd.Parameters.Clear();cmd.CommandText=$"CREATE DATABASE [{database}]";await cmd.ExecuteNonQueryAsync();
    }
    await using var connection=new SqlConnection(target.ConnectionString);await connection.OpenAsync();await Identity(connection,false);
    await using var db=new LedgerFixture(dbOptions);
    await using var tx=await db.Database.BeginTransactionAsync();
    // Only current model dependency closure; not migrations/EnsureCreated/application Seeder.
    var batches=Regex.Split(db.Database.GenerateCreateScript(),@"(?im)^\s*GO\s*$");
    string? Table(string sql){var m=Regex.Match(sql,@"CREATE TABLE (?:\[dbo\]\.)?\[([^]]+)\]");return m.Success?m.Groups[1].Value:null;}
    var tableSql=batches.Select(b=>(Name:Table(b),Sql:b)).Where(t=>t.Name!=null).ToDictionary(t=>t.Name!,t=>t.Sql);
    var wanted=new HashSet<string>{"tblUserBranch","tblRolePermission","tblOrderPaymentAdjustment","tblVnpayIpnEvent","tblMomoPayment","tblPaymentMethodAdjustment","tblOrderPromotion","tblPromotionBranch","tblPromotionUsage","tblPointHistory","BookingCancellation","tblOrder_cancelled","tblOrder_detail","tblMembershipCard"};
    bool changed;do{changed=false;foreach(var table in wanted.ToArray())foreach(Match m in Regex.Matches(tableSql[table],@"REFERENCES (?:\[dbo\]\.)?\[([^]]+)\]"))changed|=wanted.Add(m.Groups[1].Value);}while(changed);
    foreach(var batch in batches)
    {var t=Table(batch);var i=Regex.Match(batch,@"CREATE (?:UNIQUE )?INDEX .* ON (?:\[dbo\]\.)?\[([^]]+)\]");if(t!=null&&wanted.Contains(t)||i.Success&&wanted.Contains(i.Groups[1].Value))await db.Database.ExecuteSqlRawAsync(batch);}
    db.AddRange(new tblRole{IdRole=3,RoleName="Customer"},
        new tblUser{IdUser=20,IdRole=3,UserName=customerName,Password="FIXTURE-NOT-A-LOGIN-HASH",IsActive=true},
        new tblCustomer{IdCustomer=1,IdUser=20,FullName="P32 Synthetic Customer",Email="p32@example.invalid",IsActive=true},
        new tblBranch{IdBranch=1,BranchName="P32 Synthetic Branch",IsActive=true},
        new tblBooking_status{IdStatus=1,StatusName="Reserved",isActive=true},
        new tblMembershipCard{IdCustomer=1,CardNumber="P32-SYNTHETIC",Points=0,Status="Active"});
    await db.SaveChangesAsync();
    // Dedicated fake orders: unpromoted and promoted. Never reuse older phase fixtures.
    var orderIds=new List<int>();
    for(var n=0;n<2;n++)
    {
        var booking=new tblBooking{IdBranch=1,IdCustomer=1,IdStatus=1,isActive=true,BookingDate=DateTime.Today,TimeSlot="18:00",NumberGuests=2,Email="p32@example.invalid"};
        var order=new tblOrder{Booking=booking,IdCustomer=1,OrderDate=DateTime.Now,Status=1,TotalAmount=100000,OriginalAmount=100000,IsPristineDraft=false};
        order.tblOrder_detail.Add(new(){Quantity=1,PriceSale=100000,OriginalPrice=100000,Amount=100000});db.Add(order);await db.SaveChangesAsync();orderIds.Add(order.IdOrder);
        if(n==1)
        {
            db.Add(new tblPromotion{Code="P32TEST",Name="Synthetic P32 discount",DiscountType=PromotionDiscountType.FixedAmount,FixedAmount=10000,ApplyToAllBranches=true,StartAtUtc=DateTime.UtcNow.AddDays(-1),EndAtUtc=DateTime.UtcNow.AddDays(30),CreatedAtUtc=DateTime.UtcNow,MaxTotalUses=10,MaxUsesPerCustomer=2});
            await db.SaveChangesAsync();
        }
    }
    await tx.CommitAsync();
    await tx.DisposeAsync();
    var settlement=new MomoSettlementService(db,new NoNetworkMomo(),new MembershipService(db));
    await new OrderPromotionService(db,settlement).ApplyAsync(orderIds[1],"P32TEST");
    Console.WriteLine(JsonSerializer.Serialize(new{Prepared=true,Server=server,Database=database,Orders=orderIds,Customer=customerName,SchemaTables=wanted.Count,NoProviderNetwork=true}));
    return;
}
// Verify only this exact fixture exists, is ONLINE and contains task-owned markers.
await using(var connection=new SqlConnection(target.ConnectionString)){await connection.OpenAsync();await Identity(connection,false);}
int[] fixtureOrders;
await using(var db=new LedgerFixture(dbOptions))
{
    if(!await db.tblUser.AnyAsync(u=>u.IdUser==20&&u.UserName==customerName&&u.IsActive))throw new Exception("Fixture marker missing");
    fixtureOrders=await db.tblOrder.Where(o=>o.IdCustomer==1&&(o.IdOrder==1||o.IdOrder==2)).OrderBy(o=>o.IdOrder).Select(o=>o.IdOrder).ToArrayAsync();
    if(fixtureOrders.Length!=2||!await VnpayStore.AvailableAsync(db))throw new Exception("Incomplete fixture; STOP");
}
if(queryChecks)
{if(args[0]=="--querydr-http-checks")await QueryDrChecks.RunHttpOnlyAsync(dbOptions);else await QueryDrChecks.RunAsync(dbOptions);return;}
string Env(string key)=>Environment.GetEnvironmentVariable(key,EnvironmentVariableTarget.Process)??"";
var publicUrl=probe?"https://p32-probe.example":Env("SandboxP32__PublicUrl");
if(!Uri.TryCreate(publicUrl,UriKind.Absolute,out var publicUri)||publicUri.Scheme!="https"||publicUri.Port!=443||publicUri.IsLoopback||
    publicUri.HostNameType!=UriHostNameType.Dns||!publicUri.Host.TrimEnd('.').Contains(".")||
    Regex.IsMatch(publicUri.Host.TrimEnd('.'),@"\.(localhost|local|localdomain|internal|lan|home|arpa)$",RegexOptions.IgnoreCase)||
    !Regex.IsMatch(publicUrl,@"\Ahttps://[^/?#\\\s]+/?\z",RegexOptions.IgnoreCase)||
    publicUri.AbsolutePath!="/"||publicUri.Query!=""||publicUri.Fragment!=""||publicUri.UserInfo!="")
    throw new Exception("Public DNS HTTPS origin on port 443 required; no path, query or fragment");
publicUrl=publicUrl.TrimEnd('/');
var loginToken=probe?"SYNTHETIC-NO-NETWORK-PROBE-ONLY":Env("SandboxP32__LoginToken");
if(loginToken.Length<24)throw new Exception("Set a unique fixture login token (24+ characters)");
if(!probe)
{
    var warning=SandboxSecretConsent.Validate(Env("SandboxP32__RotatedSecretConfirmed")=="yes",Env("SandboxP32__AllowPreviouslyExposedSandboxSecret")=="yes");
    if(warning!=null)Console.Error.WriteLine(warning);
}
var vnpay=new VnpayOptions{Enabled=true,Environment="Sandbox",Sandbox=new(){PaymentUrl="https://sandbox.vnpaytest.vn/paymentv2/vpcpay.html",TmnCode=probe?"FIXTURE1":Env("Vnpay__Sandbox__TmnCode"),HashSecret=probe?"SYNTHETIC-PROBE-ONLY":Env("Vnpay__Sandbox__HashSecret"),ReturnUrl=publicUrl+"/Vnpay/Return",IpnUrl=publicUrl+"/Vnpay/Ipn"}};
vnpay.QueryDrEnabled=!probe;
vnpay.QueryDrServerIp=probe?"127.0.0.1":Env("Vnpay__QueryDrServerIp");
if(!probe&&(!IPAddress.TryParse(vnpay.QueryDrServerIp,out var queryIp)||queryIp.Equals(IPAddress.Any)||queryIp.Equals(IPAddress.IPv6Any)))
    throw new Exception("Set Vnpay__QueryDrServerIp to the merchant server IP required by VNPAY, not the browser IP.");
_ = new VnpayProtocol(Options.Create(vnpay)).Configuration();
var builder=WebApplication.CreateEmptyBuilder(new WebApplicationOptions{ApplicationName=typeof(VnpayController).Assembly.GetName().Name,EnvironmentName="VnpaySandboxP32",ContentRootPath=root,WebRootPath=Path.Combine(root,"wwwroot")});
builder.WebHost.UseKestrel().UseUrls(probe?"http://127.0.0.1:0":local);
// No configuration providers from application settings or Production environment.
builder.Configuration.AddInMemoryCollection(new Dictionary<string,string?>{["ConnectionStrings:DefaultConnection"]=target.ConnectionString});
builder.Services.AddLogging(l=>l.ClearProviders()); // Never log raw callback queries/signatures.
builder.Services.AddDataProtection().SetApplicationName("KD.P32.SandboxOnly").UseEphemeralDataProtectionProvider();
builder.Services.AddScoped<KDContext>(_=>{AssertTarget(target.ConnectionString);return new LedgerFixture(dbOptions);});
builder.Services.AddSingleton(Options.Create(vnpay));builder.Services.AddSingleton(Options.Create(new PaymentLedgerOptions{Enabled=true}));
builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);builder.Services.AddHttpContextAccessor();builder.Services.AddScoped<AccessControl>();
builder.Services.AddScoped<IMembershipService,MembershipService>();builder.Services.AddSingleton<IMomoPaymentService,NoNetworkMomo>();
builder.Services.AddScoped<MomoSettlementService>();builder.Services.AddScoped<IVnpayGateway,VnpayProtocol>();builder.Services.AddScoped<VnpayPaymentService>();
builder.Services.AddSingleton<VnpayQueryDrLimit>();
builder.Services.AddHttpClient<IVnpayQueryDrClient,VnpayQueryDrClient>().ConfigurePrimaryHttpMessageHandler(()=>new HttpClientHandler{AllowAutoRedirect=false});
builder.Services.AddAuthentication(scheme).AddCookie(scheme,o=>{o.Cookie.Name="KD.P32."+Guid.NewGuid().ToString("N");o.Cookie.HttpOnly=true;o.Cookie.SecurePolicy=CookieSecurePolicy.Always;o.Cookie.SameSite=SameSiteMode.Lax;o.LoginPath="/fixture";o.ExpireTimeSpan=TimeSpan.FromHours(2);o.Events.OnRedirectToLogin=c=>{c.Response.StatusCode=401;return Task.CompletedTask;};});
builder.Services.AddAuthorization();
builder.Services.AddControllersWithViews().AddApplicationPart(typeof(VnpayController).Assembly).AddApplicationPart(typeof(HostViewsMarker).Assembly)
    .ConfigureApplicationPartManager(m=>m.FeatureProviders.Add(new VnpayOnlyFeatureProvider()));
builder.Services.Configure<RazorViewEngineOptions>(o=>o.ViewLocationFormats.Insert(0,"/SandboxViews/{0}.cshtml"));
builder.Services.Configure<ForwardedHeadersOptions>(o=>{o.ForwardedHeaders=ForwardedHeaders.XForwardedProto|ForwardedHeaders.XForwardedFor;o.ForwardLimit=1;o.KnownProxies.Clear();o.KnownNetworks.Clear();o.KnownProxies.Add(IPAddress.Loopback);});
await using var app=builder.Build();
// Check original peer before forwarding. Only loopback ngrok agent/local probes may connect.
app.Use(async(c,next)=>{if(c.Connection.RemoteIpAddress is not {} ip||!IPAddress.IsLoopback(ip)){c.Response.StatusCode=403;return;}await next();});
app.UseForwardedHeaders();
app.Use(async(c,next)=>
{
    var host=c.Request.Host.Host;
    if(host!=publicUri.Host && !(probe&&host=="127.0.0.1")){c.Response.StatusCode=400;return;}
    if(!probe&&!c.Request.IsHttps){c.Response.StatusCode=400;return;}
    c.Response.Headers.CacheControl="no-store";c.Response.Headers["Referrer-Policy"]="no-referrer";
    var p=c.Request.Path.Value??"";
    if(!(p=="/fixture"||p=="/fixture/login"||p=="/fixture/evidence"||p=="/Vnpay"||p=="/Vnpay/Start"||p=="/Vnpay/Return"||p=="/Vnpay/Ipn"||p=="/Vnpay/Query"||p.StartsWith("/admin/assets/",StringComparison.Ordinal)||p=="/assets/js/vnpay-payment.js"||p=="/assets/js/vnpay-query.js")){c.Response.StatusCode=404;return;}
    await next();
});
app.UseStaticFiles();app.UseRouting();app.UseAuthentication();app.UseAuthorization();
string E(string s)=>WebUtility.HtmlEncode(s);
app.MapGet("/fixture",(HttpContext c,IAntiforgery anti)=>Results.Content("<!doctype html><meta charset='utf-8'><h1>P3.2 Sandbox fixture</h1><p>"+E(database)+"</p>"+
    (c.User.Identity?.IsAuthenticated==true?string.Join("",fixtureOrders.Select(id=>$"<p><a href='/Vnpay?orderId={id}'>Order #{id}</a></p>"))+"<a href='/fixture/evidence'>Read-only evidence</a>":
    "<form method='post' action='/fixture/login'><input type='hidden' name='__RequestVerificationToken' value='"+E(anti.GetAndStoreTokens(c).RequestToken!)+"'><label>Fixture login token <input type='password' name='token' required></label><button>Login fake Customer</button></form>"),"text/html; charset=utf-8"));
var loginAttempts=new System.Collections.Concurrent.ConcurrentDictionary<string,(int Count,DateTime Until)>();
app.MapPost("/fixture/login",async(HttpContext c,IAntiforgery anti)=>
{
    try{await anti.ValidateRequestAsync(c);}catch(AntiforgeryValidationException){return Results.BadRequest();}
    var key=c.Connection.RemoteIpAddress?.ToString()??"unknown";var attempt=loginAttempts.AddOrUpdate(key,_ => (1,DateTime.UtcNow.AddMinutes(10)),(_,old)=>old.Until<DateTime.UtcNow?(1,DateTime.UtcNow.AddMinutes(10)):(old.Count+1,old.Until));
    if(attempt.Count>5)return Results.StatusCode(429);
    var form=await c.Request.ReadFormAsync();
    if(!CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(form["token"].ToString())),SHA256.HashData(Encoding.UTF8.GetBytes(loginToken))))return Results.StatusCode(401);
    await c.SignInAsync(scheme,new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,"20"),new(ClaimTypes.Name,customerName),new(ClaimTypes.Role,"Customer")],scheme)));
    return Results.Redirect("/fixture");
});
app.MapGet("/fixture/evidence",async(KDContext db)=>
{
    var loaded=await db.tblOrder.AsNoTracking().Include(o=>o.Promotion).Where(o=>fixtureOrders.Contains(o.IdOrder)).ToListAsync();
    var orders=loaded.Select(o=>new{o.IdOrder,o.TotalAmount,o.PromotionDiscountAmount,o.PayableAmount,o.RedeemAmount,o.TotalCost,o.PaymentTime,o.PointsEarned,o.Status}).ToList();
    var receipts=await db.OrderPayments.AsNoTracking().Select(p=>new{p.Id,p.IdOrder,p.Amount,p.Status,p.PaymentMethod}).ToListAsync();
    var attempts=await db.VnpayPayments.AsNoTracking().Select(v=>new{v.Id,v.IdOrder,v.TxnRef,v.State,v.ReviewReason}).ToListAsync();
    var audit=await db.VnpayIpnEvents.AsNoTracking().Select(e=>new{e.Id,e.VnpayPaymentId,e.Outcome}).ToListAsync();
    var usage=await db.tblPromotionUsage.AsNoTracking().Select(u=>new{u.IdOrder,u.IdPromotion,u.State}).ToListAsync();
    var points=await db.tblPointHistory.AsNoTracking().Select(h=>new{h.ReferenceId,h.Points,h.ChangeType}).ToListAsync();
    var revenue=await new RestaurantStatisticsService(db).Paid(db.tblBranch).Where(o=>fixtureOrders.Contains(o.Id)).Select(o=>new{o.Id,o.Revenue}).ToListAsync();
    return Results.Json(new{Database=database,Orders=orders,Receipts=receipts,Attempts=attempts,Audit=audit,Usage=usage,Points=points,Revenue=revenue});
}).RequireAuthorization();
app.MapControllerRoute("vnpay","Vnpay/{action=Index}",new{controller="Vnpay"});
await app.StartAsync();
Console.WriteLine("P32 HOST ONLY: "+(probe?"local probe":local)+" | "+database+" | No Worker/SMTP/MoMo/Seeder. Stop this host with Ctrl+C.");
if(probe)
{
    try
    {
        var actual=app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        using var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){BaseAddress=new Uri(actual)};
        var returned=await client.GetAsync("/Vnpay/Return");if(returned.StatusCode!=HttpStatusCode.OK)throw new Exception("Return Razor probe failed: "+(int)returned.StatusCode);
        var ipn=await client.GetStringAsync("/Vnpay/Ipn");if(!ipn.Contains("97"))throw new Exception("Unsigned IPN not rejected");
        if((await client.GetAsync("/Admin/PaymentLedger")).StatusCode!=HttpStatusCode.NotFound)throw new Exception("Non-Vnpay surface exposed");
        var blocked=new HttpRequestMessage(HttpMethod.Get,"/Vnpay/Return");blocked.Headers.Host="attacker.invalid";
        if((await client.SendAsync(blocked)).StatusCode!=HttpStatusCode.BadRequest)throw new Exception("Host validation failed");
        // Exercise actual trusted-loopback proxy, CSRF/cookie login and original payment Razor.
        using var proxied=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){BaseAddress=new Uri(actual)};
        proxied.DefaultRequestHeaders.Host=publicUri.Host;proxied.DefaultRequestHeaders.Add("X-Forwarded-Proto","https");proxied.DefaultRequestHeaders.Add("X-Forwarded-For","203.0.113.10");
        var login=await proxied.GetAsync("/fixture");var html=await login.Content.ReadAsStringAsync();
        var csrf=WebUtility.HtmlDecode(Regex.Match(html,"name='__RequestVerificationToken' value='([^']+)'").Groups[1].Value);
        var cookie=string.Join("; ",login.Headers.GetValues("Set-Cookie").Select(v=>v.Split(';')[0]));
        proxied.DefaultRequestHeaders.Add("Cookie",cookie);
        var signedIn=await proxied.PostAsync("/fixture/login",new FormUrlEncodedContent(new Dictionary<string,string>{{"__RequestVerificationToken",csrf},{"token",loginToken}}));
        if(signedIn.StatusCode!=HttpStatusCode.Redirect)throw new Exception("Proxy/CSRF fixture login failed");
        cookie+="; "+string.Join("; ",signedIn.Headers.GetValues("Set-Cookie").Select(v=>v.Split(';')[0]));
        proxied.DefaultRequestHeaders.Remove("Cookie");proxied.DefaultRequestHeaders.Add("Cookie",cookie);
        foreach(var id in fixtureOrders)
        {
            var page=await proxied.GetAsync("/Vnpay?orderId="+id);var body=await page.Content.ReadAsStringAsync();
            if(page.StatusCode!=HttpStatusCode.OK||!body.Contains("id=\"vnpay-start\""))throw new Exception("Original payment Razor/readiness failed");
        }
        var evidence=await proxied.GetAsync("/fixture/evidence");if(evidence.StatusCode!=HttpStatusCode.OK)throw new Exception("Read-only evidence unavailable");
        using(var e=JsonDocument.Parse(await evidence.Content.ReadAsStringAsync()))
        {
            var amounts=e.RootElement.GetProperty("orders").EnumerateArray().Select(o=>o.GetProperty("payableAmount").GetInt32()).ToArray();
            if(!amounts.Order().SequenceEqual(new[]{90000,100000})||e.RootElement.GetProperty("revenue").GetArrayLength()!=0)throw new Exception("Synthetic financial baseline incorrect");
        }
        await using var db=new LedgerFixture(dbOptions);
        if(await db.OrderPayments.AnyAsync()||await db.VnpayIpnEvents.AnyAsync()||await db.tblPointHistory.AnyAsync())throw new Exception("Read-only probe changed payment state");
        Console.WriteLine("PASS: Return Razor 200, unsigned IPN 97, unrelated route 404, wrong Host 400, trusted proxy HTTPS + CSRF/cookie login, original payment Razor for both orders, evidence 200, zero receipts/audits/points. Loopback only; no public network.");
    }
    finally{await app.StopAsync();}
    return;
}
await app.WaitForShutdownAsync();

public sealed class HostViewsMarker { }
sealed class VnpayOnlyFeatureProvider: IApplicationFeatureProvider<Microsoft.AspNetCore.Mvc.Controllers.ControllerFeature>
{
    public void PopulateFeature(IEnumerable<ApplicationPart> parts,Microsoft.AspNetCore.Mvc.Controllers.ControllerFeature feature)
    {foreach(var c in feature.Controllers.Where(c=>c.AsType()!=typeof(VnpayController)).ToArray())feature.Controllers.Remove(c);}
}
