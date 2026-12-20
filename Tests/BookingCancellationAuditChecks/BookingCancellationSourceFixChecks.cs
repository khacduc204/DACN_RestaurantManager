using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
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
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

internal static class BookingCancellationSourceFixChecks
{
    public static async Task RunAsync()
    {
        var checks=0;
        void Check(bool value,string label){if(!value)throw new Exception("Audit source fix: "+label);checks++;}
        var options=new DbContextOptionsBuilder<KDContext>().UseInMemoryDatabase("AuditFix-"+Guid.NewGuid())
            .ReplaceService<IDbContextTransactionManager,MemoryTransactions>().Options;
        var utc=new DateTime(2026,11,20,3,4,5,DateTimeKind.Utc);
        var day=DateTime.Today.AddDays(-1);
        await using(var db=new MemoryDb(options))
        {
            foreach(var (id,name) in new[]{(1,"Admin"),(2,"Manager"),(3,"Staff"),(4,"Customer")})db.Add(new tblRole{IdRole=id,RoleName=name});
            foreach(var (id,role) in new[]{(11,1),(12,1),(14,2),(15,3),(17,3),(20,4),(21,3)})db.Add(new tblUser{IdUser=id,IdRole=role,UserName=id==21?"   ":"fixture"+id,FirstName=id==14?"Actor name":null,IsActive=true});
            foreach(var id in new[]{1,2,3})db.Add(new tblBranch{IdBranch=id,BranchName="BRANCH-"+id,IsActive=true});
            foreach(var (id,branch) in new[]{(12,1),(14,1),(14,2),(15,1),(17,2)})db.Add(new tblUserBranch{IdUser=id,IdBranch=branch});
            foreach(var role in new[]{1,2,3})db.Add(new tblRolePermission{IdRole=role,PermissionKey=PermissionKeys.BookingManagement,IsAllowed=true});
            for(var id=1;id<=10;id++)db.Add(new tblBooking{IdBooking=id,IdBranch=id==7?2:id==10?3:1,IdStatus=id is 1 or 2 or 3 or 9?3:id==5?4:1,isActive=id is not(1 or 2 or 3 or 9 or 5),BookingDate=day,Note="Booking "+id});
            db.Add(new BookingCancellation{BookingId=1,CancelledByUserId=14,CancelledAtUtc=utc,Reason="Booking reason ONLY"});
            db.Add(new BookingCancellation{BookingId=3,CancelledByUserId=21,CancelledAtUtc=utc,Reason=null});
            db.Add(new BookingCancellation{BookingId=9,CancelledByUserId=999,CancelledAtUtc=default,Reason=" "}); // missing navigation fixture, never production
            foreach(var (id,booking) in new[]{(60,6),(61,6),(62,6),(80,8)})db.Add(new tblOrder{IdOrder=id,IdBooking=booking,OrderDate=day,TotalAmount=0,OriginalAmount=0});
            db.AddRange(new tblOrder_cancelled{Id=1,IdOrder=60,CancelledBy=14,CancelledTime=day,Description="ORDER-60-REASON"},
                new tblOrder_cancelled{Id=2,IdOrder=61,CancelledBy=null,CancelledTime=null,Description=null},
                new tblOrder_cancelled{Id=3,IdOrder=62,CancelledBy=21,CancelledTime=day,Description="ORDER-62-REASON"},
                new tblOrder_cancelled{Id=4,IdOrder=80,CancelledBy=14,CancelledTime=day,Description="LEGACY-80-ONLY"});
            await db.SaveChangesAsync();
        }
        var config=new ConfigurationManager();config["Security:SuperAdminUserIds:0"]="11";
        await using(var db=new MemoryDb(options))
        using(var provider=new ServiceCollection().AddSingleton<IConfiguration>(config).BuildServiceProvider())
        {
            BookingsController Controller()=>new(db,NullLogger<BookingsController>.Instance,new SilentNotifications(),new MomoSettlementService(db,new LocalGateway(),new MembershipService(db)))
                {ControllerContext=new(){HttpContext=new DefaultHttpContext{User=Caller(11,"Admin"),RequestServices=provider}},Url=new LocalUrls(),TempData=new TempDataDictionary(new DefaultHttpContext(),new EmptyTempData())};
            async Task<BookingDetailViewModel> Detail(int id,int? order=null)=>(BookingDetailViewModel)((ViewResult)await Controller().Details(id,"/return",order)).Model!;
            var audited=await Detail(1);
            Check(audited.BookingCancellationAudit?.ActorDisplay=="Actor name"&&audited.BookingCancellationAudit.Reason=="Booking reason ONLY","actual actor and reason");
            Check(audited.BookingCancellationAudit!.CancelledAtUtc==utc&&audited.BookingCancellationAudit.CancelledAtUtc.Value.Kind==DateTimeKind.Utc,"UTC retained");
            Check(audited.BookingCancellationAudit.CancelledAtLocal==utc.ToLocalTime(),"local display from UTC only");
            var absent=await Detail(2);
            Check(absent.BookingCancellationAudit==null&&absent.Booking.CancellationAuditMessage=="Booking đã hủy nhưng chưa có audit hủy cấp Booking.","cancelled without audit explicit");
            var blank=await Detail(3);
            Check(blank.BookingCancellationAudit!.ActorDisplay=="Chưa xác định người hủy"&&blank.BookingCancellationAudit.ReasonDisplay=="Chưa ghi nhận","blank name/reason placeholders");
            var orphan=await Detail(9);
            Check(orphan.BookingCancellationAudit!.ActorDisplay=="Chưa xác định người hủy"&&orphan.BookingCancellationAudit.TimeDisplay=="Chưa ghi nhận","missing actor navigation/default time placeholders");
            Check(new BookingCancellationAuditViewModel{ActorName="Unproven"}.ActorDisplay=="Chưa xác định người hủy","actor name without valid ID not trusted");
            foreach(var id in new[]{4,5}){
                var detail=await Detail(id);
                Check(detail.Booking.CancellationAuditMessage=="Chưa ghi nhận lịch sử hủy"&&!detail.Timeline.Any(e=>e.CancellationSource.HasValue),"open/finished never labelled cancelled "+id);
            }
            Check((await Detail(1)).Payment.OrderId==null,"Booking without Order supported");
            Check(await Controller().Details(6) is ViewResult,"read-only overview supports all Orders");
            var many=await Detail(6,61);
            Check(many.Payment.OrderId==61&&many.OrderCancellationHistory.Select(h=>h.OrderId).OrderBy(x=>x).SequenceEqual(new int?[]{60,61,62}),"explicit Order selection plus all independent events");
            Check(many.BookingCancellationAudit==null&&many.Booking.CancelledAt==null&&many.Booking.CancelledByName==null&&many.Booking.CancellationReason==null,"no legacy values leak into Booking fields");
            Check(many.Timeline.Where(e=>e.CancellationSource.HasValue).All(e=>e.CancellationSource==CancellationEventSource.Order&&e.Title.StartsWith("Hủy Order #")&&e.SourceOrderId.HasValue),"timeline source and Order ID");
            var single=await Detail(8);
            Check(single.OrderCancellationHistory.Single().OrderId==80&&single.BookingCancellationAudit==null,"single Order event stays Order-only");
            var history=(BookingHistoryViewModel)((ViewResult)await Controller().History(pageSize:500)).Model!;
            Check(history.Bookings.Single(b=>b.Id==8).BookingCancellationAudit==null&&history.Bookings.Single(b=>b.Id==8).CancellationReason==null,"History legacy is not Booking audit");
            Check(history.Bookings.Single(b=>b.Id==6).OrderCancellationHistory.Count==3,"History preserves all Orders even ambiguous");
            Check(history.Bookings.Single(b=>b.Id==2).CancellationAuditMessage.Contains("chưa có audit"),"History missing audit state");
            var filtered=(BookingHistoryViewModel)((ViewResult)await Controller().History(tab:"cancelled",branchId:1,date:day,pageSize:500)).Model!;
            Check(filtered.Bookings.All(b=>b.BranchId==1&&b.StatusKey=="cancelled"&&b.BookingDate.Date==day),"server filters tab/branch/date");
            Check(((BookingHistoryViewModel)((ViewResult)await Controller().History(branchId:2)).Model!).Bookings.Single().Id==7,"server can load newly selected branch");
            Check(((BookingHistoryViewModel)((ViewResult)await Controller().History(search:"LEGACY-80-ONLY")).Model!).Bookings.Single().Id==8,"search legacy reason remains available");
            Check(((BookingHistoryViewModel)((ViewResult)await Controller().History(tab:"unsupported")).Model!).ActiveTab=="all","unknown tab normalized");
            Check(((BookingHistoryViewModel)((ViewResult)await Controller().History(pageSize:5)).Model!).Bookings.Count==5,"server page-size limit");
        }
        // Actual Razor/HTTP in a separate ephemeral host. Only the fixture DbContext is registered.
        var builder=WebApplication.CreateBuilder(new WebApplicationOptions{ContentRootPath=Directory.GetCurrentDirectory(),EnvironmentName="AuditFixFixture",ApplicationName=typeof(BookingsController).Assembly.GetName().Name});
        builder.Logging.ClearProviders();builder.Logging.AddConsole().SetMinimumLevel(LogLevel.Warning);
        builder.Configuration.Sources.Clear();builder.Configuration.AddInMemoryCollection(new Dictionary<string,string?>{{"Security:SuperAdminUserIds:0","11"}});
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddScoped<KDContext>(_=>new MemoryDb(options));builder.Services.AddHttpContextAccessor();builder.Services.AddScoped<AccessControl>();
        // Shared Razor partials now inject CustomerText even when the caller is Admin.
        builder.Services.AddLocalization(o=>o.ResourcesPath="Resources");
        builder.Services.AddScoped<KD_Restaurant.Localization.CustomerText>();
        builder.Services.AddScoped<IAuthorizationHandler,PermissionHandler>();builder.Services.AddAuthorization();
        builder.Services.AddAuthentication("AuditFixture").AddScheme<AuthenticationSchemeOptions,AuditAuthentication>("AuditFixture",_=>{});
        builder.Services.AddScoped<IMembershipService,MembershipService>();builder.Services.AddSingleton<IMomoPaymentService,LocalGateway>();builder.Services.AddSingleton<IBookingNotificationService,SilentNotifications>();builder.Services.AddScoped<MomoSettlementService>();
        builder.Services.AddControllersWithViews(o=>o.Filters.Add<AdminAccessFilter>()).AddApplicationPart(typeof(BookingsController).Assembly);
        await using var app=builder.Build();app.UseRouting();app.UseAuthentication();app.UseAuthorization();
        app.MapControllerRoute("areas","{area:exists}/{controller=Home}/{action=Index}/{id?}");await app.StartAsync();
        try{
            var address=app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){BaseAddress=new Uri(address)};
            client.DefaultRequestHeaders.Add("X-Audit-User","11");
            async Task<string> Page(string path){var response=await client.GetAsync(path);var text=await response.Content.ReadAsStringAsync();Check(response.StatusCode==HttpStatusCode.OK,"HTTP render "+path+" status="+response.StatusCode);return WebUtility.HtmlDecode(text);}
            var recorded=await Page("/Admin/Bookings/Details/1");
            Check(recorded.Contains("Actor name")&&recorded.Contains("Booking reason ONLY")&&recorded.Contains(utc.ToLocalTime().ToString("dd/MM/yyyy HH:mm")),"audit fields rendered");
            foreach(var id in new[]{2,3,9}){
                var html=await Page("/Admin/Bookings/Details/"+id);
                Check(html.Contains(id==2?"Booking đã hủy nhưng chưa có audit hủy cấp Booking.":"Chưa xác định người hủy")&&!html.Contains("Hệ thống"),"HTML no guessed actor/missing audit "+id);
            }
            foreach(var id in new[]{4,5})Check((await Page("/Admin/Bookings/Details/"+id)).Contains("Chưa ghi nhận lịch sử hủy"),"HTML open/finished "+id);
            var multi=await Page("/Admin/Bookings/Details/6?orderId=61");
            Check(new[]{"Hủy Order #60","Hủy Order #61","Hủy Order #62"}.All(multi.Contains)&&!multi.Contains("Hủy Booking #6")&&!multi.Contains("Huỷ đặt bàn"),"all Orders rendered separately, no false Booking event");
            Check((await client.GetAsync("/Admin/Bookings/Details/6")).StatusCode==HttpStatusCode.OK,"HTTP ambiguous identity");
            Check((await client.GetAsync("/Admin/Bookings/Details/6?orderId=80")).StatusCode==HttpStatusCode.NotFound,"HTTP mismatched Order identity");
            var history=await Page("/Admin/Bookings/History?tab=cancelled&branchId=1&date="+day.ToString("yyyy-MM-dd")+"&search=Booking&pageSize=25");
            Check(history.Contains("Booking đã hủy nhưng chưa có audit hủy cấp Booking.")&&!history.Contains("Booking c? nhi?u"),"History audit/UTF8 text");
            var allLink=Regex.Match(history,"href=\"([^\"]+)\"[^>]*data-booking-tab=\"all\"").Groups[1].Value;
            Check(allLink.Contains("tab=all")&&allLink.Contains("branchId=1")&&allLink.Contains("date="+day.ToString("yyyy-MM-dd"))&&allLink.Contains("search=Booking")&&allLink.Contains("pageSize=25"),"tab GET preserves other filters");
            Check((await Page(allLink)).Contains("data-booking-id=\"5\""),"Tất cả link loads server-excluded completed row again");
            var resetTag=Regex.Match(history,"<a\\b[^>]*data-action=\"history-reset\"[^>]*>").Value;
            var reset=Regex.Match(resetTag,"href=\"([^\"]+)\"").Groups[1].Value;
            Check(reset.Length>0&&!reset.Contains('?')&&(await Page(reset)).Contains("data-booking-id=\"7\""),"reset GET restores other branch rows in scope");
            Check(history.Contains("method=\"get\"")&&history.Contains("name=\"branchId\"")&&history.Contains("name=\"date\"")&&history.Contains("booking-history.js")&&File.ReadAllText("wwwroot/admin/assets/js/booking-history.js").Contains("requestSubmit()")&&!history.Contains("row.classList"),"native GET form and external change handler replace client hiding");
            var detailLink=Regex.Match(history,"href=\"([^\"]*Details[^\"]+)\"").Groups[1].Value;
            var detailHtml=await Page(detailLink);
            var back=Regex.Match(detailHtml,"class=\"btn btn-light\" href=\"([^\"]+)\"").Groups[1].Value;
            Check(back.Contains("tab=cancelled")&&back.Contains("branchId=1")&&back.Contains("pageSize=25"),"Details return URL preserves filter");
            await Page(back);
            foreach(var (id,allowed,denied) in new[]{(12,1,7),(14,7,10),(15,1,7),(17,7,1)}){
                client.DefaultRequestHeaders.Remove("X-Audit-User");client.DefaultRequestHeaders.Add("X-Audit-User",id.ToString());
                await Page("/Admin/Bookings/Details/"+allowed);
                Check((await client.GetAsync("/Admin/Bookings/Details/"+denied)).StatusCode==HttpStatusCode.Forbidden,"HTTP foreign branch denied "+id);
            }
            client.DefaultRequestHeaders.Remove("X-Audit-User");client.DefaultRequestHeaders.Add("X-Audit-User","15");
            Check((await client.GetAsync("/Admin/Bookings/History?branchId=2")).StatusCode==HttpStatusCode.Forbidden,"forged History branch denied");
            client.DefaultRequestHeaders.Remove("X-Audit-User");client.DefaultRequestHeaders.Add("X-Audit-User","20");
            foreach(var path in new[]{"/Admin/Bookings/Details/1","/Admin/Bookings/History"})Check((await client.GetAsync(path)).StatusCode==HttpStatusCode.Forbidden,"Customer denied "+path);
        }finally{await app.StopAsync();} // Own isolated test host, never the user's serving process.
        Console.WriteLine($"PASS: {checks} Booking cancellation source/UI/HTTP checks, fixture InMemory only; no production connection or database initialization.");
    }
    private static ClaimsPrincipal Caller(int id,string role)=>new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,id.ToString()),new(ClaimTypes.Role,role)],"fixture"));
    private sealed class AuditAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,ILoggerFactory logger,UrlEncoder encoder):AuthenticationHandler<AuthenticationSchemeOptions>(options,logger,encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync(){var id=Request.Headers["X-Audit-User"].ToString();var role=id switch{"11" or "12"=>"Admin","14"=>"Manager","15" or "17"=>"Staff","20"=>"Customer",_=>""};return Task.FromResult(role==""?AuthenticateResult.NoResult():AuthenticateResult.Success(new AuthenticationTicket(Caller(int.Parse(id),role),Scheme.Name)));}
    }
    private sealed class LocalUrls:IUrlHelper
    {
        public ActionContext ActionContext{get;}=new();public string? Action(UrlActionContext context)=>"/Admin/Bookings";public string? Content(string? path)=>path;
        public bool IsLocalUrl(string? url)=>url=="/return";public string? Link(string? name,object? values)=>"/Admin/Bookings";public string? RouteUrl(UrlRouteContext context)=>"/Admin/Bookings";
    }
    private sealed class EmptyTempData:ITempDataProvider
    {public IDictionary<string,object> LoadTempData(HttpContext context)=>new Dictionary<string,object>();public void SaveTempData(HttpContext context,IDictionary<string,object> values){}}
}
