using System.Net.Http;
using System.Text.Json;

namespace Demo3D.Components;

internal sealed record WeatherSite(string Name, double? Latitude, double? Longitude)
{
    public bool Configured => !string.IsNullOrWhiteSpace(Name) && Latitude is >= -90 and <= 90 && Longitude is >= -180 and <= 180;
    public string Key => FormattableString.Invariant($"{Latitude:R}_{Longitude:R}");
    public Uri Request => new(FormattableString.Invariant(
        $"https://api.open-meteo.com/v1/forecast?latitude={Latitude:R}&longitude={Longitude:R}&current=temperature_2m,relative_humidity_2m&hourly=temperature_2m,relative_humidity_2m&temperature_unit=celsius&timezone=GMT&timeformat=unixtime&past_hours=2&forecast_hours=168"));
}

internal readonly record struct WeatherReading(DateTimeOffset Time, double Temperature, double Humidity);

internal sealed record WeatherSeries(DateTimeOffset Downloaded, WeatherReading Current, WeatherReading[] Hourly)
{
    public static WeatherSeries Parse(string json, DateTimeOffset downloaded)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        foreach (string name in new[] { "current_units", "hourly_units" })
        {
            var units = root.GetProperty(name);
            if (units.GetProperty("temperature_2m").GetString() != "°C" ||
                units.GetProperty("relative_humidity_2m").GetString() != "%")
                throw new InvalidDataException("Unexpected Open-Meteo weather units.");
        }
        var current = root.GetProperty("current");
        var reading = Read(current.GetProperty("time"), current.GetProperty("temperature_2m"), current.GetProperty("relative_humidity_2m"));
        if (reading.Time < downloaded.AddMinutes(-30) || reading.Time > downloaded.AddMinutes(5))
            throw new InvalidDataException("Open-Meteo current timestamp is outside the permitted window.");

        var hourly = root.GetProperty("hourly");
        var timestamps = hourly.GetProperty("time");
        var temperatures = hourly.GetProperty("temperature_2m");
        var humidities = hourly.GetProperty("relative_humidity_2m");
        int count = timestamps.GetArrayLength();
        if (count < 2 || count > 240 || temperatures.GetArrayLength() != count || humidities.GetArrayLength() != count)
            throw new InvalidDataException("Incomplete Open-Meteo hourly weather.");

        var values = new List<WeatherReading>(count);
        for (int i = 0; i < count; i++)
        {
            if (temperatures[i].ValueKind == JsonValueKind.Null || humidities[i].ValueKind == JsonValueKind.Null) continue;
            var next = Read(timestamps[i], temperatures[i], humidities[i]);
            if (values.Count > 0 && values[^1].Time >= next.Time)
                throw new InvalidDataException("Weather timestamps must increase.");
            values.Add(next);
        }
        if (values.Count < 2) throw new InvalidDataException("No usable Open-Meteo hourly weather.");
        return new WeatherSeries(downloaded, reading, values.ToArray());
    }

    public WeatherReading? At(DateTimeOffset now)
    {
        if (now >= Current.Time && now - Current.Time <= TimeSpan.FromMinutes(30)) return Current;
        for (int i = 0; i < Hourly.Length; i++)
        {
            var next = Hourly[i];
            if (next.Time == now) return next;
            if (next.Time < now) continue;
            if (i == 0) return null;
            var previous = Hourly[i - 1];
            if (next.Time - previous.Time > TimeSpan.FromHours(1)) return null;
            double ratio = (now - previous.Time) / (next.Time - previous.Time);
            return new WeatherReading(now, previous.Temperature + ratio * (next.Temperature - previous.Temperature),
                previous.Humidity + ratio * (next.Humidity - previous.Humidity));
        }
        return null;
    }

    private static WeatherReading Read(JsonElement time, JsonElement temperature, JsonElement humidity)
    {
        double celsius = temperature.GetDouble(), rh = humidity.GetDouble();
        if (!double.IsFinite(celsius) || celsius is < -70 or > 65 || !double.IsFinite(rh) || rh is < 0 or > 100)
            throw new InvalidDataException("Weather values outside the permitted range.");
        return new WeatherReading(DateTimeOffset.FromUnixTimeSeconds(time.GetInt64()), celsius, rh);
    }
}

internal sealed class SiteWeather : IDisposable
{
    private sealed record CacheEntry(string SiteKey, DateTimeOffset Downloaded, string Response);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(6), MaxResponseContentBufferSize = 256 * 1024 };
    private static readonly JsonSerializerOptions SiteJson = new() { PropertyNameCaseInsensitive = true };
    private readonly string? cachePath;
    private readonly CancellationTokenSource stop = new();
    private WeatherSeries? series;
    private Task<(WeatherSeries Series, string Status)>? request;
    private DateTimeOffset retryAt;
    private bool live;
    public WeatherSite? Site { get; }
    public string Status { get; private set; }
    public DateTimeOffset? Downloaded => series?.Downloaded;

    public SiteWeather(string? projectRoot)
    {
        Status = "Site coordinates required";
        if (string.IsNullOrWhiteSpace(projectRoot)) return;
        try
        {
            string config = Path.Combine(projectRoot, "integration", "weather-site.json");
            if (!File.Exists(config)) return;
            var site = JsonSerializer.Deserialize<WeatherSite>(File.ReadAllText(config), SiteJson);
            if (site?.Configured != true) return;
            Site = site;
            string stateRoot = Environment.GetEnvironmentVariable("OLYMPUS_STATE_ROOT") ??
                Path.Combine(projectRoot, "work");
            cachePath = Path.Combine(stateRoot, "weather-cache", site.Key + ".json");
            Status = "Waiting for Open-Meteo";
            if (!File.Exists(cachePath)) return;
            var entry = JsonSerializer.Deserialize<CacheEntry>(File.ReadAllText(cachePath));
            if (entry?.SiteKey == site.Key)
                series = WeatherSeries.Parse(entry.Response, entry.Downloaded);
        }
        catch (Exception error) when (DataError(error))
        {
            Status = Site == null ? "Invalid site configuration" : "Weather cache unreadable; waiting for refresh";
        }
    }

    public (WeatherReading? Reading, string Source) Update(DateTimeOffset now, bool cacheOnly)
    {
        if (Site == null) return (null, "");
        if (request?.IsCompleted == true)
        {
            if (request.IsCompletedSuccessfully)
            {
                (series, Status) = request.Result;
                retryAt = now.AddMinutes(15);
                live = true;
            }
            else
            {
                _ = request.Exception;
                Status = "Open-Meteo unavailable (retry in 2 min)";
                retryAt = now.AddMinutes(2);
                live = false;
            }
            request = null;
        }
        if (!cacheOnly && request == null && now >= retryAt)
            request = FetchAsync(Site, cachePath!, stop.Token);

        if (series == null || now < series.Downloaded.AddMinutes(-5)) return (null, "");
        if (!cacheOnly && live && now - series.Downloaded <= TimeSpan.FromMinutes(20) &&
            now - series.Current.Time <= TimeSpan.FromMinutes(30))
            return (series.Current, "LIVE MODEL");

        var reading = series.At(now);
        if (reading == null) return (null, "");
        return (reading, now > series.Current.Time.AddMinutes(30) ? "CACHED FORECAST" : "CACHED MODEL");
    }

    private static async Task<(WeatherSeries, string)> FetchAsync(WeatherSite site, string cachePath, CancellationToken token)
    {
        var response = await Http.GetStringAsync(site.Request, token).ConfigureAwait(false);
        var downloaded = DateTimeOffset.UtcNow;
        var result = WeatherSeries.Parse(response, downloaded);
        string temporary = cachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(new CacheEntry(site.Key, downloaded, response)), token)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, cachePath, overwrite: true);
            return (result, "Open-Meteo updated");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return (result, "Open-Meteo updated; cache write failed");
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static bool DataError(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException or KeyNotFoundException or FormatException;

    public void Dispose()
    {
        stop.Cancel();
        stop.Dispose();
    }
}
