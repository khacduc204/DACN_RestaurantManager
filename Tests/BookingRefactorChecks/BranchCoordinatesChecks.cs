using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using KD_Restaurant.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Services;
using KD_Restaurant.Security;
using KD_Restaurant.ViewModels;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

internal static class BranchCoordinatesChecks
{
 public static async Task SqlReadOnlyAsync()
 {
  await using var db=new KDContext(new DbContextOptionsBuilder<KDContext>().UseSqlServer(@"Server=KHACDUC204\SQLEXPRESS;Database=KD_Restaurant;Integrated Security=true;TrustServerCertificate=true;Connect Timeout=8;Application Name=KD BranchCoordinates ReadOnly").Options);
  await db.Database.OpenConnectionAsync();await using(var cmd=db.Database.GetDbConnection().CreateCommand())
  {
   cmd.CommandTimeout=10;cmd.CommandText="SELECT CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')),DB_NAME(),CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status'))";
   await using var r=await cmd.ExecuteReaderAsync();if(!await r.ReadAsync()||r.GetString(0)!=@"KHACDUC204\SQLEXPRESS"||r.GetString(1)!="KD_Restaurant"||r.GetString(2)!="ONLINE")throw new Exception("Wrong read-only target");
  }
  var rows=await db.tblBranch.AsNoTracking().OrderBy(b=>b.IdBranch).Select(b=>new{b.IdBranch,b.Latitude,b.Longitude,b.IsActive}).ToListAsync();
  if(rows.Any(b=>b.IsActive&&!BranchCoordinates.Valid(b.Latitude,b.Longitude))||db.ChangeTracker.Entries().Any())throw new Exception("Unverified actual coordinates");
  Console.WriteLine($"PASS: real SQL SELECT materializes nullable float coordinates for {rows.Count} branches; no schema/data changes or provider calls.");
 }
 public static async Task RunAsync()
 {
  var count=0;void Check(bool ok,string label){if(!ok)throw new Exception(label);count++;}
  var fallback=new HomeWeatherOptions{Branches=new(){[1]=new(){Latitude=18,Longitude=105},[2]=new(){Latitude=-20,Longitude=120}}};
  Check(BranchCoordinates.Resolve(1,21,106,fallback)==new BranchCoordinate(21,106),"database takes precedence over configuration");
  foreach(var invalid in new[]{(Latitude:(double?)null,Longitude:(double?)null),(double.NaN,(double?)105),(91,(double?)105),((double?)18,double.PositiveInfinity),(18,(double?)181),(null,(double?)105)})
   Check(BranchCoordinates.Resolve(1,invalid.Latitude,invalid.Longitude,fallback)==new BranchCoordinate(18,105),"invalid/missing database pair falls back to same branch");
  Check(BranchCoordinates.Resolve(3,null,null,fallback)==null&&BranchCoordinates.Resolve(0,18,105,fallback)==null,"missing branch never borrows another branch coordinates");
  Check(BranchCoordinates.Valid(-90,-180)&&BranchCoordinates.Valid(90,180)&&BranchCoordinates.Valid(0,0),"valid coordinate boundaries include zero");
  foreach(var values in new[]{(Lat:(double?)18,Lon:(double?)null),(double.NaN,(double?)1),(1,(double?)double.NegativeInfinity),(91,(double?)0),(0,(double?)181)})
  {var form=new BranchFormModel{BranchName="Synthetic",Latitude=values.Lat,Longitude=values.Lon};var errors=new List<ValidationResult>();Check(!Validator.TryValidateObject(form,new ValidationContext(form),errors,true),"server validates pair, finite numbers and ranges");}
  foreach(var pair in new[]{((double?)null,(double?)null),((double?)0,(double?)0),((double?)-90,(double?)-180)}){var form=new BranchFormModel{BranchName="Synthetic",Latitude=pair.Item1,Longitude=pair.Item2};Check(Validator.TryValidateObject(form,new ValidationContext(form),[],true),"legacy null pair and valid boundaries allowed");}
  await using(var modelDb=new KDContext(new DbContextOptionsBuilder<KDContext>().UseSqlServer("Server=never-open.invalid;Database=ModelOnly;Integrated Security=true").Options))
  {
   var branch=modelDb.Model.FindEntityType(typeof(tblBranch))!;
   foreach(var name in new[]{"Latitude","Longitude"})Check(branch.FindProperty(name) is {IsNullable:true,ClrType:var type} p&&type==typeof(double?)&&p.GetColumnType()=="float","EF nullable double to existing SQL float mapping");
  }
  var dbOptions=new DbContextOptionsBuilder<KDContext>().UseInMemoryDatabase("BranchCoordinates_"+Guid.NewGuid()).Options;
  await using(var db=new KDContext(dbOptions))
  {
   db.AddRange(new tblRole{IdRole=1,RoleName="Admin"},new tblRole{IdRole=2,RoleName="Customer"},new tblUser{IdUser=11,IdRole=1,UserName="fixture-admin",Password="synthetic",IsActive=true},new tblUser{IdUser=12,IdRole=2,UserName="fixture-customer",Password="synthetic",IsActive=true},new tblBranch{IdBranch=1,BranchName="Fixture",Latitude=21,Longitude=106,IsActive=true},new tblBranch{IdBranch=2,BranchName="Legacy fallback",IsActive=true},new tblBranch{IdBranch=9,BranchName="Missing",IsActive=true},new tblBranch{IdBranch=99,BranchName="Inactive",Latitude=22,Longitude=107,IsActive=false});await db.SaveChangesAsync();
  }
  var wire=new WeatherWire();using var http=new HttpClient(wire){BaseAddress=new Uri("https://api.open-meteo.com/")};using var cache=new MemoryCache(new MemoryCacheOptions());
  var weather=new HomeWeatherClient(http,cache,Options.Create(fallback),Microsoft.Extensions.Logging.Abstractions.NullLogger<HomeWeatherClient>.Instance);
  var builder=WebApplication.CreateBuilder(new WebApplicationOptions{ApplicationName=typeof(HomeController).Assembly.GetName().Name,ContentRootPath=Directory.GetCurrentDirectory(),EnvironmentName="BranchCoordinatesFixture"});
  builder.Configuration.Sources.Clear();builder.Configuration.AddInMemoryCollection(new Dictionary<string,string?>{["Security:SuperAdminUserIds:0"]="11"});builder.Logging.ClearProviders();builder.WebHost.UseUrls("http://127.0.0.1:0");
  builder.Services.AddScoped(_=>new KDContext(dbOptions));builder.Services.AddSingleton<IOptions<HomeWeatherOptions>>(Options.Create(fallback));builder.Services.AddSingleton(weather);builder.Services.AddScoped<CustomerPresentationService>();builder.Services.AddScoped<AccessControl>();builder.Services.AddHttpContextAccessor();builder.Services.AddDistributedMemoryCache();builder.Services.AddSession();builder.Services.AddLocalization(o=>o.ResourcesPath="Resources");builder.Services.AddScoped<KD_Restaurant.Localization.CustomerText>();builder.Services.AddControllersWithViews().AddApplicationPart(typeof(HomeController).Assembly);
  builder.Services.AddAuthentication("Fixture").AddScheme<AuthenticationSchemeOptions,Auth>("Fixture",_=>{});builder.Services.AddAuthorization();builder.Services.AddScoped<IAuthorizationHandler,PermissionHandler>();
  await using var app=builder.Build();app.UseRouting();app.Use(async(h,next)=>{var culture=CultureInfo.CurrentCulture;try{CultureInfo.CurrentCulture=new CultureInfo(h.Request.Headers["X-Fixture-Culture"].FirstOrDefault()??"vi-VN");await next();}finally{CultureInfo.CurrentCulture=culture;}});app.UseSession();app.UseAuthentication();app.UseAuthorization();
  app.MapGet("/fixture/csrf",(HttpContext h,IAntiforgery anti)=>anti.GetAndStoreTokens(h).RequestToken);app.MapControllerRoute("areas","{area:exists}/{controller=Home}/{action=Index}/{id?}");app.MapControllerRoute("default","{controller=Home}/{action=Index}/{id?}");await app.StartAsync();
  try
  {
   using var handler=new HttpClientHandler{CookieContainer=new CookieContainer(),AllowAutoRedirect=false};using var client=new HttpClient(handler){BaseAddress=new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())};client.DefaultRequestHeaders.Add("X-Fixture-Actor","11");
   async Task<HttpResponseMessage> Post(string action,Dictionary<string,string> values){values["__RequestVerificationToken"]=await client.GetStringAsync("/fixture/csrf");return await client.PostAsync(action,new FormUrlEncodedContent(values));}
   async Task<List<StoreBranchViewModel>> Locator(){await using var db=new KDContext(dbOptions);var c=new HomeController(db,Microsoft.Extensions.Logging.Abstractions.NullLogger<HomeController>.Instance);return ((StoreLocatorViewModel)((Microsoft.AspNetCore.Mvc.ViewResult)await c.StoreLocator(Options.Create(fallback),default)).Model!).Branches.ToList();}
   var original=(await Locator()).Single(b=>b.Id==1);Check(original.Latitude==21&&original.Longitude==106,"Store Locator uses live database over fallback");
   var reading=await client.GetFromJsonAsync<HomeWeatherReading>("/Home/Weather?branchId=1");Check(reading!.Available&&wire.Urls.Last().Contains("latitude=21&longitude=106"),"Weather uses same database coordinate resolution");
   await client.GetAsync("/Home/Weather?branchId=1");Check(wire.Urls.Count==1,"15-minute cache reused for same location");
   foreach(var culture in new[]{"vi-VN","en-US"})foreach(var separator in new[]{".",","})
   {
    client.DefaultRequestHeaders.Remove("X-Fixture-Culture");client.DefaultRequestHeaders.Add("X-Fixture-Culture",culture);
    var response=await Post("/Admin/Branch/Create",new(){["BranchName"]="Dynamic "+culture+separator,["Latitude"]="18"+separator+"680220191914213",["Longitude"]="105"+separator+"70465293842659",["IsActive"]="true"});
    Check(response.StatusCode==HttpStatusCode.Redirect,"actual Admin Create POST accepts decimal punctuation independent of culture");
   }
   int added;await using(var db=new KDContext(dbOptions)){var branch=await db.tblBranch.OrderByDescending(b=>b.IdBranch).FirstAsync();added=branch.IdBranch;Check(branch.Latitude==18.680220191914213&&branch.Longitude==105.70465293842659,"Create preserves full double precision");}
   var dynamicBranch=(await Locator()).Single(b=>b.Id==added);Check(dynamicBranch.Latitude.HasValue&&!fallback.Branches.ContainsKey(added),"new branch appears without configuration/restart");
   reading=await client.GetFromJsonAsync<HomeWeatherReading>("/Home/Weather?branchId="+added);Check(reading is {Available:true}&&reading.BranchId==added,"new branch weather without configuration");
   await using(var db=new KDContext(dbOptions)){var chrome=await new CustomerPresentationService(db).ChromeAsync();Check(chrome.Branches.Any(b=>b.IdBranch==added)&&chrome.Branches.All(b=>b.IdBranch!=99),"existing dropdown automatically reads new active branch");}
   var editPage=await client.GetStringAsync("/Admin/Branch/Edit/"+added);Check(editPage.Contains("data-branch-coordinate=\"latitude\"")&&editPage.Contains("data-branch-coordinate=\"longitude\"")&&editPage.Contains("branch-coordinates.js"),"Edit Razor renders existing pair and scoped validation script");
   var fields=new Dictionary<string,string>{["Id"]=added.ToString(),["BranchName"]="Edited dynamic",["Latitude"]="20.1234567890123",["Longitude"]="106.9876543210123",["IsActive"]="true"};
   Check((await Post("/Admin/Branch/Edit/"+added,fields)).StatusCode==HttpStatusCode.Redirect,"Edit saves new coordinates through existing permission guard");
   var calls=wire.Urls.Count;reading=await client.GetFromJsonAsync<HomeWeatherReading>("/Home/Weather?branchId="+added);Check(reading!.Available&&wire.Urls.Count==calls+1&&wire.Urls.Last().Contains("latitude=20.1234567890123&longitude=106.9876543210123"),"changed coordinates bypass old weather cache");
   Check((await Locator()).Single(b=>b.Id==added).Latitude==20.1234567890123,"Store Locator refresh reads edited coordinates");
   fields.Remove("Latitude");fields.Remove("Longitude");fields["BranchName"]="Only name edit";await Post("/Admin/Branch/Edit/"+added,fields);
   await using(var db=new KDContext(dbOptions)){var branch=await db.tblBranch.FindAsync(added);Check(branch!.Latitude==20.1234567890123&&branch.Longitude==106.9876543210123,"old form callers editing other fields do not erase coordinates");}
   foreach(var invalid in new[]{("91","105"),("18","181"),("NaN","105"),("18","Infinity"),("18",""),("","105"),("1,234.5","105")})
   {
    var denied=await Post("/Admin/Branch/Edit/"+added,new(){["Id"]=added.ToString(),["BranchName"]="Must not persist",["Latitude"]=invalid.Item1,["Longitude"]=invalid.Item2,["IsActive"]="true"});Check(denied.StatusCode==HttpStatusCode.OK,"invalid coordinate POST returns validation form");
    await using var db=new KDContext(dbOptions);var branch=await db.tblBranch.FindAsync(added);Check(branch!.BranchName=="Only name edit"&&branch.Latitude==20.1234567890123,"invalid coordinate request cannot update any branch field");
   }
   Check((await client.GetAsync("/Home/Weather?branchId=99")).StatusCode==HttpStatusCode.NotFound&&!(await Locator()).Any(b=>b.Id==99),"inactive branch excluded from weather and locator");
   Check((await Post("/Admin/Branch/Edit/"+added,new(){["Id"]=added.ToString(),["BranchName"]="Must not clear",["Latitude"]="",["IsActive"]="true"})).StatusCode==HttpStatusCode.OK,"a one-field empty post cannot erase the saved pair");
   await Post("/Admin/Branch/ToggleStatus",new(){["id"]=added.ToString()});
   Check(!(await Locator()).Any(b=>b.Id==added)&&(await client.GetAsync("/Home/Weather?branchId="+added)).StatusCode==HttpStatusCode.NotFound,"newly inactive branch immediately excluded without cache leakage");
   await Post("/Admin/Branch/ToggleStatus",new(){["id"]=added.ToString()});
   Check((await Locator()).Single(b=>b.Id==added).Latitude==20.1234567890123,"reactivating branch preserves coordinates");
   var clear=await Post("/Admin/Branch/Edit/"+added,new(){["Id"]=added.ToString(),["BranchName"]="Cleared pair",["Latitude"]="",["Longitude"]="",["IsActive"]="true"});
   Check(clear.StatusCode==HttpStatusCode.Redirect&&(await Locator()).Single(b=>b.Id==added).Latitude==null,"explicit empty pair is supported for legacy compatibility");
   calls=wire.Urls.Count;reading=await client.GetFromJsonAsync<HomeWeatherReading>("/Home/Weather?branchId="+added);
   Check(reading is {Available:false}&&wire.Urls.Count==calls,"cleared location never returns the old coordinate cache");
   reading=await client.GetFromJsonAsync<HomeWeatherReading>("/Home/Weather?branchId=9");Check(reading is {Available:false,Temperature:null},"missing both sources returns honest no-weather state");
   reading=await client.GetFromJsonAsync<HomeWeatherReading>("/Home/Weather?branchId=2");Check(reading!.Available&&wire.Urls.Last().Contains("latitude=-20&longitude=120"),"legacy fallback remains scoped to own branch");
   client.DefaultRequestHeaders.Remove("X-Fixture-Actor");client.DefaultRequestHeaders.Add("X-Fixture-Actor","12");Check((await Post("/Admin/Branch/Create",new(){["BranchName"]="Forbidden",["Latitude"]="1",["Longitude"]="2"})).StatusCode==HttpStatusCode.Forbidden,"customer cannot create branches");
  }
  finally{await app.StopAsync();}
  Console.WriteLine($"PASS: {count} branch coordinate mapping/resolver/Admin HTTP/culture/cache/dynamic dropdown checks. Isolated InMemory; provider mock; no production writes.");
 }
 private sealed class WeatherWire:HttpMessageHandler
 {
  public List<string> Urls{get;}=[];
  protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){Urls.Add(request.RequestUri!.Query);return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("{\"current\":{\"temperature_2m\":27,\"weather_code\":0,\"is_day\":1,\"time\":1796700000}}",System.Text.Encoding.UTF8,"application/json")});}
 }
 private sealed class Auth(IOptionsMonitor<AuthenticationSchemeOptions> o,ILoggerFactory l,UrlEncoder e):AuthenticationHandler<AuthenticationSchemeOptions>(o,l,e)
 {
  protected override Task<AuthenticateResult> HandleAuthenticateAsync(){var id=Request.Headers["X-Fixture-Actor"].ToString();return Task.FromResult(id is "11" or "12"?AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,id),new(ClaimTypes.Role,id=="11"?"Admin":"Customer")],Scheme.Name)),Scheme.Name)):AuthenticateResult.NoResult());}
 }
}
