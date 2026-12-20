using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Razor.TagHelpers;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

internal static class RbacBranchHotfixChecks
{
    private static ClaimsPrincipal Caller(int id) => new(new ClaimsIdentity([
        new(ClaimTypes.NameIdentifier,id.ToString()),new(ClaimTypes.Role,id switch {11 or 12=>"Admin",14=>"Manager",20=>"Customer",_=>"Staff"})],"fixture"));
    public static async Task RunAsync()
    {
        var count=0;
        void Check(bool ok,string label){if(!ok)throw new Exception("RBAC: "+label);count++;}
        var options=new DbContextOptionsBuilder<KDContext>().UseInMemoryDatabase("Rbac-"+Guid.NewGuid())
            .ReplaceService<IDbContextTransactionManager,MemoryTransactions>().Options;
        var config=new ConfigurationManager();config["Security:SuperAdminUserIds:0"]="11";
        config["Security:GlobalModulesByUser:12:0"]="Role";
        config["Security:GlobalModulesByUser:12:1"]="Employee";
        await using(var db=new MemoryDb(options))
        {
            await using var tx=await db.Database.BeginTransactionAsync();
            foreach(var (id,name) in new[]{(1,"Admin"),(2,"Customer"),(3,"Manager"),(4,"Staff")})db.Add(new tblRole{IdRole=id,RoleName=name});
            foreach(var (id,role) in new[]{(11,1),(12,1),(14,3),(15,4),(17,4),(18,4),(20,2)})db.Add(new tblUser{IdUser=id,IdRole=role,UserName="fixture-"+id,IsActive=true});
            foreach(var id in new[]{1,2})db.Add(new tblBranch{IdBranch=id,BranchName="Fixture-"+id,IsActive=true});
            foreach(var (id,branch) in new[]{(12,1),(14,1),(14,2),(15,1),(17,2)})db.Add(new tblUserBranch{IdUser=id,IdBranch=branch});
            foreach(var role in new[]{1,3,4})foreach(var key in PermissionKeys.All)db.Add(new tblRolePermission{IdRole=role,PermissionKey=key,IsAllowed=true});
            foreach(var branch in new[]{1,2})db.Add(new tblBranchDeliverySetting{IdBranch=branch,IsEnabled=true});
            await db.SaveChangesAsync();
            foreach(var branch in new[]{1,2})
            {
                db.Add(new tblBooking{IdBooking=branch,IdBranch=branch,BookingDate=DateTime.Today});
                db.Add(new tblOrder{IdOrder=branch,IdBooking=branch,OrderDate=DateTime.Today});
                var delivery=new tblOrderDelivery{IdOrder=branch+10,IdBranch=branch,PaymentChoice=DeliveryPaymentChoice.Cod,RecipientName="Fixture",Phone="000",Address="Fixture"};
                db.Add(new tblOrder{IdOrder=branch+10,OrderType=OrderType.Delivery,OrderDate=DateTime.Today,Delivery=delivery});
                db.Add(new tblOrderDeliveryEvent{IdOrder=branch+10,Delivery=delivery,RequestKey=Guid.NewGuid(),ToState=DeliveryState.AwaitingAcceptance});
            }
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }
        await using(var db=new MemoryDb(options))
        {
            var http=new HttpContextAccessor{HttpContext=new DefaultHttpContext()};
            var access=new AccessControl(db,config,http);
            void Request(int id)=>http.HttpContext=new DefaultHttpContext{User=Caller(id)};
            foreach(var controller in PermissionCatalog.Modules.Keys)
            {
                Request(11);Check(await access.RouteAsync(Caller(11),controller,"Index"),"Super Admin module "+controller);
                Request(18);Check(!await access.RouteAsync(Caller(18),controller,"Index"),"no assignment "+controller);
                Request(15);var allowed=await access.RouteAsync(Caller(15),controller,"Index");
                Check(allowed==!PermissionCatalog.RestrictedAdministration(controller),"assigned Staff explicit module grant "+controller);
                var module=PermissionCatalog.Modules[controller];var grant=await db.tblRolePermission.FindAsync(4,module);grant!.IsAllowed=false;await db.SaveChangesAsync();
                Request(15);Check(!await access.RouteAsync(Caller(15),controller,"Index"),"next request grant revocation "+controller);
                grant.IsAllowed=true;await db.SaveChangesAsync();
            }
            Request(14);Check(await access.RouteAsync(Caller(14),"UserBranch","Edit"),"Manager may assign within scope");
            Check(!await access.RouteAsync(Caller(14),"Role","Edit")&&!await access.RouteAsync(Caller(14),"Employee","Edit"),"no privilege escalation");
            Check(!await access.RouteAsync(Caller(14),"VnpayTransactions","Refund"),"refund capability ceiling");
            Request(15);Check(!await access.RouteAsync(Caller(15),"UserBranch","Edit"),"Staff cannot assign branches");
            Check(!await access.RouteAsync(Caller(15),"Branch","Create"),"branch creation remains protected");
            var edit=await db.tblRolePermission.FindAsync(4,PermissionKeys.MenuCatalog+".create");edit!.IsAllowed=false;await db.SaveChangesAsync();
            Request(15);Check(await access.RouteAsync(Caller(15),"MenuItem","Index")&&!await access.RouteAsync(Caller(15),"MenuItem","Create"),"View never implies Create");

            async Task<bool> Link(string href)
            {
                var attributes=new TagHelperAttributeList{new("href",href)};
                var output=new TagHelperOutput("a",new TagHelperAttributeList(attributes),(_,_)=>Task.FromResult<TagHelperContent>(new DefaultTagHelperContent()));
                var helper=new PermissionTagHelper(access){ViewContext=new ViewContext{HttpContext=http.HttpContext!,RouteData=new RouteData()}};
                await helper.ProcessAsync(new TagHelperContext(attributes,new Dictionary<object,object>(),Guid.NewGuid().ToString()),output);
                return output.TagName!=null;
            }
            Check(await Link("/Admin/MenuItem")&&!await Link("/Admin/MenuItem/Create"),"raw href menu matches backend action");
            Check(!await Link("/Admin/MenuCategory#category-create"),"inline Create anchor needs Create");
            Check(await Link("/Delivery")&&await Link("https://example.invalid/Admin/Role"),"customer/external links unaffected");

            async Task<bool> Resource(int actor,string controller,string action,string name,object id)
            {
                Request(actor);
                var descriptor=new ControllerActionDescriptor{ControllerName=controller,ActionName=action};
                var ctx=new ActionExecutingContext(new ActionContext(http.HttpContext!,new RouteData(),descriptor,new ModelStateDictionary()),[],new Dictionary<string,object?>{{name,id}},new object());
                return await new AdminResourceAccess(db,access).AllowedAsync(ctx,controller,action);
            }
            Check(await Resource(15,"Bookings","Details","id",1)&&!await Resource(15,"Bookings","Details","id",2),"Booking entity branch on server");
            Check(await Resource(17,"Bookings","Details","id",2)&&!await Resource(17,"Bookings","Details","id",1),"opposite branch denied");
            Check(await Resource(14,"Bookings","Details","id",1)&&await Resource(14,"Bookings","Details","id",2),"multi-branch Manager");
            Check(await Resource(15,"Delivery","Details","id",11)&&!await Resource(15,"Delivery","Details","id",12),"Delivery without Booking resolves actual branch");
            Check(await Resource(15,"PaymentLedger","Index","orderId",11)&&!await Resource(15,"PaymentLedger","Index","orderId",12),"financial Order scope supports Delivery");
            Check(!await Resource(15,"VnpayTransactions","Details","id",Guid.NewGuid()),"unresolved provider ID denied");
            var assignmentService=new UserBranchService(db,access);
            Request(14);
            var version=UserBranchService.Version(await db.tblUserBranch.AsNoTracking().Where(a=>a.IdUser==15).ToListAsync());
            await assignmentService.SaveAsync(Caller(14),15,[1,2],true,false,version);
            Request(15);Check((await access.BranchesAsync(Caller(15))).Count()==2,"Manager grants multiple authorized branches");
            Request(14);version=UserBranchService.Version(await db.tblUserBranch.AsNoTracking().Where(a=>a.IdUser==15).ToListAsync());
            await assignmentService.SaveAsync(Caller(14),15,[1],true,false,version);
            var assignment=await db.tblUserBranch.FindAsync(15,1);assignment!.IsActive=false;await db.SaveChangesAsync();Request(15);
            Check(!await access.RouteAsync(Caller(15),"Tables","Index"),"branch revoked during active session");assignment.IsActive=true;await db.SaveChangesAsync();
            var user=await db.tblUser.FindAsync(15);user!.IsActive=false;await db.SaveChangesAsync();Request(15);
            Check(!await access.AllowedAsync(Caller(15),PermissionKeys.TableManagement),"disabled account denied next request");user.IsActive=true;await db.SaveChangesAsync();
            Request(20);Check(!await access.RouteAsync(Caller(20),"Tables","Index"),"Customer not employee");
        }
        // Real MVC/Razor/anti-forgery pipeline, no main Program, hosted worker or external configuration.
        var builder=WebApplication.CreateBuilder(new WebApplicationOptions{ContentRootPath=Directory.GetCurrentDirectory(),EnvironmentName="RbacFixture",ApplicationName=typeof(RoleController).Assembly.GetName().Name});
        builder.Configuration.Sources.Clear();builder.Configuration.AddInMemoryCollection(config.AsEnumerable());
        builder.Logging.ClearProviders();builder.Logging.AddConsole().SetMinimumLevel(LogLevel.Warning);builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddScoped<KDContext>(_=>new MemoryDb(options));builder.Services.AddHttpContextAccessor();builder.Services.AddScoped<AccessControl>();builder.Services.AddScoped<UserBranchService>();
        builder.Services.AddDistributedMemoryCache();builder.Services.AddSingleton<AccountSessions>();
        builder.Services.AddLocalization(o=>o.ResourcesPath="Resources");builder.Services.AddScoped<KD_Restaurant.Localization.CustomerText>();
        builder.Services.AddScoped<IAuthorizationHandler,PermissionHandler>();builder.Services.AddAuthorization();
        builder.Services.AddAuthentication("RbacFixture").AddScheme<AuthenticationSchemeOptions,FixtureAuth>("RbacFixture",_=>{});
        builder.Services.AddControllersWithViews(o=>o.Filters.Add<AdminAccessFilter>()).AddApplicationPart(typeof(RoleController).Assembly);
        await using var app=builder.Build();app.UseRouting();app.UseAuthentication();app.UseAuthorization();
        app.MapControllerRoute("areas","{area:exists}/{controller=Home}/{action=Index}/{id?}");await app.StartAsync();
        try
        {
            foreach(var action in app.Services.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items.OfType<ControllerActionDescriptor>().Where(a=>a.RouteValues.TryGetValue("area",out var area)&&area=="Admin"))
                Check(PermissionCatalog.Required(action.ControllerName,action.ActionName) is string key&&PermissionCatalog.Known(key),"registered action mapping "+action.ControllerName+"."+action.ActionName);
            Check(typeof(PaymentLedgerController).GetMethod("VnpayQuery")!.GetCustomAttributes<PermissionAuthorizeAttribute>().Any(),"counter QueryDR has explicit reconciliation authorization despite ActionName alias");
            var address=app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){BaseAddress=new Uri(address)};
            void Actor(int id){client.DefaultRequestHeaders.Remove("X-Rbac-User");client.DefaultRequestHeaders.Add("X-Rbac-User",id.ToString());}
            async Task<string> Page(string path){var r=await client.GetAsync(path);var body=await r.Content.ReadAsStringAsync();Check(r.StatusCode==HttpStatusCode.OK,"HTTP/Razor "+path+" "+r.StatusCode);return WebUtility.HtmlDecode(body);}
            Actor(11);var rolePage=await Page("/Admin/Role");
            Check(rolePage.Contains("Super Admin · Quyền cố định")&&rolePage.Contains("Quyền cấu hình riêng cho Admin thông thường"),"fixed Super Admin and configurable ordinary Admin distinct");
            Check(!Regex.Match(rolePage,"<details[^>]*>").Value.Contains("open"),"ordinary Admin permission list collapsed by default");
            var own=await Page("/Admin/Role/Edit/1");Check(own.Contains("Quyền Admin thông thường")&&!own.Contains("Thông tin dưới đây chỉ để xem"),"Super Admin can configure ordinary grants without losing fixed access");
            var form=await Page("/Admin/Role/Edit/3");
            Check(Regex.IsMatch(form,"<input[^>]*value=\"booking.manage.refund\"[^>]*disabled"),"role ceiling displayed disabled");
            var token=Regex.Match(form,"name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;Check(token.Length>0,"real CSRF token");
            var fields=new List<KeyValuePair<string,string>>{new("__RequestVerificationToken",token),new("RoleId","3"),new("RoleName","Manager")};
            foreach(var key in PermissionKeys.All.Where(k=>PermissionCatalog.ConfigurableForRole("Manager",k)&&k!=PermissionKeys.MenuCatalog+".edit"&&k!=PermissionKeys.MenuCatalog+".create"))fields.Add(new("GrantedPermissions",key));
            var save=await client.PostAsync("/Admin/Role/Edit",new FormUrlEncodedContent(fields));Check(save.StatusCode==HttpStatusCode.Redirect,"HTTP save permissions");
            await using(var db=new MemoryDb(options))
            {
                Check(!await db.tblRolePermission.AnyAsync(p=>p.IdRole==3&&p.PermissionKey==PermissionKeys.MenuCatalog+".edit"&&p.IsAllowed),"grant saved to fixture");
                Check(await db.tblRolePermission.AnyAsync(p=>p.IdRole==3&&p.PermissionKey==PermissionKeys.BookingManagement+".refund"&&p.IsAllowed),"disabled stored grants preserved");
            }
            Actor(14);var roster=await Page("/Admin/UserBranch");
            Check(roster.Contains("Phân công chi nhánh")&&!roster.Contains("href=\"/Admin/MenuItem/Create\""),"sidebar binding and action grant");
            Check((await client.GetAsync("/Admin/Role/Edit/4")).StatusCode==HttpStatusCode.Forbidden,"Manager direct sensitive GET denied");
            // Index may have no POST form: use valid token from the same authenticated fixture client.
            var forged=await client.PostAsync("/Admin/Role/Edit",new FormUrlEncodedContent(new Dictionary<string,string>{{"__RequestVerificationToken",token},{"RoleId","4"},{"RoleName","Staff"}}));
            Check(forged.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.BadRequest,"forged POST rejected without mutation");
            Actor(15);Check((await client.GetAsync("/Admin/UserBranch/Edit/17")).StatusCode==HttpStatusCode.Forbidden,"Staff cannot assign by direct GET");
            var staffRoster=await Page("/Admin/UserBranch");
            Check(!staffRoster.Contains("fixture-17")&&!staffRoster.Contains("/Admin/UserBranch/Edit"),"Staff roster hides foreign branch and assign buttons");
            Actor(18);Check((await client.GetAsync("/Admin/UserBranch")).StatusCode==HttpStatusCode.Forbidden,"HTTP no branch denied");
            Actor(12);var ordinary=await Page("/Admin/Role/Edit/1");
            Check(ordinary.Contains("Thông tin dưới đây chỉ để xem"),"ordinary Admin cannot edit own role");
            var ordinaryToken=Regex.Match(ordinary,"name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
            Check((await client.PostAsync("/Admin/Role/Edit",new FormUrlEncodedContent(new Dictionary<string,string>{{"__RequestVerificationToken",ordinaryToken},{"RoleId","1"},{"RoleName","Admin"}}))).StatusCode==HttpStatusCode.Forbidden,"ordinary Admin own-role forged POST denied");
            Actor(11);var ownToken=Regex.Match(own,"name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
            var adminFields=new List<KeyValuePair<string,string>>{new("__RequestVerificationToken",ownToken),new("RoleId","1"),new("RoleName","Admin")};
            foreach(var key in PermissionKeys.All.Where(k=>PermissionCatalog.ConfigurableForRole("Admin",k)&&k!=PermissionKeys.MenuCatalog+".create"))adminFields.Add(new("GrantedPermissions",key));
            Check((await client.PostAsync("/Admin/Role/Edit",new FormUrlEncodedContent(adminFields))).StatusCode==HttpStatusCode.Redirect,"Super Admin saves ordinary Admin grants");
            await using(var db=new MemoryDb(options))
            {
                var access=new AccessControl(db,config);
                Check(!await access.AllowedAsync(Caller(12),PermissionKeys.MenuCatalog+".create")&&await access.AllowedAsync(Caller(11),PermissionKeys.MenuCatalog+".create"),"ordinary grant change effective; Super Admin fixed capability preserved");
                var admin=await db.tblUser.FindAsync(12);admin!.IsActive=false;await db.SaveChangesAsync();
            }
            var superOnly=await Page("/Admin/Role");
            Check(Regex.IsMatch(superOnly,"Admin thông thường: 0 tài khoản đang hoạt động"),"no ordinary accounts does not remove supported configuration");
        }
        finally{await app.StopAsync();}
        Console.WriteLine($"PASS: {count} RBAC/branch/permission/Razor/HTTP checks on isolated InMemory fixture; no SQL mutation, provider or worker.");
    }
    private sealed class FixtureAuth(IOptionsMonitor<AuthenticationSchemeOptions> options,ILoggerFactory logger,UrlEncoder encoder):AuthenticationHandler<AuthenticationSchemeOptions>(options,logger,encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()=>Task.FromResult(int.TryParse(Request.Headers["X-Rbac-User"],out var id)?AuthenticateResult.Success(new AuthenticationTicket(Caller(id),Scheme.Name)):AuthenticateResult.NoResult());
    }
}
