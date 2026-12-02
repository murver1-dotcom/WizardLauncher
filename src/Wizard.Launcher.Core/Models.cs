// layer: backend | responsibility: store and API models plus the EgressTypes and ProfileTypes constant sets
using System.Diagnostics;
using System.Text.Json;

namespace Wizard.Launcher;

// Тип сетевого выхода профиля. Туннели несут весь трафик окна, socks5 — только TCP+UDP через прокси.
public static class EgressTypes
{
    public const string Direct = "direct";
    public const string Socks5 = "socks5";
    public const string Wireguard = "wireguard";
    public const string Vless = "vless";
    public const string Vmess = "vmess";
    public const string Trojan = "trojan";
    public const string Shadowsocks = "shadowsocks";
    public const string Hysteria2 = "hysteria2";

    public static readonly string[] All =
        [Direct, Socks5, Wireguard, Vless, Vmess, Trojan, Shadowsocks, Hysteria2];

    public static bool IsTunnel(string? type) =>
        Normalize(type) is Wireguard or Vless or Vmess or Trojan or Shadowsocks or Hysteria2;

    public static string Normalize(string? type) => type?.Trim().ToLowerInvariant() switch
    {
        null or "" => Direct,
        "hy2" => Hysteria2,
        "ss" => Shadowsocks,
        var value when All.Contains(value) => value,
        var value => value
    };
}

public static class ProfileTypes
{    public const string Guest = "guest";
    public const string Wizard = "wizard";
    public const string AltHub = "alt_hub";
    public const string Multiverse = "multiverse";

    public static bool IsKnown(string? type) =>
        type is Guest or Wizard or AltHub or Multiverse;

    public static bool UsesAuthToken(string type) =>
        type is Wizard or AltHub;
}

public sealed class Profile
{
    public Guid Id { get; set; }
    public string Type { get; set; } = ProfileTypes.Guest;
    public string Username { get; set; } = "";
    public string? AuthUrl { get; set; }
    public Guid? UserId { get; set; }
    public string? Token { get; set; }
    public DateTimeOffset? ExpireTime { get; set; }
    public string? MvPublicKey { get; set; }
    public string? MvPrivateKey { get; set; }
    public Guid? WindowId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string? Hwid { get; set; }
    public string? HwidSource { get; set; }
    public DateTimeOffset? HwidGeneratedAt { get; set; }
    public ProxySettings? Proxy { get; set; }
    public ProxyStatus? ProxyCheck { get; set; }
    // Полный VPN-конфиг: WireGuard .conf или URI (vless/vmess/trojan/ss/hysteria2). Секрет: только в Detail.
    public string? VpnConfig { get; set; }
    // Производное от EgressType.IsTunnel; хранится для старых клиентов.
    public bool VpnEnabled { get; set; }
    public string? EgressType { get; set; }
    // Id включённых плагинов (шаг 2.1). null = нет.
    public string[]? Plugins { get; set; }
    // Выключатель патча профиля: false — ни HWID-патча, ни читов (WIZARD_PATCH=0), окно стартует как есть.
    public bool Patcher { get; set; } = true;
    // Id включённых читов. null = пусто.
    public string[]? Cheats { get; set; }
    // Явное согласие на сторонние пакеты. По умолчанию false: чужие DLL не исполняются молча.
    public bool AllowThirdParty { get; set; }
    // Группы профиля (farm/RP/тест...). null = без группы.
    public string[]? Groups { get; set; }

    public bool HasMvKey =>
        !string.IsNullOrWhiteSpace(MvPublicKey) && !string.IsNullOrWhiteSpace(MvPrivateKey);

    public bool TokenValid(DateTimeOffset now) =>
        !string.IsNullOrWhiteSpace(Token) && ExpireTime is { } exp && exp > now;
}

public sealed class ProxySettings
{
    public string Type { get; set; } = "http";
    public string Host { get; set; } = "";
    public int Port { get; set; }
    public string? Username { get; set; }
    public string? Password { get; set; }
    public bool Enabled { get; set; } = true;
}

public sealed class ProxyStatus
{
    public bool Alive { get; set; }
    public int LatencyMs { get; set; }
    public string? EgressIp { get; set; }
    public string? CountryCode { get; set; }
    public string? Country { get; set; }
    public string? Flag { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset CheckedAt { get; set; }
    // Подпись выхода, для которого снята проверка: чужой штамп не показываем (E7/E23).
    public string? Signature { get; set; }
}

public sealed class Hub
{
    public Guid Id { get; set; }
    public string Url { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;
}

public sealed class StoreModel
{
    public List<Profile> Profiles { get; set; } = [];
    public List<Hub> Hubs { get; set; } = [];
    // Глобальный список enabled перенесён в профили: повторно не мигрируем. Отсутствие = false.
    public bool CheatsMigrated { get; set; }
}

public sealed class ServerEntry
{
    public string Address { get; set; } = "";
    public string Name { get; set; } = "";
    public int Players { get; set; }
    public int? MaxPlayers { get; set; }
    public DateTimeOffset? RoundStartedAt { get; set; }
    public List<string> Hubs { get; set; } = [];
    public List<string> Tags { get; set; } = [];
    public string? AuthMode { get; set; }
    public string? Engine { get; set; }
    public string? EngineType { get; set; }
}

public sealed class GameServerInfo
{
    public string? ConnectAddress { get; set; }
    public string AuthMode { get; set; } = "Optional";
    public string? AuthPublicKey { get; set; }
    public string? EngineVersion { get; set; }
    public string? EngineType { get; set; }
    public string? ForkId { get; set; }
    public string? Version { get; set; }
    public string? DownloadUrl { get; set; }
    public string? Hash { get; set; }
    public string? ManifestUrl { get; set; }
    public string? ManifestDownloadUrl { get; set; }
    public string? ManifestHash { get; set; }
    public bool Acz { get; set; }
    public string? Description { get; set; }
    public Dictionary<string, string>? Links { get; set; }
}

/// <summary>Что реально встало в окно: хуки, читы, целостность. Пишет загрузчик, читает вкладка «Граф».</summary>
public sealed record PatchSummary(
    string Hooks, int Cheats, string Integrity, DateTimeOffset? At,
    int Skipped = 0, string? Reason = null, int Queued = 0)
{
    public static readonly PatchSummary Unknown = new("unknown", 0, "unknown", null);
}

public static class PatchStatus
{
    // Маркер ключуется окном: два окна одного профиля на разных серверах не должны затирать друг друга.
    public static string Path(Guid windowId) => System.IO.Path.Combine(
        CheatPaths.Root, "patch-status", windowId.ToString("N") + ".json");

    // Маркер пишет дочерний процесс --loader, читает уже родитель: файл, а не общая память.
    public static void Write(
        Guid windowId, int hooked, int sites, int cheats, string integrity,
        int skipped = 0, string? reason = null, int queued = 0) =>
        Write(windowId, $"{hooked}/{sites}", cheats, integrity, skipped, reason, queued);

    // hooks строкой нужен для состояния «off»: патч выключен профилем — это не 0/0.
    public static void Write(
        Guid windowId, string hooks, int cheats, string integrity,
        int skipped = 0, string? reason = null, int queued = 0)
    {
        try
        {
            var path = Path(windowId);
            var dir = System.IO.Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(dir);
            // Пишем во временный файл и переносим: опрос раз в 3 с не увидит половину документа.
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(new PatchSummary(
                hooks, cheats, integrity, DateTimeOffset.UtcNow, skipped, reason, queued), JsonOpts.Api));
            File.Move(tmp, path, overwrite: true);
            Prune(dir);
        }
        catch (Exception)
        {
            // Маркер необязателен: без него сессия покажет unknown. Любая ошибка здесь
            // не должна превращаться в exit code 3 и убивать окно.
        }
    }

    // Маркеры ключуются окном и копятся вечно: старые просто выбрасываем.
    private static void Prune(string dir)
    {
        var deadline = DateTime.UtcNow.AddDays(-30);
        foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
            if (File.GetLastWriteTimeUtc(file) < deadline)
                File.Delete(file);
    }

    public static PatchSummary? Read(Guid windowId)
    {
        try
        {
            var path = Path(windowId);
            if (!File.Exists(path))
                return null;
            return JsonSerializer.Deserialize<PatchSummary>(File.ReadAllText(path), JsonOpts.Api);
        }
        catch (Exception)
        {
            // Битый или недописанный файл — тот же unknown; опрос не должен получать 500.
            return null;
        }
    }
}

public sealed class SessionRecord
{
    public Guid WindowId { get; set; }
    public Guid ProfileId { get; set; }
    public string ServerAddress { get; set; } = "";
    public int ProcessId { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public Process? Process { get; set; }
    public Task? Teardown { get; set; }
}

public sealed class EngineBuild{    public required string Version { get; init; }
    public required string Url { get; init; }
    public required string Signature { get; init; }
    public string? Sha256 { get; init; }
    public bool Insecure { get; init; }
}
