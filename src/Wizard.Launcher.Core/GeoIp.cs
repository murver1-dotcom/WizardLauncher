// layer: backend | responsibility: cached country lookup for a server IP via ipwho.is
using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;

namespace Wizard.Launcher;

public sealed class GeoIpResult
{
    public required string Ip { get; init; }
    public string Country { get; init; } = "";
    public string CountryCode { get; init; } = "";
    public string Flag { get; init; } = "";
}

// Сервис геолокации по IP: ipwho.is/{ip}, кэш на час, максимум 512 записей.
// Вход — только IP-адрес (IPAddress.TryParse), не произвольный URL.
public sealed class GeoIp
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private const int Capacity = 512;

    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, (GeoIpResult Result, DateTimeOffset Expires)> _cache =
        new(StringComparer.OrdinalIgnoreCase);

    public GeoIp(HttpClient? http = null)
    {
        if (http == null)
        {
            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            return;
        }

        _http = http;
    }

    public async Task<(GeoIpResult Result, bool Cached)> LookupAsync(string? ip, CancellationToken cancellationToken)
    {
        var normalized = (ip ?? "").Trim();
        if (normalized.Length == 0 || !IPAddress.TryParse(normalized, out _))
            throw new ApiException(400, "bad_request", "Нужен корректный IP-адрес.");

        var key = normalized.ToLowerInvariant();
        if (_cache.TryGetValue(key, out var hit) && DateTimeOffset.UtcNow < hit.Expires)
            return (hit.Result, true);

        var result = await FetchAsync(normalized, cancellationToken);
        Cache(key, result);
        return (result, false);
    }

    private async Task<GeoIpResult> FetchAsync(string ip, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        string json;
        try
        {
            using var response = await _http.GetAsync($"https://ipwho.is/{ip}", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode)
                throw new ApiException(502, "geoip_unreachable", "Сервис геолокации не ответил.");
            json = await response.Content.ReadAsStringAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ApiException(502, "geoip_unreachable", "Сервис геолокации не ответил.");
        }
        catch (HttpRequestException)
        {
            throw new ApiException(502, "geoip_unreachable", "Сервис геолокации не ответил.");
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var parsedIp = ProxyTester.Str(root, "ip");
            if (string.IsNullOrWhiteSpace(parsedIp))
                throw new ApiException(502, "geoip_unreachable", "Сервис геолокации не распознал адрес.");
            return new GeoIpResult
            {
                Ip = parsedIp,
                Country = ProxyTester.Str(root, "country") ?? "",
                CountryCode = ProxyTester.Str(root, "country_code") ?? "",
                Flag = ProxyTester.FlagOf(root) ?? ""
            };
        }
        catch (JsonException)
        {
            throw new ApiException(502, "geoip_unreachable", "Сервис геолокации вернул не JSON.");
        }
    }

    private void Cache(string key, GeoIpResult result)
    {
        Prune();
        if (_cache.Count >= Capacity)
            return;
        _cache[key] = (result, DateTimeOffset.UtcNow.Add(Lifetime));
    }

    private void Prune()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var (key, entry) in _cache)
            if (now >= entry.Expires)
                _cache.TryRemove(key, out _);
    }
}
