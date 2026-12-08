using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using KD_Restaurant.Areas.Admin.Controllers;
using KD_Restaurant.Models;
using KD_Restaurant.Security;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

internal static class StatisticsHttpChecks
{
    public static async Task<int> RunAsync(KDContext db, IConfiguration config,bool runtimeReadOnly=false)
    {
        var checks = 0;
        void Check(bool ok, string name) { if (!ok) throw new Exception("HTTP statistics: " + name); checks++; }
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = Directory.GetCurrentDirectory(),
            EnvironmentName = "StatisticsFixture", ApplicationName = typeof(HomeController).Assembly.GetName().Name });
        builder.Logging.ClearProviders();
        builder.Configuration.AddConfiguration(config);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton(db);
        builder.Services.AddHttpContextAccessor(); builder.Services.AddScoped<AccessControl>();
        builder.Services.AddAuthorization(); builder.Services.AddScoped<IAuthorizationHandler, PermissionHandler>();
        builder.Services.AddAuthentication("Fixture").AddScheme<AuthenticationSchemeOptions, FixtureAuthentication>("Fixture", _ => { });
        var mvc=builder.Services.AddControllersWithViews(o => o.Filters.Add<AdminAccessFilter>()).AddApplicationPart(typeof(HomeController).Assembly);
        if(runtimeReadOnly)
        {
            // Existing test HTTP composition only: GET two views against SELECT-only DbContext.
            // No provider client/Worker, financial POST, real cookie issuance or DB writes.
            mvc.AddRazorRuntimeCompilation();
            var settings=Options.Create(new KD_Restaurant.Options.VnpayOptions{Environment="Sandbox"});
            var ledger=Options.Create(new KD_Restaurant.Options.PaymentLedgerOptions{Enabled=true});
            builder.Services.AddSingleton(settings);builder.Services.AddSingleton(ledger);
            builder.Services.AddScoped(_=>new KD_Restaurant.Services.VnpayPaymentService(db,null!,null!,settings,ledger,TimeProvider.System));
            builder.Services.AddScoped(sp=>new KD_Restaurant.Services.VnpayRefundService(db,sp.GetRequiredService<AccessControl>(),null!,settings,ledger,TimeProvider.System));
        }
        await using var app = builder.Build();
        app.UseStaticFiles();
        app.UseRouting(); app.UseAuthentication(); app.UseAuthorization();
        app.MapGet("/fixture-csrf", (Microsoft.AspNetCore.Http.HttpContext http, IAntiforgery anti) => anti.GetAndStoreTokens(http).RequestToken);
        app.MapControllerRoute("areas", "{area:exists}/{controller=Home}/{action=Index}/{id?}");
        await app.StartAsync();
        try
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = new Uri(address) };
            client.DefaultRequestHeaders.Add("X-Fixture-User", "11");
            if(runtimeReadOnly)
            {
                foreach(var path in new[]{"/Admin/Home?range=homnay","/Admin/VnpayTransactions"})
                {
                    var watch=System.Diagnostics.Stopwatch.StartNew();var page=await client.GetAsync(path);var body=await page.Content.ReadAsStringAsync();
                    Check(page.StatusCode==HttpStatusCode.OK&&body.Contains("sidebar")&&!body.Contains("CS1061")&&!body.Contains("Không thể tải báo cáo"),"live SQL + Razor RuntimeCompilation "+path+" HTTP200 in "+watch.Elapsed.TotalSeconds.ToString("F2")+"s");
                }
                return checks;
            }
            const string query = "?range=custom&startDate=2026-11-25&endDate=2026-11-25&branchId=1&table=orders&pageSize=10&compare=true";
            var response = await client.GetAsync("/Admin/Home" + query);
            var html = await response.Content.ReadAsStringAsync();
            Check(response.StatusCode == HttpStatusCode.OK && html.Contains("Báo cáo kinh doanh"), "Razor view renders using actual layout");
            Check(html.Contains("270.000") && html.Contains("businessChartData"), "view displays fixture aggregates/chart");
            Check(html.Contains("startDate=2026-11-25") && html.Contains("branchId=1"), "pagination keeps filter");
            Check(!html.Contains("cdn.jsdelivr.net/npm/chart.js"), "no chart CDN added");
            var invalidDates = await client.GetAsync("/Admin/Home?range=custom&startDate=2026-11-26&endDate=2026-11-25");
            Check(invalidDates.StatusCode == HttpStatusCode.BadRequest && (await invalidDates.Content.ReadAsStringAsync()).Contains("report-error"), "invalid dates render safe error page");
            var export = await client.GetAsync("/Admin/Home/Export" + query);
            var bytes = await export.Content.ReadAsByteArrayAsync();
            Check(export.StatusCode == HttpStatusCode.OK && bytes.Take(3).SequenceEqual(new byte[] { 239,187,191 }), "CSV UTF8 BOM");
            var csv = System.Text.Encoding.UTF8.GetString(bytes);
            Check(csv.Contains("70000") && !csv.Contains("fixture20"), "CSV correct payment amount without account data");
            var token = await client.GetStringAsync("/fixture-csrf");
            var fields = new Dictionary<string,string> { ["range"]="custom", ["startDate"]="2026-11-25", ["endDate"]="2026-11-25", ["branchId"]="1", ["__RequestVerificationToken"]=token };
            Check((await client.PostAsync("/Admin/Home/Export", new FormUrlEncodedContent(fields))).StatusCode == HttpStatusCode.OK, "POST export antiforgery and permission");
            Check((await client.PostAsync("/Admin/Home/Export", new FormUrlEncodedContent(new Dictionary<string,string>()))).StatusCode == HttpStatusCode.BadRequest, "POST export missing CSRF denied");
            foreach (var (id, allowedBranch, forbiddenBranch) in new[] { (14, 2, 3), (15, 1, 2), (17, 2, 1) })
            {
                client.DefaultRequestHeaders.Remove("X-Fixture-User"); client.DefaultRequestHeaders.Add("X-Fixture-User", id.ToString());
                Check((await client.GetAsync($"/Admin/Home?range=homnay&branchId={allowedBranch}")).StatusCode == HttpStatusCode.OK, "scoped GET " + id);
                Check((await client.GetAsync($"/Admin/Home?branchId={forbiddenBranch}")).StatusCode == HttpStatusCode.Forbidden, "foreign URL GET " + id);
                Check((await client.GetAsync("/Admin/Home/Export" + query)).StatusCode == HttpStatusCode.Forbidden, "export requires explicit grant " + id);
            }
            // Give export permission only to an in-memory fixture role, to isolate scope enforcement.
            db.Add(new tblRolePermission { IdRole = 3, PermissionKey = "dashboard.view.export", IsAllowed = true }); await db.SaveChangesAsync();
            client.DefaultRequestHeaders.Remove("X-Fixture-User"); client.DefaultRequestHeaders.Add("X-Fixture-User", "15");
            var staffToken = await client.GetStringAsync("/fixture-csrf"); fields["__RequestVerificationToken"] = staffToken; fields["branchId"]="2";
            Check((await client.GetAsync("/Admin/Home/Export?branchId=2")).StatusCode == HttpStatusCode.Forbidden, "GET export foreign branch with export grant");
            Check((await client.PostAsync("/Admin/Home/Export", new FormUrlEncodedContent(fields))).StatusCode == HttpStatusCode.Forbidden, "POST export foreign branch with export grant");
            db.Remove(await db.tblRolePermission.FindAsync(3,"dashboard.view.export") ?? throw new Exception()); await db.SaveChangesAsync();
            client.DefaultRequestHeaders.Remove("X-Fixture-User"); client.DefaultRequestHeaders.Add("X-Fixture-User", "20");
            Check((await client.GetAsync("/Admin/Home")).StatusCode == HttpStatusCode.Forbidden, "Customer HTTP dashboard denied");
            Check((await client.GetAsync("/Admin/Home/Export")).StatusCode == HttpStatusCode.Forbidden, "Customer HTTP export denied");
            if (Environment.GetEnvironmentVariable("KD_STATISTICS_BROWSER_SMOKE") == "1")
            {
                var start = new System.Diagnostics.ProcessStartInfo("node") { UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true };
                start.ArgumentList.Add("Tests/StatisticsChecks/browser-smoke.cjs"); start.ArgumentList.Add(address);
                using var browser = System.Diagnostics.Process.Start(start)!;
                var output = browser.StandardOutput.ReadToEndAsync(); var error = browser.StandardError.ReadToEndAsync();
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                try { await browser.WaitForExitAsync(deadline.Token); }
                catch { if (!browser.HasExited) browser.Kill(entireProcessTree: true); throw; }
                Console.WriteLine(await output);
                Check(browser.ExitCode == 0, "responsive browser: " + await error);
            }
            return checks;
        }
        finally { await app.StopAsync(); } // Own ephemeral fixture host only, never the user's application.
    }
    private sealed class FixtureAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var id = Request.Headers["X-Fixture-User"].ToString();
            var role = id switch { "11" or "12" => "Admin", "14" => "Manager", "15" or "17" => "Staff", "20" => "Customer", _ => "" };
            if (role == "") return Task.FromResult(AuthenticateResult.NoResult());
            var caller = new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier,id),new(ClaimTypes.Role,role)], Scheme.Name));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(caller,Scheme.Name)));
        }
    }
}
