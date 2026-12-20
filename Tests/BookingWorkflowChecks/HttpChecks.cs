using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using KD_Restaurant.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using KD_Restaurant.Extensions;

internal static class HttpChecks
{
 public static async Task<int> RunAsync(DbContextOptions<KDContext> options,IConfiguration config,IOptions<BookingWorkflowOptions> policy,Func<Task<int>> seed)
 {
  var builder=WebApplication.CreateBuilder(new WebApplicationOptions{ApplicationName=typeof(ReservationsController).Assembly.GetName().Name,ContentRootPath=Directory.GetCurrentDirectory(),EnvironmentName="WorkflowSqlFixture"});
  builder.Logging.ClearProviders();builder.WebHost.UseUrls("http://127.0.0.1:0");builder.Configuration.AddConfiguration(config);
  builder.Services.AddScoped<KDContext>(_=>new Fixture(options));builder.Services.AddSingleton(policy);
  builder.Services.AddMemoryCache();
  builder.Services.AddHttpClient<HomeWeatherClient>().ConfigurePrimaryHttpMessageHandler(() => new OfflineWeather());
  builder.Services.AddDistributedMemoryCache();builder.Services.AddSession();
  builder.Services.AddLocalization(o=>o.ResourcesPath="Resources");builder.Services.AddScoped<KD_Restaurant.Localization.CustomerText>();builder.Services.AddScoped<CustomerPresentationService>();
  builder.Services.AddSingleton<IMomoPaymentService,NoNetworkMomo>();builder.Services.AddScoped<IMembershipService,MembershipService>();
  builder.Services.AddScoped<MomoSettlementService>();builder.Services.AddScoped<BookingSelfCancellationService>();
  builder.Services.AddSingleton<IEmailSender,CaptureSender>();builder.Services.AddScoped<BookingEmailDispatcher>();
  builder.Services.AddScoped<AccessControl>();builder.Services.AddHttpContextAccessor();builder.Services.AddAuthorization();builder.Services.AddScoped<IAuthorizationHandler,PermissionHandler>();
  builder.Services.AddAuthentication("Fixture").AddScheme<AuthenticationSchemeOptions,Auth>("Fixture",_=>{});
  builder.Services.AddControllersWithViews(o=>o.Filters.Add<AdminAccessFilter>()).AddApplicationPart(typeof(ReservationsController).Assembly);
  await using var app=builder.Build();
  app.Use(async(context,next)=>{try{await next();}catch(Exception ex){Console.WriteLine("Isolated HTTP failure: "+ex.GetType().Name+": "+ex.Message);throw;}});
  app.UseRouting();app.UseSession();app.UseAuthentication();app.UseAuthorization();
  // Test-only cart setup. This route exists only in the ephemeral LocalDB host, never the application.
  app.MapGet("/fixture-cart",async (HttpContext http,KDContext db)=>
  {
   var menu=await db.tblMenuItem.FirstOrDefaultAsync();
   if(menu==null){var category=new tblMenuCategory{Title="Fixture",IsActive=true};menu=new tblMenuItem{Title="Fixture",Category=category,Price=100000,PriceCost=20000,IsActive=true};db.Add(menu);await db.SaveChangesAsync();}
   http.Session.SetObjectAsJson("Cart",new List<CartItem>{new(){IdMenuItem=menu.IdMenuItem,Price=100000,OriginalPrice=100000,Quantity=1}});
   return Results.Ok();
  });
  app.MapGet("/fixture-csrf",(HttpContext http,IAntiforgery antiforgery)=>antiforgery.GetAndStoreTokens(http).RequestToken);
  app.MapControllerRoute("areas","{area:exists}/{controller=Home}/{action=Index}/{id?}");app.MapControllerRoute("default","{controller=Home}/{action=Index}/{id?}");
  await app.StartAsync();var checks=0;void Check(bool ok,string name){if(!ok)throw new Exception("HTTP FAIL: "+name);checks++;Console.WriteLine("PASS: HTTP "+name);}
  try
  {
   var url=app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
   using var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){BaseAddress=new Uri(url)};
   var id=await seed();
   Check((await client.PostAsync("/Reservations/Cancel",new FormUrlEncodedContent(new Dictionary<string,string>{{"id",id.ToString()}}))).StatusCode==HttpStatusCode.Unauthorized,"anonymous cancellation rejected");
   client.DefaultRequestHeaders.Add("X-Fixture-User","20");
   var editPath = "/Reservations/Edit/" + id;
   var initialDetails = await client.GetStringAsync("/Reservations/Details/" + id);
   Check(initialDetails.Contains(editPath), "eligible owner sees edit link");
   var editHtml = await client.GetStringAsync(editPath);
   var version = System.Text.RegularExpressions.Regex.Match(editHtml,"name=\"Version\"[^>]*value=\"([A-F0-9]{64})\"").Groups[1].Value;
   Check(version.Length==64 && editHtml.Contains("__RequestVerificationToken") && editHtml.Contains("value=\"18:30\""), "edit form includes version, slot and token");
   var editFields = new Dictionary<string,string> { ["Version"]=version, ["Date"]=KD_Restaurant.Utilities.BookingSchedule.VietnamNow.Date.AddDays(5).ToString("yyyy-MM-dd"),
       ["Slot"]="17:30", ["Guests"]="3", ["Note"]="Fixture edit", ["IdTable"]="999", ["IdBranch"]="999", ["IdStatus"]="2" };
   Check((await client.PostAsync(editPath,new FormUrlEncodedContent(editFields))).StatusCode==HttpStatusCode.BadRequest,"edit rejects missing CSRF");
   editFields["__RequestVerificationToken"]=await client.GetStringAsync("/fixture-csrf");
   Check((await client.PostAsync(editPath,new FormUrlEncodedContent(editFields))).StatusCode==HttpStatusCode.Redirect,"edit POST");
   var updatedDetails=await client.GetStringAsync("/Reservations/Details/"+id);
   Check(updatedDetails.Contains("17:30") && updatedDetails.Contains("Fixture edit") && updatedDetails.Contains(editPath),"updated details remain eligible after overposting");
   Check((await client.GetAsync("/Reservations/Cancel?id="+id)).StatusCode==HttpStatusCode.MethodNotAllowed,"GET cancellation rejected");
   Check((await client.PostAsync("/Reservations/Cancel",new FormUrlEncodedContent(new Dictionary<string,string>{{"id",id.ToString()}}))).StatusCode==HttpStatusCode.BadRequest,"missing antiforgery rejected");
   client.DefaultRequestHeaders.Remove("X-Fixture-User");client.DefaultRequestHeaders.Add("X-Fixture-User","21");
   var otherToken=await client.GetStringAsync("/fixture-csrf");
   Check((await client.PostAsync("/Reservations/Cancel",new FormUrlEncodedContent(new Dictionary<string,string>{{"id",id.ToString()},{"__RequestVerificationToken",otherToken}}))).StatusCode==HttpStatusCode.NotFound,"valid CSRF but different owner rejected");
   client.DefaultRequestHeaders.Remove("X-Fixture-User");client.DefaultRequestHeaders.Add("X-Fixture-User","20");
   var token=await client.GetStringAsync("/fixture-csrf");
   Check((await client.PostAsync("/Reservations/Cancel",new FormUrlEncodedContent(new Dictionary<string,string>{{"id",id.ToString()},{"__RequestVerificationToken",token}}))).StatusCode==HttpStatusCode.Redirect,"owner POST with CSRF commits cancellation");
   Check((await client.GetAsync("/Admin/BookingWorkflow?bookingId="+id)).StatusCode==HttpStatusCode.Forbidden,"customer cannot access admin workflow");
   Check((await client.PostAsync("/Admin/BookingWorkflow/RetryEmail",new FormUrlEncodedContent(new Dictionary<string,string>()))).StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.BadRequest,"customer cannot resend admin email");
   foreach(var withItems in new[]{false,true})
   {
    if(withItems)Check((await client.GetAsync("/fixture-cart")).IsSuccessStatusCode,"prepare isolated cart");
    var marker="http-create-"+Guid.NewGuid().ToString("N");
    token=await client.GetStringAsync("/fixture-csrf");
    var form=new Dictionary<string,string>{{"IdBranch","1"},{"BookingDate",DateTime.Today.AddDays(15).ToString("yyyy-MM-dd")},
     {"TimeSlot","18:30"},{"NumberGuests","2"},{"Note",marker},{"FullName","Fixture owner"},{"PhoneNumber","0900000000"},
     {"Email","capture@example.invalid"},{"reservationOnly",(!withItems).ToString()},{"IdTable","1"},{"TableId","1"},{"__RequestVerificationToken",token}};
    var draftResponse=await client.PostAsync("/Cart/PlaceOrder",new FormUrlEncodedContent(form));
    Check(draftResponse.StatusCode==HttpStatusCode.Redirect,"real PlaceOrder POST succeeds items="+withItems);
    await using(var db=new Fixture(options))Check(!await db.tblBooking.AnyAsync(b=>b.Note==marker),"PlaceOrder stores Draft without creating Booking");
    var draftHtml=await client.GetStringAsync(draftResponse.Headers.Location);
    var draftKey=System.Text.RegularExpressions.Regex.Match(draftHtml,"name=\"requestKey\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
    Check(Guid.TryParse(draftKey,out _),"checkout exposes session Draft key");
    Check((await client.PostAsync("/Cart/SubmitBooking",new FormUrlEncodedContent(new Dictionary<string,string>{{"requestKey",draftKey},{"paymentMethod","IN_STORE"},{"__RequestVerificationToken",token}}))).StatusCode==HttpStatusCode.Redirect,"explicit in-store submission confirms Booking without collecting money");
    int created;
    await using(var db=new Fixture(options))
    {
     var b=await db.tblBooking.SingleAsync(b=>b.Note==marker);created=b.IdBooking;
     Check(b.IdTable==null&&b.IdStatus==1&&b.isActive&&b.IdCustomer==1&&!await db.BookingConfirmations.AnyAsync(c=>c.BookingId==created)&&
      !await db.BookingEmailOutbox.AnyAsync(e=>e.BookingId==created),"fresh SQL: customer POST ignores table injection and creates no confirmation/email");
     Check(await db.tblOrder.CountAsync(o=>o.IdBooking==created)==(withItems?1:0),"real PlaceOrder persisted expected orders");
    }
    var details=await client.GetAsync("/Reservations/Details/"+created);
    Check(details.StatusCode==HttpStatusCode.OK&&(await details.Content.ReadAsStringAsync()).Contains("data-self-cancel-code=\"ALLOWED\""),"owner GET renders shared ALLOWED policy before cancellation");
    var cancelForm=new Dictionary<string,string>{{"id",created.ToString()},{"__RequestVerificationToken",token},{"CanSelfCancel","true"}};
    Check((await client.PostAsync("/Reservations/Cancel",new FormUrlEncodedContent(cancelForm))).StatusCode==HttpStatusCode.Redirect,"real customer POST cancels new booking items="+withItems);
    Check((await client.PostAsync("/Reservations/Cancel",new FormUrlEncodedContent(cancelForm))).StatusCode==HttpStatusCode.Redirect,"repeated HTTP cancellation stays idempotent");
    await using(var db=new Fixture(options))
    {
     Check(!(await db.tblBooking.FindAsync(created))!.isActive&&await db.BookingCancellations.CountAsync(c=>c.BookingId==created)==1&&
      await db.BookingEmailOutbox.CountAsync(e=>e.BookingId==created&&e.EventType==BookingEmailEvent.Cancellation)==1&&
      !await db.BookingEmailOutbox.AnyAsync(e=>e.BookingId==created&&e.EventType==BookingEmailEvent.AssignedConfirmation)&&
      !await db.BookingRefundRequests.AnyAsync(r=>r.BookingId==created),"fresh SQL: exactly one cancellation/event2, no fake refund/event1");
     if(withItems)Check((await db.tblOrder.SingleAsync(o=>o.IdBooking==created)).HasVoidMarker&&await db.tblOrder_detail.AnyAsync(d=>d.Order.IdBooking==created),"unpaid order voided and details preserved");
    }
   }
   var tableOnly=await seed();
   await using(var db=new Fixture(options)){(await db.tblBooking.FindAsync(tableOnly))!.IdTable=1;await db.SaveChangesAsync();}
   var deniedDetails=await client.GetAsync("/Reservations/Details/"+tableOnly);
   Check(deniedDetails.StatusCode==HttpStatusCode.OK&&(await deniedDetails.Content.ReadAsStringAsync()).Contains("data-self-cancel-code=\"ASSIGNMENT_UNVERIFIED\""),"GET classifies table without evidence as unverified");
   var forged=await client.PostAsync("/Reservations/Cancel",new FormUrlEncodedContent(new Dictionary<string,string>{{"id",tableOnly.ToString()},{"CanSelfCancel","true"},{"SelfCancelCode","ALLOWED"},{"__RequestVerificationToken",token}}));
   Check(forged.StatusCode==HttpStatusCode.Conflict&&forged.Headers.GetValues("X-Booking-SelfCancel-Code").Single()=="ASSIGNMENT_UNVERIFIED","POST rechecks shared policy despite forged client permission flags");
   await using(var db=new Fixture(options))Check((await db.tblBooking.FindAsync(tableOnly))!.isActive&&!await db.BookingCancellations.AnyAsync(c=>c.BookingId==tableOnly),"denied forged POST has no persisted cancellation");
   // An account disabled after a principal was issued still cannot use that principal to cancel.
   var inactive=await seed();
   await using(var db=new Fixture(options)){(await db.tblUser.FindAsync(20))!.IsActive=false;await db.SaveChangesAsync();}
   Check((await client.PostAsync("/Reservations/Cancel",new FormUrlEncodedContent(new Dictionary<string,string>{{"id",inactive.ToString()},{"__RequestVerificationToken",token}}))).StatusCode==HttpStatusCode.NotFound,"inactive owner rejected despite old fixture principal");
   await using(var db=new Fixture(options))Check((await db.tblBooking.FindAsync(inactive))!.isActive&&!await db.BookingCancellations.AnyAsync(c=>c.BookingId==inactive),"inactive denial leaves persisted booking unchanged");
  }
  finally{await app.StopAsync();}
  return checks;
 }
 private sealed class OfflineWeather : HttpMessageHandler
 {
  protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
   => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
 }
 private sealed class Auth(IOptionsMonitor<AuthenticationSchemeOptions> options,ILoggerFactory logger,UrlEncoder encoder):AuthenticationHandler<AuthenticationSchemeOptions>(options,logger,encoder)
 {
  protected override Task<AuthenticateResult>HandleAuthenticateAsync()
  {
   var id=Request.Headers["X-Fixture-User"].ToString();if(id is not("20" or "21"))return Task.FromResult(AuthenticateResult.NoResult());
   return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,id),new(ClaimTypes.Role,"Customer")],Scheme.Name)),Scheme.Name)));
  }
 }
}
