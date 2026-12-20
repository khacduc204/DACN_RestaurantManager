using System.Security.Claims;
using System.Text.Json;
using KD_Restaurant.Controllers;
using KD_Restaurant.Extensions;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.Services.Ai;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Data.SqlClient;
namespace KD_Restaurant.Tests;

internal static class ComboLookupChecks
{
    public static async Task ProductionReadOnlyAsync()
    {
        var target=new SqlConnectionStringBuilder{DataSource=@"KHACDUC204\SQLEXPRESS",InitialCatalog="KD_Restaurant",IntegratedSecurity=true,TrustServerCertificate=true,ApplicationIntent=ApplicationIntent.ReadOnly,ApplicationName="KD_AI_Combo_SelectOnly"};
        await using(var sql=new SqlConnection(target.ConnectionString))
        {
            await sql.OpenAsync();await using var cmd=sql.CreateCommand();cmd.CommandText="SELECT DB_NAME(),CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')),CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status'))";
            await using var r=await cmd.ExecuteReaderAsync();await r.ReadAsync();if(r.GetString(0)!="KD_Restaurant"||!r.GetString(1).Equals(@"KHACDUC204\SQLEXPRESS",StringComparison.OrdinalIgnoreCase)||r.GetString(2)!="ONLINE")throw new Exception("Wrong read-only target");
        }
        await using var db=new KDContext(new DbContextOptionsBuilder<KDContext>().UseSqlServer(target.ConnectionString).Options);
        foreach(var type in new[]{OrderType.Delivery,OrderType.DineIn})
        foreach(var (name,key,price,scope) in new[]{("Mua 3 tặng 1",-2,200000,OrderType.Delivery),("COMBO Ưu đãi mua hạnh phúc",-1,150000,OrderType.DineIn)})
        {
            var c=new AiToolContext(new(){Text=name+" tại CS1-KDRes",BranchId=1,OrderType=type});
            await new RestaurantAiTools(db,new PromotionCatalogService(db)).ExecuteAsync("search_products",JsonSerializer.SerializeToElement(new{}),c,default);
            var row=c.Products.Single(p=>p.Key==key);
            if(row.Price!=price||row.Eligible!=(type==scope)||row.Components.Count!=3||!row.AllBranches)throw new Exception("Production Combo lookup differs from verified source data");
            Console.WriteLine($"PASS SELECT-only EF/tool: {name}; Key={row.Key}; Price={row.Price}; Mode={type}; Eligible={row.Eligible}; Components={row.Components.Count}; Reason={row.UnavailableReason}");
        }
        if(db.ChangeTracker.HasChanges())throw new Exception("Unexpected tracked mutation");
        Console.WriteLine("PASS Production read-only tool queries. No SaveChanges, schema, AI history, business write, provider or SMTP.");
    }
    public static async Task<int> RunAsync(DbContextOptions<KDContext> opts,IConfiguration config)
    {
        var count=0;void Check(bool ok,string message){if(!ok)throw new Exception(message);count++;Console.WriteLine("PASS AI COMBO: "+message);}
        var caller=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,"1"),new(ClaimTypes.Role,"Customer")],"synthetic"));
        await using(var db=new Fixture(opts))
        {
            db.tblBranch.Add(new(){IdBranch=2,BranchName="Other synthetic branch",IsActive=true});
            for(var id=2;id<=82;id++)db.tblMenuItem.Add(new(){IdMenuItem=id,IdCategory=1,Title="Cheap synthetic dish "+id,Price=10000,PriceCost=1000,IsActive=true});
            db.tblMenuItem.Add(new(){IdMenuItem=1000,IdCategory=1,Title="Inactive component",Price=10000,IsActive=false});
            for(var id=4;id<=43;id++)db.Combos.Add(new(){IdCombo=id,Name="Unrelated synthetic bundle "+id,Price=10000,IsActive=true,OrderTypeScope=3,ApplyToAllBranches=true,CreatedAtUtc=DateTime.UtcNow,Items=[new(){IdMenuItem=1,Quantity=1}]});
            db.Combos.AddRange(
                new(){IdCombo=101,Name="Mua 3 tặng 1",Price=200000,IsActive=true,OrderTypeScope=2,ApplyToAllBranches=true,CreatedAtUtc=DateTime.UtcNow,Items=[new(){IdMenuItem=1,Quantity=3}]},
                new(){IdCombo=102,Name="COMBO Ưu đãi mua hạnh phúc",Price=150000,IsActive=true,OrderTypeScope=1,ApplyToAllBranches=true,CreatedAtUtc=DateTime.UtcNow,Items=[new(){IdMenuItem=1,Quantity=2}]},
                new(){IdCombo=103,Name="Hộp sum vầy",Price=180000,IsActive=true,OrderTypeScope=3,ApplyToAllBranches=true,CreatedAtUtc=DateTime.UtcNow,Items=[new(){IdMenuItem=1,Quantity=2}]},
                new(){IdCombo=104,Name="Bữa tiệc phương nam",Price=190000,IsActive=true,OrderTypeScope=3,ApplyToAllBranches=false,CreatedAtUtc=DateTime.UtcNow,Items=[new(){IdMenuItem=1,Quantity=1}],Branches=[new(){IdBranch=2}]},
                new(){IdCombo=105,Name="Mâm hoàng gia",Price=210000,IsActive=false,OrderTypeScope=3,ApplyToAllBranches=true,CreatedAtUtc=DateTime.UtcNow,Items=[new(){IdMenuItem=1,Quantity=1}]},
                new(){IdCombo=106,Name="Bữa cơm truyền thống",Price=220000,IsActive=true,OrderTypeScope=3,ApplyToAllBranches=true,CreatedAtUtc=DateTime.UtcNow,Items=[new(){IdMenuItem=1000,Quantity=1}]});
            await db.SaveChangesAsync();
        }
        async Task<AiProduct[]> Find(string text,OrderType type=OrderType.Delivery)
        {
            await using var db=new Fixture(opts);var ctx=new AiToolContext(new(){Text=text,BranchId=1,OrderType=type,Budget=10000,People=1});
            var payload=JsonSerializer.SerializeToElement(await new RestaurantAiTools(db,new PromotionCatalogService(db)).ExecuteAsync("search_products",JsonSerializer.SerializeToElement(new{}),ctx,default));
            Check(payload.TryGetProperty("matchedCombos",out _),"named matches have explicit fresh evidence payload: "+text);return ctx.Products.ToArray();
        }
        foreach(var question in new[]{"Có Combo Mua 3 tặng 1 không?","combo mua 3 tang 1","mua 3 tagn 1 giá 200k","combo 200.000đ"})
        {var rows=await Find(question);Check(rows.Any(p=>p.Key==-101&&p.Name=="Mua 3 tặng 1"&&p.Price==200000&&p.Eligible&&p.Components.Single().Quantity==3),"accent/typo/price lookup survives 81 cheap dishes + 40 earlier Combos + low budget");}
        Check(!(await Find("Mua 3 tặng 1",OrderType.DineIn)).Single().Eligible&&(await Find("Mua 3 tặng 1",OrderType.DineIn)).Single().UnavailableReason!.Contains("giao hàng"),"delivery-only Combo remains visible with correct DineIn restriction");
        Check((await Find("COMBO Ưu đãi mua hạnh phúc",OrderType.DineIn)).Single().Eligible,"restaurant-only Combo purchasable in DineIn");
        Check(!(await Find("combo hanh phuc")).Single().Eligible,"partial unaccented restaurant Combo is recognized but not purchasable for Delivery");
        foreach(var type in new[]{OrderType.DineIn,OrderType.Delivery})Check((await Find("Hộp sum vầy",type)).Single().Eligible,"both-scope Combo supports "+type);
        Check((await Find("Bữa tiệc phương nam")).Single() is {Eligible:false,AllBranches:false} foreign&&foreign.Branches.Single().Id==2&&foreign.UnavailableReason!.Contains("chi nhánh"),"wrong-branch lookup preserves existence and reports exact branch reason");
        Check((await Find("Mâm hoàng gia")).Single().UnavailableReason!.Contains("ngừng"),"inactive Combo not offered for purchase");
        Check((await Find("Bữa cơm truyền thống")).Single().UnavailableReason!.Contains("thành phần"),"inactive ingredient blocks purchase without claiming nonexistent Combo");
        var session=new ActionSession();var gate=new AiRequestGate();var fake=new FakeGemini();Guid convo;
        AiActionService Actions(KDContext db)
        {
            var membership=new MembershipService(db);var settlement=new MomoSettlementService(db,new NeverProvider(),membership);
            return new(db,new AccessControl(db,config),new PromotionCatalogService(db,settlement),settlement,new DeliveryOrderService(db,new AccessControl(db,config),membership,settlement,Microsoft.Extensions.Options.Options.Create(new PaymentLedgerOptions{Enabled=true}),TimeProvider.System));
        }
        AiChatService Chat(KDContext db,IGeminiClient client)
        {
            var http=new DefaultHttpContext{User=caller};http.Features.Set<Microsoft.AspNetCore.Http.Features.ISessionFeature>(new ActionSessionFeature{Session=session});
            return new(db,new AccessControl(db,config),client,new RestaurantAiTools(db,new PromotionCatalogService(db)),gate,Actions(db),new HttpContextAccessor{HttpContext=http});
        }
        await using(var db=new Fixture(opts)){var c=new tblAiConversation{IdUser=1,CreatedAtUtc=DateTime.UtcNow,UpdatedAtUtc=DateTime.UtcNow};db.Add(c);await db.SaveChangesAsync();convo=c.Id;}
        await using(var db=new Fixture(opts))
        {
            var reply=await Chat(db,fake).SendAsync(caller,new(){ConversationId=convo,RequestId=Guid.NewGuid(),Text="Giao hàng tại chi nhánh 1, có Combo Mua 3 tặng 1 giá 200k không?"},default);
            Check(reply.Products.Any(p=>p.Key==-101)&&reply.Text.Contains("Mua 3 tặng 1")&&reply.Text.Contains("200.000")&&fake.Calls==0,"named public question returns verified DTO/text instead of hallucinated model denial");
            await session.CommitAsync();
        }
        await using(var db=new Fixture(opts)){(await db.Combos.SingleAsync(c=>c.IdCombo==101)).Price=205000;await db.SaveChangesAsync();}
        await using(var db=new Fixture(opts))
        {
            var reply=await Chat(db,fake).SendAsync(caller,new(){ConversationId=convo,RequestId=Guid.NewGuid(),Text="Mua 3 tang 1"},default);
            Check(reply.Products.Single().Price==205000&&reply.Text.Contains("205.000"),"next direct question refreshes SQL price instead of using old chat context");
        }
        await using(var db=new Fixture(opts)){(await db.Combos.SingleAsync(c=>c.IdCombo==101)).Price=200000;await db.SaveChangesAsync();}
        AiActionPreview preview;
        await using(var db=new Fixture(opts))
        {
            using var wire=new Capture();wire.Responses.Enqueue((System.Net.HttpStatusCode.OK,"""{"candidates":[{"content":{"role":"model","parts":[{"functionCall":{"name":"prepare_delivery","args":{"branchId":1,"changes":[{"key":-101,"quantity":1,"operation":"add"}]}}}]}}]}"""));
            wire.Responses.Enqueue((System.Net.HttpStatusCode.OK,"""{"candidates":[{"content":{"parts":[{"text":"Không có Combo này trong catalog."}]}}]}"""));
            var client=new GeminiClient(new HttpClient(wire),Microsoft.Extensions.Options.Options.Create(new GeminiOptions{Enabled=true,ApiKey="synthetic-combo"}));
            var reply=await Chat(db,client).SendAsync(caller,new(){ConversationId=convo,RequestId=Guid.NewGuid(),Text="Thêm 1 Combo Mua 3 tặng 1 và chuẩn bị giao hàng tại chi nhánh 1"},default);
            Check(reply.Actions.Count==1&&!reply.Text.Contains("Không có")&&reply.Products.Any(p=>p.Key==-101),"Function Calling uses typed Combo ID and backend overrides stale/false negative provider prose");preview=reply.Actions.Single();
            using var body=JsonDocument.Parse(wire.Bodies[0]);var prompt=body.RootElement.GetProperty("contents").EnumerateArray().Last().GetProperty("parts")[0].GetProperty("text").GetString()!;
            Check(prompt.Contains("Mua 3 tặng 1")&&prompt.Contains("Components")&&prompt.Contains("200000")&&prompt.Contains("-101"),"actual Gemini payload contains fresh name/price/components/typed ID");
            await session.CommitAsync();
        }
        await using(var db=new Fixture(opts))
        {
            var done=await Actions(db).ConfirmAsync(caller,new(preview.Id,preview.Version,preview.RequestId),session,false,default);
            Check(done.Status==1&&done.NextUrl=="/Delivery/Checkout"&&session.GetObjectFromJson<List<CartItem>>("Cart").Single() is {IdCombo:101,Quantity:1,Price:200000},"confirmation adds exactly one Combo and hands off to existing Delivery Checkout");
        }
        await using(var db=new Fixture(opts))
        {
            var membership=new MembershipService(db);var settlement=new MomoSettlementService(db,new NeverProvider(),membership);
            var service=new DeliveryOrderService(db,new AccessControl(db,config),membership,settlement,Microsoft.Extensions.Options.Options.Create(new PaymentLedgerOptions{Enabled=true}),TimeProvider.System);
            var http=new DefaultHttpContext{User=caller};http.Features.Set<Microsoft.AspNetCore.Http.Features.ISessionFeature>(new ActionSessionFeature{Session=session});
            var controller=new DeliveryController(db,service,new AccessControl(db,config),new PromotionCatalogService(db)){ControllerContext=new(){HttpContext=http}};
            var page=(ViewResult)await controller.Checkout();
            Check(controller.ModelState.IsValid&&page.Model is DeliveryCheckoutPage p&&p.Form.BranchId==1&&p.Items.Single().IdCombo==101,"real customer Delivery.Checkout controller loads Combo and branch with intact form contract");
        }
        await using(var db=new Fixture(opts))
        {
            using var args=JsonDocument.Parse(JsonSerializer.Serialize(new{branchId=1,bookingDate=KD_Restaurant.Utilities.BookingSchedule.VietnamNow.Date.AddDays(1).ToString("yyyy-MM-dd"),timeSlot="18:30"}));
            var scheduled=await Actions(db).ProposeAsync(caller,convo,Guid.NewGuid(),0,"prepare_delivery",args.RootElement,new(){BranchId=1,OrderType=OrderType.Delivery},session,default);
            await Actions(db).ConfirmAsync(caller,new(scheduled.Id,scheduled.Version,scheduled.RequestId),session,false,default);
        }
        await using(var db=new Fixture(opts))
        {
            var membership=new MembershipService(db);var settlement=new MomoSettlementService(db,new NeverProvider(),membership);
            var service=new DeliveryOrderService(db,new AccessControl(db,config),membership,settlement,Microsoft.Extensions.Options.Options.Create(new PaymentLedgerOptions{Enabled=true}),TimeProvider.System);
            var http=new DefaultHttpContext{User=caller};http.Features.Set<Microsoft.AspNetCore.Http.Features.ISessionFeature>(new ActionSessionFeature{Session=session});
            var controller=new DeliveryController(db,service,new AccessControl(db,config),new PromotionCatalogService(db)){ControllerContext=new(){HttpContext=http}};
            var page=(DeliveryCheckoutPage)((ViewResult)await controller.Checkout()).Model!;
            Check(page.Form.BranchId==1&&page.Form.Mode==DeliveryMode.Scheduled&&page.Form.ScheduledLocal==KD_Restaurant.Utilities.BookingSchedule.VietnamNow.Date.AddDays(1).AddHours(18).AddMinutes(30)&&page.Items.Single().IdCombo==101,"scheduled AI handoff preserves branch/date/time/Combo through actual Delivery.Checkout");
            foreach(var json in new[]{"""{"branchId":1,"bookingDate":"2099-01-02"}""","""{"branchId":1,"timeSlot":"18:30"}""","""{"branchId":1,"bookingDate":"2099-01-02","timeSlot":"29:90"}"""})
            {
                using var args=JsonDocument.Parse(json);var denied=false;
                try{await Actions(db).ProposeAsync(caller,convo,Guid.NewGuid(),0,"prepare_delivery",args.RootElement,new(){BranchId=1,OrderType=OrderType.Delivery},session,default);}
                catch(AiUnavailable){denied=true;}
                Check(denied,"partial/invalid delivery schedule never silently becomes immediate delivery");
            }
        }
        return count;
    }
}
