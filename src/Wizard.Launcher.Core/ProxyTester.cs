// layer: proxy | responsibility: checks a proxy by fetching https://ipwho.is/ through it
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Wizard.Launcher;

// Проверка прокси: запрос GET https://ipwho.is/ через прокси и разбор ответа.
// Пароль прокси никогда не попадает в лог — он используется только внутри URI соединения.
public static class ProxyTester
{
    private const string CheckUrl = "https://ipwho.is/";
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan TotalTimeout = TimeSpan.FromSeconds(10);

    public static Task<ProxyStatus> TestAsync(ProxySettings proxy, CancellationToken cancellationToken) =>
        TestCoreAsync(proxy, cancellationToken);

    // Проверка egress-IP профиля: через его прокси или напрямую (proxy == null).
    // Нужна, чтобы доказать, что у каждого окна свой выход в сеть.
    public static Task<ProxyStatus> TestEgressAsync(ProxySettings? proxy, CancellationToken cancellationToken) =>
        TestCoreAsync(proxy is { Enabled: true } ? proxy : null, cancellationToken);

    // Прямой baseline для конкретной семьи: сервис, отвечающий только по v4 или только по v6.
    public static async Task<ProxyStatus> TestDirectAsync(bool ipv6, CancellationToken cancellationToken)
    {
        var started = Stopwatch.StartNew();
        ProxyStatus status;
        try
        {
            var url = ipv6 ? "https://api6.ipify.org" : "https://api4.ipify.org";
            using var handler = new SocketsHttpHandler
            {
                Proxy = null,
                UseProxy = false,
                ConnectTimeout = ConnectTimeout
            };
            using var http = new HttpClient(handler) { Timeout = TotalTimeout };
            var text = (await http.GetStringAsync(url, cancellationToken)).Trim();
            status = IPAddress.TryParse(text, out var ip)
                ? new ProxyStatus { Alive = true, EgressIp = ip.ToString() }
                : new ProxyStatus { Alive = false, Error = "Сервис проверки IP вернул не IP." };
        }
        catch (OperationCanceledException)
        {
            status = new ProxyStatus { Alive = false, Error = "Сервис проверки IP не ответил за отведённое время." };
        }
        catch (Exception ex) when (ex is HttpRequestException or UriFormatException or InvalidOperationException)
        {
            status = new ProxyStatus { Alive = false, Error = Short(ex.Message) };
        }

        status.LatencyMs = (int)started.ElapsedMilliseconds;
        status.CheckedAt = DateTimeOffset.UtcNow;
        return status;
    }

    private static async Task<ProxyStatus> TestCoreAsync(ProxySettings? proxy, CancellationToken cancellationToken)
    {
        var started = Stopwatch.StartNew();
        ProxyStatus status;
        try
        {
            using var handler = new SocketsHttpHandler
            {
                Proxy = proxy is null ? null : BuildProxy(proxy),
                UseProxy = proxy is not null,
                ConnectTimeout = ConnectTimeout
            };
            using var http = new HttpClient(handler) { Timeout = TotalTimeout };
            using var request = new HttpRequestMessage(HttpMethod.Get, CheckUrl);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var fallback = (int)response.StatusCode is 429 or 403
                    ? await TryIpifyAsync(proxy, cancellationToken)
                    : null;
                status = fallback != null
                    ? new ProxyStatus { Alive = true, EgressIp = fallback }
                    : new ProxyStatus { Alive = false, Error = $"ipwho.is ответил HTTP {(int)response.StatusCode}." };
            }
            else
            {
                var json = await response.Content.ReadAsStringAsync(cancellationToken);
                status = ParseIpWho(json);
                if (!status.Alive)
                {
                    // ipwho.is часто режет VPN/прокси (429): для доказательства IP хватит ipify.
                    var fallback = await TryIpifyAsync(proxy, cancellationToken);
                    if (fallback != null)
                        status = new ProxyStatus { Alive = true, EgressIp = fallback };
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            status = new ProxyStatus { Alive = false, Error = proxy is null ? "Сервис проверки IP не ответил за отведённое время." : "Прокси не ответил за отведённое время." };
        }
        catch (Exception ex) when (ex is HttpRequestException or UriFormatException or InvalidOperationException)
        {
            var fallback = await TryIpifyAsync(proxy, cancellationToken);
            status = fallback != null
                ? new ProxyStatus { Alive = true, EgressIp = fallback }
                : new ProxyStatus { Alive = false, Error = Short(ex.Message) };
        }

        status.LatencyMs = (int)started.ElapsedMilliseconds;
        status.CheckedAt = DateTimeOffset.UtcNow;
        return status;
    }

    private static async Task<string?> TryIpifyAsync(ProxySettings? proxy, CancellationToken cancellationToken)
    {
        try
        {
            using var handler = new SocketsHttpHandler
            {
                Proxy = proxy is null ? null : BuildProxy(proxy),
                UseProxy = proxy is not null,
                ConnectTimeout = ConnectTimeout
            };
            using var http = new HttpClient(handler) { Timeout = TotalTimeout };
            foreach (var url in new[] { "http://api.ipify.org", "http://ifconfig.me/ip", "https://api.ipify.org?format=json" })
            {
                try
                {
                    using var response = await http.GetAsync(url, cancellationToken);
                    if (!response.IsSuccessStatusCode)
                        continue;
                    var text = (await response.Content.ReadAsStringAsync(cancellationToken)).Trim();
                    if (url.Contains("ipify.org?format=json"))
                    {
                        using var doc = JsonDocument.Parse(text);
                        return Str(doc.RootElement, "ip");
                    }
                    if (text.Length is > 0 and < 64 && text.All(c => char.IsDigit(c) || c == '.' || c == ':'))
                        return text;
                }
                catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
                {
                    // Пробуем следующий сервис.
                }
            }
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            return null;
        }
    }

    // Разбор ответа ipwho.is без сети: success == true + поле ip считаем успехом.
    public static ProxyStatus ParseIpWho(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var success = root.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.True;
            var ip = Str(root, "ip");
            if (!success || string.IsNullOrWhiteSpace(ip))
                return new ProxyStatus { Alive = false, Error = Str(root, "message") ?? "ipwho.is вернул неудачный ответ." };
            return new ProxyStatus
            {
                Alive = true,
                EgressIp = ip,
                Country = Str(root, "country"),
                CountryCode = Str(root, "country_code"),
                Flag = FlagOf(root)
            };
        }
        catch (JsonException)
        {
            return new ProxyStatus { Alive = false, Error = "ipwho.is вернул не JSON." };
        }
    }

    public static string? Str(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            return null;
        var text = value.GetString();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    public static string? FlagOf(JsonElement root)
    {
        if (!root.TryGetProperty("flag", out var flag) || flag.ValueKind != JsonValueKind.Object)
            return null;
        return Str(flag, "emoji");
    }

    // URL прокси без trailing slash: socks5://user:pass@host:port. Пароль заэскейплен, не логируется.
    public static string ProxyUrl(ProxySettings proxy)
    {
        var scheme = proxy.Type == "socks5" ? "socks5" : "http";
        var authority = $"{proxy.Host}:{proxy.Port}";
        if (!string.IsNullOrWhiteSpace(proxy.Username))
            authority = $"{Uri.EscapeDataString(proxy.Username)}:{Uri.EscapeDataString(proxy.Password ?? "")}@{authority}";
        return $"{scheme}://{authority}";
    }

    public static Uri BuildProxyUri(ProxySettings proxy) => new(ProxyUrl(proxy) + "/");

    // .NET не читает user:pass из адреса SOCKS5-прокси — креды передаются только через Credentials.
    public static WebProxy BuildProxy(ProxySettings proxy)
    {
        var scheme = proxy.Type == "socks5" ? "socks5" : "http";
        var result = new WebProxy($"{scheme}://{proxy.Host}:{proxy.Port}");
        if (!string.IsNullOrWhiteSpace(proxy.Username))
            result.Credentials = new NetworkCredential(proxy.Username, proxy.Password ?? "");
        return result;
    }

    private static string Short(string text) =>
        text.Length <= 300 ? text : text[..300] + "…";
}
