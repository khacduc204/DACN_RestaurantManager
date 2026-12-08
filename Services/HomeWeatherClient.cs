using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using KD_Restaurant.Options;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
namespace KD_Restaurant.Services;

public sealed record HomeWeatherReading(bool Available, double? Temperature, int? Code, bool IsDay,
    string? Location, DateTimeOffset? UpdatedAtUtc, bool Stale, string Message, int? BranchId = null)
{
    public string? Phone { get; init; }
    public string? OpenTime { get; init; }
    public string? CloseTime { get; init; }
    public string? OpeningDays { get; init; }
}

public sealed class HomeWeatherClient(HttpClient http, IMemoryCache cache, IOptions<HomeWeatherOptions> options,
    ILogger<HomeWeatherClient> logger)
{
    private sealed record Cached(HomeWeatherReading Reading, DateTimeOffset FreshUntil);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> Gates = new();
    private sealed class Forecast
    {
        [JsonPropertyName("current")] public Current? Current { get; set; }
    }
    private sealed class Current
    {
        [JsonPropertyName("temperature_2m")] public double? Temperature { get; set; }
        [JsonPropertyName("weather_code")] public int? Code { get; set; }
        [JsonPropertyName("is_day")] public int IsDay { get; set; }
        [JsonPropertyName("time")] public long? Time { get; set; }
    }
    public async Task<HomeWeatherReading> ReadAsync(int branchId, string branchName, CancellationToken ct,
        double? databaseLatitude=null,double? databaseLongitude=null)
    {
        var coordinates=BranchCoordinates.Resolve(branchId,databaseLatitude,databaseLongitude,options.Value);
        if (coordinates==null)
            return new(false, null, null, true, branchName, null, false, "Chi nhánh chưa cấu hình tọa độ thời tiết", branchId);
        var lat=coordinates.Latitude;var lon=coordinates.Longitude;
        var key = FormattableString.Invariant($"home-weather:{lat:R},{lon:R}");
        var gate = Gates.GetOrAdd(key, _ => new(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            cache.TryGetValue<Cached>(key, out var cached);
            if (cached != null && DateTimeOffset.UtcNow < cached.FreshUntil)
                return cached.Reading with { Location = branchName, BranchId = branchId };
            try
            {
                var url = FormattableString.Invariant($"v1/forecast?latitude={lat:R}&longitude={lon:R}&current=temperature_2m,weather_code,is_day&timeformat=unixtime&timezone=Asia%2FHo_Chi_Minh");
                var payload = await http.GetFromJsonAsync<Forecast>(url, ct);
                var c = payload?.Current;
                if (c?.Temperature is not double temperature || !double.IsFinite(temperature) || c.Code == null || c.Time == null)
                    throw new System.Text.Json.JsonException("Incomplete weather data");
                var reading = new HomeWeatherReading(true, temperature, c.Code, c.IsDay == 1, branchName,
                    DateTimeOffset.FromUnixTimeSeconds(c.Time.Value), false, "", branchId);
                cache.Set(key, new Cached(reading, DateTimeOffset.UtcNow.AddMinutes(15)), TimeSpan.FromHours(1));
                return reading;
            }
            catch (Exception e) when (e is HttpRequestException or System.Text.Json.JsonException or TaskCanceledException or ArgumentOutOfRangeException)
            {
                if (ct.IsCancellationRequested) throw;
                logger.LogWarning("Home weather temporarily unavailable ({ErrorType}).", e.GetType().Name);
                var fallback = cached?.Reading.UpdatedAtUtc is DateTimeOffset updated && DateTimeOffset.UtcNow - updated < TimeSpan.FromHours(1)
                    ? cached.Reading with { Stale = true, Message = "Dữ liệu lần cập nhật trước", Location = branchName, BranchId = branchId }
                    : new HomeWeatherReading(false, null, null, true, branchName, null, false, "Thời tiết tạm thời chưa có dữ liệu", branchId);
                // Negative caching also prevents a provider outage from causing repeated API calls.
                cache.Set(key, new Cached(fallback, DateTimeOffset.UtcNow.AddMinutes(1)), TimeSpan.FromMinutes(30));
                return fallback;
            }
        }
        finally { gate.Release(); }
    }
}
