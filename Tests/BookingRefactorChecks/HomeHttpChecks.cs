using System.Net;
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
        await using var app = builder.Build();
        app.UseStaticFiles(); app.UseRouting(); app.UseMiddleware<KD_Restaurant.Localization.CustomerUiCultureMiddleware>(); app.UseSession(); app.UseMiddleware<KD_Restaurant.Services.Ai.AiCartSessionMiddleware>();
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
            var bytes = await client.GetByteArrayAsync("/assets/fonts/home/be-vietnam-pro-400-vietnamese.woff2");
            Check(System.Text.Encoding.ASCII.GetString(bytes,0,4) == "wOF2", "font served as actual local WOFF2");
            await File.WriteAllTextAsync(Path.Combine(Path.GetTempPath(), "KD_HomeFive_Rendered.html"), html);
            Console.WriteLine($"PASS: {checks} isolated real Razor/HTTP/CSRF/branch/font assertions. No real SQL or provider.");
        }
        finally { await app.StopAsync(); }
    }
}
