using System.Text.Json;
using KD_Restaurant.Options;
using KD_Restaurant.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

internal static class SmtpProductionCheck
{
 public static async Task RunAsync()
 {
    // Explicitly authorized single SMTP test. No SQL connection or Booking event.
    const string receipt="docs/BookingWorkflowSmtpTest.json";
    string? User(string key)=>Environment.GetEnvironmentVariable("Smtp__"+key,EnvironmentVariableTarget.User);
    var o=new SmtpOptions{Host=User("Host")??"",Port=int.TryParse(User("Port"),out var port)?port:0,EnableSsl=bool.TryParse(User("EnableSsl"),out var tls)&&tls,
        UserName=User("UserName"),Password=User("Password"),FromEmail=User("FromEmail"),FromName=User("FromName"),Timeout=30000};
    if(o.Host!="smtp.gmail.com"||o.Port!=587||!o.EnableSsl||string.IsNullOrWhiteSpace(o.UserName)||string.IsNullOrWhiteSpace(o.Password)||
        !string.Equals(o.UserName,o.FromEmail,StringComparison.OrdinalIgnoreCase)||!o.UserName.EndsWith("@gmail.com",StringComparison.OrdinalIgnoreCase)||o.FromName!="KD_Restaurant")
        throw new InvalidOperationException("SMTP User configuration invalid; nothing sent. Credentials are not printed.");
    var recipient=Environment.GetEnvironmentVariable("KD_SMTP_TEST_RECIPIENT");
    if(!System.Net.Mail.MailAddress.TryCreate(recipient,out var address)||address.Address!=recipient)
        throw new InvalidOperationException("Set KD_SMTP_TEST_RECIPIENT to the approved test recipient.");
    var id=Guid.NewGuid();var attempt=new {AttemptId=id,StartedAtUtc=DateTime.UtcNow,Status="ATTEMPT_STARTED_DO_NOT_REPLAY",Recipient="[redacted]",PasswordLogged=false};
    using(var stream=new FileStream(receipt,FileMode.CreateNew,FileAccess.Write,FileShare.None))await JsonSerializer.SerializeAsync(stream,attempt);
    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
    EmailDeliveryResult result;
    try{result=await new SmtpEmailSender(Options.Create(o),NullLogger<SmtpEmailSender>.Instance).SendOutboxAsync(id,recipient,
        "[KD_Restaurant] Kiểm tra cấu hình Gmail SMTP",
        "<h1>KD_Restaurant</h1><p>Đây là email kiểm tra hệ thống KD_Restaurant theo yêu cầu của chủ dự án. Thư này không tạo Booking, Order, Payment hoặc giao dịch hoàn tiền.</p>",timeout.Token);}
    catch{result=new(EmailDeliveryState.NeedsReview,"SMTP_TEST_OUTCOME_UNKNOWN");}
    var final=new {AttemptId=id,CompletedAtUtc=DateTime.UtcNow,Status=result.State.ToString(),result.ErrorCode,Host=o.Host,Port=o.Port,StartTls=o.EnableSsl,
        SenderName=o.FromName,SenderMasked=o.UserName[..Math.Min(2,o.UserName.IndexOf('@'))]+"***@gmail.com",Recipient="[redacted]",PasswordLogged=false,
        SmtpAccepted=result.State==EmailDeliveryState.Sent,InboxVerified=false};
    await File.WriteAllTextAsync(receipt,JsonSerializer.Serialize(final,new JsonSerializerOptions{WriteIndented=true}));
    Console.WriteLine(result.State==EmailDeliveryState.Sent?"PASS: exactly one SMTP test accepted by Gmail; inbox delivery NOT verified.":"STOP: SMTP test not confirmed; worker must remain disabled. Do not replay automatically.");
    if(result.State!=EmailDeliveryState.Sent)Environment.ExitCode=1;
 }
}
