using System.Net;
using KD_Restaurant.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.ViewModels;
using KD_Restaurant.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

internal static class StoreLocatorChecks
{
 public static async Task RunAsync()
 {
  var count=0;void Check(bool ok,string name){if(!ok)throw new Exception(name);count++;}
  var options=new DbContextOptionsBuilder<KDContext>().UseInMemoryDatabase("Locator_"+Guid.NewGuid()).Options;
  var locations=new HomeWeatherOptions{Branches=new(){[1]=new(){Latitude=18.65,Longitude=105.69},[2]=new(){Latitude=double.NaN,Longitude=105},[99]=new(){Latitude=12,Longitude=13}}};
  await using(var db=new KDContext(options))
  {
   db.AddRange(new tblBranch{IdBranch=1,BranchName="Branch <script>alert(1)</script>",Address="Fixture address",PhoneNumber="0900000000",IsActive=true},new tblBranch{IdBranch=2,BranchName="No coordinates",Address="Another address",IsActive=true},new tblBranch{IdBranch=99,BranchName="Inactive",IsActive=false});
   db.Add(new tblRestaurantInfo{Id=1,OpenTime=new TimeSpan(9,0,0),CloseTime=new TimeSpan(23,0,0)});await db.SaveChangesAsync();
   var controller=new HomeController(db,Microsoft.Extensions.Logging.Abstractions.NullLogger<HomeController>.Instance);
   var result=(Microsoft.AspNetCore.Mvc.ViewResult)await controller.StoreLocator(Options.Create(locations),default);var model=(StoreLocatorViewModel)result.Model!;
   Check(model.Branches.Count==2&&!model.Branches.Any(b=>b.Id==99),"only real active branches exposed");
   Check(model.Branches.Single(b=>b.Id==1).Latitude==18.65&&model.Branches.Single(b=>b.Id==1).Longitude==105.69,"coordinates reused by real IdBranch");
   Check(model.Branches.Single(b=>b.Id==2).Latitude==null&&model.Branches.Single(b=>b.Id==2).Longitude==null,"invalid coordinates never replaced by fake defaults");
   Check(model.Branches.All(b=>b.Hours=="09:00 – 23:00"),"existing restaurant hours used without fabricated branch hours");
   Check(db.ChangeTracker.Entries().All(e=>e.State==EntityState.Unchanged),"StoreLocator controller is read-only");
  }
  var builder=WebApplication.CreateBuilder(new WebApplicationOptions{ApplicationName=typeof(HomeController).Assembly.GetName().Name,ContentRootPath=Directory.GetCurrentDirectory(),EnvironmentName="LocatorFixture"});
  builder.Configuration.Sources.Clear();builder.Configuration.AddInMemoryCollection();builder.Logging.ClearProviders();builder.WebHost.UseUrls("http://127.0.0.1:0");
  builder.Services.AddScoped(_=>new KDContext(options));builder.Services.AddSingleton<IOptions<HomeWeatherOptions>>(Options.Create(locations));builder.Services.AddScoped<CustomerPresentationService>();builder.Services.AddScoped<KD_Restaurant.Security.AccessControl>();builder.Services.AddHttpContextAccessor();builder.Services.AddDistributedMemoryCache();builder.Services.AddSession();
  builder.Services.AddLocalization(o=>o.ResourcesPath="Resources");builder.Services.AddScoped<KD_Restaurant.Localization.CustomerText>();builder.Services.AddControllersWithViews(o=>o.Filters.Add<KD_Restaurant.Localization.CustomerPresentationFilter>()).AddApplicationPart(typeof(HomeController).Assembly);
  await using var app=builder.Build();app.UseStaticFiles();app.UseRouting();app.UseMiddleware<KD_Restaurant.Localization.CustomerUiCultureMiddleware>();app.UseSession();app.MapControllerRoute("locator","{controller=Home}/{action=Index}/{id?}");await app.StartAsync();
  try
  {
   using var handler=new HttpClientHandler{CookieContainer=new CookieContainer()};using var client=new HttpClient(handler){BaseAddress=new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())};
   foreach(var language in new[]{"vi-VN","en-US"})
   {
    handler.CookieContainer.Add(client.BaseAddress,new Cookie("KD.UiLanguage",language));var html=await client.GetStringAsync("/Home/StoreLocator");
    Check(html.Contains(language=="vi-VN"?"lang=\"vi\"":"lang=\"en\""),"HTML language matches website language");
    var decoded=WebUtility.HtmlDecode(html);
    Check(decoded.Contains(language=="vi-VN"?"Sử dụng vị trí của tôi":"Use my location"),"geolocation action localized");
    Check(decoded.Contains(language=="vi-VN"?"Chưa có tọa độ xác minh":"No verified coordinates"),"missing coordinates clearly localized");
    Check(html.Contains("leaflet.js")&&!html.Contains("maps.googleapis.com")&&!html.Contains("AIza"),"local Leaflet replaces key-based Google Maps SDK");
    Check(!html.Contains("<script>alert(1)</script>")&&html.Contains("Branch &lt;script&gt;"),"database text safely encoded in cards/JSON");
    Check(html.Contains("action=\"/Cart/SelectDisplayBranch\"")&&html.Contains("__RequestVerificationToken"),"reservation CTA retains existing CSRF-protected branch guard");
    Check(html.Contains("data-locator-data")&&html.Contains("data-store-locator")&&html.Contains("data-locator-empty"),"Razor JS contract and no-coordinates cards present");
    Check(html.Contains("openstreetmap.org/fixthemap")&&html.Contains("routing.openstreetmap.de/about.html"),"routing attribution and map correction links present");
    await File.WriteAllTextAsync(Path.Combine(Path.GetTempPath(),"KD_StoreLocator_"+language+".html"),html);
   }
   foreach(var asset in new[]{"/assets/vendor/leaflet/leaflet.js","/assets/vendor/leaflet/leaflet.css","/assets/css/store-locator.css","/assets/js/store-locator.js"})Check((await client.GetAsync(asset)).IsSuccessStatusCode,"asset route served: "+asset);
  }
  finally{await app.StopAsync();}
  Console.WriteLine($"PASS: {count} Store Locator controller/Razor/HTTP/VI-EN/encoding/CTA/asset assertions. InMemory fixture; no real SQL/provider/geolocation.");
 }
}
