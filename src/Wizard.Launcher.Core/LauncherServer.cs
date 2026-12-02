// layer: backend | responsibility: loopback HTTP API and its routes; also hosts ServerBrowser (hub merge, info cache)
using System.Net.NetworkInformation;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Wizard.Launcher;

public sealed class ServerBrowser
{
    private readonly ProfileStore _store;
    private readonly IHubSource _hubs;
    private readonly IServerInfoSource _info;
    private readonly ConcurrentDictionary<string, GameServerInfo> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<Guid, string?> _errors = new();
    private readonly object _listGate = new();
    private IReadOnlyList<ServerEntry> _lastServers = [];

    // Ставится хостом после сборки: проверка сервера поднимает выход через сессии.
    public SessionManager? Sessions { get; set; }

    public ServerBrowser(ProfileStore store, IHubSource hubs, IServerInfoSource info)
    {
        _store = store;
        _hubs = hubs;
        _info = info;
    }

    public IReadOnlyList<object> Hubs() =>
        _store.Hubs.Select(hub => (object)new
        {
            id = hub.Id,
            url = hub.Url,
            name = hub.Name,
            enabled = hub.Enabled,
            lastError = _errors.TryGetValue(hub.Id, out var error) ? error : null,
            alt = KnownUrls.IsAltHub(hub.Url),
            authUrl = KnownUrls.AuthForHub(hub.Url),
            registerUrl = KnownUrls.RegisterForAuth(KnownUrls.AuthForHub(hub.Url))
        }).ToList();

    public async Task<Hub> AddHubAsync(string url, CancellationToken cancellationToken)
    {
        url = HubUrl.Normalize(url);
        try
        {
            _ = await _hubs.GetServersAsync(url, cancellationToken);
        }
        catch (ApiException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            throw new ApiException(502, "hub_unreachable", "По этой ссылке нет списка api/servers.");
        }

        return _store.AddHub(url, HubUrl.NameFrom(url));
    }

    private async Task<(Hub Hub, IReadOnlyList<ServerEntry>? Servers, string? Error)> ReadHubListAsync(Hub hub, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(39));
        try
        {
            var servers = await _hubs.GetServersAsync(hub.Url, timeout.Token);
            return (hub, servers, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (hub, null, "Хаб не ответил.");
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or OperationCanceledException or JsonException)
        {
            return (hub, null, ex.Message);
        }
    }

    public async Task<IReadOnlyList<ServerEntry>> ServersAsync(string? query, Guid? hubId, CancellationToken cancellationToken)
    {
        var hubs = _store.Hubs.Where(hub => hub.Enabled && (hubId == null || hub.Id == hubId)).ToList();
        var fetched = await Task.WhenAll(hubs.Select(hub => ReadHubListAsync(hub, cancellationToken)));
        var lists = new List<(string HubName, IReadOnlyList<ServerEntry> Servers)>();
        foreach (var (hub, servers, error) in fetched)
        {
            _errors[hub.Id] = error;
            if (servers != null)
                lists.Add((hub.Name, servers));
        }

        if (lists.Count == 0 && hubs.Count > 0)
            throw new ApiException(502, "hub_unreachable", _errors.Values.FirstOrDefault(e => !string.IsNullOrWhiteSpace(e)) ?? "Хабы не ответили.");

        var merged = ServerListMerge.Merge(lists).ToList();
        foreach (var server in merged)
        {
            if (!_cache.TryGetValue(ServerListMerge.Key(server.Address), out var info))
                continue;
            server.AuthMode ??= info.AuthMode;
            server.Engine ??= info.EngineVersion;
            server.EngineType ??= info.EngineType;
        }

        // Запоминаем полный (без поискового фильтра) список — вкладка «Граф» берёт его без сети.
        lock (_listGate)
            _lastServers = merged;

        if (!string.IsNullOrWhiteSpace(query))
        {
            merged = merged.Where(server =>
                server.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || server.Address.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        return merged;
    }

    // Текущий кэш списков серверов без сетевого запроса — для вкладки «Граф».
    public IReadOnlyList<ServerEntry> CachedServers()
    {
        lock (_listGate)
            return _lastServers;
    }

    public async Task<object> InspectAsync(string address, Guid? profileId, CancellationToken cancellationToken)
    {
        var profile = profileId is { } id
            ? _store.Find(id) ?? throw new ApiException(404, "not_found", "Профиль не найден.")
            : null;
        // Проверка сервера тоже идёт выходом профиля, если он выбран: иначе она светит домашний IP.
        await using var egress = profile is null || Sessions is null
            ? new SessionManager.CheckEgress(null, null)
            : await Sessions.CheckEgressAsync(profile, cancellationToken);
        var info = await _info.GetInfoAsync(address, cancellationToken, egress.Client);
        _cache[ServerListMerge.Key(address)] = info;
        bool? compatible = null;
        string? reason = null;
        if (profile is not null)
        {
            var check = Compatibility.Check(profile, info, DateTimeOffset.UtcNow);
            compatible = check.Ok;
            reason = check.Reason;
        }

        return new
        {
            address,
            authMode = info.AuthMode,
            engineVersion = info.EngineVersion,
            engineType = info.EngineType,
            compatible,
            reason
        };
    }
}

public sealed class LauncherServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cancel = new();
    private readonly ProfileStore _store;
    private readonly IAuthClient _auth;
    private readonly ServerBrowser _browser;
    private readonly SessionManager _sessions;
    private readonly CheatCatalog _cheats;
    private readonly GeoIp _geoip;
    private readonly string? _webRoot;
    private Task? _loop;
    private readonly string _apiToken = ApiAuth.NewToken();
    private readonly HashSet<string> _allowedOrigins;
    private readonly int _port;

    private readonly string _logDirectory;
    private readonly FavoritesStore _favorites;
    private readonly LocalServerHost _localServers;
    private readonly BotOrchestrator _bots;

    // Поля hwid/proxy можно присылать только в PATCH профиля; в остальных телах они по-прежнему под запретом.
    private static readonly string[] ProfilePatchFields =
        ["hwid", "proxy", "vpn", "egress", "patcher", "cheats", "allowthirdparty"];

    // Обязательная статика лаунчера: пропажа любой молча ломает экран (networks.json — кнопку «Похожие»).
    // Проверка дешёвая (File.Exists) и отдаётся на /v1/health, чтобы клиент не кешировал состояние.
    private static readonly string[] RequiredWebAssets =
        ["index.html", "app.js", "app.css", "chrome.css", "field.js", "patch-status.js", "music-player.js", "networks.json"];

    public LauncherServer(ProfileStore store, IAuthClient auth, ServerBrowser browser, SessionManager sessions,
        CheatCatalog cheats, string? webRoot, string logDirectory, int port, HttpClient? http = null)
    {
        _store = store;
        _auth = auth;
        _browser = browser;
        _sessions = sessions;
        _cheats = cheats;
        _geoip = new GeoIp(http);
        _webRoot = webRoot;
        _logDirectory = logDirectory;
        _favorites = new FavoritesStore(logDirectory);
        _localServers = new LocalServerHost(logDirectory);
        _bots = new BotOrchestrator(store, sessions, logDirectory);
        Prefix = $"http://127.0.0.1:{port}/";
        _port = port;
        _allowedOrigins = [$"http://127.0.0.1:{port}", $"http://localhost:{port}"];
        _listener.Prefixes.Add(Prefix);
    }

    public string Prefix { get; }

    // Токен, который инжектится в WebView2 и прикладывается к каждому /v1/* запросу.
    public string ApiToken => _apiToken;

    public void Start()
    {
        _listener.Start();
        _loop = Task.Run(LoopAsync);
    }

    public void Dispose()
    {
        _cancel.Cancel();
        _listener.Close();
        try
        {
            _loop?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // The accept loop ends when the listener closes.
        }

        _localServers.Dispose();
        _cancel.Dispose();
    }

    private async Task LoopAsync()
    {
        while (!_cancel.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception) when (_cancel.IsCancellationRequested || !_listener.IsListening)
            {
                break;
            }
            catch (HttpListenerException)
            {
                break;
            }

            _ = Task.Run(() => SafeHandleAsync(context));
        }
    }

    private async Task SafeHandleAsync(HttpListenerContext context)
    {
        try
        {
            await HandleAsync(context);
        }
        catch (Exception ex)
        {
            // Task.Run не должен молча терять исключения.
            Log($"необработанная ошибка запроса: {Short(ex.ToString())}");
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        var request = context.Request;
        var response = context.Response;
        var answered = false;
        try
        {
            answered = await ProcessAsync(request, response);
        }
        catch (ApiException ex)
        {
            answered = await TryWriteError(response, ex.Status, ex.Code, ex.Message);
        }
        catch (OperationCanceledException)
        {
            answered = await TryWriteError(response, 408, "request_canceled", "Запрос отменён.");
        }
        catch (HttpListenerException ex)
        {
            // Клиент уже оборвал соединение (995) — не маскируем это под «внутреннюю ошибку».
            Log($"ответ оборван: {Short(ex.Message)}");
        }
        catch (HttpRequestException ex)
        {
            Log($"ошибка обработки запроса: {Short(ex.ToString())}");
            answered = await TryWriteError(response, 502, "network", Short(ex.Message));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"ошибка обработки запроса: {Short(ex.ToString())}");
            answered = await TryWriteError(response, 502, "io_error", Short(ex.Message));
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Log($"ошибка обработки запроса: {Short(ex.ToString())}");
            answered = await TryWriteError(response, 502, "process_failed", Short(ex.Message));
        }
        catch (Exception ex)
        {
            Log($"ошибка обработки запроса: {Short(ex.ToString())}");
            answered = await TryWriteError(response, 500, "internal",
                "Внутренняя ошибка лаунчера: " + Short(ex.Message));
        }
        finally
        {
            if (!answered)
            {
                // Гарантия: соединение не остаётся висеть, даже если запись уже сорвалась.
                try { response.Abort(); }
                catch (Exception ex) { Log($"не удалось закрыть ответ: {Short(ex.Message)}"); }
            }
        }
    }

    private async Task<bool> ProcessAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        var path = request.Url?.AbsolutePath.TrimEnd('/') ?? "";
        if (path.Length == 0)
            path = "/";
        var method = request.HttpMethod;
        // Host на каждом запросе, включая статику: только 127.0.0.1/localhost и наш порт.
        RequireHost(request);
        if (!path.StartsWith("/v1", StringComparison.Ordinal))
        {
            await WriteFileAsync(response, path);
            return true;
        }

        // --- Защита всех /v1/* маршрутов ---
        // CSRF: чужая страница не может отправлять запросы от имени браузера.
        if (request.Headers["Origin"] is { Length: > 0 } origin && !_allowedOrigins.Contains(origin))
            throw new ApiException(403, "forbidden", "Недопустимый Origin.");
        // Токен обязателен везде, кроме GET /v1/health (шлюзы стат health-check).
        if (!(method == "GET" && path == "/v1/health") && !ApiAuth.Matches(_apiToken, request.Headers[ApiAuth.Header]))
            throw new ApiException(403, "forbidden", "Нет доступа.");
        // У всех методов с телом — только JSON (ReadJsonAsync органы парсит слепо).
        if (method is "POST" or "PATCH" or "DELETE" && request.HasEntityBody)
        {
            var mediaType = (request.ContentType ?? "").Split(';')[0].Trim();
            if (!string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase))
                throw new ApiException(415, "unsupported_media", "Тело должно быть application/json.");
        }

        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var query = Query(request.Url);
        bool ok;
        if (method == "GET" && path == "/v1/health")
        {
            var missingAssets = MissingWebAssets();
            ok = await WriteJsonAsync(response, 200, new
            {
                ok = true,
                version = AppVersion.Local,
                webAssets = new { ok = missingAssets.Length == 0, missing = missingAssets }
            });
        }
        else if (method == "GET" && path == "/v1/version")
            ok = await WriteJsonAsync(response, 200, new { version = AppVersion.Local });
        else if (method == "GET" && path == "/v1/version/check")
            ok = await WriteJsonAsync(response, 200, await AppVersion.CheckLatestAsync(_cancel.Token));
        else if (method == "GET" && path == "/v1/version/update")
            ok = await WriteJsonAsync(response, 200, SelfUpdate.Status());
        else if (method == "POST" && path == "/v1/version/update")
            ok = await WriteJsonAsync(response, 202, SelfUpdate.Start());
        else if (method == "GET" && path == "/v1/profiles")
            ok = await WriteJsonAsync(response, 200, _store.Profiles.Select(p => ProfileStore.Public(p, DateTimeOffset.UtcNow)));
        else if (method == "POST" && path == "/v1/profiles")
            ok = await CreateProfileAsync(request, response);
        else if (parts is ["v1", "profiles", var id] && Guid.TryParse(id, out var profileId))
            ok = await ProfileAsync(method, request, response, profileId);
        else if (parts is ["v1", "profiles", var id2, "login"] && Guid.TryParse(id2, out var loginId) && method == "POST")
            ok = await LoginAsync(request, response, loginId);
        else if (parts is ["v1", "profiles", var id3, "logout"] && Guid.TryParse(id3, out var logoutId) && method == "POST")
            ok = await LogoutAsync(response, logoutId);
        else if (parts is ["v1", "profiles", var id4, "mv-key"] && Guid.TryParse(id4, out var keyId))
            ok = await MvKeyAsync(method, request, response, keyId);
        else if (parts is ["v1", "profiles", var id5, "hwid"] && Guid.TryParse(id5, out var hwidId) && method == "POST")
            ok = await HwidGenerateAsync(response, hwidId);
        else if (parts is ["v1", "profiles", var id6, "proxy"] && Guid.TryParse(id6, out var proxyId) && method == "DELETE")
            ok = await ProxyDeleteAsync(response, proxyId);
        else if (parts is ["v1", "profiles", var idE, "egress"] && Guid.TryParse(idE, out var egressProfile) && method == "DELETE")
        {
            ok = await WriteJsonAsync(response, 200, ProfileStore.Public(_store.SetEgress(egressProfile, "direct", null, null), DateTimeOffset.UtcNow));
        }
        else if (parts is ["v1", "profiles", var idWg, "vpn"] && Guid.TryParse(idWg, out var wireguardId) && method == "DELETE")
        {
            _store.ClearVpn(wireguardId);
            ok = await WriteJsonAsync(response, 200, ProfileStore.Public(_store.Find(wireguardId)!, DateTimeOffset.UtcNow));
        }
        else if (parts is ["v1", "profiles", var id7, "proxy", "test"] && Guid.TryParse(id7, out var proxyTestId) && method == "POST")
            ok = await ProxyTestAsync(response, proxyTestId);
        else if (parts is ["v1", "profiles", var idEgressTest, "egress", "test"] && Guid.TryParse(idEgressTest, out var draftId) && method == "POST")
            ok = await EgressDraftTestAsync(request, response, draftId);
        else if (method == "GET" && path == "/v1/egress/system")
            ok = await WriteJsonAsync(response, 200, SystemVpn());
        else if (parts is ["v1", "profiles", var idEgress2, "egress"] && Guid.TryParse(idEgress2, out var egressId) && method == "GET")
            ok = await EgressAsync(response, egressId);
        else if (method == "GET" && path == "/v1/plugins")
            ok = await PluginsAsync(response);
        else if (method == "POST" && path == "/v1/plugins/open-folder")
            ok = await OpenPluginsFolderAsync(response);
        else if (method == "GET" && path == "/v1/patcher/dlls")
            ok = await PatcherDllsAsync(response);
        else if (method == "POST" && path == "/v1/patcher/select")
            ok = await PatcherSelectAsync(request, response);
        else if (method == "POST" && path == "/v1/patcher/pin")
            ok = await PatcherPinAsync(request, response);
        else if (method == "GET" && path == "/v1/patcher/master")
            ok = await PatcherMasterGetAsync(response);
        else if (method == "POST" && path == "/v1/patcher/master")
            ok = await PatcherMasterSetAsync(request, response);
        else if (method == "POST" && path == "/v1/patcher/open-folder")
            ok = await PatcherOpenFolderAsync(response);
        else if (method == "POST" && path == "/v1/patcher/add-folder")
            ok = await PatcherAddFolderAsync(request, response);
        else if (method == "GET" && path == "/v1/cheat/control")
            ok = await CheatControlGetAsync(query, response);
        else if (method == "POST" && path == "/v1/cheat/control")
            ok = await CheatControlSetAsync(request, response);
        else if (method == "GET" && path == "/v1/bots")
            ok = await WriteJsonAsync(response, 200, _bots.List());
        else if (method == "POST" && path == "/v1/bots/start")
            ok = await BotsStartAsync(request, response);
        else if (method == "POST" && path == "/v1/bots/stop")
            ok = await BotsStopAsync(request, response);
        else if (method == "GET" && path == "/v1/bots/reports")
            ok = await WriteJsonAsync(response, 200, _bots.Reports());
        else if (method == "GET" && path == "/v1/music")
            ok = await WriteJsonAsync(response, 200, MusicLibrary.List(_logDirectory));
        else if (method == "GET" && path == "/v1/music/file")
            ok = await MusicFileAsync(query, response);
        else if (method == "POST" && path == "/v1/music/open-folder")
            ok = await MusicOpenFolderAsync(response);
        else if (method == "GET" && path == "/v1/local-server/builds")
            ok = await WriteJsonAsync(response, 200, _localServers.ListBuilds());
        else if (method == "GET" && path == "/v1/local-server/status")
            ok = await WriteJsonAsync(response, 200, _localServers.Status());
        else if (method == "POST" && path == "/v1/local-server/open-folder")
            ok = await LocalServerOpenFolderAsync(response);
        else if (method == "POST" && path == "/v1/local-server/launch")
            ok = await LocalServerLaunchAsync(request, response);
        else if (method == "POST" && path == "/v1/local-server/stop")
            ok = await WriteJsonAsync(response, 200, _localServers.Stop());
        else if (parts is ["v1", "profiles", var id8, "token"] && Guid.TryParse(id8, out var tokenId) && method == "DELETE")
            ok = await TokenDeleteAsync(response, tokenId);
        else if (method == "GET" && path == "/v1/geoip")
            ok = await GeoIpAsync(query, response);
        else if (parts is ["v1", "profiles", var id9, "launch-status"] && Guid.TryParse(id9, out var statusId) && method == "GET")
            ok = await WriteJsonAsync(response, 200, _sessions.Progress(statusId));
        else if (method == "GET" && path == "/v1/hubs")
            ok = await WriteJsonAsync(response, 200, _browser.Hubs());
        else if (method == "POST" && path == "/v1/hubs")
            ok = await AddHubAsync(request, response);
        else if (parts is ["v1", "hubs", var hub] && Guid.TryParse(hub, out var hubId) && method == "DELETE")
        {
            _store.DeleteHub(hubId);
            response.StatusCode = 204;
            response.Close();
            ok = true;
        }
        else if (method == "GET" && path == "/v1/servers")
        {
            Guid? filter = query.TryGetValue("hubId", out var hubText) && Guid.TryParse(hubText, out var parsed) ? parsed : null;
            query.TryGetValue("q", out var q);
            ok = await WriteJsonAsync(response, 200, await _browser.ServersAsync(q, filter, _cancel.Token));
        }
        else if (method == "GET" && path == "/v1/servers/info")
        {
            if (!query.TryGetValue("address", out var address) || string.IsNullOrWhiteSpace(address))
                throw new ApiException(400, "bad_request", "Нужен адрес сервера.");
            Guid? profile = query.TryGetValue("profileId", out var profileText) && Guid.TryParse(profileText, out var pid) ? pid : null;
            ok = await WriteJsonAsync(response, 200, await _browser.InspectAsync(address, profile, _cancel.Token));
        }
        else if (method == "POST" && path == "/v1/system/open-data-folder")
            ok = await OpenDataFolderAsync(response);
        else if (method == "GET" && path == "/v1/favorites")
            ok = await WriteJsonAsync(response, 200, new { addresses = _favorites.Load() });
        else if (method == "POST" && path == "/v1/favorites")
            ok = await FavoritesToggleAsync(request, response);
        else if (method == "GET" && path == "/v1/sessions")
            ok = await WriteJsonAsync(response, 200, _sessions.List());
        else if (method == "GET" && path == "/v1/graph")
            ok = await WriteJsonAsync(response, 200, await GraphAsync(_cancel.Token));
        else if (method == "POST" && path == "/v1/sessions")
            ok = await StartSessionAsync(request, response);
        else if (method == "POST" && path == "/v1/sessions/layout")
            ok = await LayoutAsync(request, response);
        else if (parts is ["v1", "sessions", var window] && Guid.TryParse(window, out var windowId) && method == "DELETE")
        {
            _sessions.Stop(windowId);
            response.StatusCode = 204;
            response.Close();
            ok = true;
        }
        else if (parts is ["v1", "sessions", var focusId, "focus"] && Guid.TryParse(focusId, out var focus) && method == "POST")
            ok = await WriteJsonAsync(response, 200, new { focused = _sessions.Focus(focus) });
        else
            throw new ApiException(404, "not_found", "Нет такого запроса.");
        return ok;
    }

    private async Task<bool> CreateProfileAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        var json = await ReadJsonAsync(request);
        var type = RequiredString(json, "type");
        var username = OptionalString(json, "username");
        var authUrl = OptionalString(json, "authUrl");
        var profile = _store.Add(type, username, authUrl);
        return await WriteJsonAsync(response, 200, ProfileStore.Public(profile, DateTimeOffset.UtcNow));
    }

    private async Task<bool> ProfileAsync(string method, HttpListenerRequest request, HttpListenerResponse response, Guid id)
    {
        if (method == "GET")
        {
            var profile = _store.Find(id) ?? throw new ApiException(404, "not_found", "Профиль не найден.");
            // vpnConfig содержит PrivateKey и пароли узлов — кэш WebView2 его запомнит иначе.
            response.Headers["Cache-Control"] = "no-store";
            response.Headers["Pragma"] = "no-cache";
            return await WriteJsonAsync(response, 200, ProfileStore.Detail(profile, DateTimeOffset.UtcNow));
        }

        if (method == "PATCH")
        {
            var json = await ReadJsonAsync(request, ProfilePatchFields);
            var hasUsername = json.ValueKind == JsonValueKind.Object
                && json.TryGetProperty("username", out var usernameValue)
                && usernameValue.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(usernameValue.GetString());
            var hasToken = json.ValueKind == JsonValueKind.Object && json.TryGetProperty("token", out _);
            JsonElement hwidValue = default;
            JsonElement proxyValue = default;
            var hasHwid = json.ValueKind == JsonValueKind.Object
                          && json.TryGetProperty("hwid", out hwidValue)
                          && hwidValue.ValueKind == JsonValueKind.String;
            var hasProxy = json.ValueKind == JsonValueKind.Object && json.TryGetProperty("proxy", out proxyValue);
            JsonElement vpnValue = default;
            var hasVpn = json.ValueKind == JsonValueKind.Object
                               && json.TryGetProperty("vpn", out vpnValue);
            if (hasVpn && vpnValue.ValueKind != JsonValueKind.Object)
                throw new ApiException(400, "bad_request", "Поле vpn должно быть объектом.");
            JsonElement egressValue = default;
            var hasEgress = json.ValueKind == JsonValueKind.Object && json.TryGetProperty("egress", out egressValue);
            if (hasEgress && egressValue.ValueKind != JsonValueKind.Object)
                throw new ApiException(400, "bad_request", "Поле egress должно быть объектом.");
            JsonElement pluginsValue = default;
            var hasPlugins = json.ValueKind == JsonValueKind.Object
                             && json.TryGetProperty("plugins", out pluginsValue)
                             && pluginsValue.ValueKind == JsonValueKind.Array;
            JsonElement patcherValue = default;
            var hasPatcher = json.ValueKind == JsonValueKind.Object && json.TryGetProperty("patcher", out patcherValue);
            if (hasPatcher && patcherValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new ApiException(400, "bad_request", "Поле patcher должно быть true или false.");
            JsonElement allowThirdPartyValue = default;
            var hasAllowThirdParty = json.ValueKind == JsonValueKind.Object
                                     && json.TryGetProperty("allowThirdParty", out allowThirdPartyValue);
            if (hasAllowThirdParty && allowThirdPartyValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new ApiException(400, "bad_request", "Поле allowThirdParty должно быть true или false.");
            JsonElement cheatsValue = default;
            var hasCheats = json.ValueKind == JsonValueKind.Object && json.TryGetProperty("cheats", out cheatsValue);
            if (hasCheats && cheatsValue.ValueKind != JsonValueKind.Array)
                throw new ApiException(400, "bad_request", "Поле cheats должно быть массивом строк.");
            JsonElement groupsValue = default;
            var hasGroups = json.ValueKind == JsonValueKind.Object && json.TryGetProperty("groups", out groupsValue);
            if (hasGroups && groupsValue.ValueKind != JsonValueKind.Array)
                throw new ApiException(400, "bad_request", "Поле groups должно быть списком строк.");
            if (hasProxy && proxyValue.ValueKind != JsonValueKind.Object)
                throw new ApiException(400, "bad_request", "Поле proxy должно быть объектом.");
            if (hasEgress)
            {
                var type = OptionalString(egressValue, "type") ?? EgressTypes.Direct;
                var socks = EgressTypes.Normalize(type) == EgressTypes.Socks5 ? ReadProxySetting(egressValue) : null;
                var updated = _store.SetEgress(id, type, socks, OptionalString(egressValue, "config"));
                return await WriteJsonAsync(response, 200, ProfileStore.Public(updated, DateTimeOffset.UtcNow));
            }

            if (hasPlugins)
            {
                var ids = new List<string>();
                foreach (var item in pluginsValue.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String)
                        throw new ApiException(400, "bad_request", "Поле plugins должно быть массивом строк.");
                    var value = item.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(value))
                        ids.Add(value);
                }
                if (ids.Count > 32)
                    throw new ApiException(400, "bad_request", "Слишком много плагинов.");
                _store.SetPlugins(id, ids.Distinct().ToArray());
                return await WriteJsonAsync(response, 200, ProfileStore.Public(_store.Find(id)!, DateTimeOffset.UtcNow));
            }
            if (!hasUsername && !hasToken && !hasHwid && !hasProxy && !hasVpn
                && !hasPatcher && !hasCheats && !hasGroups && !hasAllowThirdParty)
                throw new ApiException(400, "bad_request",
                    "Нужно поле username, token, hwid, proxy, vpn, plugins, patcher, cheats, allowThirdParty или groups.");

            Profile? profile = null;
            if (hasUsername)
                profile = _store.UpdateUsername(id, RequiredString(json, "username"));
            if (hasToken)
                profile = _store.SetToken(id, OptionalString(json, "token"));
            if (hasHwid)
                profile = _store.SetManualHwid(id, hwidValue.GetString()!);
            if (hasProxy && proxyValue.ValueKind == JsonValueKind.Object)
            {
                var current = _store.Find(id);
                profile = !hasVpn && current != null && EgressTypes.IsTunnel(current.EgressType)
                    ? _store.SetProxyOnly(id, ReadProxySetting(proxyValue))
                    : _store.SetProxy(id, ReadProxySetting(proxyValue));
            }
            if (hasVpn)
            {
                var enabled = OptionalBool(vpnValue, "enabled") ?? true;
                profile = _store.SetVpn(id, OptionalString(vpnValue, "config"), enabled);
            }
            if (hasPatcher)
            {
                _store.SetPatcher(id, patcherValue.GetBoolean());
                profile = _store.Find(id);
            }
            if (hasAllowThirdParty)
            {
                _store.SetAllowThirdParty(id, allowThirdPartyValue.GetBoolean());
                profile = _store.Find(id);
            }
            if (hasCheats)
            {
                var ids = new List<string>();
                foreach (var item in cheatsValue.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String)
                        throw new ApiException(400, "bad_request", "Поле cheats должно быть массивом строк.");
                    var value = item.GetString()?.Trim();
                    if (string.IsNullOrWhiteSpace(value))
                        continue;
                    // env склеивается через ';' и режется по нему же: id с ';' стал бы двумя id.
                    if (value.Contains(';'))
                        throw new ApiException(400, "bad_request", $"Id чита «{value}» не может содержать ';'.");
                    ids.Add(value);
                }
                if (ids.Count > 32)
                    throw new ApiException(400, "bad_request", "Слишком много читов.");

                // Известные id остаются, мёртвые (файл удалён/переименован) тихо отваливаются:
                // сохранение выбора не должно падать из-за устаревшего id.
                var known = KnownCheatIds();
                if (known is not null)
                    ids = ids.Where(known.Contains).ToList();

                _store.SetCheats(id, ids.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
                profile = _store.Find(id);
            }
            if (hasGroups)
            {
                var names = new List<string>();
                foreach (var item in groupsValue.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String)
                        throw new ApiException(400, "bad_request", "Группа — строка.");
                    var value = item.GetString()?.Trim();
                    if (string.IsNullOrWhiteSpace(value)) continue;
                    if (value.Length > 32)
                        throw new ApiException(400, "bad_request", "Слишком длинная группа (макс. 32 символа).");
                    names.Add(value);
                }
                if (names.Count > 8)
                    throw new ApiException(400, "bad_request", "Максимум 8 групп на профиль.");
                _store.SetGroups(id, names.Distinct().ToArray());
                profile = _store.Find(id);
            }
            return await WriteJsonAsync(response, 200, ProfileStore.Public(profile!, DateTimeOffset.UtcNow));
        }

        if (method == "DELETE")
        {
            _sessions.StopProfile(id);
            _store.Delete(id);
            response.StatusCode = 204;
            response.Close();
            return true;
        }

        throw new ApiException(404, "not_found", "Нет такого запроса.");
    }

    private async Task<bool> LoginAsync(HttpListenerRequest request, HttpListenerResponse response, Guid id)
    {
        var profile = _store.Find(id) ?? throw new ApiException(404, "not_found", "Профиль не найден.");
        if (!ProfileTypes.UsesAuthToken(profile.Type))
            throw new ApiException(409, "wrong_type", "Вход по паролю только у профилей wizard и alt_hub.");

        var json = await ReadJsonAsync(request);
        var username = RequiredString(json, "username");
        var password = RequiredString(json, "password");
        var authUrl = OptionalString(json, "authUrl");
        var tfa = OptionalString(json, "tfaCode");
        if (profile.Type == ProfileTypes.AltHub && string.IsNullOrWhiteSpace(authUrl) && string.IsNullOrWhiteSpace(profile.AuthUrl))
            throw new ApiException(400, "bad_request", "Для альт-хаба нужен authUrl.");
        authUrl = string.IsNullOrWhiteSpace(authUrl) ? profile.AuthUrl ?? KnownUrls.WizardsAuth : authUrl;
        if (!KnownUrls.IsSecureAuthUrl(authUrl))
            throw new ApiException(400, "bad_request", "authUrl должен быть https (http — только localhost).");

        var login = await _auth.LoginAsync(KnownUrls.EnsureSlash(authUrl), username, password, tfa, _cancel.Token);
        profile.Username = login.Username;
        profile.UserId = login.UserId;
        profile.Token = login.Token;
        profile.ExpireTime = login.ExpireTime;
        profile.AuthUrl = KnownUrls.EnsureSlash(authUrl);
        _store.SaveProfile(profile);
        return await WriteJsonAsync(response, 200, new { userId = login.UserId, expireTime = login.ExpireTime });
    }

    private async Task<bool> LogoutAsync(HttpListenerResponse response, Guid id)
    {
        var profile = _store.Find(id) ?? throw new ApiException(404, "not_found", "Профиль не найден.");
        if (!ProfileTypes.UsesAuthToken(profile.Type))
            throw new ApiException(409, "wrong_type", "Выход только у профилей с токеном auth.");
        if (!string.IsNullOrWhiteSpace(profile.Token) && !string.IsNullOrWhiteSpace(profile.AuthUrl))
            await _auth.LogoutAsync(profile.AuthUrl, profile.Token, _cancel.Token);
        profile.Token = null;
        profile.ExpireTime = null;
        _store.SaveProfile(profile);
        response.StatusCode = 204;
        response.Close();
        return true;
    }

    private async Task<bool> MvKeyAsync(string method, HttpListenerRequest request, HttpListenerResponse response, Guid id)
    {
        var profile = _store.Find(id) ?? throw new ApiException(404, "not_found", "Профиль не найден.");
        if (profile.Type != ProfileTypes.Multiverse)
            throw new ApiException(409, "wrong_type", "Ключ Multiverse создаётся только на профиле multiverse.");

        if (method == "GET")
        {
            if (!profile.HasMvKey)
                throw new ApiException(404, "not_found", "Ключ ещё не создан.");
            // Presence-only: приватный ключ в UI/кэш WebView2 не отдаём.
            response.Headers["Cache-Control"] = "no-store";
            response.Headers["Pragma"] = "no-cache";
            return await WriteJsonAsync(response, 200, new
            {
                hasKey = true,
                username = profile.Username,
                publicKey = profile.MvPublicKey
            });
        }

        if (method != "POST")
            throw new ApiException(404, "not_found", "Нет такого запроса.");
        if (profile.HasMvKey)
            throw new ApiException(409, "key_exists", "Ключ уже есть. Это личность этого профиля.");

        var json = await ReadJsonAsync(request);
        var username = OptionalString(json, "username");
        if (string.IsNullOrWhiteSpace(username))
            username = profile.Username;
        username = ProfileStore.NormalizeUsername(ProfileTypes.Multiverse, username, allowEmpty: false)
                   ?? throw new ApiException(400, "invalid_username", "Нужен ник для ключа.");
        var (publicPem, privatePem) = MvKeys.Create();
        profile.Username = username;
        profile.MvPublicKey = publicPem;
        profile.MvPrivateKey = privatePem;
        _store.SaveProfile(profile);
        return await WriteJsonAsync(response, 200, new { username, publicKey = publicPem });
    }

    private async Task<bool> HwidGenerateAsync(HttpListenerResponse response, Guid id)
    {
        if (!OperatingSystem.IsWindows())
            throw new ApiException(400, "unsupported", "HWID доступен только на Windows.");
        var hex = Hwid.Generate();
        var profile = _store.SetGeneratedHwid(id, hex);
        return await WriteJsonAsync(response, 200, new { hwid = hex, hwidSource = profile.HwidSource, generatedAt = profile.HwidGeneratedAt });
    }

    private async Task<bool> ProxyDeleteAsync(HttpListenerResponse response, Guid id)
    {
        var updated = _store.SetEgress(id, EgressTypes.Direct, null, null);
        return await WriteJsonAsync(response, 200, ProfileStore.Public(updated, DateTimeOffset.UtcNow));
    }

    private async Task<bool> ProxyTestAsync(HttpListenerResponse response, Guid id)
    {
        var profile = _store.Find(id) ?? throw new ApiException(404, "not_found", "Профиль не найден.");
        var status = await CheckAsync(profile);
        var stored = _store.SetProxyCheck(id, status);
        return await WriteJsonAsync(response, 200, new
        {
            stored,
            status.Alive,
            status.EgressIp,
            status.Country,
            status.CountryCode,
            status.Flag,
            status.LatencyMs,
            status.Error,
            status.CheckedAt,
            status.Signature
        });
    }

    // Общая обёртка над пробой: одинаковый маппинг ошибок для карточки, IP-эндпоинта и черновика.
    private async Task<ProxyStatus> CheckAsync(Profile profile)
    {
        try
        {
            return await EgressProbe.CheckAsync(profile, _logDirectory, _cancel.Token);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ApiException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ApiException(502, "proxy_unreachable", $"Проверка выхода не удалась: {Short(ex.Message)}");
        }
    }

    // POST /v1/profiles/{id}/egress/test — проверить черновик, ничего не сохраняя.
    private async Task<bool> EgressDraftTestAsync(HttpListenerRequest request, HttpListenerResponse response, Guid id)
    {
        _ = _store.Find(id) ?? throw new ApiException(404, "not_found", "Профиль не найден.");
        var draft = EgressDraft.Apply(await ReadJsonAsync(request));

        ProxyStatus status;
        try
        {
            status = await EgressProbe.CheckDraftAsync(draft, _logDirectory, _cancel.Token);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ApiException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ApiException(502, "proxy_unreachable", $"Проверка выхода не удалась: {Short(ex.Message)}");
        }

        return await WriteJsonAsync(response, 200, new
        {
            stored = false,
            status.Alive,
            status.EgressIp,
            status.Country,
            status.CountryCode,
            status.Flag,
            status.LatencyMs,
            status.Error,
            status.CheckedAt,
            status.Signature
        });
    }

    // GET /v1/profiles/{id}/egress — с какого IP выходит именно это окно.
    // Если у профиля есть включённый прокси — проверяем через него, иначе напрямую.
    private static object SystemVpn()
    {
        string[] marks = ["wireguard", "wintun", "openvpn", "tap-", "tailscale", "amnezia", "hiddify"];
        var found = NetworkInterface.GetAllNetworkInterfaces()
            .Where(nic => nic.OperationalStatus == OperationalStatus.Up)
            .Where(nic =>
            {
                var text = (nic.Name + " " + nic.Description).ToLowerInvariant();
                return marks.Any(mark => text.Contains(mark));
            })
            .Select(nic => nic.Name)
            .Take(5)
            .ToList();

        return new
        {
            active = found.Count > 0,
            interfaces = found,
            note = found.Count > 0
                ? "Системный VPN активен и меняет IP всем окнам сразу."
                : "Системный VPN не обнаружен."
        };
    }

    private async Task<bool> EgressAsync(HttpListenerResponse response, Guid id)
    {
        var profile = _store.Find(id) ?? throw new ApiException(404, "not_found", "Профиль не найден.");
        var proxy = profile.Proxy is { Enabled: true } ? profile.Proxy : null;

        var status = await CheckAsync(profile);
        var stored = _store.SetProxyCheck(id, status);
        var viaVpn = profile.VpnEnabled;

        return await WriteJsonAsync(response, 200, new
        {
            profileId = profile.Id,
            proxy = proxy is not null,
            vpn = viaVpn,
            proxyType = proxy?.Type,
            stored,
            status.Alive,
            status.EgressIp,
            status.Country,
            status.CountryCode,
            status.Flag,
            status.LatencyMs,
            status.Error,
            status.CheckedAt
        });
    }

    // GET /v1/plugins — список плагинов из %LOCALAPPDATA%\WizardLauncher\plugins.
    private async Task<bool> PluginsAsync(HttpListenerResponse response)
    {
        return await WriteJsonAsync(response, 200, PluginLoader.Discover(PluginsRoot()));
    }

    // POST /v1/plugins/open-folder — открыть папку плагинов в проводнике.
    private async Task<bool> OpenDataFolderAsync(HttpListenerResponse response)
    {
        try
        {
            Directory.CreateDirectory(_logDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + _logDirectory + "\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            throw new ApiException(500, "open_failed", $"Не удалось открыть папку данных: {Short(ex.Message)}");
        }
        return await WriteJsonAsync(response, 200, new { ok = true, path = _logDirectory });
    }

    private async Task<bool> OpenPluginsFolderAsync(HttpListenerResponse response)
    {
        var root = PluginsRoot();
        Directory.CreateDirectory(root);
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + root + "\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            throw new ApiException(500, "open_failed", $"Не удалось открыть папку: {Short(ex.Message)}");
        }
        return await WriteJsonAsync(response, 200, new { ok = true, path = root });
    }

    private string PluginsRoot() =>
        Path.Combine(_logDirectory, "plugins");

    // GET /v1/patcher/dlls — каталог читов, состояние целостности и мастер-флаг.
    private async Task<bool> PatcherDllsAsync(HttpListenerResponse response)
    {
        var catalog = _cheats;
        try
        {
            var settings = catalog.Load();
            var entries = catalog.Scan(settings.Pins);
            var pruned = catalog.Prune(settings, entries);
            return await WriteJsonAsync(response, 200, new
            {
                entries,
                selected = pruned.Selected,
                enabled = pruned.Enabled,
                master = pruned.Master,
                running = _sessions.Snapshot().Count > 0
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Папка читов подменена файлом или недоступна: экран должен сказать почему, а не получить 500.
            return await WriteJsonAsync(response, 200, new
            {
                entries = Array.Empty<CheatEntry>(),
                selected = (string?)null,
                enabled = Array.Empty<string>(),
                master = true,
                running = _sessions.Snapshot().Count > 0,
                broken = Short(ex.Message)
            });
        }
    }

    // POST /v1/patcher/pin — перепиновать файл: его текущий хеш становится эталоном.
    private async Task<bool> PatcherPinAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        var id = await ReadIdAsync(request);
        var catalog = _cheats;
        // Поиск, скан и запись — в одной критической секции: параллельный мастер-флаг
        // не должен затирать пин, а пин — мастер-флаг.
        CheatEntry? entry = null;
        CheatSettings pinned;
        bool saved;
        try
        {
            pinned = catalog.Update(settings =>
            {
                entry = catalog.Find(id);
                return entry is null ? settings : catalog.Pin(settings, entry.Id);
            }, out saved);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Папка читов недоступна: это не наша ошибка ввода, но и не 500 без объяснения.
            throw new ApiException(503, "cheats_unreadable", "Папка читов недоступна: " + Short(ex.Message));
        }

        var found = entry;
        if (found is null)
            throw new ApiException(404, "not_found", "Такого файла нет в папке читов.");
        // Файл мог исчезнуть между поиском и перепиновкой — тогда Pin не записал эталон.
        if (pinned.Pins is null || !pinned.Pins.TryGetValue(found.Id, out var sha))
            throw new ApiException(404, "not_found", "Файл исчез из папки читов.");

        return await WriteJsonAsync(response, 200, new
        {
            id = found.Id,
            state = "ok",
            sha256 = sha,
            saved
        });
    }

    // GET /v1/patcher/master — мастер-флаг: выключенный глушит все читы разом.
    // Читает его только тест Master_round_trip: UI берёт master из /patcher/dlls.
    private async Task<bool> PatcherMasterGetAsync(HttpListenerResponse response)
    {
        try
        {
            return await WriteJsonAsync(response, 200, new { master = _cheats.Load().Master });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return await WriteJsonAsync(response, 200, new { master = true, broken = Short(ex.Message) });
        }
    }

    // POST /v1/patcher/master — включить или выключить мастер-флаг.
    private async Task<bool> PatcherMasterSetAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        var json = await ReadJsonAsync(request);
        if (json.ValueKind != JsonValueKind.Object
            || !json.TryGetProperty("enabled", out var enabled)
            || enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new ApiException(400, "bad_request", "Нужно поле enabled: true или false.");

        var catalog = _cheats;
        var master = enabled.GetBoolean();
        catalog.Update(settings => settings with { Master = master }, out var saved);
        return await WriteJsonAsync(response, 200, new { master, saved });
    }

    // POST /v1/patcher/select — какой файл показан в поле патчера.
    // Запуск берёт читы из профиля; UI при смене файла сам переключает profile.cheats.
    private async Task<bool> PatcherSelectAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        var id = await ReadIdAsync(request);
        var catalog = _cheats;
        var entries = catalog.Scan();

        // Неизвестный id — просто снимаем выбор, а не падаем.
        var selected = id is not null && entries.Any(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase))
            ? id
            : null;
        // Prune применяется к свежему состоянию внутри Update, чтобы не потерять чужую запись.
        var next = catalog.Update(settings => catalog.Prune(settings, entries) with { Selected = selected }, out var saved);
        return await WriteJsonAsync(response, 200, new
        {
            selected = next.Selected,
            enabled = next.Enabled,
            decidesLaunch = false,
            saved,
            note = "Выбор файла в UI переключает инжект профиля; patcher.json сам на запуск не влияет."
        });
    }

    // POST /v1/patcher/add-folder — превратить выбранную папку в пакет, записав cheat.json.
    // Внутрь папки читов только: не трогаем произвольные каталоги на диске.
    private async Task<bool> PatcherAddFolderAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        var json = await ReadJsonAsync(request);
        var path = json.ValueKind == JsonValueKind.Object
                   && json.TryGetProperty("path", out var value)
                   && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(path))
            throw new ApiException(400, "bad_request", "Нужно поле path — путь к папке.");

        var root = Path.GetFullPath(_cheats.Folder);
        var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        var folder = Path.IsPathRooted(path) ? Path.GetFullPath(path) : Path.GetFullPath(Path.Combine(root, path));
        if (!folder.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new ApiException(400, "bad_request", "Папка должна быть внутри папки читов.");

        try
        {
            var target = new DirectoryInfo(folder).ResolveLinkTarget(returnFinalTarget: true);
            if (target is not null
                && !Path.GetFullPath(target.FullName).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new ApiException(400, "bad_request", "Папка-ссылка уводит за пределы папки читов.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ApiException(400, "bad_request", "Папка не читается: " + Short(ex.Message));
        }

        if (!Directory.Exists(folder))
            throw new ApiException(404, "not_found", "Папка не найдена.");

        List<string> dlls;
        try
        {
            dlls = Directory.EnumerateFiles(folder, "*.dll", SearchOption.TopDirectoryOnly).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ApiException(503, "cheats_unreadable", "Папка не читается: " + Short(ex.Message));
        }
        if (dlls.Count == 0)
            throw new ApiException(400, "bad_request", "В папке нет DLL — нечего добавлять.");

        var gameclient = dlls.FirstOrDefault(ContentModuleSideload.IsGameClientModule);
        var entry = gameclient ?? dlls.OrderByDescending(p => new FileInfo(p).Length).First();
        var name = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar));
        var id = PackageId(name);
        var manifest = new
        {
            id,
            name,
            entry = Path.GetFileName(entry),
            kind = gameclient is null ? "managed" : "gameclient",
            trusted = false
        };
        try
        {
            File.WriteAllText(Path.Combine(folder, "cheat.json"), JsonSerializer.Serialize(manifest, JsonOpts.Api));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ApiException(503, "cheats_unreadable", "Не удалось записать cheat.json: " + Short(ex.Message));
        }

        return await WriteJsonAsync(response, 200, new
        {
            id,
            entry = Path.GetFileName(entry),
            kind = manifest.kind
        });
    }

    private static string PackageId(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name.ToLowerInvariant())
            sb.Append(char.IsLetterOrDigit(ch) ? ch : '-');
        var id = sb.ToString().Trim('-');
        return id.Length == 0 ? "cheat" : id;
    }

    // POST /v1/patcher/open-folder — открыть папку читов в проводнике.
    private async Task<bool> PatcherOpenFolderAsync(HttpListenerResponse response)
    {
        var root = _cheats.Folder;
        Directory.CreateDirectory(root);
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + root + "\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            throw new ApiException(500, "open_failed", $"Не удалось открыть папку: {Short(ex.Message)}");
        }
        return await WriteJsonAsync(response, 200, new { ok = true, path = root });
    }

    private async Task<bool> MusicFileAsync(Dictionary<string, string> query, HttpListenerResponse response)
    {
        if (!query.TryGetValue("id", out var id) || string.IsNullOrWhiteSpace(id))
            throw new ApiException(400, "bad_request", "Нужен id трека.");
        var path = MusicLibrary.ResolvePath(_logDirectory, id)
            ?? throw new ApiException(404, "not_found", "Трек не найден.");
        var bytes = await File.ReadAllBytesAsync(path);
        response.StatusCode = 200;
        response.ContentType = MusicLibrary.ContentType(path);
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes);
        response.Close();
        return true;
    }

    private async Task<bool> MusicOpenFolderAsync(HttpListenerResponse response)
    {
        var root = MusicLibrary.Root(_logDirectory);
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + root + "\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            throw new ApiException(500, "open_failed", $"Не удалось открыть папку музыки: {Short(ex.Message)}");
        }
        return await WriteJsonAsync(response, 200, new { ok = true, path = root });
    }

    private async Task<bool> LocalServerOpenFolderAsync(HttpListenerResponse response)
    {
        Directory.CreateDirectory(_localServers.Root);
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + _localServers.Root + "\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            throw new ApiException(500, "open_failed", $"Не удалось открыть папку серверов: {Short(ex.Message)}");
        }
        return await WriteJsonAsync(response, 200, new { ok = true, path = _localServers.Root });
    }

    private async Task<bool> LocalServerLaunchAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        var id = await ReadIdAsync(request)
            ?? throw new ApiException(400, "bad_request", "Нужен id сборки.");
        return await WriteJsonAsync(response, 200, _localServers.Launch(id));
    }

    private async Task<bool> CheatControlGetAsync(Dictionary<string, string> query, HttpListenerResponse response)
    {
        if (!query.TryGetValue("profileId", out var pidRaw) || !Guid.TryParse(pidRaw, out var profileId))
            throw new ApiException(400, "bad_request", "Нужен profileId.");
        if (!query.TryGetValue("processId", out var procRaw) || !int.TryParse(procRaw, out var processId))
            throw new ApiException(400, "bad_request", "Нужен processId.");
        var snap = await CheatPipe.QueryAsync(profileId, processId, _cancel.Token);
        if (snap is null)
            throw new ApiException(404, "pipe_unavailable", "Чит не слушает pipe (окно без Melee?).");
        return await WriteJsonAsync(response, 200, snap);
    }

    private async Task<bool> CheatControlSetAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        var json = await ReadJsonAsync(request);
        if (json.ValueKind != JsonValueKind.Object)
            throw new ApiException(400, "bad_request", "Нужен JSON.");
        if (!json.TryGetProperty("profileId", out var pidEl) || !Guid.TryParse(pidEl.GetString(), out var profileId))
            throw new ApiException(400, "bad_request", "Нужен profileId.");
        if (!json.TryGetProperty("processId", out var procEl) || !procEl.TryGetInt32(out var processId))
            throw new ApiException(400, "bad_request", "Нужен processId.");

        bool? OptBool(string name) =>
            json.TryGetProperty(name, out var el) && (el.ValueKind is JsonValueKind.True or JsonValueKind.False)
                ? el.GetBoolean()
                : null;
        int? OptInt(string name) =>
            json.TryGetProperty(name, out var el) && el.TryGetInt32(out var n) ? n : null;

        var op = json.TryGetProperty("op", out var opEl) && opEl.ValueKind == JsonValueKind.String
            ? opEl.GetString()
            : "set";
        var text = json.TryGetProperty("text", out var textEl) && textEl.ValueKind == JsonValueKind.String
            ? textEl.GetString()
            : null;
        var cmd = new CheatPipe.Command(
            Op: string.IsNullOrWhiteSpace(op) ? "set" : op!,
            MeleeArmed: OptBool("meleeArmed"),
            EspEnabled: OptBool("espEnabled"),
            EspDetails: OptBool("espDetails"),
            EyeLayer: OptInt("eyeLayer"),
            FaceTarget: OptBool("faceTarget"),
            Text: text,
            AimAssist: OptBool("aimAssist"),
            SilentAim: OptBool("silentAim"),
            AutoSlipWalk: OptBool("autoSlipWalk"));
        var snap = await CheatPipe.ApplyAsync(profileId, processId, cmd, _cancel.Token);
        if (snap is null)
            throw new ApiException(404, "pipe_unavailable", "Чит не слушает pipe (окно без Melee?).");
        return await WriteJsonAsync(response, 200, snap);
    }

    private async Task<bool> BotsStartAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        var json = await ReadJsonAsync(request);
        if (json.ValueKind != JsonValueKind.Object)
            throw new ApiException(400, "bad_request", "Нужен JSON.");
        if (!json.TryGetProperty("profileId", out var pidEl) || !Guid.TryParse(pidEl.GetString(), out var profileId))
            throw new ApiException(400, "bad_request", "Нужен profileId.");
        var address = json.TryGetProperty("address", out var addr) ? addr.GetString() : null;
        var scenario = json.TryGetProperty("scenario", out var sc) ? sc.GetString() : null;
        var result = await _bots.StartAsync(profileId, address ?? "", scenario, _cancel.Token);
        return await WriteJsonAsync(response, 200, result);
    }

    private async Task<bool> BotsStopAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        var json = await ReadJsonAsync(request);
        if (!json.TryGetProperty("profileId", out var pidEl) || !Guid.TryParse(pidEl.GetString(), out var profileId))
            throw new ApiException(400, "bad_request", "Нужен profileId.");
        return await WriteJsonAsync(response, 200, _bots.Stop(profileId));
    }

    private static async Task<string?> ReadIdAsync(HttpListenerRequest request)
    {
        var json = await ReadJsonAsync(request);
        return json.ValueKind == JsonValueKind.Object
               && json.TryGetProperty("id", out var value)
               && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    // Известные id читов; null — папка не читается, и тогда PATCH не судит о существовании.
    private HashSet<string>? KnownCheatIds()
    {
        try
        {
            return _cheats.Scan().Select(e => e.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private async Task<bool> TokenDeleteAsync(HttpListenerResponse response, Guid id)
    {
        _store.ClearAuth(id);
        response.StatusCode = 204;
        response.Close();
        return true;
    }

    // Узел графа — словарь, чтобы у каждого типа был свой набор полей, как в spec-graph.md.
    private static Dictionary<string, object?> GraphNode(string id, string type, string label) => new(StringComparer.Ordinal)
    {
        ["id"] = id,
        ["type"] = type,
        ["label"] = label
    };

    private static Dictionary<string, object?> GraphLink(string source, string target, string kind) => new(StringComparer.Ordinal)
    {
        ["source"] = source,
        ["target"] = target,
        ["kind"] = kind
    };

    private async Task<object> GraphAsync(CancellationToken cancellationToken)
    {
        var hubs = _store.Hubs;
        var profiles = _store.Profiles;
        var sessions = _sessions.Snapshot();

        var cached = _browser.CachedServers();
        if (cached.Count == 0)
        {
            // Кэш пуст (страницу открыли раньше первого /v1/servers) — один короткий обход хабов.
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(4));
                cached = await _browser.ServersAsync(null, null, timeout.Token);
            }
            catch (Exception ex) when (ex is ApiException or HttpRequestException or OperationCanceledException or JsonException)
            {
                cached = [];
            }
        }

        var nodes = new List<object>();
        var links = new List<object>();
        var present = new HashSet<string>(StringComparer.Ordinal);

        // Хабы: все, включая выключенные.
        var hubIdByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hub in hubs)
        {
            var id = $"hub:{hub.Id}";
            hubIdByName[hub.Name] = id;
            present.Add(id);
            var node = GraphNode(id, "hub", hub.Name);
            node["active"] = hub.Enabled;
            nodes.Add(node);
        }

        // Профили: все, кроме гостевых без активной сессии.
        var sessionProfileIds = sessions.Select(s => s.ProfileId).ToHashSet();
        var profileById = new Dictionary<Guid, Profile>();
        foreach (var profile in profiles)
        {
            if (profile.Type == ProfileTypes.Guest && !sessionProfileIds.Contains(profile.Id))
                continue;
            profileById[profile.Id] = profile;
            var id = $"profile:{profile.Id}";
            present.Add(id);
            var label = string.IsNullOrWhiteSpace(profile.Username) ? profile.Type : profile.Username;
            var node = GraphNode(id, "profile", label);
            node["kind"] = profile.Type;
            nodes.Add(node);
        }

        var labelByServer = new Dictionary<string, string>(StringComparer.Ordinal);

        void AddServer(string address, string name, int players, IReadOnlyList<string> hubNames)
        {
            address = address.Trim();
            var id = $"server:{address}";
            if (!present.Add(id))
                return;
            var label = string.IsNullOrWhiteSpace(name) ? address : name;
            var node = GraphNode(id, "server", label);
            node["players"] = players;
            nodes.Add(node);
            labelByServer[id] = label;
            string? firstHub = null;
            foreach (var hubName in hubNames)
            {
                if (!hubIdByName.TryGetValue(hubName, out var hubId) || !present.Contains(hubId))
                    continue;
                firstHub ??= hubId;
                links.Add(GraphLink(hubId, id, "hub"));
            }
            node["hub"] = firstHub;
        }

        // Серверы активных сессий добавляем всегда — иначе узлы сессий повиснут без цели.
        var liveAddresses = sessions.Select(s => ServerListMerge.Key(s.ServerAddress)).ToHashSet(StringComparer.Ordinal);
        var cachedByKey = new Dictionary<string, ServerEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in cached)
            cachedByKey[ServerListMerge.Key(entry.Address)] = entry;
        var liveCount = sessions.Select(s => ServerListMerge.Key(s.ServerAddress)).ToHashSet(StringComparer.Ordinal).Count;
        foreach (var session in sessions)
        {
            var key = ServerListMerge.Key(session.ServerAddress);
            if (cachedByKey.TryGetValue(key, out var entry))
                AddServer(entry.Address, entry.Name, entry.Players, entry.Hubs);
            else
                AddServer(session.ServerAddress, "", 0, Array.Empty<string>());
        }

        // Остальные серверы: только с игроками, по их количеству, с обрезкой по лимиту в 300 узлов.
        var others = cached
            .Where(e => e.Players > 0 && !liveAddresses.Contains(ServerListMerge.Key(e.Address)))
            .OrderByDescending(e => e.Players)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var budget = 300 - (hubs.Count + profileById.Count + sessions.Count + liveCount);
        var take = Math.Clamp(budget, 0, Math.Min(200, others.Count));
        var truncated = take < others.Count;
        foreach (var entry in others.Take(take))
            AddServer(entry.Address, entry.Name, entry.Players, entry.Hubs);

        // Сессии: активные окна.
        foreach (var session in sessions)
        {
            var serverId = $"server:{session.ServerAddress.Trim()}";
            var profileId = $"profile:{session.ProfileId}";
            var sessionId = $"session:{session.WindowId}";
            present.Add(sessionId);
            var profileName = profileById.TryGetValue(session.ProfileId, out var profile)
                              && !string.IsNullOrWhiteSpace(profile.Username) ? profile.Username : "окно";
            var node = GraphNode(sessionId, "session", $"{profileName} @ {labelByServer.GetValueOrDefault(serverId, session.ServerAddress.Trim())}");
            node["profile"] = profileId;
            node["server"] = serverId;
            nodes.Add(node);
            if (present.Contains(profileId))
                links.Add(GraphLink(profileId, sessionId, "running"));
            if (present.Contains(serverId))
                links.Add(GraphLink(serverId, profileId, "played"));
        }

        return new { nodes, links, truncated, generatedAt = DateTimeOffset.UtcNow };
    }

    private async Task<bool> GeoIpAsync(Dictionary<string, string> query, HttpListenerResponse response)
    {
        if (!query.TryGetValue("ip", out var ip) || string.IsNullOrWhiteSpace(ip))
            throw new ApiException(400, "bad_request", "Нужен IP-адрес.");
        var (result, cached) = await _geoip.LookupAsync(ip, _cancel.Token);
        return await WriteJsonAsync(response, 200, new
        {
            ip = result.Ip,
            countryCode = result.CountryCode,
            country = result.Country,
            flag = result.Flag,
            cached
        });
    }

    private static ProxySettings ReadProxySetting(JsonElement value)
    {
        var settings = new ProxySettings
        {
            Type = OptionalString(value, "type") ?? "http",
            Host = OptionalString(value, "host") ?? "",
            Username = OptionalString(value, "username"),
            Password = OptionalString(value, "password"),
            Enabled = OptionalBool(value, "enabled") ?? true
        };
        if (!value.TryGetProperty("port", out var portValue))
            throw new ApiException(400, "bad_request", "Нужно поле port.");
        if (portValue.ValueKind != JsonValueKind.Number || !portValue.TryGetInt32(out var port))
            throw new ApiException(400, "bad_request", "Поле port должно быть числом.");
        settings.Port = port;
        return settings;
    }

    private static bool? OptionalBool(JsonElement json, string name)
    {
        if (!json.TryGetProperty(name, out var value))
            return null;
        return value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;
    }

    private async Task<bool> AddHubAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        var json = await ReadJsonAsync(request);
        var url = RequiredString(json, "url");
        var hub = await _browser.AddHubAsync(url, _cancel.Token);
        return await WriteJsonAsync(response, 200, new { id = hub.Id, url = hub.Url, name = hub.Name });
    }

    private async Task<bool> StartSessionAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        var json = await ReadJsonAsync(request);
        var profileText = RequiredString(json, "profileId");
        var address = RequiredString(json, "address");
        if (!Guid.TryParse(profileText, out var profileId))
            throw new ApiException(400, "bad_request", "profileId должен быть uuid.");

        var minimize = json.ValueKind == JsonValueKind.Object
                       && json.TryGetProperty("minimizeAfterConnect", out var min)
                       && min.ValueKind == JsonValueKind.True;
        var session = await _sessions.StartAsync(profileId, address, _cancel.Token, minimize);
        return await WriteJsonAsync(response, 200, new { windowId = session.WindowId, processId = session.ProcessId });
    }

    private async Task<bool> LayoutAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        var json = await ReadJsonAsync(request);
        var mode = RequiredString(json, "mode");
        Guid? windowId = null;
        var text = OptionalString(json, "windowId");
        if (!string.IsNullOrWhiteSpace(text))
        {
            if (!Guid.TryParse(text, out var parsed))
                throw new ApiException(400, "bad_request", "windowId должен быть uuid.");
            windowId = parsed;
        }

        _sessions.Layout(mode, windowId);
        return await WriteJsonAsync(response, 200, new { applied = true });
    }

    private async Task<bool> FavoritesToggleAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        var json = await ReadJsonAsync(request, ["address"]);
        var address = RequiredString(json, "address");
        if (address.Length > 400)
            throw new ApiException(400, "bad_request", "Слишком длинный адрес сервера.");
        return await WriteJsonAsync(response, 200, new { addresses = _favorites.Toggle(address) });
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpListenerRequest request, string[]? allowedFields = null)
    {
        if (!request.HasEntityBody)
            throw new ApiException(400, "bad_request", "Нужно тело JSON.");
        // Лимит по ContentLength64 до чтения. Нет длины (chunked) — тоже отказ, тело не читаем.
        var length = request.ContentLength64;
        if (length < 0 || length > 1_000_000)
            throw new ApiException(413, "too_large", "Слишком большой запрос.");
        var buffer = new byte[(int)length];
        var count = 0;
        while (count < buffer.Length)
        {
            var read = await request.InputStream.ReadAsync(buffer.AsMemory(count));
            if (read == 0)
                break;
            count += read;
        }

        using var reader = new StreamReader(new MemoryStream(buffer, 0, count), request.ContentEncoding);
        var text = await reader.ReadToEndAsync();
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            throw new ApiException(400, "bad_request", "Тело не JSON.");
        }

        using (doc)
        {
            RejectBanned(doc.RootElement, allowedFields);
            return doc.RootElement.Clone();
        }
    }

    private static void RejectBanned(JsonElement element, string[]? allowedFields)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                var name = property.Name.Replace("_", "", StringComparison.Ordinal).ToLowerInvariant();
                if (name is "hwid" or "guesttoken" or "proxy" or "socks" or "socks5" or "externalip"
                    && allowedFields?.Contains(name) != true)
                    throw new ApiException(400, "rejected_field", $"Поле {property.Name} не используется.");
                RejectBanned(property.Value, allowedFields);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                RejectBanned(item, allowedFields);
        }
    }

    private static string RequiredString(JsonElement json, string name)
    {
        var value = OptionalString(json, name);
        if (string.IsNullOrWhiteSpace(value))
            throw new ApiException(400, "bad_request", $"Нужно поле {name}.");
        return value;
    }

    private static string? OptionalString(JsonElement json, string name)
    {
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty(name, out var value))
            return null;
        return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
    }

    private void RequireHost(HttpListenerRequest request)
    {
        // Fallback на UserHostName убран: без явного Host-заголовка запрос не наш клиент.
        var raw = request.Headers["Host"]?.Trim();
        if (string.IsNullOrEmpty(raw) || raw.Contains(','))
            throw new ApiException(403, "forbidden", "Недопустимый Host.");
        if (!LoopbackHost(raw, request.Url?.Port))
            throw new ApiException(403, "forbidden", "Недопустимый Host.");
    }

    private bool LoopbackHost(string? host, int? urlPort)
    {
        if (string.IsNullOrEmpty(host))
            return false;
        var name = host;
        var port = urlPort;
        if (host.StartsWith('['))
        {
            // IPv6-литерал в скобках: [::1]:port.
            var close = host.IndexOf(']');
            if (close < 0)
                throw new ApiException(403, "forbidden", "Недопустимый Host.");
            if (host.IndexOf('[') is not 0)
                throw new ApiException(403, "forbidden", "Недопустимый Host.");
            name = host[1..close];
            var after = close + 1;
            if (after >= host.Length)
                throw new ApiException(403, "forbidden", "Недопустимый Host.");
            if (host[after] != ':' || !int.TryParse(host[(after + 1)..], out var v6Port))
                throw new ApiException(403, "forbidden", "Недопустимый Host.");
            port = v6Port;
        }
        else
        {
            var colon = host.IndexOf(':');
            if (colon >= 0)
            {
                if (!int.TryParse(host[(colon + 1)..], out var parsed))
                    throw new ApiException(403, "forbidden", "Недопустимый Host.");
                name = host[..colon];
                port = parsed;
            }
        }

        var loopback = name.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
            || name.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || name.Equals("::1", StringComparison.OrdinalIgnoreCase);
        return loopback && port == _port;
    }

    private static Dictionary<string, string> Query(Uri? url)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var text = url?.Query;
        if (string.IsNullOrEmpty(text))
            return map;
        if (text.StartsWith('?'))
            text = text[1..];
        foreach (var part in text.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0)
                continue;
            map[Uri.UnescapeDataString(part[..eq])] = Uri.UnescapeDataString(part[(eq + 1)..]);
        }

        return map;
    }

    // Каких обязательных файлов UI нет на диске. Без корня считаем, что нет ни одного.
    private string[] MissingWebAssets() =>
        string.IsNullOrWhiteSpace(_webRoot)
            ? RequiredWebAssets
            : RequiredWebAssets.Where(name => !File.Exists(Path.Combine(_webRoot, name))).ToArray();

    private async Task<bool> WriteFileAsync(HttpListenerResponse response, string path)    {
        if (string.IsNullOrWhiteSpace(_webRoot))
            throw new ApiException(404, "not_found", "Нет страницы.");
        var name = path == "/" ? "index.html" : path.TrimStart('/');
        if (name is not ("index.html" or "app.js" or "app.css" or "chrome.css" or "field.js" or "patch-status.js" or "music-player.js" or "cosmos.mp4" or "favicon.ico" or "networks.json"
            or "geist-sans-latin.woff2" or "geist-sans-cyrillic.woff2" or "geist-mono-latin.woff2" or "geist-mono-cyrillic.woff2"))
            throw new ApiException(404, "not_found", "Нет страницы.");
        var full = Path.Combine(_webRoot, name);
        if (!File.Exists(full))
            throw new ApiException(404, "not_found", "Нет страницы.");
        var bytes = await File.ReadAllBytesAsync(full);
        response.StatusCode = 200;
        response.ContentType = name switch
        {
            "app.js" or "field.js" or "patch-status.js" or "music-player.js" => "text/javascript; charset=utf-8",
            "app.css" or "chrome.css" => "text/css; charset=utf-8",
            "cosmos.mp4" => "video/mp4",
            "favicon.ico" => "image/x-icon",
            "networks.json" => "application/json; charset=utf-8",
            "geist-sans-latin.woff2" or "geist-sans-cyrillic.woff2" or "geist-mono-latin.woff2" or "geist-mono-cyrillic.woff2" => "font/woff2",
            _ => "text/html; charset=utf-8"
        };
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes);
        response.Close();
        return true;
    }

    private static async Task<bool> WriteJsonAsync(HttpListenerResponse response, int status, object body)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(body, JsonOpts.Api);
        response.StatusCode = status;
        response.ContentType = "application/json; charset=utf-8";
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes);
        response.Close();
        return true;
    }

    // Пишет ошибку безопасно: если запись уже сорвалась (тело закрыто, клиент отвалился) — вернёт false.
    private static async Task<bool> TryWriteError(HttpListenerResponse response, int status, string code, string message)
    {
        try
        {
            return await WriteJsonAsync(response, status, new { error = code, message });
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(_logDirectory);
            File.AppendAllText(Path.Combine(_logDirectory, "launcher.log"), message + Environment.NewLine);
        }
        catch (Exception)
        {
            // Лог не должен ронять обработку запроса.
        }
    }

    // В лог не должны попадать полные сообщения с URL/секретами — обрезаем.
    private static string Short(string text) =>
        text.Length <= 300 ? text : text[..300] + "…";
}
