using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.Extensions.Caching.Distributed;

namespace KD_Restaurant.Security;

// No database maintenance. Restarting the default memory store expires existing logins safely.
public sealed class AccountSessions(IDistributedCache cache)
{
    public const string Claim = "KD.SessionId";
    public async Task<string> CreateAsync(int userId)
    {
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var accountId = userId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var epoch = await cache.GetStringAsync("KD.UserEpoch:" + accountId);
        if (epoch == null)
        {
            epoch = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            await cache.SetStringAsync("KD.UserEpoch:" + accountId, epoch);
        }
        await cache.SetStringAsync("KD.Login:" + id, accountId + ":" + epoch,
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(8) });
        return id;
    }
    public async Task<bool> ValidAsync(ClaimsPrincipal principal)
    {
        var id = principal.FindFirstValue(Claim);
        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        var epoch = userId == null ? null : await cache.GetStringAsync("KD.UserEpoch:" + userId);
        return id?.Length == 64 && epoch != null && await cache.GetStringAsync("KD.Login:" + id) == userId + ":" + epoch;
    }
    public Task RevokeUserAsync(int userId) => cache.SetStringAsync("KD.UserEpoch:" + userId.ToString(System.Globalization.CultureInfo.InvariantCulture),
        Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
    public async Task RevokeAsync(ClaimsPrincipal principal)
    {
        var id = principal.FindFirstValue(Claim);
        if (id?.Length == 64) await cache.RemoveAsync("KD.Login:" + id);
    }
}
