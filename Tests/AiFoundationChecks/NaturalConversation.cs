using System.Security.Claims;
using System.Text.Json;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.Services.Ai;
using KD_Restaurant.ViewModels;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

internal static class NaturalConversation
{
    internal static readonly string[] Questions=["Xin chào, bạn có thể giúp tôi những gì?","Tôi có 500k cho 4 người, tư vấn món ăn.","Tôi không thích món cay.","Nếu tăng lên 6 người thì sao?","Có Combo nào tiết kiệm hơn không?","Tôi muốn giao tận nơi."];
    public static async Task RunAsync()
    {
        const string fixture="KD_AiFoundation_Test_cd39245fe3ef4c1790152ecb24480894";
        var cs=new SqlConnectionStringBuilder{DataSource=@"(localdb)\MSSQLLocalDB",InitialCatalog=fixture,IntegratedSecurity=true,TrustServerCertificate=true,Pooling=false};
        await using(var sql=new SqlConnection(cs.ConnectionString))
        {
            await sql.OpenAsync();await using var cmd=sql.CreateCommand();cmd.CommandText="SELECT DB_NAME(),CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName'))";
            await using var rows=await cmd.ExecuteReaderAsync();await rows.ReadAsync();
            if(rows.GetString(0)!=fixture||!rows.GetString(1).StartsWith("LOCALDB#",StringComparison.OrdinalIgnoreCase))throw new Exception("Unsafe fixture target");
        }
        var cfg=new ConfigurationBuilder().AddJsonFile(Path.Combine(Directory.GetCurrentDirectory(),"appsettings.json"),true).AddJsonFile(Path.Combine(Directory.GetCurrentDirectory(),"appsettings.Development.json"),true).AddUserSecrets(typeof(KDContext).Assembly).AddEnvironmentVariables().Build();
        var opt=new GeminiOptions();cfg.GetSection("Gemini").Bind(opt);
        using var wire=new BudgetWire();using var http=new HttpClient(wire);var client=new GeminiClient(http,Options.Create(opt));
        if(!client.Ready)throw new Exception("BLOCKED: Gemini key/config missing");
        var dbOptions=new DbContextOptionsBuilder<KDContext>().UseSqlServer(cs.ConnectionString).Options;
        var gate=new AiRequestGate();var user=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,"1"),new(ClaimTypes.Role,"Customer")],"synthetic-ai"));
        AiChatService Service(KDContext db)=>new(db,new AccessControl(db,cfg),client,new RestaurantAiTools(db,new PromotionCatalogService(db)),gate);
        Guid id;
        await using(var db=new KDContext(dbOptions))
        {
            if(!await db.tblUser.AnyAsync(u=>u.IdUser==1&&u.UserName=="ai-owner"&&u.IsActive)||!await db.Combos.AnyAsync(c=>c.Name=="Combo giao"))throw new Exception("Fixture markers missing");
            id=await Service(db).CreateAsync(user,default);
        }
        Console.WriteLine("Isolated conversation="+id);
        for(var i=0;i<Questions.Length;i++)
        {
            await using var db=new KDContext(dbOptions);
            var answer=await Service(db).SendAsync(user,new(){ConversationId=id,RequestId=Guid.NewGuid(),Text=Questions[i]},default);
            if(string.IsNullOrWhiteSpace(answer.Text)||answer.Text.StartsWith("Sở thích:"))throw new Exception("Invalid conversational response");
            var state=answer.Context!;
            if(i==0&&(state.Budget!=null||state.People!=null))throw new Exception("Invented filter defaults");
            if(i>=1&&(state.Budget!=500000||state.People!=(i>=3?6:4)))throw new Exception("Context not retained across DbContexts");
            if(i==5&&state.OrderType!=OrderType.Delivery)throw new Exception("Delivery intent not retained");
            Console.WriteLine($"TURN {i+1}: products={answer.Products.Count}; budget={state.Budget}; people={state.People}; type={state.OrderType}; reply={answer.Text}");
        }
        await using(var verify=new KDContext(dbOptions))
        {
            var rows=await verify.AiMessages.AsNoTracking().Where(m=>m.ConversationId==id).OrderBy(m=>m.Id).ToListAsync();
            if(rows.Count!=12||!rows.Where(m=>m.Role==1).Select(m=>m.Content).SequenceEqual(Questions))throw new Exception("Natural question/history mismatch");
            var history=JsonSerializer.SerializeToElement(await Service(verify).HistoryAsync(user,id,default),new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if(history.GetProperty("messages").GetArrayLength()!=12)throw new Exception("History DTO mismatch");
        }
        Console.WriteLine("PASS REAL six-turn service/client/API/SQL/history. Synthetic catalog only; no Production, schema, business, SMTP or payment changes.");
    }
    private sealed class BudgetWire():DelegatingHandler(new HttpClientHandler{AllowAutoRedirect=false})
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            if(request.RequestUri?.Host!="generativelanguage.googleapis.com")throw new Exception("Wrong provider");
            var path=Path.Combine(Path.GetTempPath(),"KD_AiNaturalConversation_20261206_budget.txt");
            using(var file=new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))
            {
                using var reader=new StreamReader(file,leaveOpen:true);var raw=await reader.ReadToEndAsync(ct);var count=int.TryParse(raw,out var n)?n:0;
                if(count>=6)throw new AiUnavailable("BLOCKED: six real requests exhausted; no retry.");
                file.SetLength(0);file.Position=0;using var writer=new StreamWriter(file,leaveOpen:true);await writer.WriteAsync((count+1).ToString());await writer.FlushAsync(ct);
                Console.WriteLine("Real Gemini request="+(count+1));
            }
            var response=await base.SendAsync(request,ct);Console.WriteLine("Provider HTTP="+(int)response.StatusCode);return response;
        }
    }
}
