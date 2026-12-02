// layer: backend | responsibility: encrypted atomic profile store, DPAPI key, migrations with .bak, duplicate hwid guard
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Wizard.Launcher;

public sealed class ProfileStoreException : Exception
{
    public ProfileStoreException(string message) : base(message)
    {
    }

    public ProfileStoreException(string message, Exception inner) : base(message, inner)
    {
    }
}

public sealed class ProfileStore
{
    public const string CorruptFileMessage =
        "Р¤Р°Р№Р» РїСЂРѕС„РёР»РµР№ РїРѕРІСЂРµР¶РґС‘РЅ. Р›Р°СѓРЅС‡РµСЂ РµРіРѕ РЅРµ РїРµСЂРµР·Р°РїРёСЃР°Р». Р•СЃР»Рё СЂСЏРґРѕРј РµСЃС‚СЊ profiles.enc.bak вЂ” СЌС‚Рѕ РїСЂРµРґС‹РґСѓС‰Р°СЏ РєРѕРїРёСЏ.";

    private readonly string _keyPath;
    private readonly string _dataPath;
    private readonly byte[] _key;
    private readonly object _gate = new();
    private readonly CheatCatalog _cheatCatalog;
    private StoreModel _model;

    public ProfileStore(string directory)
    {
        Directory.CreateDirectory(directory);
        _keyPath = Path.Combine(directory, "key.bin");
        _dataPath = Path.Combine(directory, "profiles.enc");
        _cheatCatalog = new CheatCatalog(CheatPaths.FolderFor(directory), Path.Combine(directory, "patcher.json"));
        _key = LoadOrCreateKey();
        if (!File.Exists(_dataPath))
        {
            _model = NewModel();
            Save();
            return;
        }

        _model = Read();
        var original = CloneModel(_model);
        // РЎР±СЂРѕСЃ WindowId, РґРѕР·Р°РїРёСЃСЊ С…Р°Р±РѕРІ Рё РїРѕС‡РёРЅРєР° HWID вЂ” РјРёРіСЂР°С†РёРё. Р¤РёРєСЃРёСЂСѓРµРј С‚РѕР»СЊРєРѕ СЃ .bak.
        var changed = EnsureDefaultHubs() | ClearStaleWindows() | BackfillHwids() | BackfillEgressTypes() | BackfillCheats();
        if (!changed)
            return;

        try
        {
            Save(requireBackup: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // РќР° РґРёСЃРє РЅРµ Р»РµРіР»Рѕ вЂ” РѕС‚РєР°С‚С‹РІР°РµРј РјРѕРґРµР»СЊ, РЅРѕ HWID РІ РїР°РјСЏС‚Рё РІСЃС‘ СЂР°РІРЅРѕ С‡РёРЅРёРј,
            // РёРЅР°С‡Рµ РѕРєРЅРѕ СЃРЅРѕРІР° СѓР№РґС‘С‚ СЃ СЂРµР°Р»СЊРЅС‹Рј HWID.
            _model = original;
            BackfillHwids();
            BackfillEgressTypes();
            BackfillCheats();
        }
    }

    public IReadOnlyList<Profile> Profiles
    {
        get { lock (_gate) return _model.Profiles.ToList(); }
    }

    public IReadOnlyList<Hub> Hubs
    {
        get { lock (_gate) return _model.Hubs.ToList(); }
    }

    /// <summary>Каталог читов рядом со стором: папка cheats и patcher.json в том же каталоге.</summary>
    public CheatCatalog Cheats => _cheatCatalog;

    public Profile? Find(Guid id)
    {
        lock (_gate)
        {
            var profile = _model.Profiles.FirstOrDefault(p => p.Id == id);
            return profile == null ? null : Clone(profile);
        }
    }

    public Profile Add(string type, string? username, string? authUrl = null)
    {
        if (!ProfileTypes.IsKnown(type))
            throw new ApiException(400, "bad_request", "РўРёРї РїСЂРѕС„РёР»СЏ: guest, wizard, alt_hub РёР»Рё multiverse.");

        username = NormalizeUsername(type, username, allowEmpty: type is ProfileTypes.Wizard or ProfileTypes.AltHub or ProfileTypes.Multiverse);
        if (type == ProfileTypes.Guest && string.IsNullOrWhiteSpace(username))
            username = RandomUsername();
        if (type == ProfileTypes.Wizard)
            authUrl = KnownUrls.WizardsAuth;
        else if (type == ProfileTypes.AltHub)
            authUrl = NormalizeAuth(string.IsNullOrWhiteSpace(authUrl) ? KnownUrls.WizardsAuth : authUrl);
        else
            authUrl = null;

        var now = DateTimeOffset.UtcNow;
        var hwid = Hwid.GenerateUnique(value => HwidTaken(value, null));
        var profile = new Profile
        {
            Id = Guid.NewGuid(),
            Type = type,
            Username = username ?? "",
            AuthUrl = authUrl,
            CreatedAt = now,
            UpdatedAt = now,
            Hwid = hwid,
            HwidSource = "generated",
            HwidGeneratedAt = now
        };

        lock (_gate)
        {
            _model.Profiles.Add(profile);
            Save();
        }

        return profile;
    }

    public Profile UpdateUsername(Guid id, string username)
    {
        lock (_gate)
        {
            var profile = Require(id);
            profile.Username = NormalizeUsername(profile.Type, username, allowEmpty: false)
                               ?? throw new ApiException(400, "invalid_username", "РќСѓР¶РµРЅ РЅРёРє.");
            profile.UpdatedAt = DateTimeOffset.UtcNow;
            Save();
            return profile;
        }
    }

    public Profile SetToken(Guid id, string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
            return SetAuthSession(id, null, null);
        var value = token.Trim();
        return SetAuthSession(id, value, ReadExpiry(value) ?? DateTimeOffset.UtcNow.AddDays(30));
    }

    // Point-update for launch refresh: never CopyOnto a full snapshot (audit MEDIUM #3).
    public Profile SetAuthSession(Guid id, string? token, DateTimeOffset? expireTime)
    {
        lock (_gate)
        {
            var profile = Require(id);
            if (!ProfileTypes.UsesAuthToken(profile.Type))
                throw new ApiException(409, "wrong_type", "Токен есть только у профилей wizard и alt_hub.");
            if (string.IsNullOrWhiteSpace(token))
            {
                profile.Token = null;
                profile.ExpireTime = null;
            }
            else
            {
                profile.Token = token.Trim();
                profile.ExpireTime = expireTime ?? ReadExpiry(profile.Token) ?? DateTimeOffset.UtcNow.AddDays(30);
            }

            profile.UpdatedAt = DateTimeOffset.UtcNow;
            Save();
            return profile;
        }
    }

    public void Delete(Guid id)
    {
        lock (_gate)
        {
            var profile = Require(id);
            _model.Profiles.Remove(profile);
            Save();
        }
    }

    // WindowId РјРµРЅСЏРµС‚СЃСЏ С‚РѕР»СЊРєРѕ С‚СѓС‚: РЅРµ С‡РµСЂРµР· SaveProfile, С‡С‚РѕР±С‹ СЃРѕС…СЂР°РЅРµРЅРёРµ СЃРЅРёРјРєР° РїСЂРѕС„РёР»СЏ
    // (Р·Р°РїСѓСЃРє РѕРєРЅР°, РѕР±РЅРѕРІР»РµРЅРёРµ С‚РѕРєРµРЅР°) РЅРµ Р·Р°С‚С‘СЂР»Рѕ Р·РЅР°С‡РµРЅРёРµ, РІС‹СЃС‚Р°РІР»РµРЅРЅРѕРµ РїР°СЂР°Р»Р»РµР»СЊРЅРѕР№ РѕРїРµСЂР°С†РёРµР№.
    public void SetWindowId(Guid profileId, Guid? windowId)
    {
        lock (_gate)
        {
            var profile = Require(profileId);
            if (profile.WindowId == windowId)
                return;
            profile.WindowId = windowId;
            profile.UpdatedAt = DateTimeOffset.UtcNow;
            Save();
        }
    }

    // HWID, СЃРіРµРЅРµСЂРёСЂРѕРІР°РЅРЅС‹Р№ Р»Р°СѓРЅС‡РµСЂРѕРј.
    public Profile SetGeneratedHwid(Guid id, string hwidHex)
    {
        lock (_gate)
        {
            var profile = Require(id);
            if (!Hwid.Validate(hwidHex))
                throw BadHwid();
            EnsureHwidFree(hwidHex, profile.Id);
            profile.Hwid = hwidHex.Trim().ToLowerInvariant();
            profile.HwidSource = "generated";
            profile.HwidGeneratedAt = DateTimeOffset.UtcNow;
            profile.UpdatedAt = profile.HwidGeneratedAt.Value;
            Save();
            return profile;
        }
    }

    // HWID, РІСЃС‚Р°РІР»РµРЅРЅС‹Р№ РІСЂСѓС‡РЅСѓСЋ.
    public Profile SetManualHwid(Guid id, string hwid)
    {
        lock (_gate)
        {
            var profile = Require(id);
            if (!Hwid.Validate(hwid))
                throw BadHwid();
            var normalized = hwid.Trim().ToLowerInvariant();
            EnsureHwidFree(normalized, profile.Id);
            profile.Hwid = normalized;
            profile.HwidSource = "manual";
            profile.HwidGeneratedAt = null;
            profile.UpdatedAt = DateTimeOffset.UtcNow;
            Save();
            return profile;
        }
    }

    // Р”РІР° РїСЂРѕС„РёР»СЏ СЃ РѕРґРёРЅР°РєРѕРІС‹Рј HWID СЃРµСЂРІРµСЂ СѓРІРёРґРёС‚ РєР°Рє РѕРґРЅСѓ РјР°С€РёРЅСѓ вЂ” РґРµСЂР¶РёРј РёРЅРІР°СЂРёР°РЅС‚.
    private void EnsureHwidFree(string hwidHex, Guid exceptId)
    {
        var owner = _model.Profiles.FirstOrDefault(p =>
            p.Id != exceptId && string.Equals(p.Hwid, hwidHex, StringComparison.OrdinalIgnoreCase));
        if (owner != null)
            throw new ApiException(409, "duplicate_hwid", $"Р­С‚РѕС‚ HWID СѓР¶Рµ Р·Р°РЅСЏС‚ РїСЂРѕС„РёР»РµРј В«{owner.Username}В».");
    }

    private bool HwidTaken(string hwidHex, Guid? exceptId)
    {
        lock (_gate)
        {
            return _model.Profiles.Any(p =>
                p.Id != exceptId && string.Equals(p.Hwid, hwidHex, StringComparison.OrdinalIgnoreCase));
        }
    }

    public Profile SetProxy(Guid id, ProxySettings proxy) => SetEgress(id, EgressTypes.Socks5, proxy, null);

    // Прокси у туннельного профиля запрещён: иначе TCP уйдёт в proxy, а UDP — в туннель.
    public Profile SetProxyOnly(Guid id, ProxySettings proxy)
    {
        lock (_gate)
        {
            var profile = Require(id);
            if (EgressTypes.IsTunnel(profile.EgressType))
                throw new ApiException(409, "split_exit",
                    "При туннеле отдельный прокси выключен — иначе TCP и UDP уйдут разными выходами.");
            var normalized = ValidateProxy(proxy);
            // У socks5-выхода HTTP-прокси оставил бы игровой UDP напрямую.
            if (profile.EgressType == EgressTypes.Socks5 && normalized.Type != "socks5")
                throw new ApiException(400, "udp_required",
                    "HTTP-прокси не умеет UDP — игровой трафик ушёл бы с домашнего IP; нужен SOCKS5.");
            profile.Proxy = normalized;
            profile.ProxyCheck = null;
            profile.UpdatedAt = DateTimeOffset.UtcNow;
            Save();
            return profile;
        }
    }

    public Profile ClearProxy(Guid id)
    {
        lock (_gate)
        {
            var profile = Require(id);
            profile.Proxy = null;
            profile.ProxyCheck = null;
            profile.UpdatedAt = DateTimeOffset.UtcNow;
            Save();
            return profile;
        }
    }

    public Profile SetVpn(Guid id, string? config, bool enabled)
    {
        if (!enabled)
            return SetEgress(id, EgressTypes.Direct, null, null);

        if (string.IsNullOrWhiteSpace(config))
        {
            var current = Find(id);
            if (current is { VpnConfig: not null } && EgressTypes.IsTunnel(current.EgressType))
                return SetEgress(id, current.EgressType, null, current.VpnConfig);
            throw new ApiException(400, "bad_request", "Для VPN нужен конфиг.");
        }

        var guessed = GuessTunnel(config);
        if (guessed == EgressTypes.Direct)
            throw new ApiException(400, "bad_request", "Неизвестный VPN-конфиг: нужен WireGuard .conf или vless/vmess/trojan/ss/hysteria2.");
        return SetEgress(id, guessed, null, config);
    }

    public Profile ClearVpn(Guid id) => SetEgress(id, EgressTypes.Direct, null, null);

    public Profile SetEgress(Guid id, string? type, ProxySettings? socks, string? config)
    {
        var normalized = EgressTypes.Normalize(type);
        if (!EgressTypes.All.Contains(normalized))
            throw new ApiException(400, "bad_request",
                "Тип выхода: direct, socks5, wireguard, vless, vmess, trojan, shadowsocks или hysteria2.");

        lock (_gate)
        {
            var profile = Require(id);
            switch (normalized)
            {
                case EgressTypes.Direct:
                    profile.Proxy = null;
                    profile.VpnConfig = null;
                    break;

                case EgressTypes.Socks5:
                    var proxy = socks ?? throw new ApiException(400, "bad_request", "Нужны host и port прокси.");
                    proxy.Type = (proxy.Type ?? "").Trim().ToLowerInvariant();
                    if (proxy.Type is not ("http" or "socks5"))
                        throw new ApiException(400, "bad_request", "Тип прокси: http или socks5.");
                    if (proxy.Type == "http")
                        throw new ApiException(400, "udp_required",
                            "HTTP-прокси не умеет UDP — игровой трафик ушёл бы с домашнего IP; нужен SOCKS5.");
                    proxy.Enabled = true;
                    var old = profile.Proxy;
                    if (string.IsNullOrEmpty(proxy.Password) && old is not null
                        && old.Host == proxy.Host && old.Port == proxy.Port && old.Username == proxy.Username
                        && !string.IsNullOrEmpty(old.Password))
                        proxy.Password = old.Password;
                    profile.Proxy = ValidateProxy(proxy);
                    profile.VpnConfig = null;
                    break;

                default:
                    if (string.IsNullOrWhiteSpace(config))
                        throw new ApiException(400, "bad_request", $"Для {normalized} нужен конфиг.");
                    if (!VpnLink.TryBuild(normalized, config, null, out _, out var error))
                        throw new ApiException(400, "bad_request", error ?? "Некорректный VPN-конфиг.");
                    profile.VpnConfig = config.Trim();
                    profile.Proxy = null;
                    break;
            }

            profile.EgressType = normalized;
            profile.VpnEnabled = EgressTypes.IsTunnel(normalized);
            profile.ProxyCheck = null;
            profile.UpdatedAt = DateTimeOffset.UtcNow;
            Save();
            return profile;
        }
    }

    private static string GuessTunnel(string? config) => config?.Trim() switch
    {
        null or "" => EgressTypes.Direct,
        var text when text.Contains("[Interface]", StringComparison.OrdinalIgnoreCase) => EgressTypes.Wireguard,
        var text when text.StartsWith("vless://", StringComparison.OrdinalIgnoreCase) => EgressTypes.Vless,
        var text when text.StartsWith("vmess://", StringComparison.OrdinalIgnoreCase) => EgressTypes.Vmess,
        var text when text.StartsWith("trojan://", StringComparison.OrdinalIgnoreCase) => EgressTypes.Trojan,
        var text when text.StartsWith("ss://", StringComparison.OrdinalIgnoreCase) => EgressTypes.Shadowsocks,
        var text when text.StartsWith("hysteria2://", StringComparison.OrdinalIgnoreCase)
                    || text.StartsWith("hy2://", StringComparison.OrdinalIgnoreCase) => EgressTypes.Hysteria2,
        _ => EgressTypes.Direct
    };

    public bool SetProxyCheck(Guid id, ProxyStatus status)
    {
        lock (_gate)
        {
            var profile = Require(id);
            var current = EgressSignature.Of(profile);
            if (status.Signature is null)
                status.Signature = current;
            else if (!string.Equals(status.Signature, current, StringComparison.Ordinal))
                return false; // проверка снята для уже заменённого выхода

            profile.ProxyCheck = status;
            profile.UpdatedAt = DateTimeOffset.UtcNow;
            Save();
            return true;
        }
    }

    public void SetPlugins(Guid id, string[] plugins)
    {
        lock (_gate)
        {
            var profile = Require(id);
            profile.Plugins = plugins.Length == 0 ? null : plugins;
            profile.UpdatedAt = DateTimeOffset.UtcNow;
            Save();
        }
    }

    public void SetPatcher(Guid id, bool enabled)
    {
        lock (_gate)
        {
            var profile = Require(id);
            profile.Patcher = enabled;
            profile.UpdatedAt = DateTimeOffset.UtcNow;
            Save();
        }
    }

    public void SetAllowThirdParty(Guid id, bool enabled)
    {
        lock (_gate)
        {
            var profile = Require(id);
            profile.AllowThirdParty = enabled;
            profile.UpdatedAt = DateTimeOffset.UtcNow;
            Save();
        }
    }

    public void SetCheats(Guid id, string[] cheats)
    {
        lock (_gate)
        {
            var profile = Require(id);
            profile.Cheats = cheats.Length == 0 ? null : cheats;
            profile.UpdatedAt = DateTimeOffset.UtcNow;
            Save();
        }
    }

    public void SetGroups(Guid id, string[] groups)
    {
        lock (_gate)
        {
            var profile = Require(id);
            profile.Groups = groups.Length == 0 ? null : groups;
            profile.UpdatedAt = DateTimeOffset.UtcNow;
            Save();
        }
    }

    // РџРѕР»РЅС‹Р№ РІС‹С…РѕРґ: С‚РѕРєРµРЅ, РїРѕР»СЊР·РѕРІР°С‚РµР»СЊ Рё РІСЂРµРјСЏ РёСЃС‚РµС‡РµРЅРёСЏ СЃС‚РёСЂР°СЋС‚СЃСЏ.
    public Profile ClearAuth(Guid id)
    {
        lock (_gate)
        {
            var profile = Require(id);
            profile.Token = null;
            profile.UserId = null;
            profile.ExpireTime = null;
            profile.UpdatedAt = DateTimeOffset.UtcNow;
            Save();
            return profile;
        }
    }

    public static ProxySettings ValidateProxy(ProxySettings proxy)
    {
        proxy.Type = (proxy.Type ?? "").Trim().ToLowerInvariant();
        if (proxy.Type is not ("http" or "socks5"))
            throw new ApiException(400, "bad_request", "РўРёРї РїСЂРѕРєСЃРё: http РёР»Рё socks5.");
        proxy.Host = (proxy.Host ?? "").Trim();
        if (proxy.Host.Length == 0)
            throw new ApiException(400, "bad_request", "РќСѓР¶РµРЅ С…РѕСЃС‚ РїСЂРѕРєСЃРё.");
        if (proxy.Port is < 1 or > 65535)
            throw new ApiException(400, "bad_request", "РџРѕСЂС‚ РїСЂРѕРєСЃРё: РѕС‚ 1 РґРѕ 65535.");
        return proxy;
    }

    private static ApiException BadHwid() =>
        new(400, "bad_request", "HWID вЂ” СЌС‚Рѕ СЂРѕРІРЅРѕ 64 hex-СЃРёРјРІРѕР»Р°.");

    public void SaveProfile(Profile profile)
    {
        lock (_gate)
        {
            var stored = Require(profile.Id);
            if (!string.Equals(stored.Hwid, profile.Hwid, StringComparison.OrdinalIgnoreCase))
            {
                if (profile.Hwid is not null)
                {
                    if (!Hwid.Validate(profile.Hwid))
                        throw BadHwid();
                    EnsureHwidFree(profile.Hwid, profile.Id);
                }
            }

            var previous = stored.ProxyCheck;
            CopyOnto(stored, profile);
            // Снимок из входа/refresh мог быть снят до смены выхода: его проверка не должна
            // ни воскреснуть под новым выходом, ни стереть свежую проверку того же выхода (E7).
            var current = EgressSignature.Of(stored);
            if (stored.ProxyCheck?.Signature != current)
                stored.ProxyCheck = previous?.Signature == current ? previous : null;

            stored.UpdatedAt = DateTimeOffset.UtcNow;
            profile.UpdatedAt = stored.UpdatedAt;
            Save();
        }
    }

    public Hub AddHub(string url, string name)
    {
        url = KnownUrls.EnsureSlash(url);
        lock (_gate)
        {
            if (_model.Hubs.Any(h => string.Equals(h.Url, url, StringComparison.OrdinalIgnoreCase)))
                throw new ApiException(409, "duplicate_hub", "РўР°РєРѕР№ С…Р°Р± СѓР¶Рµ РµСЃС‚СЊ.");

            var hub = new Hub
            {
                Id = Guid.NewGuid(),
                Url = url,
                Name = name,
                Enabled = true
            };
            _model.Hubs.Add(hub);
            Save();
            return hub;
        }
    }

    public void DeleteHub(Guid id)
    {
        lock (_gate)
        {
            var hub = _model.Hubs.FirstOrDefault(h => h.Id == id)
                      ?? throw new ApiException(404, "not_found", "РҐР°Р± РЅРµ РЅР°Р№РґРµРЅ.");
            _model.Hubs.Remove(hub);
            Save();
        }
    }

    public static string RandomUsername()
    {
        string[] left = ["Rin", "Vek", "Tal", "Oru", "Nix", "Kal", "Sarn", "Pax", "Jor", "Elm", "Quill", "Bran"];
        string[] right = ["dor", "vek", "lan", "ith", "os", "ar", "en", "ul", "is", "ok", "mir", "eth"];
        return $"{left[RandomNumberGenerator.GetInt32(left.Length)]}{right[RandomNumberGenerator.GetInt32(right.Length)]}{RandomNumberGenerator.GetInt32(10, 100)}";
    }

    private static DateTimeOffset? ReadExpiry(string token)
    {
        var parts = token.Split('.');
        if (parts.Length < 2)
            return null;
        try
        {
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = (payload.Length % 4) switch
            {
                2 => payload + "==",
                3 => payload + "=",
                _ => payload
            };
            using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(payload)));
            if (!doc.RootElement.TryGetProperty("exp", out var exp) || !exp.TryGetInt64(out var seconds))
                return null;
            return DateTimeOffset.FromUnixTimeSeconds(seconds);
        }
        catch (Exception ex) when (ex is FormatException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    public static string? NormalizeUsername(string type, string? username, bool allowEmpty)
    {
        username = username?.Trim() ?? "";
        if (username.Length == 0)
            return allowEmpty ? "" : null;

        if (username.Length is < 1 or > 32)
            throw new ApiException(400, "invalid_username", "РќРёРє РѕС‚ 1 РґРѕ 32 СЃРёРјРІРѕР»РѕРІ.");

        if (username.Any(char.IsControl))
            throw new ApiException(400, "invalid_username", "Р’ РЅРёРєРµ РЅРµ РґРѕР»Р¶РЅРѕ Р±С‹С‚СЊ СѓРїСЂР°РІР»СЏСЋС‰РёС… СЃРёРјРІРѕР»РѕРІ.");

        if (type == ProfileTypes.Multiverse && username.Any(c => !char.IsLetterOrDigit(c) && c != '_'))
            throw new ApiException(400, "invalid_username", "РќРёРє РєР»СЋС‡Р° Multiverse: С‚РѕР»СЊРєРѕ Р±СѓРєРІС‹, С†РёС„СЂС‹ Рё _.");

        return username;
    }

    private static string NormalizeAuth(string url)
    {
        if (!KnownUrls.IsSecureAuthUrl(url))
            throw new ApiException(400, "bad_request", "authUrl РґРѕР»Р¶РµРЅ Р±С‹С‚СЊ https (http вЂ” С‚РѕР»СЊРєРѕ localhost).");
        var uri = new Uri(url.Trim(), UriKind.Absolute);
        return KnownUrls.EnsureSlash(uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped));
    }

    public static object Public(Profile profile, DateTimeOffset now) => new
    {
        id = profile.Id,
        type = profile.Type,
        username = profile.Username,
        authUrl = profile.AuthUrl,
        tokenValid = profile.TokenValid(now),
        hasMvKey = profile.HasMvKey,
        windowId = profile.WindowId,
        hasHwid = profile.Hwid is not null,
        hwidSource = profile.HwidSource,
        proxy = PublicProxy(profile.Proxy),
        egressType = profile.EgressType,
        hasVpn = profile.VpnConfig is not null,
        vpnEnabled = profile.VpnEnabled,
        proxyCheck = profile.ProxyCheck,
        plugins = profile.Plugins ?? [],
        patcher = profile.Patcher,
        cheats = profile.Cheats ?? [],
        allowThirdParty = profile.AllowThirdParty,
        groups = profile.Groups ?? []
    };

    public static object Detail(Profile profile, DateTimeOffset now) => new
    {
        id = profile.Id,
        type = profile.Type,
        username = profile.Username,
        authUrl = profile.AuthUrl,
        userId = profile.UserId,
        expireTime = profile.ExpireTime,
        tokenValid = profile.TokenValid(now),
        hasMvKey = profile.HasMvKey,
        publicKey = profile.MvPublicKey,
        windowId = profile.WindowId,
        createdAt = profile.CreatedAt,
        updatedAt = profile.UpdatedAt,
        hwid = profile.Hwid,
        hasHwid = profile.Hwid is not null,
        hwidSource = profile.HwidSource,
        hwidGeneratedAt = profile.HwidGeneratedAt,
        proxy = PublicProxy(profile.Proxy),
        egressType = profile.EgressType,
        hasVpn = profile.VpnConfig is not null,
        vpnEnabled = profile.VpnEnabled,
        proxyCheck = profile.ProxyCheck,
        plugins = profile.Plugins ?? [],
        patcher = profile.Patcher,
        cheats = profile.Cheats ?? [],
        allowThirdParty = profile.AllowThirdParty,
        groups = profile.Groups ?? []
    };

    // РЎР°РјРѕ Р·РЅР°С‡РµРЅРёРµ HWID РѕС‚РґР°С‘Рј С‚РѕР»СЊРєРѕ РІ Detail; РІ СЃРїРёСЃРєРµ вЂ” С‚РѕР»СЊРєРѕ С„Р°РєС‚ hasHwid.
    private static object? PublicProxy(ProxySettings? proxy) => proxy == null ? null : new
    {
        type = proxy.Type,
        host = proxy.Host,
        port = proxy.Port,
        username = proxy.Username,
        hasPassword = proxy.Password is not null,
        enabled = proxy.Enabled
    };

    private Profile Require(Guid id) =>
        _model.Profiles.FirstOrDefault(p => p.Id == id)
        ?? throw new ApiException(404, "not_found", "РџСЂРѕС„РёР»СЊ РЅРµ РЅР°Р№РґРµРЅ.");

    private static Profile Clone(Profile profile) => new()
    {
        Id = profile.Id,
        Type = profile.Type,
        Username = profile.Username,
        AuthUrl = profile.AuthUrl,
        UserId = profile.UserId,
        Token = profile.Token,
        ExpireTime = profile.ExpireTime,
        MvPublicKey = profile.MvPublicKey,
        MvPrivateKey = profile.MvPrivateKey,
        WindowId = profile.WindowId,
        CreatedAt = profile.CreatedAt,
        UpdatedAt = profile.UpdatedAt,
        Hwid = profile.Hwid,
        HwidSource = profile.HwidSource,
        HwidGeneratedAt = profile.HwidGeneratedAt,
        Proxy = CloneProxy(profile.Proxy),
        ProxyCheck = CloneStatus(profile.ProxyCheck),
        VpnConfig = profile.VpnConfig,
        EgressType = profile.EgressType,
        VpnEnabled = profile.VpnEnabled,
        Plugins = profile.Plugins,
        Patcher = profile.Patcher,
        Cheats = profile.Cheats,
        AllowThirdParty = profile.AllowThirdParty,
        Groups = profile.Groups
    };

    private static void CopyOnto(Profile target, Profile source)
    {
        target.Type = source.Type;
        target.Username = source.Username;
        target.AuthUrl = source.AuthUrl;
        target.UserId = source.UserId;
        target.Token = source.Token;
        target.ExpireTime = source.ExpireTime;
        target.MvPublicKey = source.MvPublicKey;
        target.MvPrivateKey = source.MvPrivateKey;
        target.WindowId = source.WindowId;
        target.CreatedAt = source.CreatedAt;
        target.Hwid = source.Hwid;
        target.HwidSource = source.HwidSource;
        target.HwidGeneratedAt = source.HwidGeneratedAt;
        target.Proxy = CloneProxy(source.Proxy);
        target.ProxyCheck = CloneStatus(source.ProxyCheck);
        target.VpnConfig = source.VpnConfig;
        target.EgressType = source.EgressType;
        target.VpnEnabled = source.VpnEnabled;
        target.Plugins = source.Plugins;
        target.Patcher = source.Patcher;
        target.Cheats = source.Cheats;
        target.AllowThirdParty = source.AllowThirdParty;
        target.Groups = source.Groups;
    }

    private static ProxySettings? CloneProxy(ProxySettings? proxy) => proxy == null ? null : new ProxySettings
    {
        Type = proxy.Type,
        Host = proxy.Host,
        Port = proxy.Port,
        Username = proxy.Username,
        Password = proxy.Password,
        Enabled = proxy.Enabled
    };

    private static ProxyStatus? CloneStatus(ProxyStatus? status) => status == null ? null : new ProxyStatus
    {
        Alive = status.Alive,
        LatencyMs = status.LatencyMs,
        EgressIp = status.EgressIp,
        CountryCode = status.CountryCode,
        Country = status.Country,
        Flag = status.Flag,
        Error = status.Error,
        CheckedAt = status.CheckedAt,
        Signature = status.Signature
    };

    private static StoreModel CloneModel(StoreModel model) => new()
    {
        CheatsMigrated = model.CheatsMigrated,
        Profiles = model.Profiles.Select(Clone).ToList(),
        Hubs = model.Hubs.Select(hub => new Hub
        {
            Id = hub.Id,
            Url = hub.Url,
            Name = hub.Name,
            Enabled = hub.Enabled
        }).ToList()
    };

    // РЎС‚Р°СЂС‹Рµ profiles.enc Р±РµР· HWID (Рё СЃ Р±РёС‚С‹Рј/РґСѓР±Р»РёСЂСѓСЋС‰РёРјСЃСЏ Р·РЅР°С‡РµРЅРёРµРј) С‡РёРЅРёРј РїСЂРё РѕС‚РєСЂС‹С‚РёРё:
    // РёРЅР°С‡Рµ РѕРєРЅРѕ СѓС…РѕРґРёС‚ РЅР° СЃРµСЂРІРµСЂ СЃ СЂРµР°Р»СЊРЅС‹Рј HWID РјР°С€РёРЅС‹.
    // Тип выхода добавлен позже: у старых профилей его нет, определяем по данным один раз.
    private bool BackfillEgressTypes()
    {
        var changed = false;
        foreach (var profile in _model.Profiles)
        {
            if (!string.IsNullOrWhiteSpace(profile.EgressType) && EgressTypes.All.Contains(profile.EgressType))
                continue;

            var guessed = profile.Proxy is { Host.Length: > 0 }
                ? EgressTypes.Socks5
                : profile.VpnConfig switch
                {
                    null or "" => EgressTypes.Direct,
                    var text when text.Contains("[Interface]", StringComparison.OrdinalIgnoreCase) => EgressTypes.Wireguard,
                    var text when text.StartsWith("vless://", StringComparison.OrdinalIgnoreCase) => EgressTypes.Vless,
                    var text when text.StartsWith("vmess://", StringComparison.OrdinalIgnoreCase) => EgressTypes.Vmess,
                    var text when text.StartsWith("trojan://", StringComparison.OrdinalIgnoreCase) => EgressTypes.Trojan,
                    var text when text.StartsWith("ss://", StringComparison.OrdinalIgnoreCase) => EgressTypes.Shadowsocks,
                    var text when text.StartsWith("hysteria2://", StringComparison.OrdinalIgnoreCase)
                                || text.StartsWith("hy2://", StringComparison.OrdinalIgnoreCase) => EgressTypes.Hysteria2,
                    _ => EgressTypes.Direct
                };

            profile.EgressType = guessed;
            profile.VpnEnabled = EgressTypes.IsTunnel(guessed);
            changed = true;
        }

        return changed;
    }

    private bool BackfillHwids()
    {
        var repaired = false;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in _model.Profiles)
        {
            if (Hwid.Validate(profile.Hwid) && seen.Add(profile.Hwid!))
                continue;

            profile.Hwid = Hwid.GenerateUnique(value => seen.Contains(value) || HwidTaken(value, profile.Id));
            seen.Add(profile.Hwid);
            profile.HwidSource = "generated";
            profile.HwidGeneratedAt = DateTimeOffset.UtcNow;
            repaired = true;
        }

        return repaired;
    }

    // Разовый перенос глобального списка читов в профили: WIZARD_CHEATS теперь берётся
    // только из профиля. Маркер ставится всегда, чтобы очищенный пользователем список
    // не наполнился снова на следующем старте.
    private bool BackfillCheats()
    {
        if (_model.CheatsMigrated)
            return false;

        // Каталог нужен только ради pruned-списка; битая папка читов не должна ломать стор.
        List<string> enabled;
        try
        {
            enabled = [.. _cheatCatalog.Prune(_cheatCatalog.Load(), _cheatCatalog.Scan()).Enabled];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or NotSupportedException or System.Security.SecurityException)
        {
            enabled = [];
        }

        if (enabled.Count > 0)
        {
            foreach (var profile in _model.Profiles)
            {
                if (profile.Patcher && profile.Cheats is not { Length: > 0 })
                    profile.Cheats = [.. enabled];
            }
        }

        _model.CheatsMigrated = true;
        return true;
    }

    private bool ClearStaleWindows()    {
        var cleared = false;
        foreach (var profile in _model.Profiles)
        {
            if (profile.WindowId == null)
                continue;
            profile.WindowId = null;
            cleared = true;
        }

        return cleared;
    }

    private static StoreModel NewModel() => new()
    {
        Hubs = KnownUrls.DefaultHubs.Select(hub => new Hub
        {
            Id = Guid.NewGuid(),
            Url = hub.Url,
            Name = hub.Name,
            Enabled = true
        }).ToList()
    };

    private bool EnsureDefaultHubs()
    {
        var added = false;
        foreach (var (url, name) in KnownUrls.DefaultHubs)
        {
            var slash = KnownUrls.EnsureSlash(url);
            if (_model.Hubs.Any(hub => string.Equals(hub.Url, slash, StringComparison.OrdinalIgnoreCase)))
                continue;
            _model.Hubs.Add(new Hub { Id = Guid.NewGuid(), Url = slash, Name = name, Enabled = true });
            added = true;
        }

        return added;
    }

    private byte[] LoadOrCreateKey()
    {
        if (File.Exists(_keyPath))
            return LoadKey();

        // Ключ создаётся атомарно: два первых запуска не должны получить два разных ключа.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (File.Exists(_keyPath))
                return LoadKey();

            var created = RandomNumberGenerator.GetBytes(32);
            var wrapped = ProtectedData.Protect(created, null, DataProtectionScope.CurrentUser);
            var temp = _keyPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temp, wrapped);
                try
                {
                    // Побеждает первый переименовавший; проигравший читает ключ победителя.
                    File.Move(temp, _keyPath, overwrite: false);
                    return created;
                }
                catch (IOException) when (File.Exists(_keyPath))
                {
                    return LoadKey();
                }
                catch (IOException)
                {
                    // Гонка/занятость — пробуем ещё раз.
                }
            }
            finally
            {
                try
                {
                    if (File.Exists(temp))
                        File.Delete(temp);
                }
                catch (IOException)
                {
                    // Временный файл не критичен.
                }
            }
        }

        return LoadKey();
    }

    private byte[] LoadKey()
    {
        var protectedKey = File.ReadAllBytes(_keyPath);
        var key = ProtectedData.Unprotect(protectedKey, null, DataProtectionScope.CurrentUser);
        if (key.Length != 32)
            throw new InvalidDataException("Ключ хранилища профилей повреждён.");
        return key;
    }

    private StoreModel Read()
    {
        byte[] blob;
        try
        {
            blob = File.ReadAllBytes(_dataPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Р‘РµР· РїРѕРЅСЏС‚РЅРѕР№ РѕС€РёР±РєРё Program.cs СѓРїР°Р» Р±С‹ РјРѕР»С‡Р°: РѕР±РѕСЂР°С‡РёРІР°РµРј, С‡С‚РѕР±С‹ РїРѕРєР°Р·Р°С‚СЊ РґРёР°Р»РѕРі.
            throw new ProfileStoreException(
                $"РќРµ СѓРґР°Р»РѕСЃСЊ РїСЂРѕС‡РёС‚Р°С‚СЊ С„Р°Р№Р» РїСЂРѕС„РёР»РµР№ {_dataPath}: {ex.Message}", ex);
        }

        if (blob.Length < 4 + 12 + 16 || blob[0] != (byte)'W' || blob[1] != (byte)'Z' || blob[2] != (byte)'0' || blob[3] != (byte)'1')
            throw new ProfileStoreException(CorruptFileMessage);

        try
        {
            var nonce = blob.AsSpan(4, 12);
            var tag = blob.AsSpan(16, 16);
            var cipher = blob.AsSpan(32);
            var plain = new byte[cipher.Length];
            using var aes = new AesGcm(_key, 16);
            aes.Decrypt(nonce, cipher, tag, plain);
            var json = Encoding.UTF8.GetString(plain);
            var model = JsonSerializer.Deserialize<StoreModel>(json, JsonOpts.Api);
            if (model?.Profiles == null || model.Hubs == null)
                throw new ProfileStoreException(CorruptFileMessage);
            return model;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            throw new ProfileStoreException(CorruptFileMessage, ex);
        }
    }

    private void Save(bool requireBackup = false)
    {
        var plain = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(_model, JsonOpts.Api));
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var cipher = new byte[plain.Length];
        using var aes = new AesGcm(_key, 16);
        aes.Encrypt(nonce, plain, cipher, tag);
        var blob = new byte[4 + nonce.Length + tag.Length + cipher.Length];
        blob[0] = (byte)'W';
        blob[1] = (byte)'Z';
        blob[2] = (byte)'0';
        blob[3] = (byte)'1';
        nonce.CopyTo(blob.AsSpan(4));
        tag.CopyTo(blob.AsSpan(16));
        cipher.CopyTo(blob.AsSpan(32));
        // Уникальный tmp: два параллельных сохранения в один файл не должны делить имя.
        var temp = _dataPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllBytes(temp, blob);
        try
        {
            if (!File.Exists(_dataPath))
            {
                if (requireBackup)
                    throw new IOException("РќРµР»СЊР·СЏ РјРёРіСЂРёСЂРѕРІР°С‚СЊ РїСЂРѕС„РёР»Рё Р±РµР· СЃСѓС‰РµСЃС‚РІСѓСЋС‰РµРіРѕ С„Р°Р№Р»Р°.");
                File.Move(temp, _dataPath);
                return;
            }

            // File.Replace РѕСЃС‚Р°РІР»СЏРµС‚ РїСЂРµРґС‹РґСѓС‰РёР№ profiles.enc РєР°Рє .bak. Р•СЃР»Рё РІС‹Р·РѕРІ РЅРµ СѓРґР°Р»СЃСЏ, РёСЃС…РѕРґРЅС‹Р№ С„Р°Р№Р» РЅР° РјРµСЃС‚Рµ.
            File.Replace(temp, _dataPath, _dataPath + ".bak", ignoreMetadataErrors: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try
                {
                    File.Delete(temp);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Р’СЂРµРјРµРЅРЅС‹Р№ С„Р°Р№Р» РЅРµ РґРѕР»Р¶РµРЅ РјР°СЃРєРёСЂРѕРІР°С‚СЊ РѕС€РёР±РєСѓ Р·Р°РїРёСЃРё.
                }
            }
        }
    }
}
