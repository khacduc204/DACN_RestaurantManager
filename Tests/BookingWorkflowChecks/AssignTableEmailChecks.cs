using System.Security.Claims;
using System.Text.Json;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

internal static class AssignTableEmailChecks
{
    public static async Task<int> RunAsync(DbContextOptions<KDContext> options, IConfiguration config, Func<Task<int>> seed)
    {
        var count=0;
        void Check(bool ok,string name){if(!ok)throw new Exception("Assignment/email: "+name);count++;Console.WriteLine("PASS: assignment/email "+name);}
        var policy=Options.Create(new BookingWorkflowOptions{SelfCancelEnabled=true,LegacyBookingHighWatermark=1000,OutboxWorkerEnabled=true,MaxEmailAttempts=3,EmailTimeoutSeconds=5});
        MomoSettlementService Settlement(KDContext db)=>new(db,new NoNetworkMomo(),new NoPoints());
        var admin=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,"11"),new(ClaimTypes.Role,"Admin")],"isolated-controller"));
        async Task<bool> Assign(int id,int table)
        {
            await using var db=new Fixture(options);
            using var services=new ServiceCollection().AddSingleton<IConfiguration>(config).BuildServiceProvider();
            var controller=new BookingsController(db,NullLogger<BookingsController>.Instance,new NoNotifications(),Settlement(db))
                {ControllerContext=new(){HttpContext=new DefaultHttpContext{User=admin,RequestServices=services}}};
            var result=await controller.AssignTable(new(){BookingId=id,TableId=table},config);
            return result is JsonResult json&&JsonSerializer.SerializeToElement(json.Value).GetProperty("success").GetBoolean();
        }
        async Task<string> Code(int id)
        {
            await using var db=new Fixture(options);
            var b=await db.tblBooking.Include(b=>b.Branch).SingleAsync(b=>b.IdBooking==id);
            return (await new BookingSelfCancellationService(db,Settlement(db),policy).EvaluateAsync(b)).Code;
        }
        var sender=new CaptureSender();
        // Drain only prior fixtures with a capture sender so the HostedService test has one ready message.
        for(var i=0;i<100;i++){await using var db=new Fixture(options);if(!await new BookingEmailDispatcher(db,sender,policy).DispatchOneAsync())break;}
        sender.Messages.Clear();sender.Bodies.Clear();
        await using(var db=new Fixture(options))
        {
            (await db.tblUser.FindAsync(20))!.IsActive=true; // HTTP inactive-account test is complete; fixture only.
            for(var i=10;i<=13;i++)db.Add(new tblTable{IdTable=i,IdArea=1,IdStatus=1,TableName="Email-"+i,isActive=true});
            await db.SaveChangesAsync();
        }
        var assigned=await seed();
        Check(await Assign(assigned,10),"real AssignTable controller commits");
        Guid eventId;
        await using(var db=new Fixture(options))
        {
            var b=await db.tblBooking.FindAsync(assigned);
            var c=await db.BookingConfirmations.SingleAsync(c=>c.BookingId==assigned);
            var mail=await db.BookingEmailOutbox.SingleAsync(e=>e.BookingId==assigned);
            eventId=mail.Id;
            Check(b!.IdTable==10&&c.FirstTableId==10&&c.ConfirmedByUserId==11&&c.ConfirmedAtUtc!=default&&
                mail.EventType==BookingEmailEvent.AssignedConfirmation&&mail.Status==OutboxState.Pending&&mail.AttemptCount==0,
                "fresh SQL: assignment, confirmation, one Pending Event1 committed together");
            Check(mail.Recipient==b.Email&&mail.HtmlBody.Contains("Email-10")&&mail.HtmlBody.Contains("Fixture")&&
                mail.Subject.Contains("#"+assigned)&&mail.HtmlBody.Contains(b.TimeSlot!)&&mail.HtmlBody.Contains("Số khách"),
                "snapshot recipient and template contain booking, branch, time, guests and real table");
            b.Email="changed-after-enqueue@example.invalid";
            await db.SaveChangesAsync();
        }
        Check(await Code(assigned)=="CONFIRMED","Pending email does not permit self-cancel");
        Check(await Assign(assigned,10),"repeated AssignTable accepted without new event");
        using(var services=new ServiceCollection().BuildServiceProvider())
        {
            using var disabledWorker=new BookingEmailWorker(services.GetRequiredService<IServiceScopeFactory>(),
                Options.Create(new BookingWorkflowOptions{OutboxWorkerEnabled=false}),NullLogger<BookingEmailWorker>.Instance);
            await disabledWorker.StartAsync(CancellationToken.None);await disabledWorker.StopAsync(CancellationToken.None);
        }
        await using(var db=new Fixture(options))Check((await db.BookingEmailOutbox.SingleAsync(e=>e.Id==eventId)).AttemptCount==0&&sender.Messages.Count==0,
            "disabled HostedService leaves committed Pending event unclaimed");
        // The real HostedService runs once with scoped SQL contexts and capture sender; no production Program.
        var delivered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        sender.OnSend=id=>{if(id==eventId)delivered.TrySetResult();};
        using(var services=new ServiceCollection().AddLogging().AddSingleton(policy).AddSingleton<IEmailSender>(sender)
            .AddScoped<KDContext>(_=>new Fixture(options)).AddScoped<BookingEmailDispatcher>().BuildServiceProvider())
        {
            using var worker=new BookingEmailWorker(services.GetRequiredService<IServiceScopeFactory>(),policy,NullLogger<BookingEmailWorker>.Instance);
            await worker.StartAsync(CancellationToken.None);
            try{await delivered.Task.WaitAsync(TimeSpan.FromSeconds(20));}
            finally{await worker.StopAsync(CancellationToken.None);}
        }
        sender.OnSend=null;
        await using(var db=new Fixture(options))
        {
            var mail=await db.BookingEmailOutbox.SingleAsync(e=>e.Id==eventId);
            Check(mail.Status==OutboxState.Sent&&mail.AttemptCount==1&&mail.LastAttemptAtUtc.HasValue&&mail.SentAtUtc.HasValue&&mail.LockedUntilUtc==null,
                "HostedService persists Sent only after capture send, with attempt/time/lease fields");
            Check(sender.Messages.Count(m=>m.Id==eventId)==1&&sender.Messages.Single(m=>m.Id==eventId).Recipient=="capture@example.invalid",
                "Worker sends original Booking.Email snapshot, not changed email or admin default");
            Check(await db.BookingEmailOutbox.CountAsync(e=>e.BookingId==assigned&&e.EventType==BookingEmailEvent.AssignedConfirmation)==1,
                "repeated assignment and Worker produce only one Event1");
        }
        Check(await Code(assigned)=="CONFIRMED","Sent does not change confirmation guard");
        Check(await Assign(assigned,11),"real controller transfers assigned booking");
        await using(var db=new Fixture(options))Check((await db.BookingConfirmations.FindAsync(assigned))!.FirstTableId==10&&
            await db.BookingEmailOutbox.CountAsync(e=>e.BookingId==assigned)==1,"transfer preserves original confirmation and does not enqueue another email");
        Check(await Code(assigned)=="CONFIRMED","transferred booking remains ineligible for self-cancel");

        var failed=await seed();Check(await Assign(failed,12),"prepare confirmed booking for SMTP failure");
        Guid failedId;
        await using(var db=new Fixture(options)){failedId=(await db.BookingEmailOutbox.SingleAsync(e=>e.BookingId==failed)).Id;}
        sender.Next=EmailDeliveryState.Failed;
        await using(var db=new Fixture(options))await new BookingEmailDispatcher(db,sender,policy).DispatchOneAsync();
        await using(var db=new Fixture(options))
        {
            var mail=await db.BookingEmailOutbox.SingleAsync(e=>e.Id==failedId);
            Check(mail.Status==OutboxState.Failed&&mail.AttemptCount==1&&!mail.SentAtUtc.HasValue&&
                (await db.tblBooking.FindAsync(failed))!.IdTable==12&&await db.BookingConfirmations.AnyAsync(c=>c.BookingId==failed),
                "SMTP failure preserves assignment and confirmation, never fakes Sent");
        }
        Check(await Code(failed)=="CONFIRMED","Failed email does not reopen self-cancel");
        await using(var db=new Fixture(options))await new BookingEmailDispatcher(db,sender,policy).RetryAsync(failedId,false);
        sender.Next=EmailDeliveryState.Sent;
        await using(var db=new Fixture(options))await new BookingEmailDispatcher(db,sender,policy).DispatchOneAsync();
        await using(var db=new Fixture(options))
        {
            var mail=await db.BookingEmailOutbox.SingleAsync(e=>e.Id==failedId);
            Check(mail.Status==OutboxState.Sent&&mail.AttemptCount==2&&await db.BookingEmailOutbox.CountAsync(e=>e.BookingId==failed)==1,
                "bounded explicit retry reuses Event1 and increments attempt");
        }
        var transferredBeforeSend=await seed();Check(await Assign(transferredBeforeSend,10)&&await Assign(transferredBeforeSend,13),"transfer before dispatch follows current policy");
        var calls=sender.Messages.Count;
        await using(var db=new Fixture(options))await new BookingEmailDispatcher(db,sender,policy).DispatchOneAsync();
        await using(var db=new Fixture(options))Check((await db.BookingEmailOutbox.SingleAsync(e=>e.BookingId==transferredBeforeSend)).Status==OutboxState.Suppressed&&
            await db.BookingEmailOutbox.CountAsync(e=>e.BookingId==transferredBeforeSend)==1&&sender.Messages.Count==calls,
            "existing stale-table snapshot policy suppresses pending email instead of sending stale table or duplicating");
        Check(await Code(transferredBeforeSend)=="CONFIRMED","suppressed stale-table email still does not reopen self-cancel");
        return count;
    }
}
