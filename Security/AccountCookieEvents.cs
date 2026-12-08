using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using KD_Restaurant.Models;
using KD_Restaurant.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

namespace KD_Restaurant.Security;

public sealed class AccountCookieEvents(AccessControl access, KDContext db, AccountSessions sessions) : CookieAuthenticationEvents
{
    public const string StampClaim = "KD.AccountStamp";
    public static string Stamp(tblUser user) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{user.IdUser}|{user.IdRole}|{user.UserName}|{user.Password}")));
    public override async Task ValidatePrincipal(CookieValidatePrincipalContext context)
    {
        var user = context.Principal == null ? null : await access.CurrentAsync(context.Principal);
        // Password hashes are used only inside authentication, never permission/resource queries or reports.
        if (user != null) user.Password = await db.tblUser.Where(u => u.IdUser == user.IdUser).Select(u => u.Password).SingleAsync();
        if (user != null && context.Principal!.FindFirstValue(StampClaim) == Stamp(user) && await sessions.ValidAsync(context.Principal!)) return;
        if (context.Principal != null) await sessions.RevokeAsync(context.Principal);
        context.RejectPrincipal();
        await OrderAccess.RevokeAccountOrdersAsync(db, context.HttpContext.Session);
        await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }
}
