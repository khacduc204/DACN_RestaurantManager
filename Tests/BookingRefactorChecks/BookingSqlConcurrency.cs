using System.Security.Claims;
using System.Text.Json;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

internal static class BookingSqlConcurrency
{
    public static async Task RunAsync()
    {
        var database="KD_Booking_Isolated_"+Guid.NewGuid().ToString("N");
        Console.WriteLine("Isolated table concurrency fixture: "+database);
        var connection=new SqlConnectionStringBuilder {DataSource=@"(localdb)\MSSQLLocalDB",InitialCatalog="master",IntegratedSecurity=true,TrustServerCertificate=true,Pooling=false};
        await using(var master=new SqlConnection(connection.ConnectionString))
        { await master.OpenAsync();await using var create=master.CreateCommand();create.CommandText=$"CREATE DATABASE [{database}]";await create.ExecuteNonQueryAsync(); }
        connection.InitialCatalog=database;
        var options=new DbContextOptionsBuilder<KDContext>().UseSqlServer(connection.ConnectionString).Options;
        int first,second;
        await using(var db=new SqlFixture(options))
        {
            foreach(var batch in System.Text.RegularExpressions.Regex.Split(db.Database.GenerateCreateScript(),@"(?im)^\s*GO\s*$"))
                if(!string.IsNullOrWhiteSpace(batch))await db.Database.ExecuteSqlRawAsync(batch);
            db.AddRange(new tblRole {IdRole=1,RoleName="Admin"},new tblUser {IdUser=1,IdRole=1,UserName="fixture-admin",Password="fixture-only",IsActive=true},
                new tblCustomer {IdCustomer=1,IdUser=1,IsActive=true},new tblBranch {IdBranch=1,BranchName="Fixture",IsActive=true},
                new tblBooking_status {IdStatus=1,StatusName="Chưa nhận bàn",isActive=true},new tblBooking_status {IdStatus=2,StatusName="Đã nhận bàn",isActive=true},
                new tblTable_status {IdStatus=1,StatusName="Bàn trống",isActive=true},new tblTable_status {IdStatus=2,StatusName="Đang phục vụ",isActive=true},
                new tblTable_status {IdStatus=3,StatusName="Đã đặt trước",isActive=true},new tblArea {IdArea=1,IdBranch=1,AreaName="Fixture",isActive=true},
                new tblTable {IdTable=1,IdArea=1,IdStatus=1,TableName="Fixture 1",isActive=true});
            var a=new tblBooking {IdBranch=1,IdCustomer=1,BookingDate=BookingSchedule.VietnamNow.Date.AddDays(1),TimeSlot="18:30",NumberGuests=2,IdStatus=1,isActive=true};
            var b=new tblBooking {IdBranch=1,IdCustomer=1,BookingDate=a.BookingDate,TimeSlot=a.TimeSlot,NumberGuests=2,IdStatus=1,isActive=true};
            db.AddRange(a,b);await db.SaveChangesAsync();first=a.IdBooking;second=b.IdBooking;
        }
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> { ["Security:SuperAdminUserIds:0"]="1" }).Build();
        using var services=new ServiceCollection().AddSingleton<IConfiguration>(config).BuildServiceProvider();
        BookingsController Controller(KDContext db)=>new(db,NullLogger<BookingsController>.Instance,new SilentNotifications(),new(db,new LocalGateway(),new MembershipService(db)))
        { Url=new FixtureUrl(),ControllerContext=new ControllerContext {HttpContext=new DefaultHttpContext {RequestServices=services,User=new ClaimsPrincipal(new ClaimsIdentity(new[]{new Claim(ClaimTypes.NameIdentifier,"1"),new Claim(ClaimTypes.Role,"Admin")},"fixture"))}} };
        static bool Success(IActionResult result)=>result is JsonResult json && JsonSerializer.SerializeToElement(json.Value).TryGetProperty("success",out var flag)&&flag.GetBoolean();
        var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<bool> Assign(int id) {await gate.Task;await using var db=new SqlFixture(options);return Success(await Controller(db).AssignTable(new BookingAssignRequest {BookingId=id,TableId=1}, config));}
        var assignments=new[]{Assign(first),Assign(second)};gate.SetResult();var assigned=await Task.WhenAll(assignments);
        if(assigned.Count(x=>x)!=1)throw new Exception("Expected exactly one concurrent assignment");
        var winner=assigned[0]?first:second;
        // Assignment is tested tomorrow; check-in must use an appointment within
        // the current arrival window, rather than bypass the early-arrival guard.
        await using(var db=new SqlFixture(options))
        {
            var booking=await db.tblBooking.SingleAsync(b=>b.IdBooking==winner);
            var now=BookingSchedule.VietnamNow;
            booking.BookingDate=now.Date;booking.TimeSlot=now.ToString("HH:mm");
            await db.SaveChangesAsync();
        }
        async Task<bool> CheckIn(){await using var db=new SqlFixture(options);return Success(await Controller(db).CheckIn(winner));}
        var arrivals=await Task.WhenAll(CheckIn(),CheckIn());
        if(arrivals.Any(x=>!x))throw new Exception("Repeated same Booking check-in should be idempotent");
        await using(var db=new SqlFixture(options))
        {
            if(await db.tblBooking.CountAsync(b=>b.IdTable==1)!=1 || await db.tblOrder.CountAsync()!=0 ||
                !await db.tblBooking.AnyAsync(b=>b.IdBooking==winner&&b.IdStatus==2&&b.ServiceStartedAtUtc!=null))
                throw new Exception("Concurrent writers created duplicate occupancy or an empty Order");
        }
        File.WriteAllText("docs/BookingTableConcurrencyEvidence.json",JsonSerializer.Serialize(new {CapturedAtUtc=DateTime.UtcNow,
            Server=@"(localdb)\MSSQLLocalDB",Database=database,ProductionAccess=false,ConcurrentAssignments=assigned,
            RepeatedCheckIn=arrivals,OccupiedTables=1,OrdersCreated=0,EnsureCreated=false,Migrate=false,Seeder=false,FixtureRetained=true},new JsonSerializerOptions {WriteIndented=true}));
        Console.WriteLine("PASS: real SQL concurrent table assignment and repeated check-in; one occupant, zero empty Orders. Fixture retained.");
    }
    private sealed class SqlFixture(DbContextOptions<KDContext> options):KDContext(options)
    {
        protected override void OnModelCreating(ModelBuilder model)
        {
            base.OnModelCreating(model);
            foreach(var type in new[]{typeof(tblRole),typeof(tblUser),typeof(tblCustomer),typeof(tblBranch),typeof(tblArea),typeof(tblTable),typeof(tblBooking_status),typeof(tblTable_status)})
                foreach(var key in model.Entity(type).Metadata.FindPrimaryKey()!.Properties)
                {key.ValueGenerated=ValueGenerated.Never;key.SetValueGenerationStrategy(SqlServerValueGenerationStrategy.None);}
        }
    }
    private sealed class FixtureUrl:IUrlHelper
    {
        public ActionContext ActionContext {get;}=new();
        public string? Action(Microsoft.AspNetCore.Mvc.Routing.UrlActionContext actionContext)=>"/fixture";
        public string? Content(string? path)=>path;
        public bool IsLocalUrl(string? url)=>url?.StartsWith('/')==true;
        public string? Link(string? routeName,object? values)=>"/fixture";
        public string? RouteUrl(Microsoft.AspNetCore.Mvc.Routing.UrlRouteContext routeContext)=>"/fixture";
    }
}
