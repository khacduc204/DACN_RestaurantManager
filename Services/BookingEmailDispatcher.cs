using KD_Restaurant.Models;
using KD_Restaurant.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
namespace KD_Restaurant.Services;

internal sealed record BookingEmailCandidate(Guid Id,int BookingId,DateTime CreatedAtUtc);

public sealed class BookingEmailDispatcher(KDContext db,IEmailSender sender,IOptions<BookingWorkflowOptions> options,
    ILogger<BookingEmailDispatcher>? logger=null)
{
    // Shared poll for delivery and explicit read-only runtime verification. It never claims a message.
    internal async Task<BookingEmailCandidate?> PeekAsync(CancellationToken ct=default)
    {
        var now=DateTime.UtcNow;
        var notBefore=options.Value.OutboxDispatchNotBeforeUtc;
        var eligible=db.BookingEmailOutbox.AsNoTracking().Where(x=>
            x.EventType==BookingEmailEvent.AssignedConfirmation||x.EventType==BookingEmailEvent.Cancellation);
        if(notBefore.HasValue)eligible=eligible.Where(x=>x.CreatedAtUtc>=notBefore.Value);
        // Poll only indexed queue fields. Do not sort/materialize recipient, subject and
        // nvarchar(max) body before a message is claimed. Separate status seeks preserve
        // the same FIFO/expired-lease policy without the Pending-or-Sending predicate.
        var pending=eligible.Where(x=>x.Status==OutboxState.Pending)
            .Select(x=>new{x.Id,x.BookingId,x.CreatedAtUtc});
        var expired=eligible.Where(x=>x.Status==OutboxState.Sending&&x.LockedUntilUtc<now)
            .Select(x=>new{x.Id,x.BookingId,x.CreatedAtUtc});
        return await pending.Concat(expired).OrderBy(x=>x.CreatedAtUtc)
            .Select(x=>new BookingEmailCandidate(x.Id,x.BookingId,x.CreatedAtUtc)).FirstOrDefaultAsync(ct);
    }
    public async Task<bool> DispatchOneAsync(CancellationToken ct=default)
    {
        var candidate=await PeekAsync(ct);
        if(candidate==null)return false;
        var now=DateTime.UtcNow;
        var notBefore=options.Value.OutboxDispatchNotBeforeUtc;
        tblBookingEmailOutbox claimed;
        await using(var tx=await PaymentTransaction.BeginAsync(db))
        {
            await PaymentTransaction.LockBookingAsync(db,candidate.BookingId);
            if(db.Database.IsSqlServer())await db.Database.ExecuteSqlInterpolatedAsync($"SELECT [Id] FROM dbo.tblBookingEmailOutbox WITH(UPDLOCK,HOLDLOCK) WHERE Id={candidate.Id}",ct);
            var mail=await db.BookingEmailOutbox.SingleAsync(x=>x.Id==candidate.Id,ct);await db.Entry(mail).ReloadAsync(ct);
            if(notBefore.HasValue&&mail.CreatedAtUtc<notBefore.Value)return true;
            if(mail.Status==OutboxState.Sending&&mail.LockedUntilUtc<now)
            {mail.Status=OutboxState.NeedsReview;mail.LockedUntilUtc=null;mail.LastErrorCode="LEASE_EXPIRED_OUTCOME_UNKNOWN";await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
                logger?.LogWarning("Booking Outbox {OutboxId}: lease expired; outcome unknown, manual review required.",mail.Id);return true;}
            if(mail.Status!=OutboxState.Pending)return true;
            var booking=await db.tblBooking.AsNoTracking().SingleAsync(b=>b.IdBooking==mail.BookingId,ct);
            if(mail.EventType==BookingEmailEvent.AssignedConfirmation&&(!booking.CheckoutCompleted||!booking.isActive||booking.IdStatus==3||
                !await db.BookingConfirmations.AnyAsync(c=>c.BookingId==mail.BookingId&&c.FirstTableId==booking.IdTable,ct)))
            {mail.Status=OutboxState.Suppressed;mail.LastErrorCode="CONFIRMATION_NO_LONGER_CURRENT";await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);return true;}
            if(mail.EventType==BookingEmailEvent.Cancellation&&(booking.isActive||booking.IdStatus!=3))
            {mail.Status=OutboxState.Suppressed;mail.LastErrorCode="BOOKING_NOT_CANCELLED";await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);return true;}
            if(mail.AttemptCount>=Math.Clamp(options.Value.MaxEmailAttempts,1,5))
            {mail.Status=OutboxState.Failed;mail.LastErrorCode="ATTEMPT_LIMIT";await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);return true;}
            mail.Status=OutboxState.Sending;mail.AttemptCount++;mail.LastAttemptAtUtc=now;mail.LockedUntilUtc=now.AddMinutes(3);
            await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);claimed=mail;
        }
        logger?.LogInformation("Booking Outbox {OutboxId}: claimed event {EventType}, attempt {AttemptCount}; sending committed snapshot.",
            claimed.Id,(byte)claimed.EventType,claimed.AttemptCount);
        EmailDeliveryResult outcome;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(options.Value.EmailTimeoutSeconds,5,120)));
        try{outcome=await sender.SendOutboxAsync(claimed.Id,claimed.Recipient,claimed.Subject,claimed.HtmlBody,timeout.Token);}
        catch{outcome=new(EmailDeliveryState.NeedsReview,"SENDER_OUTCOME_UNKNOWN");}
        // Do not cancel the receipt write when the sender timeout/shutdown token fires.
        await using(var tx=await PaymentTransaction.BeginAsync(db))
        {
            await PaymentTransaction.LockBookingAsync(db,claimed.BookingId);
            var mail=await db.BookingEmailOutbox.SingleAsync(x=>x.Id==claimed.Id);await db.Entry(mail).ReloadAsync();
            if(mail.Status!=OutboxState.Sending)return true;
            mail.Status=outcome.State switch{EmailDeliveryState.Sent=>OutboxState.Sent,EmailDeliveryState.Failed=>OutboxState.Failed,_=>OutboxState.NeedsReview};
            mail.SentAtUtc=outcome.State==EmailDeliveryState.Sent?DateTime.UtcNow:null;
            mail.LockedUntilUtc=null;mail.LastErrorCode=outcome.State==EmailDeliveryState.Sent?null:outcome.ErrorCode;
            await db.SaveChangesAsync();await tx.CommitAsync();
            logger?.LogInformation("Booking Outbox {OutboxId}: persisted delivery state {DeliveryState}, error code {ErrorCode}.",
                mail.Id,mail.Status,mail.LastErrorCode);
        }
        return true;
    }
    public async Task RetryAsync(Guid id,bool acknowledgeUnknown)
    {
        var item=await db.BookingEmailOutbox.AsNoTracking().SingleAsync(x=>x.Id==id);
        if(options.Value.OutboxDispatchNotBeforeUtc is DateTime boundary&&item.CreatedAtUtc<boundary)
            throw new InvalidOperationException("Thư cũ nằm trước mốc kích hoạt gửi tự động. Cần duyệt phạm vi gửi riêng; không tự đưa vào hàng đợi.");
        await using var tx=await PaymentTransaction.BeginAsync(db);await PaymentTransaction.LockBookingAsync(db,item.BookingId);
        var mail=await db.BookingEmailOutbox.SingleAsync(x=>x.Id==id);await db.Entry(mail).ReloadAsync();
        if(mail.Status is not(OutboxState.Failed or OutboxState.NeedsReview)||
            (mail.Status==OutboxState.NeedsReview&&!acknowledgeUnknown)||mail.AttemptCount>=Math.Clamp(options.Value.MaxEmailAttempts,1,5))
            throw new InvalidOperationException("Chỉ thử lại thư Failed hoặc NeedsReview đã xác nhận rủi ro, trong giới hạn số lần gửi. Không gửi lại Sent.");
        mail.Status=OutboxState.Pending;mail.LastErrorCode=null;mail.LockedUntilUtc=null;
        await db.SaveChangesAsync();await tx.CommitAsync();
    }
}
public sealed class BookingEmailWorker(IServiceScopeFactory scopes,IOptions<BookingWorkflowOptions> options,ILogger<BookingEmailWorker> logger,
    IConfiguration? configuration=null,IHostEnvironment? environment=null):BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var readOnly=configuration?.GetValue<bool>("Diagnostics:OutboxReadOnly")==true;
        if(readOnly&&environment?.IsDevelopment()!=true)throw new InvalidOperationException("Read-only polling diagnostics require Development.");
        if(readOnly)logger.LogWarning("Outbox read-only diagnostics: Worker remains enabled; polling only, no claim, state change or SMTP.");
        logger.LogInformation("Booking email worker started: Enabled={Enabled}, EmailEventTypes=1,2, PollSeconds=10, LeaseMinutes=3, MaxAttempts={MaxAttempts}, SendTimeoutSeconds={SendTimeoutSeconds}.",
            options.Value.OutboxWorkerEnabled,Math.Clamp(options.Value.MaxEmailAttempts,1,5),Math.Clamp(options.Value.EmailTimeoutSeconds,5,120));
        if(!options.Value.OutboxWorkerEnabled)
            logger.LogWarning("Booking email worker disabled by effective configuration; Pending messages will not be claimed by this instance.");
        if(options.Value.OutboxDispatchNotBeforeUtc is DateTime boundary)
            logger.LogWarning("Booking email worker dispatch boundary: {BoundaryUtc:O}. Earlier messages are retained for separate review and will not be sent automatically.",boundary);
        while(!stoppingToken.IsCancellationRequested)
        {
            if(options.Value.OutboxWorkerEnabled)
            {
                try
                {
                    await using var scope=scopes.CreateAsyncScope();
                    var dispatcher=scope.ServiceProvider.GetRequiredService<BookingEmailDispatcher>();
                    if(readOnly)
                    {
                        var timer=System.Diagnostics.Stopwatch.StartNew();
                        var candidate=await dispatcher.PeekAsync(stoppingToken);
                        logger.LogInformation("Outbox read-only poll PASS: {ElapsedMs} ms, CandidateFound={CandidateFound}; no claim or SMTP.",timer.ElapsedMilliseconds,candidate!=null);
                    }
                    else await dispatcher.DispatchOneAsync(stoppingToken);
                }
                catch(OperationCanceledException)when(stoppingToken.IsCancellationRequested){break;}
                catch(Microsoft.Data.SqlClient.SqlException ex)when(ex.Number==-2)
                {logger.LogError("Booking email worker SQL timeout: the current scope has been disposed; next poll uses a fresh context. Unclaimed messages stay Pending; an uncertain Sending lease requires review. No SMTP outcome is assumed.");}
                catch(Exception ex){logger.LogError("Booking email worker failed ({FailureType}); Pending/lease state retained for safe recovery. No exception payload or credentials logged.",ex.GetType().Name);}
            }
            try{await Task.Delay(TimeSpan.FromSeconds(10),stoppingToken);}catch(OperationCanceledException){break;}
        }
    }
}
