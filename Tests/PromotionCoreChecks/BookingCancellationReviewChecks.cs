using System.Security.Claims;
using System.Text.RegularExpressions;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Migrations;
using KD_Restaurant.Models;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

internal static class BookingCancellationReviewChecks
{
    public static async Task RunAsync()
    {
        var checks = 0;
        void Check(bool value, string label) { if (!value) throw new Exception("BookingCancellation: " + label); checks++; }
        using (var sql = new KDContext(new DbContextOptionsBuilder<KDContext>()
                   .UseSqlServer("Server=cancellation.invalid;Database=NeverConnect;Integrated Security=True").Options))
        {
            var entity = sql.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(BookingCancellation))!;
            Check(entity.GetTableName() == "BookingCancellation" && (entity.GetSchema() ?? "dbo") == "dbo", "effective mapped table, not DbSet name");
            Check(entity.FindPrimaryKey()!.Properties.Single().Name == "BookingId", "one audit per Booking");
            Check(entity.FindProperty("BookingId")!.ValueGenerated == ValueGenerated.Never, "FK primary key not identity");
            Check(entity.FindProperty("Reason")!.GetMaxLength() == 255 && entity.FindProperty("Reason")!.IsNullable, "nullable reason 255");
            Check(entity.FindProperty("CancelledAtUtc")!.GetColumnType() == "datetime2" && !entity.FindProperty("CancelledAtUtc")!.IsNullable, "required UTC timestamp");
            Check(entity.GetForeignKeys().Count() == 2 && entity.GetForeignKeys().All(f => f.DeleteBehavior == DeleteBehavior.Restrict), "both FK restrict");
            Check(entity.GetIndexes().Single().Properties.Single().Name == "CancelledByUserId" && !entity.GetIndexes().Single().IsUnique, "actor index");
            Check(!entity.GetCheckConstraints().Any() && entity.GetProperties().All(p => p.FindAnnotation(RelationalAnnotationNames.DefaultValue) == null && p.GetDefaultValueSql() == null), "no invented CHECK/default");
            var migration = new AddBookingCancellation();
            var table = migration.UpOperations.OfType<CreateTableOperation>().Single();
            Check(table.Name == "BookingCancellation" && table.Columns.Count == 4 && table.ForeignKeys.Count == 2, "existing migration defines required audit schema");
            Check(migration.UpOperations.Count == 2 && migration.UpOperations.OfType<CreateIndexOperation>().Count() == 1, "migration operations inspected, never applied");
            var query = sql.tblBooking.Include(b => b.Cancellation).ThenInclude(c => c!.CancelledByUser).Where(b => b.IdBooking == 1).ToQueryString();
            Check(query.Contains("LEFT JOIN [BookingCancellation]") && !query.Contains("IdStatus] = 3"), "even non-cancelled Booking query references audit table");
            Check(sql.Database.GetDbConnection().State == System.Data.ConnectionState.Closed, "model/translation checks opened no SQL connection");
        }
        var ddl = File.ReadAllText("docs/sql/KD_Restaurant_BookingCancellation_Review.sql");
        var statements = Regex.Replace(ddl, @"--[^\r\n]*", "");
        Check(!Regex.IsMatch(statements, @"(?im)^\s*GO\b"), "single batch, no transaction-splitting GO");
        Check(Regex.Matches(statements, @"(?i)\bBEGIN TRANSACTION\b").Count == 1 && Regex.Matches(statements, @"(?i)\bCOMMIT TRANSACTION\b").Count == 1, "one DDL transaction");
        Check(statements.Contains("BEGIN CATCH") && statements.Contains("IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;") && statements.Contains("THROW;"), "rollback and original error propagated");
        Check(!Regex.IsMatch(statements, @"(?im)^\s*(INSERT|UPDATE|DELETE|MERGE|DROP|ALTER|EXEC(?:UTE)?)\b") && !statements.Contains("__EFMigrationsHistory"), "no data/history writes, alteration, deletion, or dynamic execution");
        Check(Regex.Matches(statements, @"(?i)\bCREATE TABLE\b\s+\[").Count == 1 && statements.Contains("[dbo].[BookingCancellation]"), "only new audit table");
        Check(statements.Contains("An object named BookingCancellation already exists") && statements.Contains("@@TRANCOUNT <> 0"), "missing/existing-object and outer-transaction guards");

        // Isolated logical store, no EnsureCreated, SQL schema, startup, Seeder or real notifications.
        var options = new DbContextOptionsBuilder<KDContext>().UseInMemoryDatabase("CancelReview-" + Guid.NewGuid())
            .ReplaceService<IDbContextTransactionManager, MemoryTransactions>().Options;
        await using var db = new KDContext(options);
        foreach (var (id, name) in new[] { (1,"Admin"),(2,"Manager"),(3,"Staff"),(4,"Customer") }) db.Add(new tblRole { IdRole=id,RoleName=name });
        foreach (var (id, role) in new[] { (11,1),(12,1),(14,2),(15,3),(17,3),(20,4) }) db.Add(new tblUser { IdUser=id,IdRole=role,UserName="fixture"+id,IsActive=true });
        foreach (var id in new[] {1,2,3}) db.Add(new tblBranch { IdBranch=id,BranchName="Branch"+id,IsActive=true });
        foreach (var pair in new[] {(12,1),(14,1),(14,2),(15,1),(17,2)}) db.Add(new tblUserBranch {IdUser=pair.Item1,IdBranch=pair.Item2,IsActive=true});
        foreach(var role in new[] {1,2,3}) foreach(var key in new[] {PermissionKeys.BookingManagement, PermissionKeys.BookingManagement+".cancel"})
            db.Add(new tblRolePermission {IdRole=role,PermissionKey=key,IsAllowed=true});
        db.AddRange(new tblBooking {IdBooking=1,IdBranch=1,IdStatus=1,isActive=true,BookingDate=DateTime.Today},
            new tblBooking {IdBooking=2,IdBranch=1,IdStatus=3,isActive=false,BookingDate=DateTime.Today},
            new tblBooking {IdBooking=3,IdBranch=1,IdStatus=3,isActive=false,BookingDate=DateTime.Today},
            new tblBooking {IdBooking=4,IdBranch=2,IdStatus=1,isActive=true,BookingDate=DateTime.Today},
            new tblBooking {IdBooking=5,IdBranch=1,IdStatus=4,isActive=false,BookingDate=DateTime.Today},
            new tblBooking {IdBooking=6,IdBranch=1,IdStatus=1,isActive=true,BookingDate=DateTime.Today});
        db.Add(new BookingCancellation {BookingId=2,CancelledByUserId=14,CancelledAtUtc=new(2026,11,27,1,0,0),Reason="Booking audit reason"});
        foreach(var (id, booking) in new[] {(31,3),(61,6),(62,6)}) db.Add(new tblOrder {IdOrder=id,IdBooking=booking,OrderDate=DateTime.Today,TotalAmount=0,OriginalAmount=0});
        db.Add(new tblOrder_cancelled {Id=100,IdOrder=31,CancelledBy=15,CancelledTime=DateTime.Today,Description="Legacy order reason"});
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var config = new ConfigurationManager(); config["Security:SuperAdminUserIds:0"]="11";
        var access = new AccessControl(db,config);
        using var provider = new ServiceCollection().AddSingleton<IConfiguration>(config).BuildServiceProvider();
        ClaimsPrincipal Caller(int id,string role) => new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,id.ToString()),new(ClaimTypes.Role,role)],"fixture"));
        BookingsController Controller(int id,string role) => new(db,NullLogger<BookingsController>.Instance,new SilentNotifications(),
            new MomoSettlementService(db,new LocalGateway(),new MembershipService(db)))
            {ControllerContext=new() {HttpContext=new DefaultHttpContext {User=Caller(id,role),RequestServices=provider}},Url=new LocalUrls(),
                TempData=new TempDataDictionary(new DefaultHttpContext(),new EmptyTempData())};
        async Task<BookingDetailViewModel> Detail(int id) => (BookingDetailViewModel)((ViewResult)await Controller(11,"Admin").Details(id,"/return")).Model!;
        var open = await Detail(1);
        Check(open.BookingCancellationAudit == null && open.OrderCancellationHistory.Count == 0 && open.ReturnUrl == "/return", "existing table without audit row is normal, not missing table");
        var cancelled = await Detail(2);
        Check(cancelled.BookingCancellationAudit?.Reason == "Booking audit reason" && cancelled.Booking.CancelledAt.HasValue, "booking-level audit without Order preserved");
        var legacy = await Detail(3);
        Check(legacy.OrderCancellationHistory.Single().Reason == "Legacy order reason" && legacy.BookingCancellationAudit == null && legacy.Booking.CancelledAt == null, "legacy Order history remains separate, not migrated or erased");
        Check((await Detail(5)).Booking.StatusId == 4, "finished Booking read preserved");
        Check(await Controller(11,"Admin").Details(6) is ViewResult, "read-only Booking overview accepts multiple Orders");
        Check(await Controller(11,"Admin").Details(6,orderId:61) is ViewResult, "explicit multiple-order selection preserved");
        foreach(var (id,role,booking,allowed) in new[] {(11,"Admin",4,true),(12,"Admin",4,false),(14,"Manager",4,true),(15,"Staff",1,true),(15,"Staff",4,false),(17,"Staff",1,false),(20,"Customer",1,false)})
        {
            var canRoute=await access.RouteAsync(Caller(id,role),"Bookings","Details");
            var result=await Controller(id,role).Details(booking);
            Check((canRoute && result is ViewResult)==allowed,"role/branch read " + id + "/" + booking);
        }
        var before=await db.BookingCancellations.CountAsync();
        Check(await Controller(15,"Staff").Cancel(new() {BookingId=4,Reason="foreign branch attempt"},config) is ObjectResult {StatusCode:403} && await db.BookingCancellations.CountAsync()==before, "foreign-branch cancellation rejected before mutation");
        Check(await Controller(14,"Manager").Cancel(new() {BookingId=1,Reason="  Accepted reason  "},config) is JsonResult, "existing cancellation workflow persists audit");
        var audit=await db.BookingCancellations.SingleAsync(c=>c.BookingId==1);
        Check(audit.CancelledByUserId==14 && audit.Reason==BookingCancellationPolicy.CustomerPrefix+"Accepted reason" && (DateTime.UtcNow-audit.CancelledAtUtc).Duration()<TimeSpan.FromMinutes(1), "actor/structured reason/UTC are written by source, no SQL default needed");
        Check(await Controller(14,"Manager").Cancel(new() {BookingId=1,Reason="Accepted reason"},config) is ConflictObjectResult && await db.BookingCancellations.CountAsync(c=>c.BookingId==1)==1, "repeat cancellation cannot duplicate audit");
        Console.WriteLine($"PASS: {checks} BookingCancellation model/script/source-workflow checks; isolated InMemory only. Production deployment status is verified separately.");
    }
    private sealed class LocalUrls : IUrlHelper
    {
        public ActionContext ActionContext {get;}=new();
        public string? Action(UrlActionContext context)=>"/Admin/Bookings";
        public string? Content(string? path)=>path;
        public bool IsLocalUrl(string? url)=>url=="/return";
        public string? Link(string? name,object? values)=>"/Admin/Bookings";
        public string? RouteUrl(UrlRouteContext context)=>"/Admin/Bookings";
    }
    private sealed class EmptyTempData : ITempDataProvider
    {
        public IDictionary<string,object> LoadTempData(HttpContext context)=>new Dictionary<string,object>();
        public void SaveTempData(HttpContext context,IDictionary<string,object> values) { }
    }
}
