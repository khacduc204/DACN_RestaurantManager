using System.Data;
using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using KD_Restaurant.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Configuration;

// Explicit opt-in: existing KD_Restaurant only. No schema creation, Seeder, financial writes or account changes.
// Assignment updates are held in one rollback-only transaction shared by the isolated HTTP scopes.
internal sealed class SqlBranchAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
    UrlEncoder encoder, KDContext db) : AuthenticationHandler<AuthenticationSchemeOptions>(options,logger,encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if(!int.TryParse(Request.Headers["X-Offline-User"],out var id)) return AuthenticateResult.NoResult();
        var user=await db.tblUser.AsNoTracking().Where(u=>u.IdUser==id && u.IsActive && u.Role!=null)
            .Select(u=>new {u.IdUser,u.UserName,Role=u.Role!.RoleName}).SingleOrDefaultAsync();
        if(user==null) return AuthenticateResult.NoResult();
        var principal=new ClaimsPrincipal(new ClaimsIdentity(new[]{new Claim(ClaimTypes.NameIdentifier,id.ToString()),new Claim(ClaimTypes.Name,user.UserName),new Claim(ClaimTypes.Role,user.Role)},Scheme.Name));
        return AuthenticateResult.Success(new AuthenticationTicket(principal,Scheme.Name));
    }
}
internal static class UserBranchSqlChecks
{
    private static int count;
    private static void Check(bool value,string name) {if(!value) throw new Exception("SQL UserBranch: "+name); count++;}
    private static ClaimsPrincipal Principal(int id,string role)=>new(new ClaimsIdentity(new[]{new Claim(ClaimTypes.NameIdentifier,id.ToString()),new Claim(ClaimTypes.Role,role)},"offline-test"));
    private static async Task<string[]> Snapshot(KDContext db)=>(await db.tblUserBranch.AsNoTracking().OrderBy(a=>a.IdUser).ThenBy(a=>a.IdBranch).ToListAsync())
        .Select(a=>$"{a.IdUser}|{a.IdBranch}|{a.IsActive}|{a.AssignedAtUtc.Ticks}").ToArray();
    public static async Task RunAsync()
    {
        await using var connection=new SqlConnection("Server=KHACDUC204\\SQLEXPRESS;Database=KD_Restaurant;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=10;Application Name=KD_UserBranch_RollbackOnly_Checks");
        await connection.OpenAsync();
        var options=new DbContextOptionsBuilder<KDContext>().UseSqlServer(connection).Options;
        await using var db=new KDContext(options);
        var server=await db.Database.SqlQuery<string>($"SELECT CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')) AS [Value]").SingleAsync();
        Check(connection.Database=="KD_Restaurant" && server=="KHACDUC204\\SQLEXPRESS","exact real target");
        var before=await Snapshot(db);
        Check(before.Length==4 && before.Select(s=>string.Join('|',s.Split('|').Take(3))).SequenceEqual(new[]{"14|1|True","14|2|True","15|1|True","17|2|True"}),"exact approved active assignments");
        var customerId=await db.tblUser.AsNoTracking().Where(u=>u.IsActive && u.Role!=null && u.Role.RoleName==RoleNames.Customer).Select(u=>u.IdUser).FirstAsync();
        var config=new ConfigurationManager(); config.AddJsonFile("appsettings.BranchAccess.json",optional:false);
        Check(config.GetSection("Security:SuperAdminUserIds").GetChildren().Select(c=>c.Value).SequenceEqual(new[]{"11"}),"deployed configuration contains only Super Admin 11");
        Check(config["DeploymentTarget:Server"]==server && config["DeploymentTarget:Database"]==connection.Database,"deployed configuration is bound to this real database");
        // A deliberately bogus static grant must never become a fallback.
        config["Security:BranchesByUser:15:0"]="2";
        await using(var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            var access=new AccessControl(db,config);
            foreach(var fixture in new[]{(11,"Admin",new[]{1,2}),(14,"Manager",new[]{1,2}),(15,"Staff",new[]{1}),(17,"Staff",new[]{2})})
            {
                var actual=await (await access.BranchesAsync(Principal(fixture.Item1,fixture.Item2))).OrderBy(b=>b.IdBranch).Select(b=>b.IdBranch).ToArrayAsync();
                Check(actual.SequenceEqual(fixture.Item3),"database scope "+fixture.Item1);
            }
            Check(!await (await access.BranchesAsync(Principal(customerId,"Customer"))).AnyAsync(),"Customer no employee scope");
            Check(!await access.RouteAsync(Principal(15,"Staff"),"UserBranch","Edit"),"Staff cannot assign itself");
            Check(!await access.RouteAsync(Principal(14,"Manager"),"Employee","Index"),"Manager denied global employee module");
            Check(!await access.RouteAsync(Principal(14,"Manager"),"Promotion","Index"),"global promotion module denied without branch-aware management");
            Check(await access.RouteAsync(Principal(11,"Admin"),"UserBranch","Edit"),"Super Admin assignment permission");
            var rows=await db.tblUserBranch.AsNoTracking().Where(a=>a.IdUser==15).ToListAsync();
            var service=new UserBranchService(db,access);
            await service.SaveAsync(Principal(11,"Admin"),15,Array.Empty<int>(),true,true,UserBranchService.Version(rows));
            Check(!await (await new AccessControl(db,config).BranchesAsync(Principal(15,"Staff"))).AnyAsync(),"real EF SaveChanges revoke; static grant ignored");
            await HttpAsync(connection,tx.GetDbTransaction(),config,customerId);
            await tx.RollbackAsync();
        }
        db.ChangeTracker.Clear();
        Check((await Snapshot(db)).SequenceEqual(before),"rollback restores exact four rows and timestamps");
        Check(!await db.tblUserBranch.AnyAsync(a=>a.IdUser==11 || a.IdUser==15 && a.IdBranch==2 || a.IdUser==17 && a.IdBranch==1),"no extra assignment left behind");
        Console.WriteLine($"PASS: {count} real SQL Server/HTTP UserBranch assertions; assignment test transaction rolled back; no DDL, account or financial writes.");
    }
    private static async Task HttpAsync(SqlConnection connection,System.Data.Common.DbTransaction transaction,IConfiguration config,int customerId)
    {
        var builder=WebApplication.CreateBuilder(new WebApplicationOptions{ContentRootPath=Directory.GetCurrentDirectory(),ApplicationName=typeof(AccountController).Assembly.GetName().Name,EnvironmentName="Development"});
        builder.Logging.ClearProviders(); builder.Configuration.AddConfiguration(config); builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
        var configuredTarget=new SqlConnectionStringBuilder(builder.Configuration.GetConnectionString("DefaultConnection"));
        Check(string.Equals(configuredTarget.DataSource,config["DeploymentTarget:Server"],StringComparison.OrdinalIgnoreCase) &&
            configuredTarget.InitialCatalog==config["DeploymentTarget:Database"],"application configured database matches deployment target (no credentials logged)");
        builder.Services.AddScoped<KDContext>(_=> {var unit=new KDContext(new DbContextOptionsBuilder<KDContext>().UseSqlServer(connection).Options);unit.Database.UseTransaction(transaction);return unit;});
        builder.Services.AddScoped<AccessControl>();builder.Services.AddHttpContextAccessor();builder.Services.AddScoped<UserBranchService>();
        builder.Services.AddScoped<Microsoft.AspNetCore.Authorization.IAuthorizationHandler,PermissionHandler>();
        builder.Services.AddScoped<IMembershipService,MembershipService>();builder.Services.AddScoped<MomoSettlementService>();builder.Services.AddSingleton<IMomoPaymentService,LocalGateway>();builder.Services.AddSingleton<IBookingNotificationService,SilentNotifications>();
        builder.Services.AddScoped<OrderPromotionService>();builder.Services.AddScoped<PromotionCatalogService>();
        builder.Services.AddDistributedMemoryCache();builder.Services.AddSession();builder.Services.AddAuthorization();
        builder.Services.AddAuthentication("SQL-Offline").AddScheme<AuthenticationSchemeOptions,SqlBranchAuthentication>("SQL-Offline",_=>{});
        builder.Services.AddControllersWithViews(o=>o.Filters.Add<AdminAccessFilter>()).AddApplicationPart(typeof(AccountController).Assembly);
        await using var app=builder.Build();app.UseSession();app.UseRouting();app.UseAuthentication();app.UseAuthorization();
        app.MapControllerRoute("areas","{area:exists}/{controller=Home}/{action=Index}/{id?}");app.MapControllerRoute("default","{controller=Home}/{action=Index}/{id?}");
        await app.StartAsync();var address=new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        using var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,CookieContainer=new CookieContainer()}){BaseAddress=address};
        async Task<HttpResponseMessage> Get(int id,string path) {client.DefaultRequestHeaders.Remove("X-Offline-User");client.DefaultRequestHeaders.Add("X-Offline-User",id.ToString());return await client.GetAsync(path);}
        try
        {
            Check((await Get(15,"/Admin/Tables?branchId=1")).StatusCode==HttpStatusCode.Forbidden,"revoked Staff denied through HTTP");
            var form=await Get(11,"/Admin/UserBranch/Edit/15");var html=await form.Content.ReadAsStringAsync();
            Check(form.StatusCode==HttpStatusCode.OK,"real SQL assignment form renders");
            string Field(string key)=>WebUtility.HtmlDecode(Regex.Match(html,"name=\""+key+"\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
            var saved=await client.PostAsync("/Admin/UserBranch/Edit/15",new FormUrlEncodedContent(new Dictionary<string,string>{["IdUser"]="15",["BranchIds"]="1",["ConfirmChanges"]="true",["AssignmentVersion"]=Field("AssignmentVersion"),["__RequestVerificationToken"]=Field("__RequestVerificationToken")}));
            Check(saved.StatusCode==HttpStatusCode.Redirect,"real controller and EF restore approved assignment within rollback-only transaction");
            Check((await Get(15,"/Admin/Tables?branchId=1")).StatusCode==HttpStatusCode.OK,"Staff15 allowed CS1 request after restore");
            Check((await Get(15,"/Admin/Tables?branchId=2")).StatusCode==HttpStatusCode.Forbidden,"Staff15 denied CS2 despite bogus config");
            Check((await Get(17,"/Admin/Tables?branchId=2")).StatusCode==HttpStatusCode.OK,"Staff17 allowed CS2");
            Check((await Get(17,"/Admin/Tables?branchId=1")).StatusCode==HttpStatusCode.Forbidden,"Staff17 denied CS1");
            foreach(var branch in new[]{1,2}) Check((await Get(14,"/Admin/Tables?branchId="+branch)).StatusCode==HttpStatusCode.OK,"Manager both branches "+branch);
            Check((await Get(11,"/Admin/Home")).StatusCode==HttpStatusCode.OK,"Super Admin real SQL dashboard");
            Check((await Get(11,"/Admin/UserBranch")).StatusCode==HttpStatusCode.OK,"real SQL assignment list");
            Check((await Get(customerId,"/Admin/UserBranch")).StatusCode==HttpStatusCode.Forbidden,"real Customer denied employee module");
            Check((await Get(15,"/Admin/UserBranch/Edit/15")).StatusCode==HttpStatusCode.Forbidden,"real Staff denied self assignment URL");
            await using var resourceDb=new KDContext(new DbContextOptionsBuilder<KDContext>().UseSqlServer(connection).Options);
            resourceDb.Database.UseTransaction(transaction);
            foreach(var pair in new[]{(15,2),(17,1)})
            {
                var booking=await resourceDb.tblBooking.AsNoTracking().Where(b=>b.IdBranch==pair.Item2).Select(b=>new {b.IdBooking}).FirstOrDefaultAsync();
                if(booking!=null) Check((await Get(pair.Item1,"/Admin/Bookings/Details/"+booking.IdBooking)).StatusCode==HttpStatusCode.Forbidden,"SQL/HTTP cross-branch Booking ID denied for "+pair.Item1);
                else Console.WriteLine("SKIP: no existing Booking in branch "+pair.Item2+"; no business fixture inserted.");
                var order=await resourceDb.tblOrder.AsNoTracking().Where(o=>o.Booking!=null && o.Booking.IdBranch==pair.Item2).Select(o=>new {o.IdOrder}).FirstOrDefaultAsync();
                if(order!=null) Check((await Get(pair.Item1,"/Admin/Bookings/CurrentOrder?orderId="+order.IdOrder)).StatusCode==HttpStatusCode.Forbidden,"SQL/HTTP cross-branch Order ID denied for "+pair.Item1);
                else Console.WriteLine("SKIP: no existing Order in branch "+pair.Item2+"; no business fixture inserted.");
                var payment=await resourceDb.tblMomoPayment.AsNoTracking().Where(p=>p.Order.Booking!=null && p.Order.Booking.IdBranch==pair.Item2).Select(p=>new {p.Id}).FirstOrDefaultAsync();
                if(payment!=null)
                {
                    var page=await Get(pair.Item1,"/Admin/Tables?branchId="+(pair.Item2==1?2:1));var body=await page.Content.ReadAsStringAsync();
                    var csrf=WebUtility.HtmlDecode(Regex.Match(body,"name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
                    Check((await client.PostAsync("/Admin/MomoPayments/Reconcile",new FormUrlEncodedContent(new Dictionary<string,string>{["id"]=payment.Id.ToString(),["__RequestVerificationToken"]=csrf}))).StatusCode==HttpStatusCode.Forbidden,"SQL/HTTP cross-branch Payment POST denied for "+pair.Item1);
                }
                else Console.WriteLine("SKIP: no existing Payment in branch "+pair.Item2+"; no financial fixture inserted.");
            }
        }
        finally {await app.StopAsync();}
    }
}
