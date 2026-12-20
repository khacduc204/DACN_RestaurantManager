using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Text.RegularExpressions;
using KD_Restaurant.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

internal static class SecurityIntegrationChecks
{
    private static int checks;
    private static void Check(bool value, string name) { if (!value) throw new Exception("Security: " + name); checks++; }
    private static ClaimsPrincipal Caller(int id, string role) => new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, id.ToString()), new(ClaimTypes.Role, role)], "test"));
    public static async Task RunAsync()
    {
        var options = new DbContextOptionsBuilder<KDContext>().UseInMemoryDatabase("Security-" + Guid.NewGuid()).ReplaceService<Microsoft.EntityFrameworkCore.Storage.IDbContextTransactionManager, MemoryTransactions>().Options;
        var config = new ConfigurationManager();
        config["Security:BranchesByUser:11:0"] = "1"; config["Security:BranchesByUser:12:0"] = "1";
        config["Security:BranchesByUser:13:0"] = "1";
        var modules = PermissionCatalog.Modules.Keys.Where(PermissionCatalog.GlobalOnly).ToArray();
        for (var i = 0; i < modules.Length; i++) config[$"Security:GlobalModulesByUser:11:{i}"] = modules[i];
        await using (var db = new MemoryDb(options))
        {
            foreach (var role in new[] { (101, "Admin"), (102, "Manager"), (103, "Staff"), (104, "Customer"), (105, "Unknown") }) db.Add(new tblRole { IdRole = role.Item1, RoleName = role.Item2 });
            foreach (var pair in new[] { (11,101), (12,102), (13,103), (14,104), (15,103), (16,105), (17,101), (18,104) })
            {
                var user = new tblUser { IdUser = pair.Item1, IdRole = pair.Item2, UserName = "security" + pair.Item1, IsActive = true };
                user.Password = new PasswordHasher<tblUser>().HashPassword(user, "Test-only-Password42!"); db.Add(user);
            }
            foreach (var userId in new[] { 11,12,13 }) db.Add(new tblUserBranch {IdUser=userId,IdBranch=1});
            foreach (var role in new[] { 101,102,103,104,105 }) foreach (var key in PermissionKeys.All)
                db.Add(new tblRolePermission { IdRole = role, PermissionKey = key, IsAllowed = true });
            db.Add(new tblBranch { IdBranch = 1, BranchName = "ONLY-A", IsActive = true });
            db.Add(new tblBranch { IdBranch = 2, BranchName = "SECRET-B", IsActive = true });
            db.Add(new tblBranch { IdBranch = 3, BranchName = "OUTSIDE-C", IsActive = true });
            db.Add(new tblArea { IdArea = 1, IdBranch = 1, AreaName = "AREA-A", isActive = true });
            db.Add(new tblArea { IdArea = 2, IdBranch = 2, AreaName = "SECRET-AREA-B", isActive = true });
            db.Add(new tblTable { IdTable = 1, IdArea = 1, TableName = "TABLE-A", isActive = true });
            db.Add(new tblTable { IdTable = 2, IdArea = 2, TableName = "SECRET-TABLE-B", isActive = true });
            db.Add(new tblArea { IdArea = 3, IdBranch = 3, AreaName = "OUTSIDE-AREA-C", isActive = true });
            db.Add(new tblTable { IdTable = 3, IdArea = 3, TableName = "OUTSIDE-TABLE-C", isActive = true });
            db.Add(new tblCustomer { IdCustomer = 1, IdUser = 14, FullName = "Owner", IsActive = true });
            db.Add(new tblCustomer { IdCustomer = 2, FullName = "Guest", IsActive = true });
            db.Add(new tblCustomer { IdCustomer = 3, IdUser = 18, FullName = "Other owner", IsActive = true });
            db.Add(new tblBooking { IdBooking = 1, IdBranch = 1, IdCustomer = 1, BookingDate = DateTime.Today, isActive = true });
            db.Add(new tblBooking { IdBooking = 2, IdBranch = 2, IdCustomer = 2, BookingDate = DateTime.Today, isActive = true });
            db.Add(new tblOrder { IdOrder = 1, IdBooking = 1, IdCustomer = 1, OrderDate = DateTime.Now });
            db.Add(new tblOrder { IdOrder = 2, IdBooking = 2, IdCustomer = 2, OrderDate = DateTime.Now });
            db.Add(new tblBooking { IdBooking = 3, IdBranch = 3, IdCustomer = 3, BookingDate = DateTime.Today, isActive = true });
            db.Add(new tblOrder { IdOrder = 3, IdBooking = 3, IdCustomer = 3, OrderDate = DateTime.Now });
            for (var branch = 1; branch <= 3; branch++) db.Add(new tblMomoPayment {
                Id = 10000000000L + branch, IdOrder = branch, PartnerCode = "OFFLINE", RequestId = "scope-" + branch,
                MomoOrderId = "scope-" + branch, OrderInfo = "Test branch " + branch, PaymentMethod = "MOMO",
                Amount = 1000, OrderTotal = 1000, State = MomoPaymentState.Pending
            });
            await db.SaveChangesAsync();
        }
        await using (var db = new MemoryDb(options))
        {
            var access = new AccessControl(db, config); var staff = Caller(13, "Staff");
            Check(!await access.AllowedAsync(new ClaimsPrincipal(), PermissionKeys.Dashboard), "anonymous denied");
            Check(!await access.AllowedAsync(Caller(14,"Customer"), PermissionKeys.Dashboard), "customer denied even with malformed internal grants");
            Check(!await access.AllowedAsync(Caller(16,"Unknown"), PermissionKeys.Dashboard), "unknown role denied");
            Check(!await access.AllowedAsync(staff,"permission.does.not.exist"), "unknown permission denied");
            Check(!await access.AllowedAsync(Caller(13,"Admin"),PermissionKeys.Dashboard), "forged/stale role denied");
            Check(await access.RouteAsync(staff,"Tables","Index"), "staff assigned View");
            Check(!await access.RouteAsync(Caller(15,"Staff"),"Tables","Index"), "no assignment denied");
            Check(await access.RouteAsync(staff,"Customer","Index"), "shared customer catalog requires explicit permission and an active assignment");
            Check(!await access.RouteAsync(staff,"Role","Edit"), "staff cannot change role grants");
            Check(!await access.RouteAsync(staff,"Tables","UnregisteredAction"), "unknown action denied");
            var edit = await db.tblRolePermission.FindAsync(103,PermissionKeys.TableManagement+".edit"); edit!.IsAllowed=false; await db.SaveChangesAsync();
            Check(await access.RouteAsync(staff,"Tables","Index") && await access.RouteAsync(staff,"Tables","Create") && !await access.RouteAsync(staff,"Tables","Edit"), "View/Create does not imply Edit");
            var view=await db.tblRolePermission.FindAsync(103,PermissionKeys.TableManagement); view!.IsAllowed=false; await db.SaveChangesAsync();
            Check(!await access.RouteAsync(staff,"Tables","Create"), "no View denies route"); view.IsAllowed=true; await db.SaveChangesAsync();
            var createGrant = await db.tblRolePermission.FindAsync(103, PermissionKeys.TableManagement + ".create");
            db.Remove(createGrant!); await db.SaveChangesAsync();
            Check(!await access.RouteAsync(staff, "Tables", "Create"), "missing action row does not fall back to module manage");
            var scoped=BookingBranchAccess.ScopedBranches(db,config,staff);
            Check(await scoped.CountAsync()==1 && !await scoped.AnyAsync(b=>b.IdBranch==2), "branch A cannot read B");
            config["Security:SuperAdminUserIds:0"]="17";
            Check(await BookingBranchAccess.ScopedBranches(db,config,Caller(17,"Admin")).CountAsync()==3, "explicit super admin all branches");
            Check(!access.IsSuperAdmin(new tblUser {IdUser=17,IsActive=false,Role=new tblRole {RoleName="Admin"}}), "disabled Admin cannot be Super Admin");
            Check(!await access.AllowedAsync(Caller(17,"Admin"),"unknown.permission"), "Super Admin cannot authorize unknown permission");
            Check(!await BookingBranchAccess.ScopedBranches(db,config,Caller(11,"Admin")).AnyAsync(b=>b.IdBranch==2), "ordinary Admin not implicitly super");
            await Assign(options,13,2,true);
            await Assign(options,12,2,true);
            Check((await BookingBranchAccess.ScopedBranches(db,config,staff).OrderBy(b=>b.IdBranch).Select(b=>b.IdBranch).ToListAsync()).SequenceEqual(new[]{1,2}), "Staff has exactly two branches");
            Check((await BookingBranchAccess.ScopedBranches(db,config,Caller(12,"Manager")).OrderBy(b=>b.IdBranch).Select(b=>b.IdBranch).ToListAsync()).SequenceEqual(new[]{1,2}), "Manager has exactly two branches");
            Check(!await access.RouteAsync(staff,"Branch","Edit") && !await access.AllowedAsync(staff,PermissionKeys.BranchManagement+".edit"), "Staff cannot perform manager-only operation despite an accidental grant");
            Check(await access.RouteAsync(Caller(12,"Manager"),"Branch","Edit"), "Manager with explicit Edit grant may manage assigned branches");
            config["Security:BranchesByUser:14:0"] = "1"; config["Security:BranchesByUser:14:1"] = "2";
            Check(!await (await access.BranchesAsync(Caller(14,"Customer"))).AnyAsync() && !await BookingBranchAccess.ScopedBranches(db,config,Caller(14,"Customer")).AnyAsync(), "Customer ignores employee assignments even if configuration is malformed");
            await Assign(options,13,2,false);
            await Assign(options,12,2,false);
            await Assign(options,13,1,false);
            Check(!await access.RouteAsync(staff,"Tables","Index"), "assignment revocation immediate"); await Assign(options,13,1,true);
            var http=new DefaultHttpContext(); http.Features.Set<Microsoft.AspNetCore.Http.Features.ISessionFeature>(new TestSessionFeature());
            OrderAccess.GrantCreatedOrder(http.Session,1); OrderAccess.GrantCreatedOrder(http.Session,2);
            Check(!await OrderAccess.CanAccessAsync(db,new ClaimsPrincipal(),http.Session,1), "expired/logged-out account grant cannot become guest grant");
            Check(await OrderAccess.CanAccessAsync(db,new ClaimsPrincipal(),http.Session,2), "valid guest grant kept");
            Check(await OrderAccess.CanAccessAsync(db,Caller(14,"Customer"),http.Session,1), "owner access");
            Check(!await OrderAccess.CanAccessAsync(db,Caller(14,"Customer"),http.Session,3) && !await OrderAccess.CanAccessAsync(db,Caller(18,"Customer"),http.Session,1), "Customers cannot access each other's orders");
            Check(await OrderAccess.CanAccessAsync(db,Caller(18,"Customer"),http.Session,3), "second Customer retains own order access across staff branch scopes");
            Check(!await OrderAccess.CanAccessAsync(db,Caller(11,"Admin"),http.Session,1), "nonowner internal role cannot bypass checkout ownership");
            await OrderAccess.RevokeAccountOrdersAsync(db,http.Session);
            Check(await OrderAccess.CanAccessAsync(db,new ClaimsPrincipal(),http.Session,2), "logout retains legitimate guest order");
            var stampUser=await db.tblUser.FindAsync(11); var stamp=AccountCookieEvents.Stamp(stampUser!); stampUser!.Password+="changed";
            Check(AccountCookieEvents.Stamp(stampUser)!=stamp,"password change invalidates stamp"); db.Entry(stampUser).State=EntityState.Unchanged;
        }
        // Every real Admin action must have a known route rule; every mutation must retain CSRF protection.
        foreach (var type in typeof(AccountController).Assembly.GetTypes().Where(t=>t.Namespace=="KD_Restaurant.Areas.Admin.Controllers" && typeof(Controller).IsAssignableFrom(t)))
        foreach (var method in type.GetMethods(BindingFlags.Public|BindingFlags.Instance|BindingFlags.DeclaredOnly).Where(m=>!m.IsSpecialName && !m.IsDefined(typeof(NonActionAttribute))))
        {
            var action=method.GetCustomAttribute<ActionNameAttribute>()?.Name??method.Name;
            Check(PermissionCatalog.Required(type.Name.Replace("Controller",""),action) is string key && PermissionCatalog.Known(key), "catalogue covers "+type.Name+"."+action);
            if(method.IsDefined(typeof(HttpPostAttribute))) Check(method.IsDefined(typeof(ValidateAntiForgeryTokenAttribute)), "CSRF "+method.Name);
        }
        await HttpAsync(options,config);
        Console.WriteLine($"PASS: {checks} security assertions, real cookie authentication + isolated HTTP/InMemory; no SQL Server, DDL or Seeder.");
    }
    private static async Task Assign(DbContextOptions<KDContext> options,int userId,int branchId,bool active)
    {
        await using var db=new MemoryDb(options);
        var row=await db.tblUserBranch.FindAsync(userId,branchId);
        if(row==null) db.Add(new tblUserBranch {IdUser=userId,IdBranch=branchId,IsActive=active});
        else row.IsActive=active;
        await db.SaveChangesAsync();
    }
    private sealed class TestSessionFeature : Microsoft.AspNetCore.Http.Features.ISessionFeature { public ISession Session {get;set;}=new LocalSession(); }
    private sealed class LocalSession : ISession
    {
        private readonly Dictionary<string,byte[]> data=new(); public bool IsAvailable=>true; public string Id=>"test"; public IEnumerable<string> Keys=>data.Keys;
        public void Clear()=>data.Clear(); public Task CommitAsync(CancellationToken t=default)=>Task.CompletedTask; public Task LoadAsync(CancellationToken t=default)=>Task.CompletedTask;
        public void Remove(string key)=>data.Remove(key); public void Set(string key,byte[] value)=>data[key]=value;
        public bool TryGetValue(string key,out byte[] value)=>data.TryGetValue(key,out value!);
    }
    private static async Task HttpAsync(DbContextOptions<KDContext> options, ConfigurationManager config)
    {
        var builder=WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath=Directory.GetCurrentDirectory(),ApplicationName=typeof(AccountController).Assembly.GetName().Name,EnvironmentName="Development" });
        builder.Configuration.Sources.Clear(); builder.Configuration.AddConfiguration(config); builder.Logging.ClearProviders(); builder.Logging.AddConsole().SetMinimumLevel(LogLevel.Warning); builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
        builder.Services.AddLocalization(o=>o.ResourcesPath="Resources");
        builder.Services.AddScoped<KD_Restaurant.Localization.CustomerText>();
        builder.Services.AddScoped<CustomerPresentationService>();
        builder.Services.AddScoped<KDContext>(_=>new MemoryDb(options)); builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<AccessControl>(); builder.Services.AddScoped<AccountSessions>(); builder.Services.AddScoped<AccountCookieEvents>();
        builder.Services.AddScoped<Microsoft.AspNetCore.Authorization.IAuthorizationHandler,PermissionHandler>();
        builder.Services.AddScoped<IPasswordHasher<tblUser>,PasswordHasher<tblUser>>(); builder.Services.AddScoped<IMembershipService,MembershipService>();
        builder.Services.AddScoped<MomoSettlementService>(); builder.Services.AddSingleton<IMomoPaymentService,LocalGateway>(); builder.Services.AddSingleton<IBookingNotificationService,SilentNotifications>();
        builder.Services.AddScoped<OrderPromotionService>(); builder.Services.AddScoped<PromotionCatalogService>(); builder.Services.AddScoped<UserBranchService>();
        builder.Services.AddDistributedMemoryCache(); builder.Services.AddSession(); builder.Services.AddAuthorization();
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o=> { o.EventsType=typeof(AccountCookieEvents); o.LoginPath="/Account/Login"; o.AccessDeniedPath="/Account/AccessDenied"; o.SlidingExpiration=false; });
        builder.Services.AddControllersWithViews(o=>o.Filters.Add<AdminAccessFilter>()).AddApplicationPart(typeof(AccountController).Assembly);
        await using var app=builder.Build(); app.UseSession(); app.UseRouting(); app.UseAuthentication(); app.UseAuthorization();
        app.MapControllerRoute("areas","{area:exists}/{controller=Home}/{action=Index}/{id?}"); app.MapControllerRoute("default","{controller=Home}/{action=Index}/{id?}");
        await app.StartAsync(); var address=new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        var cookies=new CookieContainer(); using var client=new HttpClient(new HttpClientHandler { AllowAutoRedirect=false,CookieContainer=cookies }) { BaseAddress=address };
        async Task<(HttpResponseMessage Response,string Html,string Token)> Page(string path)
        { var r=await client.GetAsync(path); var html=await r.Content.ReadAsStringAsync(); return(r,html,WebUtility.HtmlDecode(Regex.Match(html,"name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value)); }
        async Task<HttpResponseMessage> Post(string path,string token,Dictionary<string,string> fields) { fields["__RequestVerificationToken"]=token; return await client.PostAsync(path,new FormUrlEncodedContent(fields)); }
        async Task Login(int id)
        { var page=await Page("/Account/Login?returnUrl=%2F"); var r=await Post("/Account/Login",page.Token,new() { ["UserName"]="security"+id,["Password"]="Test-only-Password42!" }); Check(r.StatusCode==HttpStatusCode.Redirect,"real login "+id+" status="+r.StatusCode+" token="+(page.Token.Length>0)); }
        async Task Mutate(Func<MemoryDb,Task> action) { await using var db=new MemoryDb(options); await action(db); await db.SaveChangesAsync(); }
        static bool Denied(HttpResponseMessage r)=>r.StatusCode==HttpStatusCode.Forbidden || r.StatusCode==HttpStatusCode.Redirect && r.Headers.Location!.ToString().Contains("AccessDenied");
        try
        {
            Check((await client.GetAsync("/Admin/Tables")).StatusCode==HttpStatusCode.Redirect,"anonymous challenge");
            using (var sessionScope = app.Services.CreateScope())
            {
                var registry = sessionScope.ServiceProvider.GetRequiredService<AccountSessions>();
                var principal = Caller(12, "Manager");
                ((ClaimsIdentity)principal.Identity!).AddClaim(new Claim(AccountSessions.Claim, await registry.CreateAsync(12)));
                Check(await registry.ValidAsync(principal), "issued session valid");
                await registry.RevokeUserAsync(12);
                Check(!await registry.ValidAsync(principal), "all user sessions revoked permanently even if account role later reverts");
            }
            await Login(13); var tables=await Page("/Admin/Tables");
            Check(tables.Response.StatusCode==HttpStatusCode.OK && tables.Html.Contains("TABLE-A") && !tables.Html.Contains("SECRET-TABLE-B"),"HTTP scoped tables list");
            await Assign(options,13,2,true);
            var twoBranches=await Page("/Admin/Tables");
            Check(twoBranches.Response.StatusCode==HttpStatusCode.OK && twoBranches.Html.Contains("TABLE-A") && twoBranches.Html.Contains("SECRET-TABLE-B") && !twoBranches.Html.Contains("OUTSIDE-TABLE-C"),"HTTP same Staff cookie has exactly A and B");
            Check((await client.GetAsync("/Admin/Tables?branchId=2")).StatusCode==HttpStatusCode.OK,"HTTP assigned second branch accessible");
            Check(Denied(await client.GetAsync("/Admin/Tables?branchId=3")),"HTTP third branch denied");
            Check(Denied(await client.GetAsync("/Admin/Branch/Edit/1")),"HTTP Staff cannot invoke Manager-only Edit");
            Check(Denied(await client.GetAsync("/Admin/Bookings/Details/3")),"HTTP third-branch Booking ID denied");
            Check(Denied(await Post("/Admin/Bookings/SettleOrder",tables.Token,new(){["BookingId"]="3",["OrderId"]="3"})),"HTTP third-branch Order ID denied");
            await Assign(options,13,2,false);
            Check(Denied(await client.GetAsync("/Admin/Tables?branchId=2")),"HTTP branch removal denies old Staff cookie immediately");
            Check((await client.GetAsync("/Admin/Tables?branchId=1")).StatusCode==HttpStatusCode.OK,"HTTP retained branch works without relogin");
            using (var managerClient=new HttpClient(new HttpClientHandler {AllowAutoRedirect=false,CookieContainer=new CookieContainer()}) {BaseAddress=address})
            {
                await Assign(options,12,2,true);
                var loginHtml=await managerClient.GetStringAsync("/Account/Login?returnUrl=%2F");
                var token=WebUtility.HtmlDecode(Regex.Match(loginHtml,"name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
                Check((await managerClient.PostAsync("/Account/Login",new FormUrlEncodedContent(new Dictionary<string,string>{["UserName"]="security12",["Password"]="Test-only-Password42!",["__RequestVerificationToken"]=token}))).StatusCode==HttpStatusCode.Redirect,"HTTP Manager login");
                var branchPage=await managerClient.GetAsync("/Admin/Branch"); var branchHtml=await branchPage.Content.ReadAsStringAsync();
                Check(branchPage.StatusCode==HttpStatusCode.OK && branchHtml.Contains("ONLY-A") && branchHtml.Contains("SECRET-B") && !branchHtml.Contains("OUTSIDE-C"),"HTTP Manager lists only assigned branches");
                Check((await managerClient.GetAsync("/Admin/Branch/Edit/2")).StatusCode==HttpStatusCode.OK,"HTTP Manager can edit assigned branch with permission");
                Check(Denied(await managerClient.GetAsync("/Admin/Branch/Edit/3")),"HTTP Manager cannot edit third branch");
                var payments=await managerClient.GetAsync("/Admin/MomoPayments"); var paymentHtml=await payments.Content.ReadAsStringAsync();
                Check(payments.StatusCode==HttpStatusCode.OK && !paymentHtml.Contains("10000000003"),"HTTP payment list excludes third branch");
                token=WebUtility.HtmlDecode(Regex.Match(paymentHtml,"name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
                Check(token.Length>0,"HTTP Manager payment form token");
                Check(Denied(await managerClient.PostAsync("/Admin/MomoPayments/Reconcile",new FormUrlEncodedContent(new Dictionary<string,string>{["id"]="10000000003",["__RequestVerificationToken"]=token}))),"HTTP foreign bigint Payment ID denied");
                await Assign(options,12,2,false);
                Check(Denied(await managerClient.GetAsync("/Admin/Branch/Edit/2")),"HTTP Manager branch removal affects existing cookie");
            }
            using (var superClient=new HttpClient(new HttpClientHandler {AllowAutoRedirect=false,CookieContainer=new CookieContainer()}) {BaseAddress=address})
            {
                var loginHtml=await superClient.GetStringAsync("/Account/Login?returnUrl=%2F");
                var token=WebUtility.HtmlDecode(Regex.Match(loginHtml,"name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
                Check((await superClient.PostAsync("/Account/Login",new FormUrlEncodedContent(new Dictionary<string,string>{["UserName"]="security17",["Password"]="Test-only-Password42!",["__RequestVerificationToken"]=token}))).StatusCode==HttpStatusCode.Redirect,"HTTP explicitly configured Super Admin login");
                var page=await superClient.GetAsync("/Admin/Tables"); var html=await page.Content.ReadAsStringAsync();
                Check(page.StatusCode==HttpStatusCode.OK && html.Contains("TABLE-A") && html.Contains("SECRET-TABLE-B") && html.Contains("OUTSIDE-TABLE-C"),"HTTP Super Admin sees all three branches without assignment rows");
            }
            Check(Denied(await client.GetAsync("/Admin/Tables?branchId=2")),"HTTP forged branch filter");
            Check(Denied(await Post("/Admin/Tables/Edit",tables.Token,new() { ["Id"]="1",["AreaId"]="1",["TableName"]="Changed" })),"HTTP direct Edit without Edit permission");
            Check(!tables.Html.Contains("js-edit-table" + "\""), "Edit launchers hidden without Edit");
            await Mutate(async db => (await db.tblRolePermission.FindAsync(103, PermissionKeys.TableManagement + ".edit"))!.IsAllowed = true);
            Check(Denied(await Post("/Admin/Tables/Edit", tables.Token, new() { ["Id"] = "2", ["AreaId"] = "1", ["TableName"] = "Forged" })), "HTTP staff edit foreign table denied");
            Check(Denied(await Post("/Admin/Tables/Edit", tables.Token, new() { ["Id"] = "1", ["AreaId"] = "2", ["TableName"] = "Forged" })), "HTTP staff move table to foreign branch denied");
            Check(Denied(await client.GetAsync("/Admin/Bookings/Details/2")), "HTTP foreign Booking denied");
            Check(Denied(await Post("/Admin/Bookings/SettleOrder", tables.Token, new() { ["BookingId"] = "2", ["OrderId"] = "2" })), "HTTP settle foreign order denied");
            Check(Denied(await Post("/Admin/Bookings/Cancel", tables.Token, new() { ["BookingId"] = "2" })), "HTTP cancel foreign booking denied");
            Check(Denied(await client.GetAsync("/Admin/Home?branchId=2")), "HTTP report foreign branch denied");
            await Mutate(async db => (await db.tblRolePermission.FindAsync(103, PermissionKeys.BookingManagement + ".settle"))!.IsAllowed = false);
            Check(Denied(await Post("/Admin/Bookings/SettleOrder", tables.Token, new() { ["BookingId"] = "1", ["OrderId"] = "1" })), "HTTP settle without permission denied");
            await Mutate(async db => (await db.tblRolePermission.FindAsync(103, PermissionKeys.BookingManagement + ".void"))!.IsAllowed = false);
            Check(Denied(await Post("/Admin/Bookings/VoidOrder", tables.Token, new() { ["bookingId"] = "1", ["orderId"] = "1" })), "HTTP Void without permission denied");
            Check(Denied(await client.GetAsync("/Admin/Role")),"HTTP staff cannot administer roles");
            await Mutate(async db=>(await db.tblUser.FindAsync(13))!.IsActive=false);
            Check((await client.GetAsync("/Admin/Tables")).StatusCode==HttpStatusCode.Redirect,"disabled account cookie rejected");
            await Login(11); var branch=await Page("/Admin/Branch"); Check(branch.Response.StatusCode==HttpStatusCode.OK && !branch.Html.Contains("SECRET-B"),"HTTP Admin not automatically global");
            using (var sessionScope = app.Services.CreateScope())
            {
                var registry = sessionScope.ServiceProvider.GetRequiredService<AccountSessions>();
                var manager = Caller(12, "Manager");
                ((ClaimsIdentity)manager.Identity!).AddClaim(new Claim(AccountSessions.Claim, await registry.CreateAsync(12)));
                Check((await Post("/Admin/Employee/Edit/12", branch.Token, new() { ["Id"]="12", ["UserName"]="security12", ["RoleId"]="103", ["IsActive"]="true" })).StatusCode == HttpStatusCode.Redirect, "real employee role change");
                Check(!await registry.ValidAsync(manager), "employee edit revokes target sessions");
                Check((await Post("/Admin/Employee/Edit/12", branch.Token, new() { ["Id"]="12", ["UserName"]="security12", ["RoleId"]="102", ["IsActive"]="true" })).StatusCode == HttpStatusCode.Redirect, "restore test role");
                Check(!await registry.ValidAsync(manager), "old session remains revoked after role restored");
                manager = Caller(12,"Manager"); ((ClaimsIdentity)manager.Identity!).AddClaim(new Claim(AccountSessions.Claim,await registry.CreateAsync(12)));
                Check((await Post("/Admin/Role/Edit",branch.Token,new() { ["RoleId"]="102",["RoleName"]="Manager" })).StatusCode==HttpStatusCode.Redirect,"real role permission change");
                Check(!await registry.ValidAsync(manager),"role permission edit revokes affected sessions");
                Check((await Post("/Admin/Employee/Edit/12",branch.Token,new() { ["Id"]="12",["UserName"]="security12",["RoleId"]="104",["IsActive"]="true" })).StatusCode==HttpStatusCode.Redirect,"employee conversion to Customer");
                await using(var db=new MemoryDb(options)) Check((await db.tblUser.FindAsync(12))!.IdRole==104 && !await db.tblUserBranch.AnyAsync(a=>a.IdUser==12 && a.IsActive),"Customer conversion disables assignments in account transaction");
            }
            await Mutate(async db => (await db.tblRolePermission.FindAsync(101, PermissionKeys.BranchManagement + ".delete"))!.IsAllowed = false);
            Check(Denied(await Post("/Admin/Branch/Delete/1", branch.Token, new() { ["id"] = "1" })), "HTTP Delete denied despite View");
            Check(!branch.Html.Contains("SECRET-B"), "branch filter does not expose foreign branch");
            Check((await client.GetAsync("/Cart/Checkout/1")).StatusCode == HttpStatusCode.NotFound, "HTTP nonowner Admin cannot Checkout");
            Check((await Post("/Cart/ConfirmPayment", branch.Token, new() { ["id"] = "1", ["paymentMethod"] = "CASH" })).StatusCode == HttpStatusCode.NotFound, "HTTP nonowner ConfirmPayment denied");
            Check(Denied(await Post("/Admin/Role/Edit", branch.Token, new() { ["RoleId"] = "101", ["RoleName"] = "Admin" })), "HTTP cannot edit own role permissions");
            Check((await client.PostAsync("/Admin/Tables/UpdateStatus", new FormUrlEncodedContent(new Dictionary<string,string> { ["tableId"]="1",["statusId"]="1" }))).StatusCode == HttpStatusCode.BadRequest, "HTTP missing CSRF rejected");
            await Mutate(async db=>(await db.tblRolePermission.FindAsync(101,PermissionKeys.BranchManagement))!.IsAllowed=false);
            Check(Denied(await client.GetAsync("/Admin/Branch")),"permission revocation affects existing cookie");
            await Mutate(async db=>(await db.tblRolePermission.FindAsync(101,PermissionKeys.BranchManagement))!.IsAllowed=true);
            branch=await Page("/Admin/Branch"); var cookieBefore=cookies.GetCookieHeader(address);
            Check((await Post("/Account/Logout",branch.Token,new())).StatusCode==HttpStatusCode.Redirect,"real logout");
            using(var replay=new HttpClient(new HttpClientHandler { AllowAutoRedirect=false,UseCookies=false }) { BaseAddress=address })
            { replay.DefaultRequestHeaders.Add("Cookie",cookieBefore); Check((await replay.GetAsync("/Admin/Branch")).StatusCode==HttpStatusCode.Redirect,"revoked cookie cannot replay after logout"); }
            await Login(11); await Mutate(async db=>(await db.tblUser.FindAsync(11))!.IdRole=102);
            Check((await client.GetAsync("/Admin/Branch")).StatusCode==HttpStatusCode.Redirect,"role changed cookie rejected");
            await Login(14); Check(Denied(await client.GetAsync("/Admin/Tables")),"HTTP customer denied internal URL");
            var customerPage=await Page("/Account/Profile");
            Check((await client.GetAsync("/Cart/Checkout/3")).StatusCode==HttpStatusCode.NotFound,"HTTP Customer cannot Checkout another Customer's Order");
            Check((await Post("/Cart/ConfirmPayment",customerPage.Token,new(){["id"]="3",["paymentMethod"]="CASH"})).StatusCode==HttpStatusCode.NotFound,"HTTP Customer cannot pay another Customer's Order by changing ID");
            Check((await Post("/Account/Logout",customerPage.Token,new())).StatusCode==HttpStatusCode.Redirect,"customer logout");
            Check((await client.GetAsync("/Cart/Checkout/1")).StatusCode==HttpStatusCode.NotFound,"logged out account Order denied");
            await Mutate(async db=>(await db.tblUser.FindAsync(11))!.IdRole=101); await Login(11);
            await Mutate(async db=> { var u=(await db.tblUser.FindAsync(11))!; u.Password=new PasswordHasher<tblUser>().HashPassword(u,"New-test-password42!"); });
            Check((await client.GetAsync("/Admin/Branch")).StatusCode==HttpStatusCode.Redirect,"password reset rejects previous cookie");
            var loginPage=await Page("/Account/Login?returnUrl=%2F");
            Check((await Post("/Account/Login",loginPage.Token,new() { ["UserName"]="security16",["Password"]="Test-only-Password42!" })).StatusCode==HttpStatusCode.OK,"unknown role cannot obtain cookie");
            await Mutate(async db=> { var u=(await db.tblUser.FindAsync(17))!; u.Password="plaintext-legacy"; });
            loginPage=await Page("/Account/Login?returnUrl=%2F");
            Check((await Post("/Account/Login",loginPage.Token,new() { ["UserName"]="security17",["Password"]="plaintext-legacy" })).StatusCode==HttpStatusCode.OK,"plaintext legacy password never authenticates");
            await using(var verification=new MemoryDb(options)) {
                Check((await verification.tblTables.FindAsync(1))!.TableName=="TABLE-A" && (await verification.tblTables.FindAsync(2))!.TableName=="SECRET-TABLE-B", "denied POST requests leave tables unchanged");
                Check(!(await verification.tblOrder.FindAsync(2))!.PaymentTime.HasValue, "denied financial requests do not mark order paid");
            }
        }
        finally { await app.StopAsync(); }
    }
}
