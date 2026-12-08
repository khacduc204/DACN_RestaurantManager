using KD_Restaurant.Localization;
using Microsoft.AspNetCore.Mvc;
namespace KD_Restaurant.Controllers;

public sealed class LanguageController : Controller
{
    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult Set(string culture, string returnUrl)
    {
        if (!CustomerLanguage.Supported(culture) || returnUrl == null || returnUrl.Length > 2048 || !Url.IsLocalUrl(returnUrl)) return BadRequest();
        var path = returnUrl.Split('?', '#')[0];
        if (path.StartsWith("~/", StringComparison.Ordinal)) path = path[1..];
        path = Uri.UnescapeDataString(path);
        if (path.Contains('\\') || path.Any(char.IsControl) || path.Split('/').Any(segment => segment is "." or "..")) return BadRequest();
        var check = new DefaultHttpContext(); check.Request.Path = path;
        if (!CustomerLanguage.Applies(check)) return BadRequest();
        Response.Cookies.Append(CustomerLanguage.CookieName, culture, new CookieOptions { HttpOnly = true, IsEssential = true, Secure = Request.IsHttps, SameSite = SameSiteMode.Lax, Path = "/", MaxAge = TimeSpan.FromDays(365) });
        return LocalRedirect(returnUrl);
    }
}
