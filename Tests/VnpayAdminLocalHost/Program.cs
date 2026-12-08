using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

// Outbound-only localhost host. Never loads main Program/appsettings or opens public ingress.
if(!args.SequenceEqual(new[]{"--serve"}))throw new Exception("Only --serve is supported; no schema/setup/seed mode");
const string database="KD_VnpaySandbox_P32_Test_45d6f72f971446c6a2f52f34e9d59308";
const string server=@"(localdb)\MSSQLLocalDB";
const int adminId=90020;const string scheme="P32LocalAdmin";
var root=Directory.GetCurrentDirectory();if(!File.Exists(Path.Combine(root,"KD_Restaurant.csproj")))throw new Exception("Run from repository root");
string Env(string key)=>Environment.GetEnvironmentVariable(key,EnvironmentVariableTarget.Process)??"";
_ = SandboxConsent();
bool SandboxConsent()
{if(Env("SandboxP32__AllowPreviouslyExposedSandboxSecret")!="yes")throw new Exception("Explicit Sandbox consent required");Console.Error.WriteLine("SANDBOX ONLY, synthetic fixture. Never use exposed credentials for Production.");return true;}
var token=Env("SandboxP32__LoginToken");if(token.Length<24)throw new Exception("Fixture login token requires 24+ characters");
var settings=new VnpayOptions{Enabled=true,QueryDrEnabled=true,RefundEnabled=true,QueryDrServerIp=Env("Vnpay__QueryDrServerIp"),Sandbox=new(){PaymentUrl="https://sandbox.vnpaytest.vn/paymentv2/vpcpay.html",TmnCode=Env("Vnpay__Sandbox__TmnCode"),HashSecret=Env("Vnpay__Sandbox__HashSecret")}};
VnpayRefundClient.ValidateConfiguration(Options.Create(settings)); // No Return/IPN needed for outbound-only operations.
var target=new SqlConnectionStringBuilder{DataSource=server,InitialCatalog=database,IntegratedSecurity=true,TrustServerCertificate=true,MultipleActiveResultSets=false,Pooling=false};
await using(var connection=new SqlConnection(target.ConnectionString))
{
    await connection.OpenAsync();await using var cmd=connection.CreateCommand();cmd.CommandText="SELECT DB_NAME(),CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status'))";
    await using var r=await cmd.ExecuteReaderAsync();await r.ReadAsync();if(r.GetString(0)!=database||!r.GetString(1).StartsWith("LOCALDB#",StringComparison.OrdinalIgnoreCase)||r.GetString(2)!="ONLINE")throw new Exception("Wrong/offline fixture; stop");
}
var opts=new DbContextOptionsBuilder<KDContext>().UseSqlServer(target.ConnectionString).Options;
await using(var db=new KDContext(opts))
{
    await VnpayStore.RequireAsync(db);await VnpayRefundStore.RequireAsync(db);
    if(!await db.tblUser.AnyAsync(u=>u.IdUser==adminId&&u.UserName=="p32-refund-admin"&&u.IsActive&&u.Role!=null&&u.Role.RoleName=="Admin"))throw new Exception("Synthetic local admin not provisioned; no automatic account/permission changes");
}
var b=WebApplication.CreateEmptyBuilder(new WebApplicationOptions{ApplicationName=typeof(VnpayTransactionsController).Assembly.GetName().Name,EnvironmentName="VnpayLocalAdminFixture",ContentRootPath=root,WebRootPath=Path.Combine(root,"wwwroot")});
b.WebHost.UseKestrel().UseUrls("https://localhost:7193"); // Requires existing trusted development certificate.
b.Services.AddLogging(l=>l.ClearProviders());b.Services.AddDataProtection().SetApplicationName("KD.P32.LocalAdminOnly").UseEphemeralDataProtectionProvider();
b.Services.AddScoped<KDContext>(_=>new KDContext(opts));b.Services.AddSingleton(Options.Create(settings));b.Services.AddSingleton(Options.Create(new PaymentLedgerOptions{Enabled=true}));
b.Services.AddSingleton<TimeProvider>(TimeProvider.System);b.Services.AddHttpContextAccessor();b.Services.AddScoped<AccessControl>();b.Services.AddScoped<IMembershipService,MembershipService>();
b.Services.AddSingleton<IMomoPaymentService,DisabledMomo>();b.Services.AddScoped<MomoSettlementService>();b.Services.AddScoped<IVnpayGateway,VnpayProtocol>();b.Services.AddSingleton<VnpayQueryDrLimit>();b.Services.AddScoped<VnpayPaymentService>();b.Services.AddScoped<VnpayRefundService>();
b.Services.AddHttpClient<IVnpayQueryDrClient,VnpayQueryDrClient>().ConfigurePrimaryHttpMessageHandler(()=>new HttpClientHandler{AllowAutoRedirect=false});
b.Services.AddHttpClient<IVnpayRefundClient,VnpayRefundClient>().ConfigurePrimaryHttpMessageHandler(()=>new HttpClientHandler{AllowAutoRedirect=false});
b.Services.AddAuthentication(scheme).AddCookie(scheme,o=>{o.Cookie.Name="KD.P32.Local."+Guid.NewGuid().ToString("N");o.Cookie.SecurePolicy=CookieSecurePolicy.Always;o.Cookie.HttpOnly=true;o.Cookie.SameSite=SameSiteMode.Strict;o.ExpireTimeSpan=TimeSpan.FromHours(2);o.LoginPath="/fixture";});b.Services.AddAuthorization();
b.Services.AddControllersWithViews().AddApplicationPart(typeof(VnpayTransactionsController).Assembly).ConfigureApplicationPartManager(m=>m.FeatureProviders.Add(new AdminOnly()));
await using var app=b.Build();
app.Use(async(c,next)=>
{
    if(c.Connection.RemoteIpAddress is not {} ip||!IPAddress.IsLoopback(ip)||!c.Request.IsHttps||c.Request.Host.Host!="localhost"||c.Request.Host.Port!=7193){c.Response.StatusCode=403;return;}
    var p=c.Request.Path.Value??"";if(!(p=="/fixture"||p=="/fixture/login"||p.StartsWith("/Admin/VnpayTransactions",StringComparison.OrdinalIgnoreCase)||p.StartsWith("/admin/assets/",StringComparison.OrdinalIgnoreCase))){c.Response.StatusCode=404;return;}
    c.Response.Headers["Referrer-Policy"]="no-referrer";c.Response.Headers.CacheControl="no-store";await next();
});
app.UseStaticFiles();app.UseRouting();app.UseAuthentication();app.UseAuthorization();
app.MapGet("/fixture",(HttpContext c,IAntiforgery a)=>Results.Content("<meta charset='utf-8'><h1>P32 LocalDB — VNPAY Sandbox Admin</h1><form action='/fixture/login' method='post'><input type='hidden' name='__RequestVerificationToken' value='"+WebUtility.HtmlEncode(a.GetAndStoreTokens(c).RequestToken)+"'><label>Fixture token <input type='password' name='token'></label><button>Login synthetic Admin</button></form><a href='/Admin/VnpayTransactions'>Giao dịch VNPAY</a>","text/html"));
var attempts=0;
app.MapPost("/fixture/login",async(HttpContext c,IAntiforgery a,KDContext db)=>
{
    try{await a.ValidateRequestAsync(c);}catch(AntiforgeryValidationException){return Results.BadRequest();}
    if(Interlocked.Increment(ref attempts)>5)return Results.StatusCode(429);
    var form=await c.Request.ReadFormAsync();if(!CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(form["token"].ToString())),SHA256.HashData(Encoding.UTF8.GetBytes(token))))return Results.Unauthorized();
    if(!await db.tblUser.AnyAsync(u=>u.IdUser==adminId&&u.IsActive&&u.UserName=="p32-refund-admin"&&u.Role!=null&&u.Role.RoleName=="Admin"))return Results.Unauthorized();
    await c.SignInAsync(scheme,new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,adminId.ToString()),new(ClaimTypes.Name,"P32 synthetic Admin"),new(ClaimTypes.Role,"Admin")],scheme)));
    return Results.Redirect("/Admin/VnpayTransactions");
});
app.MapControllerRoute("admin","{area:exists}/{controller=VnpayTransactions}/{action=Index}/{id?}");
await app.RunAsync();

sealed class AdminOnly:IApplicationFeatureProvider<ControllerFeature>
{public void PopulateFeature(IEnumerable<ApplicationPart> p,ControllerFeature f){foreach(var c in f.Controllers.Where(c=>c.AsType()!=typeof(VnpayTransactionsController)).ToArray())f.Controllers.Remove(c);}}
sealed class DisabledMomo:IMomoPaymentService
{
    public string PartnerCode=>"disabled";public string? ConfigurationError()=>"No network";public bool ValidateCallback(KD_Restaurant.Services.Models.MomoCallbackModel c)=>false;
    public Task<KD_Restaurant.Services.Models.MomoQueryResult?> QueryPaymentAsync(string id,CancellationToken ct=default)=>throw new InvalidOperationException("MoMo disabled");
    public Task<KD_Restaurant.Services.Models.MomoPaymentResult> CreatePaymentAsync(KD_Restaurant.Services.Models.MomoPaymentRequest r,CancellationToken ct=default)=>throw new InvalidOperationException("MoMo disabled");
}
