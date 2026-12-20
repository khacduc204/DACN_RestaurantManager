using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using System.Text.RegularExpressions;
using KD_Restaurant.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Options;
using KD_Restaurant.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

internal static class HomeHttpChecks
{
    public static async Task RunAsync(DbContextOptions<KDContext> options)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName = typeof(HomeController).Assembly.GetName().Name, ContentRootPath = Directory.GetCurrentDirectory(), EnvironmentName = "Development" });
        builder.Configuration.Sources.Clear(); builder.Configuration.AddInMemoryCollection();
        builder.Logging.ClearProviders(); builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddScoped(_ => new KDContext(options)); builder.Services.AddScoped<CustomerPresentationService>();
        builder.Services.AddScoped<KD_Restaurant.Security.AccessControl>();
        builder.Services.Configure<HomeWeatherOptions>(o => o.DefaultBranchId = 1);
        builder.Services.AddMemoryCache(); builder.Services.AddHttpClient<HomeWeatherClient>();
        builder.Services.AddDistributedMemoryCache(); builder.Services.AddSession(); builder.Services.AddHttpContextAccessor();
        builder.Services.AddLocalization(o => o.ResourcesPath = "Resources");
        builder.Services.AddScoped<KD_Restaurant.Localization.CustomerText>();
        builder.Services.AddControllersWithViews(o => o.Filters.Add<KD_Restaurant.Localization.CustomerPresentationFilter>()).AddViewLocalization().AddApplicationPart(typeof(HomeController).Assembly);
        builder.Services.AddSingleton<IMomoPaymentService,LocalGateway>();
        builder.Services.AddAuthentication("fixture").AddCookie("fixture");
        builder.Services.AddScoped<IMembershipService, MembershipService>();
        builder.Services.AddScoped<MomoSettlementService>();
        builder.Services.AddScoped<PromotionCatalogService>();
        builder.Services.AddScoped<DeliveryOrderService>();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.Configure<PaymentLedgerOptions>(o=>o.Enabled=true);
        await using var app = builder.Build();
        app.UseStaticFiles(); app.UseRouting(); app.UseMiddleware<KD_Restaurant.Localization.CustomerUiCultureMiddleware>(); app.UseSession(); app.UseMiddleware<KD_Restaurant.Services.Ai.AiCartSessionMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/fixture-customer", async context => {
            await context.SignInAsync("fixture",new ClaimsPrincipal(new ClaimsIdentity(new[]{
                new Claim(ClaimTypes.NameIdentifier,"93"),new Claim(ClaimTypes.Role,"Customer")
            },"fixture")));
        });
        app.MapControllerRoute("home-check", "{controller=Home}/{action=Index}/{id?}");
        await app.StartAsync();
        try
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var handler = new HttpClientHandler { CookieContainer = new CookieContainer(), AllowAutoRedirect = false };
            using var client = new HttpClient(handler) { BaseAddress = new Uri(address) };
            var html = await client.GetStringAsync("/"); var checks = 0;
            void Check(bool ok, string label) { if (!ok) throw new Exception(label); checks++; }
            Check(html.Contains("Later") && !html.Contains("Admin edited") && !html.Contains("hero-carousel-1.jpg"), "real Razor renders managed active banner only, no fabricated banner");
            Check(html.Contains("90,000") || html.Contains("90.000"), "actual homepage uses catalog sale price");
            Check(html.Contains("kd-old-price") && (html.Contains("100,000") || html.Contains("100.000")), "actual Razor renders original price alongside valid sale");
            Check(html.Contains("data-kd-branch-select") && html.Contains("/Cart/SelectDisplayBranch"), "real topbar branch form maps to guarded route");
            var csrf = WebUtility.HtmlDecode(Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
            Check(csrf.Length > 0, "real Razor emits antiforgery token");
            var denied = await client.PostAsync("/Cart/SelectDisplayBranch", new FormUrlEncodedContent(new Dictionary<string,string> { ["branchId"] = "3" }));
            Check(denied.StatusCode == HttpStatusCode.BadRequest, "branch POST without antiforgery rejected");
            var valid = await client.PostAsync("/Cart/SelectDisplayBranch", new FormUrlEncodedContent(new Dictionary<string,string> { ["branchId"] = "3", ["__RequestVerificationToken"] = csrf }));
            Check(valid.StatusCode == HttpStatusCode.OK, "real HTTP branch switch accepted");
            var next = await client.GetStringAsync("/");
            Check(next.Contains("data-current=\"3\"") && !next.Contains("Branch restricted"), "reload preserves committed branch and branch-scoped catalog");
            var viDish = WebUtility.HtmlDecode(await client.GetStringAsync("/menu/fixture-1.html"));
            Check(viDish.Contains("Viết đánh giá của bạn") && viDish.Contains("0 đánh giá") && viDish.Contains("dish-details.css"),"VI dish and scoped stylesheet");
            var noCsrf = await client.PostAsync("/Language/Set", new FormUrlEncodedContent(new Dictionary<string,string> { ["culture"] = "en-US", ["returnUrl"] = "/" }));
            Check(noCsrf.StatusCode == HttpStatusCode.BadRequest, "language POST requires antiforgery");
            foreach (var target in new[] { "https://evil.example/", "//evil.example/", "/Admin/PaymentLedger", "/Vnpay/Ipn", "/Cart/../Admin", "/Cart/%2e%2e/Admin" })
            {
                var unsafeUrl = await client.PostAsync("/Language/Set", new FormUrlEncodedContent(new Dictionary<string,string> { ["culture"] = "en-US", ["returnUrl"] = target, ["__RequestVerificationToken"] = csrf }));
                Check(unsafeUrl.StatusCode == HttpStatusCode.BadRequest, "unsafe/excluded return URL rejected");
            }
            var invalidCulture = await client.PostAsync("/Language/Set", new FormUrlEncodedContent(new Dictionary<string,string> { ["culture"] = "fr-FR", ["returnUrl"] = "/", ["__RequestVerificationToken"] = csrf }));
            Check(invalidCulture.StatusCode == HttpStatusCode.BadRequest, "unsupported culture rejected");
            var english = await client.PostAsync("/Language/Set", new FormUrlEncodedContent(new Dictionary<string,string> { ["culture"] = "en-US", ["returnUrl"] = "/?category=3", ["__RequestVerificationToken"] = csrf }));
            Check(english.StatusCode == HttpStatusCode.Redirect && english.Headers.Location?.OriginalString == "/?category=3", "language redirect preserves current path/query");
            Check(english.Headers.GetValues("Set-Cookie").Any(c => c.Contains("KD.UiLanguage=en-US") && c.Contains("httponly", StringComparison.OrdinalIgnoreCase)), "language cookie HTTP-only");
            var englishHtml = await client.GetStringAsync("/");
            Check(englishHtml.Contains("lang=\"en\"") && englishHtml.Contains("Explore the menu") && englishHtml.Contains("Later"), "English real Razor and unchanged managed banner data");
            Check(englishHtml.Contains("data-current=\"3\"") && englishHtml.Contains("data-kd-theme-toggle"), "language change preserves committed branch and theme widget");
            await File.WriteAllTextAsync(Path.Combine(Path.GetTempPath(), "KD_HomeEnglish_Rendered.html"), englishHtml);
            var dish = await client.GetStringAsync("/menu/fixture-1.html");
            Check(dish.Contains("5.0") && dish.Contains("No reviews yet") && dish.Contains("0 reviews"), "default score without votes");
            var token = WebUtility.HtmlDecode(Regex.Match(dish, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
            var post = new Dictionary<string,string> { ["menuid"]="1", ["name"]="Fixture", ["phone"]="0123456789",
                ["message"]="<script>invalid()</script>", ["rating"]="3", ["IsActive"]="true" };
            Task<HttpResponseMessage> Submit() => client.PostAsync("/Menu/CreateReview",new FormUrlEncodedContent(post));
            Check((await Submit()).StatusCode == HttpStatusCode.BadRequest,"review CSRF");
            post["__RequestVerificationToken"] = token;
            foreach (var (field,value) in new[]{("rating","0"),("rating","6"),("rating","bad"),("phone","abcdefghi0"),
                ("name"," "),("name",new string('a',151)),("message",new string('x',501)),("menuid","2")})
            {
                var previous=post[field];
                post[field]=value;
                Check((await (await Submit()).Content.ReadAsStringAsync()).Contains("\"status\":false"), "reject "+field);
                post[field]=previous;
            }
            Check((await (await Submit()).Content.ReadAsStringAsync()).Contains("\"status\":true"), "submit review");
            await using var reviews = new KDContext(options);
            var saved = await reviews.tblMenuReview.SingleAsync();
            Check(saved.IsActive==false && saved.Rating==3,"forced pending");
            Check(!(await client.GetStringAsync("/menu/fixture-1.html")).Contains("invalid()"),"hidden pending");
            var moderator=new KD_Restaurant.Areas.Admin.Controllers.MenuReviewController(reviews) {
                TempData=new Microsoft.AspNetCore.Mvc.ViewFeatures.TempDataDictionary(new Microsoft.AspNetCore.Http.DefaultHttpContext(),new HomePresentationChecks.Notices()) };
            await moderator.ToggleStatus(saved.IdMenuReview,null,null);
            dish=await client.GetStringAsync("/menu/fixture-1.html");
            Check(dish.Contains("3.0") && dish.Contains("1 review") && !dish.Contains(post["phone"]) &&
                dish.Contains("&lt;script&gt;invalid()") && !dish.Contains(post["message"]),"public review escaped without phone");
            foreach (var route in new[]{"/","/Menu"})
            {
                var list=await client.GetStringAsync(route);
                Check(Regex.Matches(list,"<strong>3[.]0</strong>").Count==1,route+" dish only, not combos");
            }
            await moderator.ToggleStatus(saved.IdMenuReview,null,null);
            Check((await client.GetStringAsync("/menu/fixture-1.html")).Contains("No reviews yet"),"hide review");
            async Task ChangeCart(string action, int id, int quantity)
            {
                var response = await client.PostAsync("/Cart/"+action,new FormUrlEncodedContent(new Dictionary<string,string>
                    {["id"]=id.ToString(),["quantity"]=quantity.ToString(),["__RequestVerificationToken"]=token}));
                Check(response.IsSuccessStatusCode && (await response.Content.ReadAsStringAsync()).Contains("\"success\":true"),action);
            }
            Check((await client.GetStringAsync("/Cart")).Contains("shop-empty"),"empty cart");
            await ChangeCart("AddToCart",1,1);
            await ChangeCart("AddToCart",-1,2);
            await ChangeCart("AddToCart",1,1);
            var basket = await client.GetStringAsync("/Cart");
            Check(basket.Contains("data-count=\"4\"") && basket.Contains("data-key=\"-1\"") && basket.Contains("data-key=\"1\"") &&
                Regex.Matches(basket,"data-key=").Count==2 && (basket.Contains("580,000") || basket.Contains("580.000")),"two product types and sale price");
            Check(basket.Contains("/Delivery/Checkout") && basket.Contains("/Cart/PlaceOrder"),"checkout paths");
            await ChangeCart("UpdateQuantity",-1,3);
            await ChangeCart("RemoveFromCart",1,0);
            basket=await client.GetStringAsync("/Cart");
            Check(basket.Contains("data-count=\"3\"") && !basket.Contains("data-key=\"1\"") && (basket.Contains("600,000") || basket.Contains("600.000")),"persisted quantity and total");
            await ChangeCart("RemoveFromCart",-1,0);
            Check((await client.GetStringAsync("/Cart")).Contains("data-count=\"0\""),"removed last product");
            reviews.Add(new tblUser {IdUser=93,UserName="fixture",FirstName="Minh",Role=new tblRole{IdRole=93,RoleName="Customer"},IsActive=true});
            reviews.Add(new tblCustomer {IdUser=93,IdCustomer=93,FullName="Minh",IsActive=true});
            reviews.Add(new tblBranchDeliverySetting {IdBranch=1,IsEnabled=true,FlatFee=15000,RowVersion=new byte[8]});
            await reviews.SaveChangesAsync();
            await client.GetAsync("/fixture-customer");
            await ChangeCart("AddToCart",1,2);
            basket=await client.GetStringAsync("/Cart");
            Check(basket.Contains("data-mode=\"delivery\"") && basket.Contains("data-mode=\"reserve\"") && basket.Contains("data-mode=\"dine\""),"service picker");
            await ChangeCart("AddToCart",-1,1);
            var blocked=await client.GetAsync("/Delivery/Checkout");
            Check(blocked.StatusCode==HttpStatusCode.Redirect && (await client.GetStringAsync("/Cart")).Contains("data-cart-scope-warning"),"incompatible combo blocked");
            await ChangeCart("RemoveFromCart",-1,0);
            var shipping=await client.GetStringAsync("/Delivery/Checkout");
            Check(new[]{"RecipientName","Phone","Address","BranchId","Mode","ScheduledLocal","Note","PromotionCode","Points","PaymentChoice","RequestKey"}
                .All(field=>shipping.Contains("name=\"Form."+field+"\"")),"customer delivery fields");
            string Hidden(string htmlText,string field) => WebUtility.HtmlDecode(Regex.Match(htmlText,"name=\""+Regex.Escape(field)+"\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
            var quote=await client.PostAsync("/Delivery/Checkout",new FormUrlEncodedContent(new Dictionary<string,string>{
                ["__RequestVerificationToken"]=Hidden(shipping,"__RequestVerificationToken"),
                ["Form.RequestKey"]=Hidden(shipping,"Form.RequestKey"),["Form.BranchId"]="1",
                ["Form.RecipientName"]="Fixture",["Form.Phone"]="0123456789",["Form.Address"]="Test address",
                ["Form.Mode"]="2",["Form.ScheduledLocal"]=KD_Restaurant.Utilities.BookingSchedule.VietnamNow.AddDays(1).ToString("yyyy-MM-dd")+"T12:00",
                ["Form.PaymentChoice"]="1",["Form.ConfirmOrder"]="false"
            }));
            var quoted = await quote.Content.ReadAsStringAsync();
            Check(quote.IsSuccessStatusCode && quoted.Contains("data-delivery-confirm") &&
                (quoted.Contains("195,000") || quoted.Contains("195.000")),"delivery quote only "+quote.StatusCode);
            var dine=await client.GetStringAsync("/Cart?orderType=1");
            Check(dine.Contains("data-count=\"2\"") && dine.Contains("reservationOnly"),"return to booking preserves cart");
            foreach(var reserve in new[]{false,true})
            {
                var prepare=await client.PostAsync("/Cart/PlaceOrder",new FormUrlEncodedContent(new Dictionary<string,string>{
                    ["__RequestVerificationToken"]=Hidden(dine,"__RequestVerificationToken"),["IdBranch"]="1",
                    ["BookingDate"]=KD_Restaurant.Utilities.BookingSchedule.VietnamNow.AddDays(1).ToString("yyyy-MM-dd"),
                    ["TimeSlot"]="12:00",["NumberGuests"]="2",["FullName"]="Fixture",["Email"]="fixture@example.invalid",
                    ["PhoneNumber"]="0123456789",["Note"]="fixture",["reservationOnly"]=reserve.ToString()
                }));
                Check(prepare.Headers.Location?.OriginalString.Contains("/Cart/BookingCheckout")==true,"draft redirect "+prepare.StatusCode);
                var checkout=await client.GetStringAsync(prepare.Headers.Location);
                Check(checkout.Contains("data-booking-checkout") && checkout.Contains("Fixture dish")!=reserve,"booking with/without dishes");
            }
            Check(!await reviews.tblBooking.AnyAsync() && !await reviews.tblOrder.AnyAsync(),"no order or booking created");
            var bytes = await client.GetByteArrayAsync("/assets/fonts/home/be-vietnam-pro-400-vietnamese.woff2");
            Check(System.Text.Encoding.ASCII.GetString(bytes,0,4) == "wOF2", "font served as actual local WOFF2");
            await File.WriteAllTextAsync(Path.Combine(Path.GetTempPath(), "KD_HomeFive_Rendered.html"), html);
            Console.WriteLine($"PASS: {checks} isolated real Razor/HTTP/CSRF/branch/font assertions. No real SQL or provider.");
        }
        finally { await app.StopAsync(); }
    }
}
