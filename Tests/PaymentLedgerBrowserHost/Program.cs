using System.Net;
using System.Security.Claims;
using System.Text.Json;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Hosting;

const string database="KD_LedgerPhase1_Test_f6804b8b13ab47b996671509a19a7b26";
const string server=@"(localdb)\MSSQLLocalDB";
const string url="http://127.0.0.1:5187";
const string scheme="LedgerAcceptanceCookie";
const string password="Ledger-Demo-2026!"; // Synthetic fixture password, never a real credential.
var root=Directory.GetCurrentDirectory();
if(!File.Exists(Path.Combine(root,"KD_Restaurant.csproj")))throw new Exception("Run from the project root");
if(args.Any(a=>a!="--preflight"))throw new Exception("No connection/environment override accepted");
var cs=new SqlConnectionStringBuilder{DataSource=server,InitialCatalog=database,IntegratedSecurity=true,TrustServerCertificate=true,Pooling=false};
void AssertConnection(string? value)
{
    var actual=new SqlConnectionStringBuilder(value??"");
    if(actual.DataSource!=server||actual.InitialCatalog!=database||!actual.IntegratedSecurity||actual.AttachDBFilename.Length!=0)
        throw new Exception("Acceptance connection rejected; no fallback");
}
AssertConnection(cs.ConnectionString);
var dbOptions=new DbContextOptionsBuilder<KDContext>().UseSqlServer(cs.ConnectionString,o=>o.CommandTimeout(15)).Options;
object identity;
await using(var connection=new SqlConnection(cs.ConnectionString))
{
    await connection.OpenAsync();await using var cmd=connection.CreateCommand();cmd.CommandTimeout=15;
    cmd.CommandText="SELECT DB_NAME(),CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')),CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status'))";
    await using var r=await cmd.ExecuteReaderAsync();await r.ReadAsync();
    if(r.GetString(0)!=database||!r.GetString(2).StartsWith("LOCALDB",StringComparison.OrdinalIgnoreCase)||r.GetString(3)!="ONLINE")throw new Exception("Wrong/offline fixture; stop");
    identity=new{Database=r.GetString(0),ServerName=r.GetString(1),Instance=r.GetString(2),State=r.GetString(3)};
}
await using(var db=new LedgerFixture(dbOptions))
{
    if(!await PaymentLedgerStore.AvailableAsync(db)||!await db.tblUser.AnyAsync(u=>u.IdUser==11&&u.UserName=="fixture-admin")||
        !await db.tblBranch.AnyAsync(b=>b.IdBranch==1&&b.IsActive)||!await db.tblBranch.AnyAsync(b=>b.IdBranch==2&&b.IsActive))
        throw new Exception("Required schema/fixture markers missing; stop without changes");
}
Console.WriteLine("READ-ONLY PREFLIGHT PASS: "+JsonSerializer.Serialize(identity));
if(args.Contains("--preflight"))
{
    var manifestPath=Path.Combine(root,"docs","runtime","PaymentLedgerBrowserAcceptance.json");
    if(File.Exists(manifestPath))
    {
        using var manifest=JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath));
        var ids=manifest.RootElement.GetProperty("Orders").EnumerateArray().Select(o=>o.GetProperty("Id").GetInt32()).ToArray();
        await using var db=new LedgerFixture(dbOptions);
        var initial=await db.tblOrder.AsNoTracking().Where(o=>ids.Contains(o.IdOrder)).Select(o=>new
        {
            o.IdOrder,o.IdBooking,BranchId=o.Booking.IdBranch,o.TotalAmount,o.RedeemAmount,o.PaymentTime,o.TotalCost,o.Status,
            LedgerRows=db.OrderPayments.Count(p=>p.IdOrder==o.IdOrder),AuditRows=db.OrderPaymentAdjustments.Count(p=>p.IdOrder==o.IdOrder),
            PointRows=db.tblPointHistory.Count(h=>h.ReferenceId==o.IdOrder),DetailRows=db.tblOrder_detail.Count(d=>d.IdOrder==o.IdOrder)
        }).ToListAsync();
        Console.WriteLine("READ-ONLY ORDER STATE: "+JsonSerializer.Serialize(initial));
    }
    return;
}

// Do not load any shared appsettings, Production environment configuration or main Program.
var builder=WebApplication.CreateEmptyBuilder(new WebApplicationOptions{ApplicationName=typeof(PaymentLedgerController).Assembly.GetName().Name,EnvironmentName="LedgerBrowserAcceptance",ContentRootPath=root,WebRootPath=Path.Combine(root,"wwwroot")});
builder.WebHost.UseKestrel().UseUrls(url);
builder.Configuration.AddInMemoryCollection(new Dictionary<string,string?>{["ConnectionStrings:DefaultConnection"]=cs.ConnectionString,["PaymentLedger:Enabled"]="true"});
builder.Services.AddLogging(l=>l.AddConsole().SetMinimumLevel(LogLevel.Warning));
builder.Services.AddDataProtection().SetApplicationName("KD.LedgerBrowserAcceptance").UseEphemeralDataProtectionProvider();
builder.Services.AddScoped<KDContext>(_=>{AssertConnection(cs.ConnectionString);return new LedgerFixture(dbOptions);});
builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
builder.Services.AddSingleton<IOptions<PaymentLedgerOptions>>(Options.Create(new PaymentLedgerOptions{Enabled=true}));
builder.Services.AddHttpContextAccessor();builder.Services.AddScoped<AccessControl>();
builder.Services.AddScoped<IMembershipService,MembershipService>();builder.Services.AddSingleton<IMomoPaymentService,NoNetworkMomo>();
builder.Services.AddScoped<MomoSettlementService>();builder.Services.AddScoped<OrderPaymentService>();
builder.Services.AddAuthentication(scheme).AddCookie(scheme,o=>
{
    o.Cookie.Name="KD.LedgerAcceptance."+Guid.NewGuid().ToString("N");o.Cookie.HttpOnly=true;o.Cookie.SameSite=SameSiteMode.Strict;
    o.LoginPath="/acceptance";o.ExpireTimeSpan=TimeSpan.FromHours(4);
    o.Events.OnRedirectToAccessDenied=c=>{c.Response.StatusCode=403;return c.Response.WriteAsync("403 - Khong du quyen hoac ngoai chi nhanh fixture.");};
    o.Events.OnRedirectToLogin=c=>{c.Response.Redirect("/acceptance");return Task.CompletedTask;};
});
builder.Services.AddAuthorization();builder.Services.AddControllersWithViews(o=>o.Filters.Add<AdminAccessFilter>()).AddApplicationPart(typeof(PaymentLedgerController).Assembly);
await using var app=builder.Build();
using(var scope=app.Services.CreateScope())AssertConnection(scope.ServiceProvider.GetRequiredService<KDContext>().Database.GetConnectionString());
// Bind before writing fixture data; if port is already occupied there must be no data setup.
// Routes/handlers capture this list; populated only after the exact-target preflight above.
var accounts=new List<AcceptanceAccount>();var orders=new List<AcceptanceOrder>();
var run=Guid.NewGuid().ToString("N")[..8];var hasher=new PasswordHasher<tblUser>();
string E(object? value)=>WebUtility.HtmlEncode(value?.ToString()??"");
string Shell(string body)=>"<!doctype html><html lang='vi'><meta charset='utf-8'><meta name='viewport' content='width=device-width, initial-scale=1'><title>Ledger fixture acceptance</title><link rel='stylesheet' href='/admin/assets/vendor/bootstrap/css/bootstrap.min.css'><main class='container py-4'><h1 class='h3'>Payment Ledger — môi trường nghiệm thu cô lập</h1><div class='alert alert-warning'>LOCALDB FIXTURE ONLY · Không phải Production · Không chuyển tiền hoặc gửi email thật</div>"+body+"</main></html>";
app.Use(async(context,next)=>
{
    if(context.Connection.RemoteIpAddress is not {} ip||!IPAddress.IsLoopback(ip)){context.Response.StatusCode=403;return;}
    // Only ledger endpoints, local static assets and acceptance helpers are reachable.
    var path=context.Request.Path.Value??"";
    if(!(path=="/"||path.StartsWith("/acceptance",StringComparison.OrdinalIgnoreCase)||path.Equals("/Admin/PaymentLedger",StringComparison.OrdinalIgnoreCase)||path.StartsWith("/Admin/PaymentLedger/",StringComparison.OrdinalIgnoreCase)||path.StartsWith("/admin/assets/",StringComparison.OrdinalIgnoreCase)))
    {context.Response.StatusCode=404;await context.Response.WriteAsync("Acceptance host: only Payment Ledger is available.");return;}
    if(path.StartsWith("/Admin/PaymentLedger",StringComparison.OrdinalIgnoreCase))
    {
        var supplied=context.Request.Query["orderId"].ToString();
        if(context.Request.Method=="POST"&&context.Request.HasFormContentType)supplied=(await context.Request.ReadFormAsync())["orderId"].ToString();
        if(!int.TryParse(supplied,out var id)||!orders.Any(o=>o.Id==id)){context.Response.StatusCode=404;return;}
    }
    await next();
});
app.UseStaticFiles();app.UseRouting();app.UseAuthentication();app.UseAuthorization();
app.MapGet("/",()=>Results.Redirect("/acceptance"));
app.MapGet("/acceptance",(HttpContext context,IAntiforgery anti)=>
{
    var token=E(anti.GetAndStoreTokens(context).RequestToken);
    var accountRows=string.Join("",accounts.Select(a=>$"<tr><td>{E(a.UserName)}</td><td>{E(a.Label)}</td><td>{E(a.Id)}</td></tr>"));
    var orderRows=string.Join("",orders.Select(o=>$"<tr><td><a href='/Admin/PaymentLedger?orderId={o.Id}'>Order #{o.Id}</a></td><td>Booking #{o.BookingId}</td><td>{E(o.Label)}</td><td>{o.Payable:N0} VND</td><td><a href='/acceptance/evidence/{o.Id}'>Bằng chứng chỉ đọc</a></td></tr>"));
    var form=$"<form action='/acceptance/login' method='post' class='card card-body my-3'><input type='hidden' name='__RequestVerificationToken' value='{token}'><label>Tài khoản fixture<input name='username' class='form-control' required autocomplete='username'></label><label>Mật khẩu fixture<input name='password' class='form-control' type='password' required autocomplete='current-password'></label><button class='btn btn-primary mt-3'>Đăng nhập fixture</button></form>";
    var logout=$"<form action='/acceptance/logout' method='post'><input type='hidden' name='__RequestVerificationToken' value='{token}'><button class='btn btn-outline-secondary'>Đăng xuất fixture</button></form>";
    if(context.User.FindFirstValue(ClaimTypes.NameIdentifier)==accounts.FirstOrDefault()?.Id.ToString())logout+=$"<form action='/acceptance/stop' method='post' class='mt-2'><input type='hidden' name='__RequestVerificationToken' value='{token}'><button class='btn btn-outline-danger'>Dừng riêng host nghiệm thu</button></form>";
    return Results.Content(Shell($"<p>Database: <code>{database}</code><br>Server cấu hình: <code>{E(server)}</code><br>Phiên: {run} · {E(context.User.Identity?.Name??"Chưa đăng nhập")}</p>"+
        (context.User.Identity?.IsAuthenticated==true?logout:form)+$"<h2 class='h5 mt-4'>Tài khoản giả (mật khẩu chung: <code>{E(password)}</code>)</h2><div class='table-responsive'><table class='table'><thead><tr><th>Tài khoản</th><th>Phạm vi/quyền</th><th>IdUser fixture</th></tr></thead><tbody>{accountRows}</tbody></table></div><h2 class='h5'>Order cho 5 kịch bản</h2><div class='table-responsive'><table class='table'><tbody>{orderRows}</tbody></table></div><p>Không thực hiện thanh toán trên các Order cũ khác. Chỉ thao tác trên các Order vừa chuẩn bị ở trên. Thời gian server UTC hiện tại: {DateTime.UtcNow:O}.</p>"),"text/html; charset=utf-8");
});
app.MapPost("/acceptance/login",async(HttpContext context,IAntiforgery anti,KDContext db)=>
{
    try{await anti.ValidateRequestAsync(context);}catch(AntiforgeryValidationException){return Results.BadRequest("Invalid CSRF");}
    var form=await context.Request.ReadFormAsync();var name=form["username"].ToString();var account=accounts.SingleOrDefault(a=>a.UserName==name);
    if(account==null)return Results.BadRequest("Sai tai khoan fixture");
    var user=await db.tblUser.Include(u=>u.Role).SingleAsync(u=>u.IdUser==account.Id);
    if(!user.IsActive||hasher.VerifyHashedPassword(user,user.Password,form["password"].ToString())==PasswordVerificationResult.Failed)return Results.BadRequest("Dang nhap fixture khong hop le");
    var principal=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,user.IdUser.ToString()),new(ClaimTypes.Name,user.UserName),new(ClaimTypes.Role,user.Role!.RoleName)],scheme));
    await context.SignInAsync(scheme,principal);return Results.Redirect("/acceptance");
});
app.MapPost("/acceptance/logout",async(HttpContext context,IAntiforgery anti)=>
{
    try{await anti.ValidateRequestAsync(context);}catch(AntiforgeryValidationException){return Results.BadRequest("Invalid CSRF");}
    await context.SignOutAsync(scheme);return Results.Redirect("/acceptance");
});
app.MapPost("/acceptance/stop",async(HttpContext context,IAntiforgery anti)=>
{
    if(context.User.FindFirstValue(ClaimTypes.NameIdentifier)!=accounts.FirstOrDefault()?.Id.ToString())return Results.StatusCode(403);
    try{await anti.ValidateRequestAsync(context);}catch(AntiforgeryValidationException){return Results.BadRequest("Invalid CSRF");}
    context.Response.OnCompleted(()=>{app.Lifetime.StopApplication();return Task.CompletedTask;});
    return Results.Text("Da yeu cau dung rieng host nghiem thu. Production khong bi tac dong.");
});
app.MapGet("/acceptance/evidence/{id:int}",async(int id,HttpContext context,KDContext db,OrderPaymentService service)=>
{
    if(!orders.Any(o=>o.Id==id))return Results.NotFound();
    try
    {
        var summary=await service.ReadAsync(context.User,id);
        var paidCount=await new RestaurantStatisticsService(db).Paid(db.tblBranch).CountAsync(o=>o.Id==id);
        var revenue=await new RestaurantStatisticsService(db).Paid(db.tblBranch).Where(o=>o.Id==id).SumAsync(o=>(decimal?)o.Revenue)??0;
        var earnCount=await db.tblPointHistory.CountAsync(p=>p.ReferenceId==id&&p.ChangeType=="Earn");
        var points=await db.tblPointHistory.Where(p=>p.ReferenceId==id&&p.ChangeType=="Earn").SumAsync(p=>(int?)p.Points)??0;
        return Results.Content(Shell($"<h2 class='h4'>Order #{id}: bằng chứng chỉ đọc</h2><p>Ledger rows: {summary?.Payments.Count??0}<br>Confirmed: {summary?.Confirmed??0:N0}<br>Held: {summary?.Held??0:N0}<br>Readiness: {E(summary?.Readiness.ToString()??"Chưa có ledger")}<br>Số dòng doanh thu Order: {paidCount}<br>Doanh thu: {revenue:N0} VND<br>Số bút toán Earn: {earnCount}<br>Tổng điểm Earn: {points}<br>Số audit điều chỉnh: {summary?.Adjustments.Count??0}</p><a href='/acceptance'>Quay lại fixture</a>"),"text/html; charset=utf-8");
    }
    catch(UnauthorizedAccessException){return Results.StatusCode(403);}
});
app.MapControllerRoute("areas","{area:exists}/{controller=Home}/{action=Index}/{id?}");
await app.StartAsync();
try
{
    // All writes below are new synthetic fixture rows, one transaction, no changes to old records.
    await using var db=new LedgerFixture(dbOptions);await using var transaction=await db.Database.BeginTransactionAsync();
    var roleBase=await db.tblRole.MaxAsync(r=>r.IdRole)+10;var userBase=await db.tblUser.MaxAsync(u=>u.IdUser)+10;
    for(var i=0;i<4;i++)db.Add(new tblRole{IdRole=roleBase+i,RoleName=i==0?"Manager":"Staff"});
    var grants=new[]{new[]{"booking.manage","booking.manage.settle","booking.manage.adjust"},new[]{"booking.manage","booking.manage.settle","booking.manage.adjust"},new[]{"booking.manage","booking.manage.settle"},new[]{"booking.manage"}};
    for(var i=0;i<grants.Length;i++)foreach(var key in grants[i])db.Add(new tblRolePermission{IdRole=roleBase+i,PermissionKey=key,IsAllowed=true});
    var specs=new[]{("manager",roleBase,1,"Manager · CS1 · thu/điều chỉnh"),("staff",roleBase+1,1,"Staff · CS1 · thu/điều chỉnh"),("noadjust",roleBase+2,1,"Staff · CS1 · thu, KHÔNG điều chỉnh"),("nopermission",roleBase+3,1,"Staff · KHÔNG có quyền settle/adjust"),("branch2",roleBase+1,2,"Staff · CHỈ CS2"),("customer",3,0,"Customer · KHÔNG có quyền ledger")};
    foreach(var (name,role,branch,label) in specs)
    {
        var user=new tblUser{IdUser=userBase+accounts.Count,IdRole=role,UserName=$"accept_{run}_{name}",FirstName="Acceptance",LastName=name,IsActive=true};
        user.Password=hasher.HashPassword(user,password);db.Add(user);accounts.Add(new(user.IdUser,user.UserName,label));
        if(branch>0)db.Add(new tblUserBranch{IdUser=user.IdUser,IdBranch=branch,IsActive=true,AssignedAtUtc=DateTime.UtcNow});
    }
    var customerId=Math.Max(await db.tblCustomer.MaxAsync(c=>c.IdCustomer)+10,userBase+100);
    db.Add(new tblCustomer{IdCustomer=customerId,IdUser=accounts.Last().Id,FullName="Acceptance synthetic customer "+run,Email="acceptance@example.invalid",IsActive=true});
    db.Add(new tblMembershipCard{IdCustomer=customerId,CardNumber="ACCEPT"+run,Status="Active",Points=0});
    foreach(var (branch,amount,label) in new[]{(1,500000,"CS1 · mới · Cash 200.000 + Bank 300.000"),(1,500000,"CS1 · mới · nhiều lần 100.000 + 150.000 + 250.000"),(2,500000,"CS2 · mới · kiểm tra truy cập chéo chi nhánh")})
    {
        var booking=new tblBooking{IdBranch=branch,IdCustomer=customerId,IdStatus=1,isActive=true,BookingDate=DateTime.Today,TimeSlot="18:00",Email="acceptance@example.invalid"};
        var order=new tblOrder{Booking=booking,IdCustomer=customerId,OrderDate=DateTime.Now,Status=1,TotalAmount=amount,OriginalAmount=amount,PaymentMethod="Chưa xác định",IsPristineDraft=false};
        order.tblOrder_detail.Add(new(){Quantity=1,PriceSale=amount,OriginalPrice=amount,Amount=amount});db.Add(order);
        await db.SaveChangesAsync();orders.Add(new(order.IdOrder,booking.IdBooking,amount,label));
    }
    await transaction.CommitAsync();
    // Reuse a genuinely old fixture receipt for the expiry display, without changing it.
    var expiredCandidates=await db.OrderPayments.AsNoTracking().Where(p=>p.Status==LedgerStatus.Confirmed&&p.ConfirmedAtUtc<DateTime.UtcNow.AddMinutes(-60)&&!p.IsDisputed&&p.RefundedAtUtc==null&&p.ReconciledAtUtc==null&&p.ClosedAtUtc==null)
        .Select(p=>p.IdOrder).Distinct().Take(12).ToListAsync();
    using(var scope=app.Services.CreateScope())
    {
        var service=scope.ServiceProvider.GetRequiredService<OrderPaymentService>();
        var principal=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,accounts[0].Id.ToString()),new(ClaimTypes.Role,"Manager")],scheme));
        foreach(var id in expiredCandidates)
        {
            try
            {
                var summary=await service.ReadAsync(principal,id);
                if(summary?.Readiness!=OrderReadiness.Paid||summary.Payments.Any(p=>p.ConfirmedAtUtc>DateTime.UtcNow.AddMinutes(-60)))continue;
                var booking=await db.tblOrder.Where(o=>o.IdOrder==id).Select(o=>o.IdBooking).SingleAsync();
                orders.Add(new(id,booking!.Value,summary.Payable,"Fixture cũ · Paid · quá hạn điều chỉnh · CHỈ đọc/thử từ chối"));break;
            }
            catch(UnauthorizedAccessException){ /* Candidate may be outside the prepared Manager branch. */ }
        }
    }
    var manifest=new{Url=url,Environment="LedgerBrowserAcceptance",ConnectionString=cs.ConnectionString,Identity=identity,Run=run,ProcessId=Environment.ProcessId,StartedAtUtc=DateTime.UtcNow,Accounts=accounts,Orders=orders,FixturePassword=password};
    Directory.CreateDirectory(Path.Combine(root,"docs","runtime"));
    await File.WriteAllTextAsync(Path.Combine(root,"docs","runtime","PaymentLedgerBrowserAcceptance.json"),JsonSerializer.Serialize(manifest,new JsonSerializerOptions{WriteIndented=true}));
    Console.WriteLine("READY: "+url+"/acceptance PID="+Environment.ProcessId);
    Console.WriteLine("Fixture accounts/orders: docs/runtime/PaymentLedgerBrowserAcceptance.json");
    await app.WaitForShutdownAsync();
}
finally{await app.StopAsync();}

record AcceptanceAccount(int Id,string UserName,string Label);
record AcceptanceOrder(int Id,int BookingId,int Payable,string Label);
