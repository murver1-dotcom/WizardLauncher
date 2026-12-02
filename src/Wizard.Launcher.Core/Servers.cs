// layer: backend | responsibility: hub and /info HTTP sources, and the foreign-JSON readers ReadHub/ReadInfo/FindEngine/ReadTags plus ServerListMerge and HubUrl
using System.Text.Json;

namespace Wizard.Launcher;

public interface IHubSource
{
    Task<IReadOnlyList<ServerEntry>> GetServersAsync(string hubUrl, CancellationToken cancellationToken);
}

public interface IServerInfoSource
{
    Task<GameServerInfo> GetInfoAsync(string address, CancellationToken cancellationToken, HttpClient? http = null);
}

public sealed class HubSource : IHubSource
{
    private readonly HttpClient _http;

    public HubSource(HttpClient http) => _http = http;

    public async Task<IReadOnlyList<ServerEntry>> GetServersAsync(string hubUrl, CancellationToken cancellationToken)
    {
        var url = KnownUrls.EnsureSlash(hubUrl) + "api/servers";
        using var response = await _http.GetAsync(url, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new ApiException(502, "hub_unreachable", $"Хаб ответил {(int)response.StatusCode}.");
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            throw new ApiException(502, "hub_unreachable", "Хаб прислал не список серверов.");
        return ServerListMerge.ReadHub(doc.RootElement);
    }
}

public sealed class ServerInfoSource : IServerInfoSource
{
    private readonly HttpClient _http;

    public ServerInfoSource(HttpClient http) => _http = http;

    // Через VPN handshake+DNS часто долго: 60 с (раньше 30/8 обрезали живые сервера).
    // Egress (явный http) получает вторую попытку — иначе один зависший туннель валит запуск.
    internal static readonly TimeSpan InfoTimeout = TimeSpan.FromSeconds(60);

    public async Task<GameServerInfo> GetInfoAsync(string address, CancellationToken cancellationToken, HttpClient? http = null)
    {
        Uri url;
        try
        {
            url = Ss14Uris.Info(address);
        }
        catch (UriFormatException)
        {
            throw new ApiException(400, "bad_request", "Адрес сервера не разобран.");
        }

        var client = http ?? _http;
        var attempts = http is null ? 1 : 2;
        Exception? last = null;
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(InfoTimeout);
            try
            {
                using var response = await client.GetAsync(url, timeout.Token);
                if (!response.IsSuccessStatusCode)
                    throw new ApiException(502, "server_unreachable", $"Сервер не отдал /info ({(int)response.StatusCode}).");
                await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);
                return ServerListMerge.ReadInfo(doc.RootElement);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                last = new ApiException(502, "server_unreachable",
                    $"Сервер не ответил на /info за {(int)InfoTimeout.TotalSeconds} секунд.");
                if (attempt < attempts)
                    continue;
                throw last;
            }
            // Сеть (DNS, отказ соединения, TLS) и не-JSON ответ — это недоступность сервера,
            // а не внутренняя ошибка лаунчера: наружу должен уйти 502 с понятным текстом.
            catch (HttpRequestException ex)
            {
                throw new ApiException(502, "server_unreachable", DescribeInfoNetworkFailure(ex));
            }
            catch (JsonException)
            {
                throw new ApiException(502, "server_unreachable", "Сервер прислал не JSON на /info.");
            }
            catch (InvalidOperationException)
            {
                // Значение не того типа (например, auth.mode числом) — тоже кривой /info.
                throw new ApiException(502, "server_unreachable", "Сервер прислал /info неожиданного вида.");
            }
        }

        throw last ?? new ApiException(502, "server_unreachable", "Сервер не отдал /info.");
    }

    // Windows часто даёт только «An error occurred while sending the request» —
    // отказ :1212 сидит в SocketException внутри цепочки, без слова refused снаружи.
    internal static string DescribeInfoNetworkFailure(HttpRequestException ex)
    {
        var text = Flatten(ex);
        if (HasSocket(ex, System.Net.Sockets.SocketError.ConnectionRefused)
            || text.Contains("отверг", StringComparison.OrdinalIgnoreCase)
            || text.Contains("refused", StringComparison.OrdinalIgnoreCase)
            || text.Contains("actively refused", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Невозможно соединиться", StringComparison.OrdinalIgnoreCase))
            return "Сервер не принимает соединения (порт закрыт) — сейчас офлайн или другой адрес.";
        if (text.Contains("proxy tunnel", StringComparison.OrdinalIgnoreCase)
            || text.Contains("прокси", StringComparison.OrdinalIgnoreCase))
            return "Не достучаться до /info через VPN/прокси — проверь выход аккаунта.";
        if (HasSocket(ex, System.Net.Sockets.SocketError.TimedOut)
            || HasSocket(ex, System.Net.Sockets.SocketError.HostUnreachable)
            || HasSocket(ex, System.Net.Sockets.SocketError.NetworkUnreachable)
            || text.Contains("timed out", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Timeout", StringComparison.Ordinal)
            || text.Contains("время ожидания", StringComparison.OrdinalIgnoreCase)
            || text.Contains("i/o timeout", StringComparison.OrdinalIgnoreCase))
            return "Сервер не ответил на /info (таймаут) — хост недоступен или режет вход.";
        // Типичный .NET wrapper без деталей: при ручном IP это почти всегда мёртвый хост.
        if (text.Contains("error occurred while sending", StringComparison.OrdinalIgnoreCase)
            || text.Contains("ошибка при отправке", StringComparison.OrdinalIgnoreCase))
            return "Сервер не принимает соединения (порт закрыт или нет маршрута) — сейчас офлайн.";
        return "Сервер не отдал /info: " + ShortNet(ex.Message);
    }

    private static string Flatten(Exception ex)
    {
        var parts = new List<string>();
        for (Exception? cur = ex; cur != null; cur = cur.InnerException)
            parts.Add(cur.Message);
        return string.Join(" ", parts);
    }

    private static bool HasSocket(Exception ex, System.Net.Sockets.SocketError code)
    {
        for (Exception? cur = ex; cur != null; cur = cur.InnerException)
        {
            if (cur is System.Net.Sockets.SocketException sock && sock.SocketErrorCode == code)
                return true;
        }

        return false;
    }

    private static string ShortNet(string text) =>
        text.Length <= 160 ? text : text[..160] + "…";
}

public static class ServerListMerge
{
    public static IReadOnlyList<ServerEntry> Merge(IEnumerable<(string HubName, IReadOnlyList<ServerEntry> Servers)> lists)
    {
        var map = new Dictionary<string, ServerEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var (hubName, servers) in lists)
        {
            foreach (var server in servers)
            {
                var key = Key(server.Address);
                if (!map.TryGetValue(key, out var existing))
                {
                    existing = new ServerEntry
                    {
                        Address = server.Address.Trim(),
                        Name = server.Name,
                        Players = server.Players,
                        Engine = server.Engine,
                        EngineType = server.EngineType,
                        AuthMode = server.AuthMode,
                        Tags = [..server.Tags]
                    };
                    map[key] = existing;
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(existing.Name))
                        existing.Name = server.Name;
                    existing.Players = Math.Max(existing.Players, server.Players);
                    if (string.IsNullOrWhiteSpace(existing.Engine))
                        existing.Engine = server.Engine;
                    if (string.IsNullOrWhiteSpace(existing.EngineType))
                        existing.EngineType = server.EngineType;
                    if (string.IsNullOrWhiteSpace(existing.AuthMode))
                        existing.AuthMode = server.AuthMode;
                    foreach (var tag in server.Tags)
                    {
                        if (!existing.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
                            existing.Tags.Add(tag);
                    }
                }

                if (!existing.Hubs.Contains(hubName, StringComparer.OrdinalIgnoreCase))
                    existing.Hubs.Add(hubName);
            }
        }

        return map.Values
            .OrderByDescending(s => s.Players)
            .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static List<ServerEntry> ReadHub(JsonElement root)
    {
        var list = new List<ServerEntry>();
        foreach (var item in root.EnumerateArray())
        {
            if (!item.TryGetProperty("address", out var addressEl))
                continue;
            var address = addressEl.GetString();
            if (string.IsNullOrWhiteSpace(address))
                continue;
            var entry = new ServerEntry { Address = address };
            JsonDocument? owned = null;
            var status = default(JsonElement);
            var hasStatus = false;
            if (item.TryGetProperty("statusData", out var raw))
            {
                if (raw.ValueKind == JsonValueKind.Object)
                {
                    status = raw;
                    hasStatus = true;
                }
                else if (raw.ValueKind == JsonValueKind.String)
                {
                    try
                    {
                        owned = JsonDocument.Parse(raw.GetString() ?? "");
                        if (owned.RootElement.ValueKind == JsonValueKind.Object)
                        {
                            status = owned.RootElement;
                            hasStatus = true;
                        }
                    }
                    catch (JsonException)
                    {
                        owned?.Dispose();
                        owned = null;
                    }
                }
            }

            if (hasStatus)
            {
                if (status.TryGetProperty("name", out var name))
                    entry.Name = name.GetString() ?? "";
                if (status.TryGetProperty("players", out var players) && players.TryGetInt32(out var count))
                    entry.Players = count;
                else if (status.TryGetProperty("playerCount", out var playerCount) && playerCount.TryGetInt32(out count))
                    entry.Players = count;
                if (status.TryGetProperty("soft_max_players", out var softMax) && softMax.TryGetInt32(out var max))
                    entry.MaxPlayers = max;
                if (status.TryGetProperty("round_start_time", out var roundStart))
                {
                    var text = roundStart.ValueKind == JsonValueKind.String ? roundStart.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(text) && DateTimeOffset.TryParse(text, out var roundAt))
                        entry.RoundStartedAt = roundAt;
                }
                if (status.TryGetProperty("engine", out var engine))
                    entry.Engine = engine.GetString();
                if (status.TryGetProperty("engine_type", out var engineType))
                    entry.EngineType = engineType.GetString();
            }

            entry.Tags = ReadTags(item, hasStatus ? status : default, entry.Name);
            owned?.Dispose();
            list.Add(entry);
        }

        return list;
    }

    public static GameServerInfo ReadInfo(JsonElement root)
    {
        var info = new GameServerInfo();
        if (root.TryGetProperty("connect_address", out var connect))
            info.ConnectAddress = connect.GetString();
        if (root.TryGetProperty("auth", out var auth) && auth.ValueKind == JsonValueKind.Object)
        {
            if (auth.TryGetProperty("mode", out var mode))
                info.AuthMode = mode.GetString() ?? "Optional";
            if (auth.TryGetProperty("public_key", out var key))
                info.AuthPublicKey = key.GetString();
        }

        if (root.TryGetProperty("build", out var build) && build.ValueKind == JsonValueKind.Object)
        {
            info.EngineVersion = Str(build, "engine_version");
            info.EngineType = Str(build, "engine_type");
            info.ForkId = Str(build, "fork_id");
            info.Version = Str(build, "version");
            info.DownloadUrl = Str(build, "download_url");
            info.Hash = Str(build, "hash");
            info.ManifestUrl = Str(build, "manifest_url");
            info.ManifestDownloadUrl = Str(build, "manifest_download_url");
            info.ManifestHash = Str(build, "manifest_hash");
            if (build.TryGetProperty("acz", out var acz) && acz.ValueKind is JsonValueKind.True or JsonValueKind.False)
                info.Acz = acz.GetBoolean();
        }

        if (string.IsNullOrWhiteSpace(info.EngineType) && root.TryGetProperty("engine_type", out var top))
            info.EngineType = top.GetString();

        if (root.TryGetProperty("desc", out var desc) && desc.ValueKind == JsonValueKind.String)
            info.Description = desc.GetString();

        if (root.TryGetProperty("links", out var links))
        {
            if (links.ValueKind == JsonValueKind.Object)
            {
                info.Links = [];
                foreach (var link in links.EnumerateObject())
                {
                    var url = link.Value.ValueKind == JsonValueKind.String ? link.Value.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(url))
                        info.Links[link.Name] = url;
                }
            }
            else if (links.ValueKind == JsonValueKind.Array)
            {
                info.Links = [];
                foreach (var link in links.EnumerateArray())
                {
                    var url = Str(link, "url");
                    if (string.IsNullOrWhiteSpace(url)) continue;
                    var label = Str(link, "name");
                    info.Links[string.IsNullOrWhiteSpace(label) ? url : label] = url;
                }
            }
        }

        return info;
    }

    public static EngineBuild? FindEngine(JsonElement root, string version, int depth = 0)
    {
        if (depth > 4 || !root.TryGetProperty(version, out var entry))
            return null;
        if (entry.ValueKind == JsonValueKind.String)
            return FindEngine(root, entry.GetString() ?? "", depth + 1);
        if (entry.ValueKind != JsonValueKind.Object)
            return null;
        if (entry.TryGetProperty("redirect", out var redirect) && redirect.ValueKind == JsonValueKind.String)
            return FindEngine(root, redirect.GetString() ?? "", depth + 1);

        var insecure = entry.TryGetProperty("insecure", out var flag) && flag.ValueKind == JsonValueKind.True;
        if (!entry.TryGetProperty("platforms", out var platforms) || !platforms.TryGetProperty("win-x64", out var win))
            return null;
        var url = Str(win, "url");
        var sig = Str(win, "sig");
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(sig))
            return null;
        return new EngineBuild
        {
            Version = version,
            Url = url,
            Signature = sig,
            Sha256 = Str(win, "sha256"),
            Insecure = insecure
        };
    }

    public static List<string> ReadTags(JsonElement item, JsonElement status, string name)
    {
        var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectTags(tags, item, "tags");
        CollectTags(tags, item, "inferredTags");
        if (status.ValueKind == JsonValueKind.Object)
            CollectTags(tags, status, "tags");
        if (!tags.Contains("no_tag_infer"))
            InferTags(tags, name);
        return tags.OrderBy(tag => tag, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void CollectTags(HashSet<string> tags, JsonElement owner, string property)
    {
        if (owner.ValueKind != JsonValueKind.Object || !owner.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.Array)
            return;
        foreach (var tag in value.EnumerateArray())
        {
            if (tag.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(tag.GetString()))
                tags.Add(CanonicalTag(tag.GetString()!.Trim()));
        }
    }

    private static void InferTags(HashSet<string> tags, string name)
    {
        if (!tags.Contains("18+") && (HasMark(name, "18+") || HasMark(name, "+18")))
            tags.Add("18+");
        if (!tags.Any(tag => tag.StartsWith("rp:", StringComparison.OrdinalIgnoreCase)))
        {
            if (HasMark(name, "NRP")) tags.Add("rp:none");
            else if (HasMark(name, "LRP")) tags.Add("rp:low");
            else if (HasMark(name, "MRP")) tags.Add("rp:med");
            else if (HasMark(name, "HRP")) tags.Add("rp:high");
        }

        if (!tags.Any(tag => tag.StartsWith("lang:", StringComparison.OrdinalIgnoreCase)))
        {
            if (HasMark(name, "EN")) tags.Add("lang:en");
            if (HasMark(name, "RU")) tags.Add("lang:ru");
        }
    }

    private static string CanonicalTag(string tag)
    {
        if (!tag.StartsWith("rp:", StringComparison.OrdinalIgnoreCase))
            return tag;
        var level = tag[3..].ToLowerInvariant();
        level = level switch
        {
            "medium" or "mrp" => "med",
            "lrp" => "low",
            "hrp" => "high",
            "nrp" => "none",
            _ => level
        };
        return "rp:" + level;
    }

    private static bool HasMark(string name, string mark) =>
        name.Contains("[" + mark + "]", StringComparison.OrdinalIgnoreCase)
        || name.Contains("[" + mark + "+]", StringComparison.OrdinalIgnoreCase);

    public static string Key(string address) => address.Trim().TrimEnd('/').ToLowerInvariant();

    private static string? Str(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

public static class HubUrl
{
    public static string Normalize(string url)
    {
        var text = url.Trim();
        if (!text.EndsWith('/'))
            throw new ApiException(400, "invalid_hub", "Ссылка хаба должна заканчиваться на /.");
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new ApiException(400, "invalid_hub", "Нужна короткая ссылка http(s) с / на конце.");
        if (!string.IsNullOrEmpty(uri.UserInfo))
            throw new ApiException(400, "invalid_hub", "В ссылке хаба не должно быть логина и пароля.");
        return text;
    }

    public static string NameFrom(string url)
    {
        var host = new Uri(url).Host;
        return host.StartsWith("cdn.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;
    }
}
