using System.Data.Common;
using System.Security.Claims;
using KD_Restaurant.Models;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;

// Explicit opt-in production smoke: SELECT projections only, no application startup or writes.
internal static class BookingCancellationSqlReadChecks
{
    public static async Task RunAsync()
    {
        var checks=0;
        void Check(bool value,string label){if(!value)throw new Exception("Read-only cancellation smoke: "+label);checks++;}
        var config=new ConfigurationBuilder().SetBasePath(Directory.GetCurrentDirectory()).AddJsonFile("appsettings.json")
            .AddJsonFile("appsettings.BranchAccess.json").Build();
        var connection=config.GetConnectionString("DefaultConnection")!;
        var target=new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connection);
        Check(target.DataSource.Equals(@"KHACDUC204\SQLEXPRESS",StringComparison.OrdinalIgnoreCase)&&target.InitialCatalog=="KD_Restaurant","configured target");
        await using var db=new KDContext(new DbContextOptionsBuilder<KDContext>().UseSqlServer(connection).AddInterceptors(new OnlySelect()).Options);
        Check((await db.Database.SqlQueryRaw<string>("SELECT DB_NAME() AS [Value]").SingleAsync())=="KD_Restaurant","live database");
        Check((await db.Database.SqlQueryRaw<string>("SELECT CAST(SERVERPROPERTY('ServerName') AS nvarchar(128)) AS [Value]").SingleAsync()).Equals(@"KHACDUC204\SQLEXPRESS",StringComparison.OrdinalIgnoreCase),"live server");
        Check(await db.Database.SqlQueryRaw<int>("SELECT CASE WHEN OBJECT_ID(N'dbo.BookingCancellation',N'U') IS NULL THEN 0 ELSE 1 END AS [Value]").SingleAsync()==1,"audit table exists");
        Check(await db.BookingCancellations.AsNoTracking().CountAsync()==0,"no audit backfill");
        var access=new AccessControl(db,config);
        ClaimsPrincipal Caller(int id,string role)=>new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,id.ToString()),new(ClaimTypes.Role,role)],"read-only-smoke"));
        foreach(var (id,role,expected) in new[]{(11,"Admin",new[]{1,2}),(14,"Manager",new[]{1,2}),(15,"Staff",new[]{1}),(17,"Staff",new[]{2})})
        {
            var caller=Caller(id,role);
            Check(await access.RouteAsync(caller,"Bookings","Details"),"Details permission "+id);
            Check(await access.RouteAsync(caller,"Bookings","History"),"History permission "+id);
            var branches=BookingBranchAccess.ReadableBranches(db,config,caller,PermissionKeys.BookingManagement);
            Check((await branches.OrderBy(b=>b.IdBranch).Select(b=>b.IdBranch).ToListAsync()).SequenceEqual(expected),"branch assignment "+id);
            // Reuse the exact source history scope. Projection deliberately excludes authentication
            // columns from both the cancellation actor and any legacy actor relations.
            var historyScope=typeof(BookingBranchAccess).GetMethod("ReadableBookingHistory",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Source history scope method not found.");
            var readable=(IQueryable<tblBooking>)historyScope.Invoke(null,new object[]{db,branches})!;
            var projection=readable.Select(b=>new {
                b.IdBooking,b.IdBranch,b.IdStatus,b.isActive,
                HasAudit=b.Cancellation!=null,
                CancelledAt=b.Cancellation==null?(DateTime?)null:b.Cancellation.CancelledAtUtc,
                Reason=b.Cancellation==null?null:b.Cancellation.Reason,
                Actor=b.Cancellation==null?null:b.Cancellation.CancelledByUser.UserName,
                LegacyEvents=b.tblOrder.SelectMany(o=>o.Cancellations).Count()
            });
            var sql=projection.ToQueryString();
            Check(sql.Contains("[BookingCancellation]")&&!sql.Contains("[Password]"),"source relationship SQL, no authentication columns "+id);
            var details=await projection.OrderBy(b=>b.IdBooking).ToListAsync();
            Check(details.Count>0&&details.All(b=>b.IdBranch.HasValue&&expected.Contains(b.IdBranch.Value)),"Details relationship reads and scope "+id);
            var today=DateTime.UtcNow.AddHours(7).Date;
            var history=await readable.Where(b=>!b.isActive||b.IdStatus==3||b.IdStatus==4||b.BookingDate.Date<today)
                .Select(b=>new {b.IdBooking,HasAudit=b.Cancellation!=null,LegacyEvents=b.tblOrder.SelectMany(o=>o.Cancellations).Count()}).ToListAsync();
            Check(history.Count>0,"History relationship reads "+id);
            var outside=await db.tblBooking.AsNoTracking().Where(b=>b.IdBranch!=null&&!expected.Contains(b.IdBranch.Value)).Select(b=>(int?)b.IdBooking).FirstOrDefaultAsync();
            if(outside.HasValue)Check(!await readable.AnyAsync(b=>b.IdBooking==outside.Value),"foreign Booking ID excluded "+id);
            if(id==11)
            {
                Check(details.Any(b=>b.IdStatus==1&&b.isActive),"existing not-cancelled Booking read");
                Check(details.Any(b=>b.IdStatus==3&&!b.isActive),"existing cancelled Booking read without invented audit");
                Check(details.Any(b=>b.IdStatus==4&&!b.isActive),"finished Booking read");
                Check(details.Sum(b=>b.LegacyEvents)>0,"legacy Order cancellation history retained");
            }
            Console.WriteLine($"READ ONLY caller {id}/{role}: Details projection {details.Count} Booking; History projection {history.Count}; legacy events {details.Sum(b=>b.LegacyEvents)}; audit rows {details.Count(b=>b.HasAudit)}.");
        }
        var customer=await db.tblUser.AsNoTracking().Where(u=>u.IsActive&&u.Role!=null&&u.Role.RoleName=="Customer").Select(u=>(int?)u.IdUser).FirstOrDefaultAsync();
        Check(customer.HasValue,"existing Customer available for permission check");
        Check(!await access.RouteAsync(Caller(customer!.Value,"Customer"),"Bookings","Details"),"Customer denied Details");
        Check(!await access.RouteAsync(Caller(customer.Value,"Customer"),"Bookings","History"),"Customer denied History");
        Check(!await access.RouteAsync(Caller(customer.Value,"Customer"),"Bookings","Cancel"),"Customer denied Cancel");
        Console.WriteLine($"PASS: {checks} production SELECT-only cancellation smoke checks. No real login, Booking cancellation, schema initialization or business writes.");
    }
    private sealed class OnlySelect:DbCommandInterceptor
    {
        private static void Validate(DbCommand command)
        {
            if(!command.CommandText.TrimStart().StartsWith("SELECT",StringComparison.OrdinalIgnoreCase)||command.CommandText.Contains("[Password]",StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Only SELECT projections without authentication columns are permitted.");
        }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,CommandEventData data,InterceptionResult<DbDataReader> result,CancellationToken token=default)
        {Validate(command);return base.ReaderExecutingAsync(command,data,result,token);}
        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command,CommandEventData data,InterceptionResult<DbDataReader> result)
        {Validate(command);return result;}
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,CommandEventData data,InterceptionResult<int> result,CancellationToken token=default)=>throw new InvalidOperationException("Non-query commands prohibited.");
        public override InterceptionResult<int> NonQueryExecuting(DbCommand command,CommandEventData data,InterceptionResult<int> result)=>throw new InvalidOperationException("Non-query commands prohibited.");
        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command,CommandEventData data,InterceptionResult<object> result,CancellationToken token=default)
        {Validate(command);return base.ScalarExecutingAsync(command,data,result,token);}
        public override InterceptionResult<object> ScalarExecuting(DbCommand command,CommandEventData data,InterceptionResult<object> result)
        {Validate(command);return result;}
    }
}
