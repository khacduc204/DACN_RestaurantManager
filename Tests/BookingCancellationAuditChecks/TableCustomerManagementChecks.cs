using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

internal static class TableCustomerManagementChecks
{
    public static async Task RunAsync()
    {
        var checks=0;void Check(bool ok,string name){if(!ok)throw new Exception("Table/customer: "+name);checks++;}
        var options=new DbContextOptionsBuilder<KDContext>().UseInMemoryDatabase("TableCrud-"+Guid.NewGuid())
            .ReplaceService<IDbContextTransactionManager,MemoryTransactions>().Options;
        var config=new ConfigurationManager();config["Security:SuperAdminUserIds:0"]="11";
        await using(var db=new MemoryDb(options))
        {
            foreach(var (id,name) in new[]{(1,"Admin"),(2,"Customer"),(3,"Manager"),(4,"Staff"),(5,"Internal")})db.Add(new tblRole{IdRole=id,RoleName=name});
            foreach(var (id,role) in new[]{(11,1),(14,3),(15,4),(20,2),(21,5)})db.Add(new tblUser{IdUser=id,IdRole=role,UserName="fixture-"+id});
            foreach(var id in new[]{1,2})db.Add(new tblBranch{IdBranch=id,BranchName="B"+id,IsActive=true});
            foreach(var (id,branch) in new[]{(14,1),(15,1)})db.Add(new tblUserBranch{IdUser=id,IdBranch=branch});
            foreach(var role in new[]{3,4})foreach(var key in new[]{PermissionKeys.TableManagement,PermissionKeys.TableManagement+".create",PermissionKeys.TableManagement+".edit"})db.Add(new tblRolePermission{IdRole=role,PermissionKey=key,IsAllowed=role==3||key==PermissionKeys.TableManagement});
            foreach(var id in new[]{1,2,3})db.Add(new tblTable_status{IdStatus=id,isActive=true,StatusName="S"+id});
            foreach(var id in new[]{1,2})db.Add(new tblArea{IdArea=id,AreaName="Area"+id,IdBranch=id,isActive=true});
            db.Add(new tblTable_type{IdType=1,TypeName="Shared",MaxSeats=4,isActive=true});
            foreach(var id in new[]{1,2})db.Add(new tblTable{IdTable=id,IdArea=id,IdType=1,IdStatus=1,TableName="T"+id,isActive=true});
            foreach(var (id,user) in new (int,int?)[]{(1,11),(2,14),(3,15),(4,20),(5,null),(6,21),(7,999)})db.Add(new tblCustomer{IdCustomer=id,IdUser=user,FullName="Profile"+id,IsActive=true,LastLogin=DateTime.UtcNow});
            db.Add(new tblBooking{IdBooking=1,IdBranch=1,IdTable=1,IdCustomer=4,IdStatus=4,isActive=false,BookingDate=DateTime.Today.AddDays(-1),ServiceEndedAtUtc=DateTime.Today.AddHours(5)});
            await db.SaveChangesAsync();
            var ids=await CustomerDirectory.Query(db).OrderBy(c=>c.IdCustomer).Select(c=>c.IdCustomer).ToListAsync();
            Check(ids.SequenceEqual(new[]{4,5}),"Customer role and guests only; internal and orphan accounts excluded");
            foreach(var (id,customer) in new[]{(1,4),(2,1)})db.Add(new tblOrder{IdOrder=id,IdBooking=1,IdCustomer=customer,OrderDate=DateTime.Today,PaymentTime=DateTime.Today,
                PaymentMethod="Tiền mặt",TotalAmount=100000,OriginalAmount=100000,TotalCost=100000,IsPristineDraft=false});
            await db.SaveChangesAsync();
            var totals=await new RestaurantStatisticsService(db,new OfflineSchema()).TotalsAsync(db.tblBranch,new StatisticsPeriod(DateTime.Today,DateTime.Today.AddDays(1)),default);
            Check(totals.Customers==1&&totals.PaidOrders==2&&totals.Revenue==200000,"customer statistics exclude internal accounts without removing their historical revenue");
            var ambiguous=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,"20"),new(ClaimTypes.Role,"Customer"),new(ClaimTypes.Role,"Staff")],"fixture"));
            Check(await new AccessControl(db,config).CurrentAsync(ambiguous)==null,"ambiguous multiple-role claims remain rejected");
            var customerPage=(CustomerManagementViewModel)((Microsoft.AspNetCore.Mvc.ViewResult)await new CustomerController(db,Microsoft.Extensions.Logging.Abstractions.NullLogger<CustomerController>.Instance).Index(null)).Model!;
            Check(customerPage.TotalCustomers==2&&customerPage.ActiveCustomers==2&&customerPage.NewCustomersThisWeek==2,"all customer overview counters share the role-filtered base query");
        }
        // Translation check uses the SQL Server provider without opening any connection.
        using(var sql=new KDContext(new DbContextOptionsBuilder<KDContext>().UseSqlServer("Server=never.invalid;Database=NeverConnect;Integrated Security=True").Options))
            Check(CustomerDirectory.Query(sql).ToQueryString().Contains("Customer"),"role filter translates to SQL");
        var builder=WebApplication.CreateBuilder(new WebApplicationOptions{ContentRootPath=Directory.GetCurrentDirectory(),EnvironmentName="TableCrudFixture",ApplicationName=typeof(TablesController).Assembly.GetName().Name});
        builder.Configuration.Sources.Clear();builder.Configuration.AddInMemoryCollection(config.AsEnumerable());builder.Logging.ClearProviders();builder.Logging.AddConsole().SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.UseUrls("http://127.0.0.1:0");builder.Services.AddScoped<KDContext>(_=>new MemoryDb(options));
        builder.Services.AddHttpContextAccessor();builder.Services.AddScoped<AccessControl>();builder.Services.AddScoped<IAuthorizationHandler,PermissionHandler>();
        builder.Services.AddScoped<CustomerPresentationService>();builder.Services.AddLocalization(o=>o.ResourcesPath="Resources");builder.Services.AddScoped<KD_Restaurant.Localization.CustomerText>();
        builder.Services.AddDistributedMemoryCache();builder.Services.AddSession();builder.Services.AddAuthorization();
        builder.Services.AddAuthentication("TablesFixture").AddScheme<AuthenticationSchemeOptions,Auth>("TablesFixture",_=>{});
        builder.Services.AddControllersWithViews(o=>o.Filters.Add<AdminAccessFilter>()).AddApplicationPart(typeof(TablesController).Assembly);
        await using var app=builder.Build();app.UseSession();app.UseRouting();app.UseAuthentication();app.UseAuthorization();
        app.MapControllerRoute("areas","{area:exists}/{controller=Home}/{action=Index}/{id?}");app.MapControllerRoute("default","{controller=Home}/{action=Index}/{id?}");await app.StartAsync();
        try
        {
            using var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){BaseAddress=new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())};
            void Actor(int id){client.DefaultRequestHeaders.Remove("X-Table-User");client.DefaultRequestHeaders.Add("X-Table-User",id.ToString());}
            async Task<(string Html,string Token)> Page(string path){var r=await client.GetAsync(path);Check(r.StatusCode==HttpStatusCode.OK,"Razor/HTTP "+path+" "+r.StatusCode);var text=await r.Content.ReadAsStringAsync();return (WebUtility.HtmlDecode(text),WebUtility.HtmlDecode(Regex.Match(text,"name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value));}
            string token="";
            async Task<HttpStatusCode> Post(string action,Dictionary<string,string> fields){fields["__RequestVerificationToken"]=token;var r=await client.PostAsync("/Admin/Tables/"+action,new FormUrlEncodedContent(fields));return r.StatusCode;}
            Actor(14);var page=await Page("/Admin/Tables");token=page.Token;
            Check(page.Html.Contains("table-areas")&&page.Html.Contains("table-types")&&page.Html.Contains("typeCreateModal"),"all management tabs and modal render");
            Check(!page.Html.Contains("data-table-id=\"2\""),"foreign branch table not rendered");
            Check(await Post("CreateArea",new(){{"AreaName","Khu mới"},{"BranchId","1"},{"IsActive","true"}})==HttpStatusCode.OK,"create area");
            int area,type,table;
            await using(var db=new MemoryDb(options))area=await db.tblArea.Where(a=>a.AreaName=="Khu mới").Select(a=>a.IdArea).SingleAsync();
            Check(await Post("CreateArea",new(){{"AreaName"," KHU MỚI "},{"BranchId","1"}})==HttpStatusCode.Conflict,"duplicate normalized area rejected");
            Check(await Post("EditArea",new(){{"Id",area.ToString()},{"AreaName","Khu sửa"},{"BranchId","1"},{"IsActive","true"}})==HttpStatusCode.OK,"edit area");
            Check(await Post("EditArea",new(){{"Id","2"},{"AreaName","Forbidden"},{"BranchId","1"}})==HttpStatusCode.Forbidden,"forged area branch denied");
            Check(await Post("CreateType",new(){{"TypeName","Nhóm 6"},{"MaxSeats","6"},{"IsActive","true"}})==HttpStatusCode.OK,"create type");
            await using(var db=new MemoryDb(options))type=await db.tblTable_type.Where(t=>t.TypeName=="Nhóm 6").Select(t=>t.IdType).SingleAsync();
            Check(await Post("CreateType",new(){{"TypeName","Invalid"},{"MaxSeats","0"}})==HttpStatusCode.BadRequest,"capacity validation");
            Check(await Post("EditType",new(){{"Id","1"},{"TypeName","Shared changed"},{"MaxSeats","2"},{"IsActive","true"}})==HttpStatusCode.Forbidden,"shared type with foreign branch references protected");
            Check(await Post("EditType",new(){{"Id",type.ToString()},{"TypeName","Nhóm 8"},{"MaxSeats","8"},{"IsActive","true"}})==HttpStatusCode.OK,"edit own type");
            var create=new Dictionary<string,string>{{"TableName","NEW-1"},{"AreaId",area.ToString()},{"TypeId",type.ToString()},{"IsActive","true"}};
            Check(await Post("Create",create)==HttpStatusCode.OK,"create table using real area and type");
            await using(var db=new MemoryDb(options))table=await db.tblTables.Where(t=>t.TableName=="NEW-1").Select(t=>t.IdTable).SingleAsync();
            Check(await Post("Create",new(){{"TableName","new-1"},{"AreaId",area.ToString()}})==HttpStatusCode.Conflict,"duplicate table in branch denied");
            Check(await Post("Create",new(){{"TableName","Forged"},{"AreaId","2"}})==HttpStatusCode.Forbidden,"foreign area create denied");
            Check(await Post("Create",new(){{"TableName","Fake serving"},{"AreaId",area.ToString()},{"StatusId","3"}})==HttpStatusCode.Conflict,"manual serving state forbidden");
            Check(await Post("DeleteArea",new(){{"id",area.ToString()}})==HttpStatusCode.Conflict,"area with table cannot delete");
            Check(await Post("DeleteType",new(){{"id",type.ToString()}})==HttpStatusCode.Conflict,"type with table cannot delete");
            var edit=new Dictionary<string,string>{{"Id",table.ToString()},{"TableName","NEW-EDIT"},{"AreaId",area.ToString()},{"TypeId",type.ToString()},{"IsActive","false"}};
            Check(await Post("Edit",edit)==HttpStatusCode.OK,"edit/deactivate table");
            var inventory=await Page("/Admin/Tables");Check(inventory.Html.Contains("NEW-EDIT"),"inactive table remains manageable");
            await using(var db=new MemoryDb(options)){var t=await db.tblTables.FindAsync(table);Check(t!=null&&!t.isActive&&t.IdType==type,"active flag and type persisted");}
            Check(await Post("UpdateStatus",new(){{"tableId",table.ToString()},{"statusId","1"}})==HttpStatusCode.Conflict,"status synchronization never reactivates inactive table");
            Check(await Post("EditArea",new(){{"Id",area.ToString()},{"AreaName","Khu sửa"},{"BranchId","1"},{"IsActive","false"}})==HttpStatusCode.OK,"inactive area retains inactive table for management");
            var inactiveOptions=await Page("/Admin/Tables");Check(inactiveOptions.Html.Contains("ngừng hoạt động"),"inactive area still available in edit options");
            Check(await Post("Edit",edit)==HttpStatusCode.OK,"edit inactive table while its area is inactive");
            Check(await Post("EditArea",new(){{"Id",area.ToString()},{"AreaName","Khu sửa"},{"BranchId","1"},{"IsActive","true"}})==HttpStatusCode.OK,"reactivate area");
            edit["IsActive"]="true";Check(await Post("Edit",edit)==HttpStatusCode.OK,"reactivate table");
            Check(await Post("Delete",new(){{"id","1"}})==HttpStatusCode.Conflict,"historical Booking table cannot delete");
            Check(await Post("Delete",new(){{"id","2"}})==HttpStatusCode.Forbidden,"foreign table delete denied");
            Check(await Post("Delete",new(){{"id",table.ToString()}})==HttpStatusCode.OK,"delete unused table");
            Check(await Post("DeleteArea",new(){{"id",area.ToString()}})==HttpStatusCode.OK,"delete unused area");
            Check(await Post("DeleteType",new(){{"id",type.ToString()}})==HttpStatusCode.OK,"delete unused type");
            await using(var db=new MemoryDb(options))Check(!await db.tblTables.AnyAsync(t=>t.IdTable==table)&&await db.tblTables.CountAsync()==2,"delete limited to target fixture table");
            await using(var db=new MemoryDb(options))
            {
                db.Add(new tblBooking{IdBooking=2,IdBranch=1,IdTable=1,IdStatus=1,isActive=true,BookingDate=BookingSchedule.VietnamNow.Date.AddDays(1),TimeSlot="12:00"});
                await db.SaveChangesAsync();
            }
            Check(await Post("Edit",new(){{"Id","1"},{"TableName","T1"},{"AreaId","1"},{"TypeId","1"},{"IsActive","false"}})==HttpStatusCode.Conflict,"future booking prevents deactivation");
            Check(await Post("UpdateStatus",new(){{"tableId","1"},{"statusId","3"}})==HttpStatusCode.Conflict,"reserved/paid does not allow manual serving");
            Actor(15);var staff=await Page("/Admin/Tables");token=staff.Token;
            Check(!staff.Html.Contains("data-bs-target=\"#typeCreateModal\""),"View permission does not show create button");
            Check(await Post("CreateType",new(){{"TypeName","Denied"},{"MaxSeats","4"}})==HttpStatusCode.Forbidden,"View permission does not grant POST");
            Actor(11);var customers=await Page("/Admin/Customer");
            Check(customers.Html.Contains("Profile4")&&customers.Html.Contains("Profile5")&&!customers.Html.Contains("Profile1")&&!customers.Html.Contains("Profile2")&&!customers.Html.Contains("Profile3")&&!customers.Html.Contains("Profile6"),"customer list excludes all internal roles");
            foreach(var action in new[]{"Details","Edit"})Check((await client.GetAsync("/Admin/Customer/"+action+"/1")).StatusCode==HttpStatusCode.NotFound,"internal customer direct "+action+" excluded");
            var locator=await Page("/Home/StoreLocator");Check(locator.Html.Contains("store-locator.css")&&locator.Html.Contains("customer-chrome.js"),"locator uses scoped CSS and measured header");
        }
        finally{await app.StopAsync();}
        Console.WriteLine($"PASS: {checks} table/area/type CRUD, branch/permission, Customer role and locator Razor/HTTP checks on isolated InMemory fixture. SQL Server translation only; no operating DB mutation.");
    }
    private sealed class Auth(IOptionsMonitor<AuthenticationSchemeOptions> opts,ILoggerFactory logger,UrlEncoder encoder):AuthenticationHandler<AuthenticationSchemeOptions>(opts,logger,encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var id=Request.Headers["X-Table-User"].ToString();var role=id switch{"11"=>"Admin","14"=>"Manager","15"=>"Staff",_=>"Customer"};
            return Task.FromResult(id==""?AuthenticateResult.NoResult():AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,id),new(ClaimTypes.Role,role)],"fixture")),Scheme.Name)));
        }
    }
    private sealed class OfflineSchema:IStatisticsPaymentSchema
    {
        public bool HasLedger(KDContext db)=>false;
        public bool HasDemoTenders(KDContext db)=>false;
    }
}
