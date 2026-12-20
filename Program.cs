using Microsoft.EntityFrameworkCore;
using KD_Restaurant.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using KD_Restaurant.Data;
using KD_Restaurant.Options;
using KD_Restaurant.Services;


var builder = WebApplication.CreateBuilder(args);
// Legacy User SMTP environment is a fallback for missing settings. It must not
// overwrite explicitly configured credentials (including process/CLI settings).
if (builder.Environment.IsDevelopment())
{
    var userSmtp = new Dictionary<string, string?>();
    var inheritedSmtp = new Dictionary<string, string?>();
    var smtpJsonProviders = ((IConfigurationRoot)builder.Configuration).Providers
        .OfType<Microsoft.Extensions.Configuration.Json.JsonConfigurationProvider>().Reverse().ToArray();
    foreach (var key in new[] { "Host", "Port", "EnableSsl", "UserName", "Password", "FromEmail", "FromName" })
    {
        var value = Environment.GetEnvironmentVariable("Smtp__" + key, EnvironmentVariableTarget.User);
        if (string.IsNullOrWhiteSpace(builder.Configuration["Smtp:" + key]) && !string.IsNullOrWhiteSpace(value))
            userSmtp["Smtp:" + key] = value;
        // IDEs also inherit User variables into Process before configuration loads.
        // Prefer an explicit JSON value only for that identifiable legacy inheritance;
        // distinct process overrides and command-line settings retain their priority.
        if (!string.IsNullOrWhiteSpace(value) &&
            Environment.GetEnvironmentVariable("Smtp__" + key, EnvironmentVariableTarget.Process) == value)
            foreach (var provider in smtpJsonProviders)
                if (provider.TryGet("Smtp:" + key, out var configured) && !string.IsNullOrWhiteSpace(configured))
                { inheritedSmtp["Smtp:" + key] = configured; break; }
    }
    builder.Configuration.AddInMemoryCollection(userSmtp);
    // Preserve explicit process environment and command-line override precedence.
    builder.Configuration.AddEnvironmentVariables();
    builder.Configuration.AddInMemoryCollection(inheritedSmtp);
    builder.Configuration.AddCommandLine(args);
}
builder.Configuration.AddJsonFile("appsettings.BranchAccess.json", optional: false, reloadOnChange: true);
var approvedSuperAdminIds = builder.Configuration.GetSection("Security:SuperAdminUserIds").GetChildren()
    .Select(entry => int.TryParse(entry.Value, out var id) ? id : 0).ToArray();
if (!approvedSuperAdminIds.SequenceEqual(new[] { 11 }))
    throw new InvalidOperationException("This deployment permits only the explicitly approved Super Admin ID 11.");
// This installation's explicit Super Admin ID must never be activated against a different database.
// Pin the login endpoint separately from the SQL instance behind a hosting alias.
var targetServer = builder.Configuration["DeploymentTarget:Server"];
var targetDatabase = builder.Configuration["DeploymentTarget:Database"];
var targetInstance = builder.Configuration["DeploymentTarget:Instance"];
var hostingDemo = builder.Configuration.GetValue<bool>("DeploymentTarget:Demo");
if (hostingDemo && (string.IsNullOrWhiteSpace(targetInstance) ||
    string.Equals(targetDatabase?.Trim(), "KD_Restaurant", StringComparison.OrdinalIgnoreCase) ||
    !builder.Configuration.GetValue<bool>("PaymentDemo:VerifySchemaOnStartup") ||
    builder.Configuration.GetValue<bool>("DatabaseMaintenance:RunSeederOnStartup") ||
    builder.Configuration.GetValue<bool>("BookingWorkflow:OutboxWorkerEnabled")))
    throw new InvalidOperationException("Unsafe demo configuration.");
var accessTarget = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(builder.Configuration.GetConnectionString("DefaultConnection"));
if (string.IsNullOrWhiteSpace(targetServer) || string.IsNullOrWhiteSpace(targetDatabase) || !string.IsNullOrWhiteSpace(accessTarget.AttachDBFilename) ||
    !string.Equals(accessTarget.DataSource, targetServer, StringComparison.OrdinalIgnoreCase) ||
    !string.Equals(accessTarget.InitialCatalog, builder.Configuration["DeploymentTarget:Database"], StringComparison.Ordinal))
    throw new InvalidOperationException("Branch access deployment target differs from the configured application database.");
builder.Services.AddDbContext<KDContext>(options =>
{
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection"));
});
builder.Services.AddScoped<IPasswordHasher<tblUser>, PasswordHasher<tblUser>>();
builder.Services.Configure<MomoOptions>(builder.Configuration.GetSection("MomoPayment"));
// MoMo is discontinued for new payments in every environment. Retain credentials,
// callbacks and reconciliation for historical transactions; stale local overrides
// must not re-enable creation through a forged checkout request.
builder.Services.PostConfigure<MomoOptions>(options => options.NewPaymentsEnabled = false);
builder.Services.Configure<SmtpOptions>(builder.Configuration.GetSection("Smtp"));
builder.Services.Configure<BookingWorkflowOptions>(builder.Configuration.GetSection("BookingWorkflow"));
builder.Services.AddScoped<BookingWorkflowJournal>();
builder.Services.AddScoped<BookingSelfCancellationService>();
builder.Services.AddScoped<BookingEmailDispatcher>();
builder.Services.AddHostedService<BookingEmailWorker>();
builder.Services.AddHttpClient<IMomoPaymentService, MomoPaymentService>();
builder.Services.AddScoped<IEmailSender, SmtpEmailSender>();
builder.Services.AddScoped<IBookingNotificationService, BookingNotificationService>();
builder.Services.AddScoped<IMembershipService, MembershipService>();
builder.Services.AddScoped<MomoSettlementService>();
builder.Services.AddScoped<OrderPromotionService>();
builder.Services.AddScoped<PromotionCatalogService>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<PaymentDemoGate>();
builder.Services.AddScoped<TenderPaymentService>();
builder.Services.Configure<PaymentLedgerOptions>(builder.Configuration.GetSection("PaymentLedger"));
builder.Services.AddScoped<OrderPaymentService>();
builder.Services.AddScoped<DeliveryOrderService>();
builder.Services.AddScoped<CustomerPresentationService>();
builder.Services.AddMemoryCache();
builder.Services.Configure<HomeWeatherOptions>(builder.Configuration.GetSection("HomeWeather"));
builder.Services.AddHttpClient<HomeWeatherClient>(client =>
{
    client.BaseAddress = new Uri("https://api.open-meteo.com/");
    client.Timeout = TimeSpan.FromSeconds(3);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.Configure<VnpayOptions>(builder.Configuration.GetSection("Vnpay"));
builder.Services.AddScoped<IVnpayGateway,VnpayProtocol>();
builder.Services.AddScoped<VnpayPaymentService>();
builder.Services.AddSingleton<VnpayQueryDrLimit>();
builder.Services.AddScoped<VnpayRefundService>();
builder.Services.AddHttpClient<IVnpayRefundClient,VnpayRefundClient>().ConfigurePrimaryHttpMessageHandler(()=>new HttpClientHandler{AllowAutoRedirect=false});
builder.Services.AddHttpClient<IVnpayQueryDrClient,VnpayQueryDrClient>()
    .ConfigurePrimaryHttpMessageHandler(()=>new HttpClientHandler{AllowAutoRedirect=false});
builder.Services.AddScoped<UserBranchService>();
builder.Services.Configure<GeminiOptions>(builder.Configuration.GetSection("Gemini"));
builder.Services.AddSingleton<KD_Restaurant.Services.Ai.AiRequestGate>();
builder.Services.AddScoped<KD_Restaurant.Services.Ai.RestaurantAiTools>();
builder.Services.AddScoped<KD_Restaurant.Services.Ai.AiChatService>();
builder.Services.AddScoped<KD_Restaurant.Services.Ai.AiActionService>();
builder.Services.AddHttpClient<KD_Restaurant.Services.Ai.IGeminiClient,KD_Restaurant.Services.Ai.GeminiClient>(c=>c.Timeout=TimeSpan.FromSeconds(20))
    .ConfigurePrimaryHttpMessageHandler(()=>new HttpClientHandler{AllowAutoRedirect=false}).RemoveAllLoggers();

builder.Services.AddDistributedMemoryCache();
builder.Services.AddScoped<KD_Restaurant.Security.AccountSessions>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<KD_Restaurant.Security.AccessControl>();
builder.Services.AddScoped<KD_Restaurant.Security.AccountCookieEvents>();
builder.Services.AddScoped<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, KD_Restaurant.Security.PermissionHandler>();
builder.Services.AddAuthorization();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.EventsType = typeof(KD_Restaurant.Security.AccountCookieEvents);
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.Cookie.Name = "KD.Auth";
        options.LoginPath = "/Account/Login";
        options.AccessDeniedPath = "/Account/AccessDenied";
        options.LogoutPath = "/Account/Logout";
        options.SlidingExpiration = false;
    });
// Add services to the container.
builder.Services.AddLocalization(o => o.ResourcesPath = "Resources");
builder.Services.AddScoped<KD_Restaurant.Localization.CustomerText>();
builder.Services.AddControllersWithViews(options => { options.Filters.Add<KD_Restaurant.Security.AdminAccessFilter>(); options.Filters.Add<KD_Restaurant.Localization.CustomerPresentationFilter>(); }).AddViewLocalization().AddRazorRuntimeCompilation();
builder.Services.AddSession();

var app = builder.Build();
// Explicit read-only startup diagnostic: run real validation, but never start hosted workers or Seeder.
var startupReadOnly = builder.Configuration.GetValue<bool>("Diagnostics:StartupReadOnly");
if(builder.Configuration.GetValue<bool>("Diagnostics:OutboxReadOnly")&&!app.Environment.IsDevelopment())
    throw new InvalidOperationException("Read-only Outbox diagnostics require Development.");
if(startupReadOnly&&builder.Configuration.GetValue<bool>("DatabaseMaintenance:RunSeederOnStartup"))
    throw new InvalidOperationException("Read-only startup refuses Seeder configuration.");
if(builder.Configuration.GetValue<bool>("Vnpay:SandboxDemo")&&
    (!app.Environment.IsDevelopment()||builder.Configuration["Vnpay:Environment"]!="Sandbox"))
    throw new InvalidOperationException("Vnpay:SandboxDemo is permitted only in Development + Sandbox; Production startup refused.");

// Explicit main-website demo profile: verify schema before serving payment features; never migrate.
if(builder.Configuration.GetValue<bool>("PaymentDemo:VerifySchemaOnStartup")||startupReadOnly)
{
    if(accessTarget.MultipleActiveResultSets)throw new InvalidOperationException("Payment demo requires MARS=false for settlement savepoints.");
    if(builder.Configuration.GetValue<bool>("DatabaseMaintenance:RunSeederOnStartup"))
        throw new InvalidOperationException("Payment demo refuses Seeder startup.");
    if(builder.Configuration.GetValue<bool>("BookingWorkflow:OutboxWorkerEnabled")&&
        builder.Configuration.GetValue<DateTime?>("BookingWorkflow:OutboxDispatchNotBeforeUtc") is not DateTime)
        throw new InvalidOperationException("Email activation on payment demo requires an explicit UTC dispatch boundary; historical Outbox must be reviewed first.");
    await using var scope=app.Services.CreateAsyncScope();var db=scope.ServiceProvider.GetRequiredService<KDContext>();
    await db.Database.OpenConnectionAsync();
    await using(var cmd=db.Database.GetDbConnection().CreateCommand())
    {
        cmd.CommandText="SELECT DB_NAME(),CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')),CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status'))";
        await using var r=await cmd.ExecuteReaderAsync();await r.ReadAsync();
        if(!r.GetString(0).Equals(targetDatabase,StringComparison.Ordinal) ||
           !r.GetString(1).Equals(targetInstance ?? targetServer,StringComparison.OrdinalIgnoreCase) ||
           r.GetString(2)!="ONLINE") throw new InvalidOperationException("Unexpected SQL target.");
    }
    if (hostingDemo && !await db.tblUser.AsNoTracking().AnyAsync(u =>
        u.IdUser == approvedSuperAdminIds[0] && u.IsActive && u.Role != null && u.Role.RoleName == "Admin"))
        throw new InvalidOperationException("Demo Super Admin not provisioned.");
    await VnpayStore.RequireAsync(db);await VnpayRefundStore.RequireAsync(db);
    if(startupReadOnly)await KD_Restaurant.Services.Ai.AiHistorySchema.VerifyAsync(db);
    if(builder.Configuration.GetValue<bool>("Vnpay:Enabled"))
    {
        var settings=app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<VnpayOptions>>();
        _=new VnpayProtocol(settings).OutboundConfiguration();
        if(!System.Net.IPAddress.TryParse(settings.Value.QueryDrServerIp,out _))throw new InvalidOperationException("QueryDR server IP missing.");
    }
    app.Logger.LogWarning("Payment demo schema VERIFIED: six tables; Seeder disabled; OutboxEnabled={OutboxEnabled}. VNPAY configured={Configured}",builder.Configuration.GetValue<bool>("BookingWorkflow:OutboxWorkerEnabled"),builder.Configuration.GetValue<bool>("Vnpay:Enabled"));
}

var workflowSettings = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<BookingWorkflowOptions>>().Value;
var smtpSettings = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<SmtpOptions>>().Value;
var smtpReady = !string.IsNullOrWhiteSpace(smtpSettings.Host) && !string.IsNullOrWhiteSpace(smtpSettings.UserName) &&
    !string.IsNullOrWhiteSpace(smtpSettings.Password) && !string.IsNullOrWhiteSpace(smtpSettings.FromEmail);
if (workflowSettings.OutboxWorkerEnabled && (!smtpReady || smtpSettings.Host != "smtp.gmail.com" || smtpSettings.Port != 587 ||
    !smtpSettings.EnableSsl || !string.Equals(smtpSettings.UserName, smtpSettings.FromEmail, StringComparison.OrdinalIgnoreCase)))
    throw new InvalidOperationException("Gmail SMTP configuration invalid; Outbox Worker activation refused. No credentials logged.");
if (workflowSettings.SelfCancelEnabled && workflowSettings.LegacyBookingHighWatermark is not >= 0)
    throw new InvalidOperationException("Self-cancel requires the verified legacy Booking boundary.");
app.Logger.LogInformation("Booking workflow startup: SelfCancel={SelfCancel}, LegacyBoundary={LegacyBoundary}, OutboxWorker={OutboxWorker}, SmtpConfigured={SmtpConfigured}, EmailEventTypes=1,2.",
    workflowSettings.SelfCancelEnabled, workflowSettings.LegacyBookingHighWatermark, workflowSettings.OutboxWorkerEnabled, smtpReady);

if(startupReadOnly)
{
    await using(var scope=app.Services.CreateAsyncScope())
    {
        var timer=System.Diagnostics.Stopwatch.StartNew();
        var candidate=await scope.ServiceProvider.GetRequiredService<BookingEmailDispatcher>().PeekAsync();
        app.Logger.LogInformation("Read-only startup PASS: schema/configuration validated; Outbox poll {ElapsedMs} ms, CandidateFound={CandidateFound}. No claim, SMTP, provider, Seeder or hosted worker started.",timer.ElapsedMilliseconds,candidate!=null);
    }
    await app.DisposeAsync();
    return;
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}
app.Lifetime.ApplicationStarted.Register(() =>
{
    if (builder.Configuration.GetValue<bool?>("LaunchBrowserOnStartup") == false) return;
    var url = builder.Configuration["urls"] ?? "http://localhost:5068";

    try
    {
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = url,
            UseShellExecute = true
        };
        System.Diagnostics.Process.Start(psi);
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Failed to launch browser: {ex.Message}");
    }
});

app.UseHttpsRedirection();
app.UseStaticFiles();

app.UseRouting();
app.UseMiddleware<KD_Restaurant.Localization.CustomerUiCultureMiddleware>();

app.UseSession();
app.UseMiddleware<KD_Restaurant.Services.Ai.AiCartSessionMiddleware>();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllerRoute(
    name: "areas",
    pattern: "{area:exists}/{controller=Home}/{action=Index}/{id?}");
app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

// Thêm vào phần cấu hình services

// Schema/data maintenance is an explicit operation, never a side effect of launching the promotion UI.
if (builder.Configuration.GetValue<bool>("DatabaseMaintenance:RunSeederOnStartup"))
    await DbSeeder.SeedAsync(app.Services);

app.Run();
