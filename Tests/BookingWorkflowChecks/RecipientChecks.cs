using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

internal static class RecipientChecks
{
 public static async Task RunAsync()
 {
    var name="KD_BookingEmailRouting_Test_"+Guid.NewGuid().ToString("N");
    var connection=new SqlConnectionStringBuilder{DataSource=@"(localdb)\MSSQLLocalDB",InitialCatalog="master",IntegratedSecurity=true,TrustServerCertificate=true,Pooling=false};
    await using(var master=new SqlConnection(connection.ConnectionString)){await master.OpenAsync();await using var cmd=master.CreateCommand();cmd.CommandText=$"CREATE DATABASE [{name}]";await cmd.ExecuteNonQueryAsync();}
    connection.InitialCatalog=name;var options=new DbContextOptionsBuilder<KDContext>().UseSqlServer(connection.ConnectionString).Options;
    int first,second;
    await using(var db=new Fixture(options))
    {
       foreach(var batch in System.Text.RegularExpressions.Regex.Split(db.Database.GenerateCreateScript(),@"(?im)^\s*GO\s*$"))if(!string.IsNullOrWhiteSpace(batch))await db.Database.ExecuteSqlRawAsync(batch);
       db.AddRange(new tblRole{IdRole=1,RoleName="Admin"},new tblUser{IdUser=11,IdRole=1,UserName="fixture",Password="fixture-only",IsActive=true},
          new tblBranch{IdBranch=1,BranchName="Fixture",IsActive=true},new tblArea{IdArea=1,IdBranch=1,AreaName="Fixture",isActive=true},new tblTable{IdTable=1,IdArea=1,TableName="Fixture",isActive=true},
          new tblBooking_status{IdStatus=1,StatusName="Reserved",isActive=true},new tblBooking_status{IdStatus=3,StatusName="Cancelled",isActive=true});
       await db.SaveChangesAsync();
       var a=new tblBooking{IdBranch=1,IdStatus=1,isActive=true,Email="alpha@example.invalid",BookingDate=new(2026,12,1),TimeSlot="18:30"};
       var b=new tblBooking{IdBranch=1,IdStatus=1,isActive=true,Email="beta@example.invalid",BookingDate=new(2026,12,2),TimeSlot="18:30"};db.AddRange(a,b);await db.SaveChangesAsync();first=a.IdBooking;second=b.IdBooking;
       foreach(var booking in new[]{a,b})
       {
          await using var tx=await db.Database.BeginTransactionAsync();await db.Entry(booking).Reference(x=>x.Branch).LoadAsync();
          var table=await db.tblTables.Include(t=>t.Area).SingleAsync();booking.IdTable=table.IdTable;
          await new BookingWorkflowJournal(db).ConfirmAsync(booking,table,11);await db.SaveChangesAsync();await tx.CommitAsync();
       }
       a.Email="changed@example.invalid";await db.SaveChangesAsync();
    }
    var capture=new RoutingSender();var policy=Options.Create(new BookingWorkflowOptions{MaxEmailAttempts=3});
    async Task Drain(){for(var i=0;i<8;i++){await using var db=new Fixture(options);if(!await new BookingEmailDispatcher(db,capture,policy).DispatchOneAsync())break;}}
    await Drain();
    Check(capture.To.SequenceEqual(new[]{"alpha@example.invalid","beta@example.invalid"}),"confirmation routes to two snapshotted Booking recipients, not updated Booking/default sender");
    await Drain();Check(capture.To.Count==2,"second worker pass does not send Sent events again");
    await using(var db=new Fixture(options))
    {
       foreach(var id in new[]{first,second})
       {
          await using var tx=await db.Database.BeginTransactionAsync();var booking=await db.tblBooking.Include(b=>b.Branch).SingleAsync(b=>b.IdBooking==id);
          booking.isActive=false;booking.IdStatus=3;await new BookingWorkflowJournal(db).EnqueueAsync(booking,BookingEmailEvent.Cancellation,null,false);await db.SaveChangesAsync();await tx.CommitAsync();
       }
    }
    await Drain();Check(capture.To.Skip(2).SequenceEqual(new[]{"changed@example.invalid","beta@example.invalid"}),"cancellation snapshots each Booking recipient at its own event time");
    Check(capture.To.All(x=>x.EndsWith("@example.invalid",StringComparison.Ordinal)),"capture-only recipient test; no real SMTP or Gmail recipient");
    Console.WriteLine("PASS: 4 focused recipient-routing checks, isolated LocalDB "+name+". No production connection or real email.");
 }
 private static void Check(bool value,string label){if(!value)throw new Exception("FAIL: "+label);Console.WriteLine("PASS: "+label);}
 private sealed class RoutingSender:IEmailSender
 {
    public List<string> To{get;}=[];
    public Task SendEmailAsync(string a,string b,string c,CancellationToken ct=default)=>throw new Exception("Direct SMTP forbidden");
    public Task<EmailDeliveryResult> SendOutboxAsync(Guid id,string to,string subject,string body,CancellationToken ct=default){To.Add(to);return Task.FromResult(new EmailDeliveryResult(EmailDeliveryState.Sent));}
 }
}
