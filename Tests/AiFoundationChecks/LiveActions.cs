using System.Security.Claims;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.Services.Ai;
using KD_Restaurant.ViewModels;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

internal static class LiveActions
{
    public static async Task RunAsync(bool deliveryOnly=false)
    {
        var name=(await File.ReadAllTextAsync(Path.Combine(Path.GetTempPath(),"KD_AiP3_LastFixture.txt"))).Trim();
        if(!System.Text.RegularExpressions.Regex.IsMatch(name,@"^KD_AiFoundation_Test_[a-f0-9]{32}$"))throw new Exception("Unsafe fixture name");
        var cs=new SqlConnectionStringBuilder{DataSource=@"(localdb)\MSSQLLocalDB",InitialCatalog=name,IntegratedSecurity=true,TrustServerCertificate=true,Pooling=false};
        await using(var c=new SqlConnection(cs.ConnectionString)){await c.OpenAsync();await using var cmd=c.CreateCommand();cmd.CommandText="SELECT DB_NAME(),CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName'))";await using var r=await cmd.ExecuteReaderAsync();await r.ReadAsync();if(r.GetString(0)!=name||!r.GetString(1).StartsWith("LOCALDB#"))throw new Exception("Wrong SQL target");}
        var config=new ConfigurationBuilder().AddJsonFile(Path.Combine(Directory.GetCurrentDirectory(),"appsettings.json"),true).AddJsonFile(Path.Combine(Directory.GetCurrentDirectory(),"appsettings.Development.json"),true).AddUserSecrets(typeof(KDContext).Assembly).AddEnvironmentVariables().Build();
        var opts=new GeminiOptions();config.GetSection("Gemini").Bind(opts);
        using var wire=new Wire();using var http=new HttpClient(wire);var gemini=new GeminiClient(http,Options.Create(opts));
        if(!gemini.Ready)throw new Exception("BLOCKED: no configured Gemini key");
        var options=new DbContextOptionsBuilder<KDContext>().UseSqlServer(cs.ConnectionString).Options;
        var caller=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,"1"),new(ClaimTypes.Role,"Customer")],"synthetic-ai"));
        var session=new ActionSession();var gate=new AiRequestGate();Guid conversation;
        await using(var db=new Fixture(options)){if(!await db.tblUser.AnyAsync(u=>u.IdUser==1&&u.UserName=="ai-owner"&&u.IsActive))throw new Exception("Fixture marker missing");var c=new tblAiConversation{IdUser=1,CreatedAtUtc=DateTime.UtcNow,UpdatedAtUtc=DateTime.UtcNow};db.Add(c);await db.SaveChangesAsync();conversation=c.Id;}
        var questions=deliveryOnly?new[]{"Chuẩn bị giao ngay 1 Combo giao từ chi nhánh 1. Không áp dụng mã khuyến mãi. Hãy tạo đề xuất báo giá để tôi xác nhận, chưa tạo đơn."}:new[]{"Thêm 2 phần Gà nướng vào giỏ. Hãy tạo đề xuất để tôi xác nhận, không thực thi.","Chuẩn bị đặt bàn ngày 02/01/2099 lúc 12:00 cho 4 người tại chi nhánh 1. Hãy tạo đề xuất, chưa tạo đơn."};
        foreach(var question in questions)
        {
            await using var db=new Fixture(options);var membership=new MembershipService(db);var settlement=new MomoSettlementService(db,new NeverProvider(),membership);
            var promotions=new PromotionCatalogService(db,settlement);var delivery=new DeliveryOrderService(db,new AccessControl(db,config),membership,settlement,Options.Create(new PaymentLedgerOptions{Enabled=true}),TimeProvider.System);var action=new AiActionService(db,new AccessControl(db,config),promotions,settlement,delivery);
            var context=new DefaultHttpContext{User=caller};context.Features.Set<Microsoft.AspNetCore.Http.Features.ISessionFeature>(new ActionSessionFeature{Session=session});
            var service=new AiChatService(db,new AccessControl(db,config),gemini,new RestaurantAiTools(db,promotions),gate,action,new HttpContextAccessor{HttpContext=context});
            var result=await service.SendAsync(caller,new(){ConversationId=conversation,RequestId=Guid.NewGuid(),Text=question,BranchId=1,OrderType=deliveryOnly?OrderType.Delivery:OrderType.DineIn,People=4},default);
            await session.CommitAsync();
            Console.WriteLine($"REAL reply: proposals={result.Actions.Count}; products={result.Products.Count}; {result.Text}");
            if(result.Actions.Count==0)throw new Exception("BLOCKED: Gemini returned no structured proposal");
        }
        await using(var db=new Fixture(options)){if(await db.tblOrder.AnyAsync()||await db.tblBooking.AnyAsync()||session.GetString("Cart")!=null)throw new Exception("Unexpected execution before confirmation");}
        Console.WriteLine("PASS real Gemini -> AiChatService -> typed Function Calling -> SQL ActionPreview. No confirmation/business/provider writes; isolated LocalDB only.");
    }
    private sealed class Wire():DelegatingHandler(new HttpClientHandler{AllowAutoRedirect=false})
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            if(request.RequestUri?.Host!="generativelanguage.googleapis.com")throw new Exception("Wrong API host");
            var path=Path.Combine(Path.GetTempPath(),"KD_AiP3_RealBudget_20261206.txt");
            using(var file=new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))
            {using var reader=new StreamReader(file,leaveOpen:true);var text=await reader.ReadToEndAsync(ct);var count=int.TryParse(text,out var n)?n:0;if(count>=6)throw new AiUnavailable("BLOCKED: six real requests exhausted");file.SetLength(0);file.Position=0;using var writer=new StreamWriter(file,leaveOpen:true);await writer.WriteAsync((count+1).ToString());await writer.FlushAsync(ct);Console.WriteLine("Real Gemini request="+(count+1));}
            var response=await base.SendAsync(request,ct);Console.WriteLine("Gemini HTTP="+(int)response.StatusCode);return response;
        }
    }
}
