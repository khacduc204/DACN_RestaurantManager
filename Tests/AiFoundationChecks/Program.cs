using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using KD_Restaurant.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.Services.Ai;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Options;

if(args.SequenceEqual(new[]{"--live-diagnostic"})){await LiveDiagnostic.RunAsync();return;}
if(args.SequenceEqual(new[]{"--live-conversation"})){await NaturalConversation.RunAsync();return;}
if(args.SequenceEqual(new[]{"--live-actions"})){await LiveActions.RunAsync();return;}
if(args.SequenceEqual(new[]{"--combo-production-readonly"})){await KD_Restaurant.Tests.ComboLookupChecks.ProductionReadOnlyAsync();return;}
if(args.SequenceEqual(new[]{"--live-delivery"})){await LiveActions.RunAsync(true);return;}
if(args.SequenceEqual(new[]{"--booking-only"}))
{
    var fixture=(await File.ReadAllTextAsync(Path.Combine(Path.GetTempPath(),"KD_AiP3_LastFixture.txt"))).Trim();
    if(!Regex.IsMatch(fixture,@"^KD_AiFoundation_Test_[a-f0-9]{32}$"))throw new Exception("Unsafe fixture target");
    var focusedTarget=new SqlConnectionStringBuilder{DataSource=@"(localdb)\MSSQLLocalDB",InitialCatalog=fixture,IntegratedSecurity=true,TrustServerCertificate=true,Pooling=false};
    Console.WriteLine("Existing isolated fixture="+fixture);
    await BookingAiChecks.RunAsync(new DbContextOptionsBuilder<KDContext>().UseSqlServer(focusedTarget.ConnectionString).Options,new ConfigurationBuilder().Build());return;
}
if(args.Length!=0&&!args.SequenceEqual(new[]{"--localization-offline"}))throw new ArgumentException("Unknown AI test mode.");
var count=0;void Check(bool ok,string name){if(!ok)throw new Exception(name);count++;Console.WriteLine("PASS: "+name);}
async Task Deny(Func<Task> action,string name){try{await action();}catch(Exception ex)when(ex is AiUnavailable or UnauthorizedAccessException or DbUpdateException){Check(true,name);return;}throw new Exception("Expected deny: "+name);}
var secret="synthetic-ai-key-not-real";
var settings=Options.Create(new GeminiOptions{Enabled=true,ApiKey=secret});
var handler=new Capture();var client=new GeminiClient(new HttpClient(handler),settings);
var raw="Tôi là Nguyễn Văn Private, mail private@example.invalid, điện thoại 0987654321, địa chỉ 123 ABC. Tư vấn combo ăn chay https://example.invalid/Return?vnp_SecureHash=secret";
var safe=AiPrivacy.ForModel(raw);
Check(AiPrivacy.Normalize("Đặt bàn cho tôi")=="dat ban cho toi","capital Vietnamese D normalizes identically to lower-case booking intent");
Check(!safe.Contains("Private")&&!safe.Contains("098")&&!safe.Contains("@")&&!safe.Contains("secret")&&safe.Contains("combo"),"outbound allowlist removes free-text PII/secret/URL");
var natural=new AiChatRequest{Text="Tư vấn cho 4 người dưới 1,5 triệu, không ăn bò. Số điện thoại 0987654321"};AiPrivacy.ReadPreferences(natural);
Check(natural.People==4&&natural.Budget==1500000&&AiPrivacy.ForModel(natural.Text).Contains("không ăn bò"),"natural-language budget/people/avoidance extracted locally without forwarding contact data");
Check(!AiPrivacy.SafeOutput("https://bad.invalid/?secret=123 mail@example.invalid 0987654321").Contains("https"),"output strips URLs and contact details");
Check(AiPrivacy.ForModel("Tôi là người ăn chay, tư vấn món phù hợp.")=="Tôi là người ăn chay, tư vấn món phù hợp.","privacy preserves dietary meaning instead of replacing natural language");
Check(!AiPrivacy.ForModel("Tôi là Lan, tư vấn món ăn.").Contains("Lan"),"self-introduced first name is redacted without losing food request");
Check(AiPrivacy.ForModel("tu van mon cho 4 nguoi")=="tu van mon cho 4 nguoi","unaccented Vietnamese is preserved");
Check(new AiChatRequest().Budget==null&&new AiChatRequest().People==null,"optional filters have no invented defaults");
Check(RestaurantAiTools.GroundReply("Gà nướng 100.000đ. Các món này đều không cay. Tổng 430.000đ.").Contains("chưa xác minh")&&!RestaurantAiTools.GroundReply("Các món này đều không cay.").Contains("đều không cay"),"unsupported spice guarantees are replaced with explicit catalog uncertainty");
Check(RestaurantAiTools.GroundReply("Bạn không thích món cay. Gà nướng: 100.000đ.")=="Bạn không thích món cay. Gà nướng: 100.000đ.","grounding retains customer preferences and verified prices");
Check(!AiPrivacy.Avoided("Tôi không thích món cay. Giờ tôi thích món cay.").Contains("cay"),"explicit preference change supersedes earlier dislike");
Check(RestaurantAiTools.Allowed.Length==5&&!RestaurantAiTools.Allowed.Any(x=>x.Contains("create")||x.Contains("pay")),"only five read-only tools");
handler.Responses.Enqueue((HttpStatusCode.OK,"""{"candidates":[{"content":{"role":"model","parts":[{"functionCall":{"name":"get_branches","args":{}},"thoughtSignature":"synthetic"}]}}]}"""));
handler.Responses.Enqueue((HttpStatusCode.OK,"""{"candidates":[{"content":{"parts":[{"text":"Tôi có thể tư vấn món theo ngân sách."}]}}],"usageMetadata":{"promptTokenCount":20,"candidatesTokenCount":10}}"""));
var called=0;var result=await client.ReplyAsync([new("user",raw)],safe,(n,a,ct)=>{called++;return Task.FromResult<object>(new{branch="Fixture"});},default);
Check(called==1&&handler.Bodies.Count==2&&result.OutputTokens==10,"real protocol function response round-trip with mock HTTP");
Check(handler.Bodies.All(b=>!b.Contains("private@example")&&!b.Contains("0987654321")&&!b.Contains(secret)),"raw history and key absent from provider body");
Check(handler.Bodies[1].Contains("thoughtSignature"),"function-call thought signature retained only in request memory");
Check(handler.Keys.All(k=>k==secret),"API key transported in header only");
foreach(var status in new[]{HttpStatusCode.TooManyRequests,HttpStatusCode.Forbidden,HttpStatusCode.NotFound,HttpStatusCode.ServiceUnavailable})
{handler.Responses.Enqueue((status,"provider raw secret must not escape"));await Deny(()=>client.ReplyAsync([],safe,(_,_,_)=>throw new Exception(),default),"safe API failure "+status);}
handler.Responses.Enqueue((HttpStatusCode.OK,"{bad"));await Deny(()=>client.ReplyAsync([],safe,(_,_,_)=>throw new Exception(),default),"malformed provider JSON");
handler.Timeout=true;await Deny(()=>client.ReplyAsync([],safe,(_,_,_)=>throw new Exception(),default),"timeout produces safe message");handler.Timeout=false;
var off=new GeminiClient(new HttpClient(handler),Options.Create(new GeminiOptions()));await Deny(()=>off.ReplyAsync([],safe,(_,_,_)=>throw new Exception(),default),"missing key does not call provider");
var repeat="""{"candidates":[{"content":{"role":"model","parts":[{"functionCall":{"name":"get_branches","args":{}}}]}}]}""";
for(var i=0;i<4;i++)handler.Responses.Enqueue((HttpStatusCode.OK,repeat));
var rounds=0;await Deny(()=>client.ReplyAsync([],safe,(_,_,_)=>{rounds++;return Task.FromResult<object>(new{ok=true});},default),"tool loop capped after three rounds");Check(rounds==3,"no fourth round of tool execution");
handler.Responses.Enqueue((HttpStatusCode.OK,"""{"candidates":[{"content":{"parts":[{"functionCall":{"name":"DROP_SQL","args":{}}}]}}]}"""));
await Deny(()=>client.ReplyAsync([],safe,(n,a,ct)=>throw new AiUnavailable("deny unknown"),default),"prompt injection cannot dispatch unlisted function");
var limits=new AiRequestGate();Check(Enumerable.Range(0,15).All(_=>limits.Admit(1))&&!limits.Admit(1)&&limits.Admit(2),"fifteen sends/min per account");
Check(Enumerable.Range(0,10).All(_=>limits.AdmitManagement(1))&&!limits.AdmitManagement(1),"conversation management uses an independent limit");
var custom=new AiRequestGate(Options.Create(new GeminiOptions{ChatRequestsPerMinute=2}));Check(custom.Admit(1)&&custom.Admit(1)&&!custom.Admit(1),"chat rate limit is configurable");
Check(!JsonSerializer.Serialize(RestaurantAiTools.Declarations).Contains("parameters"),"parameterless tools omit incompatible OpenAPI parameter schema");
var lockId=Guid.NewGuid();Check(limits.Enter(lockId)&&!limits.Enter(lockId),"conversation in-flight guard");limits.Exit(lockId);Check(limits.Enter(lockId),"guard released after processing");

if(args.SequenceEqual(new[]{"--localization-offline"}))
{
    var beforeUi=System.Globalization.CultureInfo.CurrentUICulture;
    var beforeBusiness=System.Globalization.CultureInfo.CurrentCulture;
    try
    {
        System.Globalization.CultureInfo.CurrentUICulture=new System.Globalization.CultureInfo("en-US");
        handler.Responses.Enqueue((HttpStatusCode.OK,"""{"candidates":[{"content":{"parts":[{"text":"I can help with dishes and Combos."}]}}]}"""));
        await client.ReplyAsync([],"Suggest Combos",(_,_,_)=>throw new Exception("No tool expected"),default);
        Check(handler.Bodies.Last().Contains("Trusted interface language: English"),"Gemini receives trusted English interface metadata");
        Check(System.Globalization.CultureInfo.CurrentCulture.Equals(beforeBusiness),"Gemini UI language does not change business culture");

    }
    finally { System.Globalization.CultureInfo.CurrentUICulture=beforeUi; }
    Console.WriteLine($"PASS: {count} AI offline protocol/privacy/rate-limit/localization checks. No SQL or provider.");return;
}
// New independently named LocalDB only. Never appsettings, production or old fixtures.
var name="KD_AiFoundation_Test_"+Guid.NewGuid().ToString("N");var cs=new SqlConnectionStringBuilder{DataSource=@"(localdb)\MSSQLLocalDB",InitialCatalog="master",IntegratedSecurity=true,TrustServerCertificate=true,Pooling=false};
await using(var master=new SqlConnection(cs.ConnectionString)){await master.OpenAsync();await using var cmd=master.CreateCommand();cmd.CommandText="SELECT CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),DB_ID(@name)";cmd.Parameters.AddWithValue("@name",name);await using(var rd=await cmd.ExecuteReaderAsync()){await rd.ReadAsync();if(!rd.GetString(0).StartsWith("LOCALDB#")||!rd.IsDBNull(1))throw new Exception("Unsafe fixture target");}cmd.Parameters.Clear();cmd.CommandText=$"CREATE DATABASE [{name}]";await cmd.ExecuteNonQueryAsync();}
cs.InitialCatalog=name;var dbOptions=new DbContextOptionsBuilder<KDContext>().UseSqlServer(cs.ConnectionString).Options;
await using(var db=new Fixture(dbOptions))
{
    foreach(var batch in Regex.Split(db.Database.GenerateCreateScript(),@"(?im)^\s*GO\s*$"))if(!string.IsNullOrWhiteSpace(batch))await db.Database.ExecuteSqlRawAsync(batch);
    db.AddRange(new tblRole{IdRole=1,RoleName="Customer"},new tblRole{IdRole=2,RoleName="Staff"},new tblUser{IdUser=1,IdRole=1,UserName="ai-owner",Password="synthetic",IsActive=true},new tblUser{IdUser=2,IdRole=1,UserName="ai-other",Password="synthetic",IsActive=true},new tblUser{IdUser=3,IdRole=2,UserName="ai-staff",Password="synthetic",IsActive=true},new tblBranch{IdBranch=1,BranchName="Fixture",IsActive=true},new tblMenuCategory{IdCategory=1,Title="Fixture",IsActive=true},new tblMenuItem{IdMenuItem=1,IdCategory=1,Title="Gà nướng",Price=100000,PriceCost=30000,IsActive=true});
    await db.SaveChangesAsync();
    db.Combos.AddRange(new tblCombo{IdCombo=1,Name="Combo nhà hàng",Price=150000,IsActive=true,ApplyToAllBranches=true,OrderTypeScope=1,CreatedAtUtc=DateTime.UtcNow},new tblCombo{IdCombo=2,Name="Combo giao",Price=160000,IsActive=true,ApplyToAllBranches=true,OrderTypeScope=2,CreatedAtUtc=DateTime.UtcNow},new tblCombo{IdCombo=3,Name="Combo cả hai",Price=170000,IsActive=true,ApplyToAllBranches=true,OrderTypeScope=3,CreatedAtUtc=DateTime.UtcNow});
    foreach(var id in new[]{1,2,3})db.ComboItems.Add(new(){IdCombo=id,IdMenuItem=1,Quantity=1});await db.SaveChangesAsync();
    db.AddRange(new tblBranchDeliverySetting{IdBranch=1,IsEnabled=true,FlatFee=20000,FreeShippingThreshold=500000,UpdatedAtUtc=DateTime.UtcNow},new tblRestaurantInfo{ResName="Fixture",OpenTime=TimeSpan.FromHours(9),CloseTime=TimeSpan.FromHours(23)},new tblPromotion{Code="AI10",Name="Fixture promotion",DiscountType=PromotionDiscountType.FixedAmount,FixedAmount=10000,ProductScope=3,OrderTypeScope=3,ApplyToAllBranches=true,IsActive=true,StartAtUtc=DateTime.UtcNow.AddDays(-1),EndAtUtc=DateTime.UtcNow.AddDays(1),CreatedAtUtc=DateTime.UtcNow});await db.SaveChangesAsync();
}
var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>()).Build();var gate=new AiRequestGate();var fake=new FakeGemini();
ClaimsPrincipal User(int id,string role="Customer")=>new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,id.ToString()),new(ClaimTypes.Role,role)],"fixture"));
AiChatService Service(KDContext db)=>new(db,new AccessControl(db,config),fake,new RestaurantAiTools(db,new PromotionCatalogService(db)),gate);
Guid convo;
await using(var db=new Fixture(dbOptions))
{
    convo=await Service(db).CreateAsync(User(1),default);
    await Deny(()=>Service(db).HistoryAsync(User(2),convo,default),"conversation owner protects history");
    await Deny(()=>Service(db).ArchiveAsync(User(2),convo,default),"conversation owner protects archive");
    await Deny(()=>Service(db).CreateAsync(User(3,"Staff"),default),"employee cannot use customer AI history");
    var r=new AiChatRequest{ConversationId=convo,RequestId=Guid.NewGuid(),Text=raw,BranchId=1,OrderType=OrderType.Delivery,People=4,Budget=500000};
    var reply=await Service(db).SendAsync(User(1),r,default);Check(reply.Products.Any(p=>p.Key==-1&&!p.Eligible)&&reply.Products.Any(p=>p.Key==-2&&p.Eligible),"catalog shows incompatible Combo but labels eligibility independently");
    Check(reply.Products.Single(p=>p.Key==1).Price==100000,"product card price from actual SQL catalog");
    Check(!fake.Context!.Contains("0987654321")&&!fake.Context.Contains("Private"),"service sends no raw customer prompt");
    var tc=new AiToolContext(r);var tools=new RestaurantAiTools(db,new PromotionCatalogService(db));
    var quote=JsonSerializer.SerializeToElement(await tools.ExecuteAsync("quote_delivery",JsonSerializer.SerializeToElement(new{}),tc,default));
    Check(quote.GetProperty("goods").GetInt32()==430000&&quote.GetProperty("promotionEstimate").GetInt32()==10000&&quote.GetProperty("deliveryFee").GetInt32()==20000&&quote.GetProperty("payableEstimate").GetInt32()==440000,"delivery quote uses eligible goods, promotion and frozen-policy calculator, no redemption");
    Check(tc.Promotions.Single().Code=="AI10","promotion cards come from backend eligible offers");
    var branches=JsonSerializer.Serialize(await tools.ExecuteAsync("get_branches",JsonSerializer.SerializeToElement(new{}),tc,default));Check(branches.Contains("09:00")&&!branches.Contains("Phone"),"hours/branch tools export public fields only");
    var replay=await Service(db).SendAsync(User(1),r,default);Check(replay.Replay&&fake.Calls==1,"request-key replay uses saved reply without another Gemini call");
    await Deny(()=>new RestaurantAiTools(db,new PromotionCatalogService(db)).ExecuteAsync("create_order",JsonSerializer.SerializeToElement(new{}),new(r),default),"tool allowlist blocks writes");
    await Deny(()=>new RestaurantAiTools(db,new PromotionCatalogService(db)).ExecuteAsync("search_products",JsonSerializer.SerializeToElement(new{price=1}),new(r),default),"tool arguments cannot override prices/IDs");
    await Service(db).ArchiveAsync(User(1),convo,default);await Deny(()=>Service(db).SendAsync(User(1),r,default),"archived conversation rejects writes");
}
await using(var db=new Fixture(dbOptions))
{
    Check(await db.AiMessages.CountAsync()==2&&await db.AiConversations.CountAsync()==1,"fresh context verifies durable question and successful response");
    Check(!(await db.AiMessages.SingleAsync(m=>m.Role==1)).Content.Contains("Private"),"persisted user history contains normalized preferences only");
    Check(await db.tblOrder.CountAsync()==0&&await db.tblBooking.CountAsync()==0&&await db.OrderPayments.CountAsync()==0&&await db.AiActions.CountAsync()==0,"read-only advice creates no business or executable action records");
    Check((await db.AiConversations.SingleAsync()).RowVersion.Length==8,"real SQL RowVersion generated");
    await AiHistorySchema.VerifyAsync(db);Check(true,"schema metadata verification on real SQL");
    var duplicate=new tblAiMessage{ConversationId=convo,Role=2,Content="duplicate",ClientRequestId=(await db.AiMessages.SingleAsync(m=>m.Role==2)).ClientRequestId,CreatedAtUtc=DateTime.UtcNow};db.Add(duplicate);await Deny(()=>db.SaveChangesAsync(),"SQL filtered unique rejects duplicate request");db.ChangeTracker.Clear();
    await using(var tx=await db.Database.BeginTransactionAsync()){db.AiMessages.Add(new(){ConversationId=convo,Role=1,Content="rollback",CreatedAtUtc=DateTime.UtcNow});await db.SaveChangesAsync();await tx.RollbackAsync();}db.ChangeTracker.Clear();Check(await db.AiMessages.CountAsync()==2,"SQL rollback preserves history");
    db.AiMessages.Add(new(){ConversationId=convo,Role=3,Content="invalid",CreatedAtUtc=DateTime.UtcNow});await Deny(()=>db.SaveChangesAsync(),"SQL Role CHECK rejects invalid code");db.ChangeTracker.Clear();
    db.AiMessages.Add(new(){ConversationId=Guid.NewGuid(),Role=1,Content="invalid FK",CreatedAtUtc=DateTime.UtcNow});await Deny(()=>db.SaveChangesAsync(),"SQL FK rejects orphan message");db.ChangeTracker.Clear();
}
await using(var one=new Fixture(dbOptions))await using(var two=new Fixture(dbOptions))
{
    var a=await one.AiConversations.SingleAsync();var b=await two.AiConversations.SingleAsync();a.UpdatedAtUtc=DateTime.UtcNow;await one.SaveChangesAsync();b.UpdatedAtUtc=DateTime.UtcNow;await Deny(()=>two.SaveChangesAsync(),"SQL RowVersion rejects concurrent stale history update");
}
count+=await ActionChecks.RunAsync(dbOptions,config);
// Actual HTTP controller/AntiForgery with isolated SQL, fake AI and no worker.
Guid naturalId;
await using(var db=new Fixture(dbOptions))naturalId=await Service(db).CreateAsync(User(1),default);
for(var i=0;i<NaturalConversation.Questions.Length;i++)
{
    await using var db=new Fixture(dbOptions);
    var answer=await Service(db).SendAsync(User(1),new(){ConversationId=naturalId,RequestId=Guid.NewGuid(),Text=NaturalConversation.Questions[i]},default);
    Check(i==0?answer.Context!.Budget==null&&answer.Context.People==null:answer.Context!.Budget==500000&&answer.Context.People==(i>=3?6:4),"natural turn preserves only supplied context "+i);
    Check(fake.Context!.Contains(NaturalConversation.Questions[i]),"natural question reaches client unchanged "+i);
    if(i>=2)Check(fake.Context.Contains("cay"),"negative taste preference remains explicit in grounded context "+i);
    if(i==5)Check(answer.Context!.OrderType==OrderType.Delivery,"follow-up changes serving mode without resetting budget/people");
}
await using(var db=new Fixture(dbOptions))
{
    var persisted=await db.AiMessages.AsNoTracking().Where(m=>m.ConversationId==naturalId&&m.Role==1).OrderBy(m=>m.Id).Select(m=>m.Content).ToListAsync();
    Check(persisted.SequenceEqual(NaturalConversation.Questions),"all six natural questions persist exactly across DbContexts");
    var history=JsonSerializer.SerializeToElement(await Service(db).HistoryAsync(User(1),naturalId,default),new JsonSerializerOptions(JsonSerializerDefaults.Web));
    Check(history.GetProperty("messages").GetArrayLength()==12&&history.GetProperty("context").GetProperty("people").GetInt32()==6,"history DTO carries messages and conversation context");
    var fresh=await Service(db).CreateAsync(User(1),default);
    var reply=await Service(db).SendAsync(User(1),new(){ConversationId=fresh,RequestId=Guid.NewGuid(),Text="Xin chào"},default);
    Check(reply.Context!.Budget==null&&reply.Context.People==null&&!fake.Context!.Contains("500000"),"new conversation never inherits another conversation filters");
}
var builder=WebApplication.CreateEmptyBuilder(new WebApplicationOptions{ApplicationName=typeof(AiChatController).Assembly.GetName().Name,EnvironmentName="AiOffline",ContentRootPath=Directory.GetCurrentDirectory()});
builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");builder.Services.AddLogging();builder.Services.AddSingleton<IConfiguration>(config);builder.Services.AddScoped<KDContext>(_=>new Fixture(dbOptions));builder.Services.AddScoped<AccessControl>();builder.Services.AddHttpContextAccessor();builder.Services.AddSingleton<IGeminiClient>(fake);builder.Services.AddSingleton(new AiRequestGate());builder.Services.AddScoped<PromotionCatalogService>();builder.Services.AddScoped<RestaurantAiTools>();builder.Services.AddScoped<AiChatService>();builder.Services.AddControllersWithViews().AddApplicationPart(typeof(AiChatController).Assembly);builder.Services.AddAuthentication("Fixture").AddScheme<AuthenticationSchemeOptions,TestAuth>("Fixture",_=>{});builder.Services.AddAuthorization();
builder.Services.AddDistributedMemoryCache();builder.Services.AddSession();builder.Services.AddScoped<AiActionService>();
await using(var app=builder.Build())
{
    app.UseRouting();app.UseSession();app.UseMiddleware<AiCartSessionMiddleware>();app.UseAuthentication();app.UseAuthorization();app.MapControllers();app.MapGet("/fixture-csrf",(HttpContext h,IAntiforgery a)=>a.GetAndStoreTokens(h).RequestToken);await app.StartAsync();
    try
    {
        using var browser=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){BaseAddress=new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())};
        Check((await browser.GetAsync("/AiChat/Conversations")).StatusCode==HttpStatusCode.Unauthorized,"HTTP anonymous denied");browser.DefaultRequestHeaders.Add("X-Ai-Fixture","1");
        using(var catalogDoc=JsonDocument.Parse(await browser.GetStringAsync("/AiChat/Catalog")))Check(catalogDoc.RootElement.GetProperty("branches").GetArrayLength()==1&&catalogDoc.RootElement.GetProperty("slots").GetArrayLength()>0,"HTTP widget bootstrap returns JSON branches and slots");
        fake.Available=false;
        using(var catalogDoc=JsonDocument.Parse(await browser.GetStringAsync("/AiChat/Catalog")))Check(!catalogDoc.RootElement.GetProperty("ready").GetBoolean(),"HTTP missing Gemini key does not break bootstrap");
        Check((await browser.GetAsync("/AiChat/Conversations")).StatusCode==HttpStatusCode.OK&&(await browser.GetAsync("/AiChat/History?id="+convo)).StatusCode==HttpStatusCode.OK,"HTTP history available independently of Gemini configuration");
        fake.Available=true;
        Check((await browser.PostAsync("/AiChat/New",new FormUrlEncodedContent(new Dictionary<string,string>()))).StatusCode==HttpStatusCode.BadRequest,"HTTP missing AntiForgery rejected");
        Check((await browser.PostAsync("/AiChat/ConfirmAction",System.Net.Http.Json.JsonContent.Create(new AiActionCommand(Guid.NewGuid(),"fake",Guid.NewGuid())))).StatusCode==HttpStatusCode.BadRequest,"HTTP action confirmation requires AntiForgery");
        var csrf=await browser.GetStringAsync("/fixture-csrf");browser.DefaultRequestHeaders.Add("RequestVerificationToken",csrf);
        Check((await browser.PostAsync("/AiChat/ConfirmAction",System.Net.Http.Json.JsonContent.Create(new AiActionCommand(Guid.NewGuid(),"fake",Guid.NewGuid())))).StatusCode==HttpStatusCode.NotFound,"HTTP forged Action is not executed");
        var created=await browser.PostAsync("/AiChat/New",new FormUrlEncodedContent(new Dictionary<string,string>()));Check(created.StatusCode==HttpStatusCode.OK,"HTTP create conversation with AntiForgery");
        using(var doc=JsonDocument.Parse(await created.Content.ReadAsStringAsync()))
        {
            var id=doc.RootElement.GetProperty("id").GetGuid();
            var invalid=await browser.PostAsync("/AiChat/Send",System.Net.Http.Json.JsonContent.Create(new AiChatRequest{ConversationId=id,RequestId=Guid.NewGuid(),Text=new string('a',2001)}));
            Check(invalid.StatusCode==HttpStatusCode.BadRequest,"HTTP enforces 2000 character input limit");
            var valid=await browser.PostAsync("/AiChat/Send",System.Net.Http.Json.JsonContent.Create(new AiChatRequest{ConversationId=id,RequestId=Guid.NewGuid(),Text="Tư vấn combo",BranchId=1,OrderType=OrderType.Delivery,Budget=500000}));
            Check(valid.StatusCode==HttpStatusCode.OK,"HTTP full chat POST with mock Gemini and actual SQL history");
            fake.Quota=true;
            var retryRequest=new AiChatRequest{ConversationId=id,RequestId=Guid.NewGuid(),Text="Tư vấn món",BranchId=1,OrderType=OrderType.Delivery};
            var quota=await browser.PostAsync("/AiChat/Send",System.Net.Http.Json.JsonContent.Create(retryRequest));
            Check(quota.StatusCode==HttpStatusCode.TooManyRequests&&(await quota.Content.ReadAsStringAsync()).Contains("PROVIDER_QUOTA"),"HTTP provider quota distinct from internal chat rate limit");
            Check((await browser.GetAsync("/AiChat/History?id="+id)).StatusCode==HttpStatusCode.OK,"HTTP history still loads after provider quota failure");fake.Quota=false;
            await using(var db=new Fixture(dbOptions))Check(await db.AiMessages.CountAsync(m=>m.ConversationId==id&&m.Role==1)==2&&await db.AiMessages.CountAsync(m=>m.ConversationId==id&&m.Role==2)==1,"failed provider request retains question but never fabricates assistant answer");
            var retry=await browser.PostAsync("/AiChat/Send",System.Net.Http.Json.JsonContent.Create(retryRequest));Check(retry.StatusCode==HttpStatusCode.OK,"same request can safely retry after verified provider failure");
            using(var replyDoc=JsonDocument.Parse(await retry.Content.ReadAsStringAsync()))Check(replyDoc.RootElement.GetProperty("conversationId").GetGuid()==id&&replyDoc.RootElement.GetProperty("requestId").GetGuid()==retryRequest.RequestId,"response DTO binds exact conversation and request IDs");
            await using(var db=new Fixture(dbOptions))Check(await db.AiMessages.CountAsync(m=>m.ConversationId==id)==4,"retry stores one question and one answer without duplicate question");
        }
        Check((await browser.GetAsync("/AiChat/History?id="+convo)).StatusCode==HttpStatusCode.OK,"HTTP own archived history read");browser.DefaultRequestHeaders.Remove("X-Ai-Fixture");browser.DefaultRequestHeaders.Add("X-Ai-Fixture","2");
        Check((await browser.GetAsync("/AiChat/History?id="+convo)).StatusCode==HttpStatusCode.NotFound,"HTTP other owner denied");
        await using(var db=new Fixture(dbOptions)){(await db.tblUser.FindAsync(2))!.IsActive=false;await db.SaveChangesAsync();}
        Check((await browser.GetAsync("/AiChat/Conversations")).StatusCode==HttpStatusCode.NotFound,"HTTP inactive account rejected despite old principal");
    }finally{await app.StopAsync();}
}
count+=await BookingAiChecks.RunAsync(dbOptions,config);
count+=await KD_Restaurant.Tests.ComboLookupChecks.RunAsync(dbOptions,config);
var js=await File.ReadAllTextAsync("wwwroot/assets/js/ai-chat.js");Check(!js.Contains("innerHTML")&&js.Contains("textContent"),"chat JS uses textContent, no raw HTML XSS sink");
Console.WriteLine($"PASS {count} AI mock/protocol/privacy/SQL/HTTP checks. LocalDB retained: {name}. No Production, Gemini, SMTP or payment provider access.");
await File.WriteAllTextAsync(Path.Combine(Path.GetTempPath(),"KD_AiP3_LastFixture.txt"),name);

sealed class Capture:HttpMessageHandler
{
    public Queue<(HttpStatusCode Status,string Json)> Responses {get;}=new();public List<string>Bodies{get;}=[];public List<string>Keys{get;}=[];public bool Timeout;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){if(Timeout)throw new TaskCanceledException();if(request.RequestUri!.Host!="generativelanguage.googleapis.com")throw new Exception("Wrong API host");Bodies.Add(await request.Content!.ReadAsStringAsync(ct));Keys.Add(request.Headers.GetValues("x-goog-api-key").Single());var next=Responses.Dequeue();return new(next.Status){Content=new StringContent(next.Json)};}
}
sealed class FakeGemini:IGeminiClient
{
    public bool Available=true;public bool Quota;public bool Ready=>Available;public int Calls;public string? Context;
    public Task<GeminiResult> ReplyAsync(IReadOnlyList<GeminiTurn> history,string context,Func<string,JsonElement,CancellationToken,Task<object>> tool,CancellationToken ct,bool grounded=false){Calls++;Context=context;if(Quota)throw new AiUnavailable("AI hết quota; vui lòng thử lại sau.","PROVIDER_QUOTA",429);return Task.FromResult(new GeminiResult("Gợi ý món từ catalog; kiểm tra lại tại checkout.","synthetic-model",10,10));}
}
sealed class Fixture(DbContextOptions<KDContext> options):KDContext(options)
{
    protected override void OnModelCreating(ModelBuilder m){base.OnModelCreating(m);m.Entity<tblOrder_cancelled>().ToTable("tblOrder_cancelled",t=>t.ExcludeFromMigrations(false));m.Entity<tblRestaurantInfo>().ToTable("tblRestaurant_info",t=>t.ExcludeFromMigrations(false));foreach(var type in new[]{typeof(tblRole),typeof(tblUser),typeof(tblBranch),typeof(tblMenuCategory),typeof(tblMenuItem),typeof(tblCombo)})foreach(var k in m.Entity(type).Metadata.FindPrimaryKey()!.Properties){k.ValueGenerated=ValueGenerated.Never;k.SetValueGenerationStrategy(SqlServerValueGenerationStrategy.None);}}
}
sealed class TestAuth(IOptionsMonitor<AuthenticationSchemeOptions> o,ILoggerFactory l,System.Text.Encodings.Web.UrlEncoder e):AuthenticationHandler<AuthenticationSchemeOptions>(o,l,e)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync(){var id=Request.Headers["X-Ai-Fixture"].ToString();return Task.FromResult(id is "1" or "2"?AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,id),new(ClaimTypes.Role,"Customer")],Scheme.Name)),Scheme.Name)):AuthenticateResult.NoResult());}
}
