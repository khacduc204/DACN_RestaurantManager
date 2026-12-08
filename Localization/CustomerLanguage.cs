using System.Globalization;
using Microsoft.AspNetCore.Localization;
using Microsoft.Extensions.Options;
namespace KD_Restaurant.Localization;

public static class CustomerLanguage
{
    public const string CookieName = "KD.UiLanguage";
    public const string EnabledKey = "KD.CustomerLocalization";
    public static bool Supported(string? value) => value is "vi-VN" or "en-US";
    public static bool Applies(HttpContext context)
    {
        var path = context.Request.Path;
        if (path.StartsWithSegments("/Admin") || path.StartsWithSegments("/api")) return false;
        var tail = path.Value ?? "";
        if (new[] { "ipn", "callback", "notify", "momoreturn", "momonotify" }.Any(p => tail.Contains(p, StringComparison.OrdinalIgnoreCase))) return false;
        return path == "/" || new[] { "/Home", "/Menu", "/Combo", "/Cart", "/Reservations", "/Delivery", "/Account", "/User", "/About", "/Contact", "/Vnpay", "/AiChat", "/Language" }.Any(p => path.StartsWithSegments(p));
    }
}

public sealed class CustomerUiCultureMiddleware(RequestDelegate next, ILoggerFactory logger)
{
    public async Task InvokeAsync(HttpContext http)
    {
        if (!CustomerLanguage.Applies(http)) { await next(http); return; }
        var culture = CultureInfo.CurrentCulture;
        var ui = CultureInfo.CurrentUICulture;
        var requested = http.Request.Cookies[CustomerLanguage.CookieName];
        var selected = CustomerLanguage.Supported(requested) ? requested! : "vi-VN";
        var settings = new RequestLocalizationOptions
        {
            DefaultRequestCulture = new RequestCulture(culture, CultureInfo.GetCultureInfo(selected)),
            SupportedCultures = [culture], SupportedUICultures = [new("vi-VN"), new("en-US")],
            RequestCultureProviders = [], ApplyCurrentCultureToResponseHeaders = true
        };
        http.Items[CustomerLanguage.EnabledKey] = true;
        try { await new RequestLocalizationMiddleware(next, Microsoft.Extensions.Options.Options.Create(settings), logger).Invoke(http); }
        finally { CultureInfo.CurrentCulture = culture; CultureInfo.CurrentUICulture = ui; }
    }
}
