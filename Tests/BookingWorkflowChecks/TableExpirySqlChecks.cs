using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

internal static class TableExpirySqlChecks
{
    public static async Task RunAsync()
    {
        var name="KD_TableExpiry_Test_"+Guid.NewGuid().ToString("N");
        var cs=new SqlConnectionStringBuilder{DataSource=@"(localdb)\MSSQLLocalDB",InitialCatalog="master",IntegratedSecurity=true,TrustServerCertificate=true,Pooling=false};
        await using(var connection=new SqlConnection(cs.ConnectionString))
        {
            await connection.OpenAsync();await using var command=connection.CreateCommand();
            command.CommandText="SELECT COUNT(*) FROM sys.databases WHERE name=@name";command.Parameters.AddWithValue("@name",name);
            if(Convert.ToInt32(await command.ExecuteScalarAsync())!=0)throw new Exception("Fixture exists; do not overwrite");
            command.Parameters.Clear();command.CommandText=$"CREATE DATABASE [{name}]";await command.ExecuteNonQueryAsync();
        }
        cs.InitialCatalog=name;
        var options=new DbContextOptionsBuilder<KDContext>().UseSqlServer(cs.ConnectionString).Options;
        var now=BookingSchedule.VietnamNow;
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{["Security:SuperAdminUserIds:0"]="11"}).Build();
        using var services=new ServiceCollection().AddSingleton<IConfiguration>(config).BuildServiceProvider();
        var caller=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,"11"),new(ClaimTypes.Role,"Admin")],"fixture"));
        var count=0;void Check(bool ok,string label){if(!ok)throw new Exception(label);count++;Console.WriteLine("PASS: "+label);}
        int expiredId,servingId;
        await using(var db=new Fixture(options))
        {
            foreach(var batch in Regex.Split(db.Database.GenerateCreateScript(),@"(?im)^\s*GO\s*$").Where(b=>!string.IsNullOrWhiteSpace(b)))await db.Database.ExecuteSqlRawAsync(batch);
            db.AddRange(new tblRole{IdRole=1,RoleName="Admin"},new tblUser{IdUser=11,IdRole=1,UserName="synthetic",Password="fixture-only",IsActive=true},
                new tblBranch{IdBranch=1,BranchName="Fixture",IsActive=true},new tblArea{IdArea=1,IdBranch=1,AreaName="Fixture",isActive=true});
            for(var i=1;i<=3;i++){db.Add(new tblBooking_status{IdStatus=i,StatusName="Fixture "+i,isActive=true});db.Add(new tblTable_status{IdStatus=i,StatusName="Fixture "+i,isActive=true});}
            for(var i=1;i<=3;i++)db.Add(new tblTable{IdTable=i,IdArea=1,IdStatus=2,TableName="Fixture "+i,isActive=true});
            await db.SaveChangesAsync();
            tblBooking Reservation(int table,DateTime start)=>new(){IdBranch=1,IdTable=table,BookingDate=start.Date,TimeSlot=start.ToString("HH:mm"),IdStatus=1,isActive=true,NumberGuests=2};
            var expired=Reservation(1,now.AddMinutes(-121));var active=Reservation(2,now.AddMinutes(-30));
            var serving=Reservation(3,now.AddDays(-1));serving.IdStatus=2;serving.ServiceStartedAtUtc=DateTime.UtcNow.AddDays(-1);
            db.AddRange(expired,active,serving,Reservation(1,now.AddDays(1)));await db.SaveChangesAsync();expiredId=expired.IdBooking;servingId=serving.IdBooking;
        }
        await using(var db=new Fixture(options))
        {
            var c=new TablesController(db,NullLogger<TablesController>.Instance){ControllerContext=new(){HttpContext=new DefaultHttpContext{User=caller,RequestServices=services}}};
            c.TempData=new TempDataDictionary(c.HttpContext,new EmptyTempData());
            var page=await c.Index();var model=(TableManagementViewModel)((ViewResult)page).Model!;
            Check(model.Tables.Single(t=>t.Id==1).StatusId==1,"table GET renders expired booking empty despite future reservation");
            Check(model.Tables.Single(t=>t.Id==2).StatusId==2,"unexpired booking remains reserved");
            Check(model.Tables.Single(t=>t.Id==3).StatusId==3,"overnight serving is not released");
            Check(model.StatusCounters.Values.Sum()==3,"table counters agree with cards");
        }
        await using(var db=new Fixture(options))
        {
            Check((await db.tblTables.FindAsync(1))!.IdStatus==1&&(await db.tblTables.FindAsync(3))!.IdStatus==3,"fresh context confirms stored status synchronization");
            var expired=(await db.tblBooking.FindAsync(expiredId))!;
            Check(expired.isActive&&expired.IdStatus==1&&expired.IdTable==1&&expired.ServiceEndedAtUtc==null,"expiry does not cancel or rewrite Booking");
            Check(await TableAvailability.AvailableAsync(db,1,now.Date,now.ToString("HH:mm"),seating:true,branchId:1,guests:2),"expired table actually accepts walk-in/transfer");
            Check(!await TableAvailability.AvailableAsync(db,3,now.Date,now.ToString("HH:mm"),seating:true,branchId:1,guests:2),"overnight service blocks walk-in/transfer");
            var c=new BookingsController(db,NullLogger<BookingsController>.Instance,new NoNotifications(),new MomoSettlementService(db,new NoNetworkMomo(),new NoPoints()))
                {ControllerContext=new(){HttpContext=new DefaultHttpContext{User=caller,RequestServices=services}}};
            Check(await c.CheckIn(expiredId) is ConflictObjectResult,"controller rejects expired check-in");
            Check(await c.AssignTable(new BookingAssignRequest{BookingId=expiredId,TableId=1},config) is ConflictObjectResult,"controller rejects assigning expired reservation without rescheduling");
            Check(await db.BookingConfirmations.CountAsync()==0&&await db.BookingEmailOutbox.CountAsync()==0,"denied requests create no confirmation/email");
        }
        await using(var db=new Fixture(options))
        {
            await using(var tx=await PaymentTransaction.BeginAsync(db))
            {
                var b=(await db.tblBooking.FindAsync(servingId))!;b.ServiceEndedAtUtc=DateTime.UtcNow;
                await TableAvailability.RefreshAsync(db,3);await db.SaveChangesAsync();await tx.RollbackAsync();
            }
        }
        await using(var fresh=new Fixture(options))Check((await fresh.tblTables.FindAsync(3))!.IdStatus==3&&(await fresh.tblBooking.FindAsync(servingId))!.ServiceEndedAtUtc==null,"rollback preserves original service/table state");
        Console.WriteLine($"PASS: {count} table expiry SQL/controller checks. LocalDB fixture retained: {name}. No production/SMTP/provider access.");
    }
    private sealed class EmptyTempData:ITempDataProvider
    {
        public IDictionary<string,object> LoadTempData(HttpContext context)=>new Dictionary<string,object>();
        public void SaveTempData(HttpContext context,IDictionary<string,object> values){}
    }
}
