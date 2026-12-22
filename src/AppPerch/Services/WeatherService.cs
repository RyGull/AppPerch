using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.Tasks;
using AppPerch.Models;

namespace AppPerch.Services;

/// <summary>Current conditions and today's range for one place. Temperatures in °C, wind in km/h.</summary>
public sealed record WeatherReport(double Temperature, double FeelsLike, int Code, bool IsDay, double High, double Low,
    int Humidity, double WindKmh, DateTime FetchedAt);

/// <summary>A geocoding match for the location box.</summary>
public sealed record WeatherPlace(string Name, double Latitude, double Longitude)
{
    public override string ToString() => Name;
}

/// <summary>
/// Weather from Open-Meteo (open-meteo.com, free for non-commercial use, no key or account). Only the
/// widget's coordinates are sent. Reports are cached per place and refreshed every 15 minutes while a
/// weather widget is on a dock. Requests run asynchronously and complete on the UI thread, which is the
/// only thread that touches the cache; the dock's widget timer repaints with the new values.
/// </summary>
public static class WeatherService
{
    private static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(2);

    private sealed class Entry
    {
        public WeatherReport? Report;
        public DateTime LastAttempt = DateTime.MinValue;
        public bool Busy;
        public string? Error;
    }

    private static readonly Dictionary<string, Entry> Cache = new();
    private static readonly HttpClient Http = CreateClient();

    private static string? Key(DockItem item) =>
        item.WeatherLatitude is { } lat && item.WeatherLongitude is { } lon
            ? string.Create(CultureInfo.InvariantCulture, $"{lat:F3},{lon:F3}")
            : null;

    /// <summary>The latest report for the widget's place, or null. Starts a refresh when due.</summary>
    public static WeatherReport? Get(DockItem item)
    {
        var key = Key(item);
        if (key == null) return null;
        if (!Cache.TryGetValue(key, out var e)) Cache[key] = e = new Entry();
        var now = DateTime.UtcNow;
        bool stale = e.Report == null || now - e.Report.FetchedAt > RefreshEvery;
        if (stale && !e.Busy && now - e.LastAttempt > RetryAfter) _ = FetchAsync(item.WeatherLatitude!.Value, item.WeatherLongitude!.Value, e);
        return e.Report;
    }

    /// <summary>Why the last request failed, if it did.</summary>
    public static string? Error(DockItem item) => Key(item) is { } k && Cache.TryGetValue(k, out var e) ? e.Error : null;

    /// <summary>Fetches again on the next <see cref="Get"/>.</summary>
    public static void Refresh(DockItem item)
    {
        if (Key(item) is { } k && Cache.TryGetValue(k, out var e))
        {
            e.LastAttempt = DateTime.MinValue;
            if (e.Report != null) e.Report = e.Report with { FetchedAt = DateTime.MinValue };
        }
    }

    private static async Task FetchAsync(double lat, double lon, Entry e)
    {
        e.Busy = true;
        e.LastAttempt = DateTime.UtcNow;
        try
        {
            var url = string.Create(CultureInfo.InvariantCulture, $"https://api.open-meteo.com/v1/forecast?latitude={lat:F4}&longitude={lon:F4}") +
                "&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,is_day,wind_speed_10m" +
                "&daily=temperature_2m_max,temperature_2m_min&forecast_days=1&timezone=auto";
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
            var cur = doc.RootElement.GetProperty("current");
            var daily = doc.RootElement.GetProperty("daily");
            e.Report = new WeatherReport(
                cur.GetProperty("temperature_2m").GetDouble(),
                cur.GetProperty("apparent_temperature").GetDouble(),
                cur.GetProperty("weather_code").GetInt32(),
                cur.GetProperty("is_day").GetInt32() == 1,
                daily.GetProperty("temperature_2m_max")[0].GetDouble(),
                daily.GetProperty("temperature_2m_min")[0].GetDouble(),
                (int)Math.Round(cur.GetProperty("relative_humidity_2m").GetDouble()),
                cur.GetProperty("wind_speed_10m").GetDouble(),
                DateTime.UtcNow);
            e.Error = null;
        }
        catch (Exception ex)
        {
            e.Error = ex is HttpRequestException or TaskCanceledException ? "couldn't reach Open-Meteo" : "unexpected response from Open-Meteo";
            Log.Write($"Weather request failed: {ex.Message}");
        }
        finally
        {
            e.Busy = false;
        }
    }

    /// <summary>Places matching a name or postal code (Open-Meteo geocoding, GeoNames data).</summary>
    public static async Task<List<WeatherPlace>> SearchAsync(string query)
    {
        var url = "https://geocoding-api.open-meteo.com/v1/search?count=8&format=json&language=" +
                  Uri.EscapeDataString(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName) +
                  "&name=" + Uri.EscapeDataString(query.Trim());
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
        var list = new List<WeatherPlace>();
        if (!doc.RootElement.TryGetProperty("results", out var results)) return list;
        foreach (var r in results.EnumerateArray())
        {
            var parts = new List<string> { r.GetProperty("name").GetString() ?? "" };
            if (r.TryGetProperty("admin1", out var a1) && a1.GetString() is { Length: > 0 } admin && admin != parts[0]) parts.Add(admin);
            if (r.TryGetProperty("country", out var c) && c.GetString() is { Length: > 0 } country) parts.Add(country);
            list.Add(new WeatherPlace(string.Join(", ", parts), r.GetProperty("latitude").GetDouble(), r.GetProperty("longitude").GetDouble()));
        }
        return list;
    }

    /// <summary>WMO weather interpretation code as text.</summary>
    public static string Describe(int code) => code switch
    {
        0 => "Clear",
        1 => "Mainly clear",
        2 => "Partly cloudy",
        3 => "Overcast",
        45 or 48 => "Fog",
        51 or 53 or 55 => "Drizzle",
        56 or 57 => "Freezing drizzle",
        61 => "Light rain",
        63 => "Rain",
        65 => "Heavy rain",
        66 or 67 => "Freezing rain",
        71 => "Light snow",
        73 => "Snow",
        75 => "Heavy snow",
        77 => "Snow grains",
        80 or 81 => "Rain showers",
        82 => "Heavy rain showers",
        85 or 86 => "Snow showers",
        95 => "Thunderstorm",
        96 or 99 => "Thunderstorm with hail",
        _ => "Unknown",
    };

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("AppPerch", App.VersionString));
        return c;
    }
}
