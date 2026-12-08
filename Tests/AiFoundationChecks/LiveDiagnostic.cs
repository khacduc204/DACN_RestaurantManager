using System.Net;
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

internal static class LiveDiagnostic
{
    public static async Task RunAsync()
    {
        // Existing task-owned SQL fixture only. No schema changes or original data edits.
        const string name="KD_AiFoundation_Test_cd39245fe3ef4c1790152ecb24480894";
        var cs=new SqlConnectionStringBuilder{DataSource=@"(localdb)\MSSQLLocalDB",InitialCatalog=name,IntegratedSecurity=true,TrustServerCertificate=true,Pooling=false};
        await using(var c=new SqlConnection(cs.ConnectionString)){await c.OpenAsync();await using var command=c.CreateCommand();command.CommandText="SELECT DB_NAME(),CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName'))";await using var r=await command.ExecuteReaderAsync();await r.ReadAsync();if(r.GetString(0)!=name||!r.GetString(1).StartsWith("LOCALDB#",StringComparison.OrdinalIgnoreCase))throw new Exception("Unsafe test target");}
        var config=new ConfigurationBuilder().AddJsonFile(Path.Combine(Directory.GetCurrentDirectory(),"appsettings.json"),optional:true).AddJsonFile(Path.Combine(Directory.GetCurrentDirectory(),"appsettings.Development.json"),optional:true).AddUserSecrets(typeof(KDContext).Assembly).AddEnvironmentVariables().Build();
        var options=new GeminiOptions();config.GetSection("Gemini").Bind(options);
        Console.WriteLine($"Live diagnostic: LocalDB={name}; Enabled={options.Enabled}; KeyPresent={!string.IsNullOrWhiteSpace(options.ApiKey)}; Model={options.Model}. No key or request text logged.");
        using var wire=new DiagnosticWire();using var http=new HttpClient(wire){Timeout=TimeSpan.FromSeconds(20)};var gemini=new GeminiClient(http,Options.Create(options));
        if(!gemini.Ready)throw new Exception("BLOCKED: key or feature configuration missing");
        var dbOptions=new DbContextOptionsBuilder<KDContext>().UseSqlServer(cs.ConnectionString).Options;
        await using var db=new KDContext(dbOptions);
        if(!await db.tblUser.AnyAsync(u=>u.IdUser==1&&u.UserName=="ai-owner"&&u.IsActive)||!await db.Combos.AnyAsync(c=>c.Name=="Combo giao"))throw new Exception("Owned fixture marker missing");
        var service=new AiChatService(db,new AccessControl(db,config),gemini,new RestaurantAiTools(db,new PromotionCatalogService(db)),new AiRequestGate());
        var caller=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,"1"),new(ClaimTypes.Role,"Customer")],"isolated-live-ai"));
        var id=await service.CreateAsync(caller,default);Console.WriteLine("New isolated conversation="+id);
        try
        {
            var reply=await service.SendAsync(caller,new AiChatRequest{ConversationId=id,RequestId=Guid.NewGuid(),Text="Tư vấn Combo và khuyến mãi",BranchId=1,OrderType=OrderType.Delivery,People=4,Budget=500000},default);
            if(string.IsNullOrWhiteSpace(reply.Text)||reply.Products.Count==0||!reply.Products.Any(p=>p.Combo))throw new Exception("Incomplete real AI reply/catalog DTO");
            var json=JsonSerializer.SerializeToElement(reply,new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if(!json.TryGetProperty("text",out _)||json.GetProperty("products").GetArrayLength()==0)throw new Exception("Invalid reply DTO");
            await using var verify=new KDContext(dbOptions);var rows=await verify.AiMessages.AsNoTracking().Where(m=>m.ConversationId==id).OrderBy(m=>m.Id).ToListAsync();
            if(rows.Count!=2||rows[0].Role!=1||rows[1].Role!=2||rows[1].Content!=reply.Text)throw new Exception("Real reply was not persisted correctly");
            var read=new AiChatService(verify,new AccessControl(verify,config),gemini,new RestaurantAiTools(verify,new PromotionCatalogService(verify)),new AiRequestGate());
            var history=JsonSerializer.SerializeToElement(await read.HistoryAsync(caller,id,default),new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if(history.GetProperty("messages").GetArrayLength()!=2)throw new Exception("History load mismatch");
            Console.WriteLine($"PASS REAL E2E: AiChatService -> GeminiClient -> Gemini API -> catalog DTO products={reply.Products.Count}, promotions={reply.Promotions?.Count??0} -> two SQL messages -> new-DbContext HistoryAsync rows={history.GetProperty("messages").GetArrayLength()}; output chars={reply.Text.Length}. No business data written.");
        }
        catch(AiUnavailable ex){Console.WriteLine("LIVE E2E BLOCKED: "+ex.Message);Console.WriteLine("PersistedMessages="+await db.AiMessages.CountAsync(m=>m.ConversationId==id));Environment.ExitCode=1;}
    }
    private sealed class DiagnosticWire:DelegatingHandler
    {
        public DiagnosticWire():base(new HttpClientHandler{AllowAutoRedirect=false}){}
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct)
        {
            if(r.RequestUri?.Host!="generativelanguage.googleapis.com")throw new Exception("Wrong provider host");
            var path=Path.Combine(Path.GetTempPath(),"KD_AiDiag_20261206_budget.txt");
            using(var file=new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))
            {
                using var reader=new StreamReader(file,leaveOpen:true);var text=await reader.ReadToEndAsync(ct);var count=int.TryParse(text,out var n)?n:0;
                if(count>=5)throw new AiUnavailable("BLOCKED: five real Gemini requests already used; no retry.");
                file.SetLength(0);file.Position=0;using var writer=new StreamWriter(file,leaveOpen:true);await writer.WriteAsync((count+1).ToString());await writer.FlushAsync(ct);Console.WriteLine("Gemini real request number="+(count+1));
            }
            var response=await base.SendAsync(r,ct);
            var body=await response.Content.ReadAsStringAsync(ct);string code="";bool additional=false,empty=false;
            try{using var json=JsonDocument.Parse(body);if(json.RootElement.TryGetProperty("error",out var e)){code=e.TryGetProperty("status",out var s)?s.GetString()??"":"";var msg=e.TryGetProperty("message",out var m)?m.GetString()??"":"";additional=msg.Contains("additionalProperties",StringComparison.OrdinalIgnoreCase);empty=msg.Contains("properties",StringComparison.OrdinalIgnoreCase)&&msg.Contains("empty",StringComparison.OrdinalIgnoreCase);}}catch(JsonException){}
            Console.WriteLine($"Provider HTTP={(int)response.StatusCode}; Code={code}; MentionsAdditionalProperties={additional}; EmptyPropertiesError={empty}. Raw payload/response NOT logged.");
            if(response.IsSuccessStatusCode)
            {
                using var json=JsonDocument.Parse(body);
                if(json.RootElement.TryGetProperty("candidates",out var list))foreach(var candidate in list.EnumerateArray())if(candidate.TryGetProperty("content",out var content)&&content.TryGetProperty("parts",out var parts))foreach(var part in parts.EnumerateArray())if(part.TryGetProperty("functionCall",out var call))
                {
                    var known=call.TryGetProperty("name",out var function)&&RestaurantAiTools.Allowed.Contains(function.GetString());
                    var kind=call.TryGetProperty("args",out var a)?a.ValueKind:JsonValueKind.Undefined;
                    Console.WriteLine($"Tool metadata: KnownFunction={known}; ArgsKind={kind}; ArgumentCount={(kind==JsonValueKind.Object?a.EnumerateObject().Count():0)}");
                }
            }
            return response;
        }
    }
}
