// layer: ops | responsibility: radarhost.json model + load/save next to exe
using System.Text.Json;
using Wizard.Launcher;

namespace Wizard.RadarHost;

public sealed class RadarHostConfig
{
    public List<RadarServerConfig> Servers { get; set; } = [];
    public int ScanIntervalSec { get; set; } = 30;
    public int RadarIntervalSec { get; set; } = 5;
    public string DiscordWebhookUrl { get; set; } = "";
    public int DiscordMinIntervalSec { get; set; } = 60;
    public bool MinimizeClients { get; set; } = true;
    public string IngestBind { get; set; } = "127.0.0.1";
    public int IngestPort { get; set; } = 8792;
    public string IngestToken { get; set; } = "radarhost-dev-token";
    /// <summary>Optional map profileId → server id (otherwise first enabled wizard profile is used).</summary>
    public Dictionary<string, string> ProfileBindings { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public static string DefaultPath =>
        Path.Combine(AppContext.BaseDirectory, "config", "radarhost.json");

    public static RadarHostConfig Load(string? path = null)
    {
        path ??= DefaultPath;
        if (!File.Exists(path))
            return MiniStationDefault();
        var cfg = JsonSerializer.Deserialize<RadarHostConfig>(File.ReadAllText(path), JsonOpts.Api)
                  ?? MiniStationDefault();
        if (cfg.Servers.Count == 0)
            cfg.Servers = MiniStationDefault().Servers;
        return cfg;
    }

    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions(JsonOpts.Api) { WriteIndented = true }));
    }

    public static RadarHostConfig MiniStationDefault() => new()
    {
        Servers =
        [
            new RadarServerConfig
            {
                Id = "ministation",
                Address = "ss14://ss14.ministation.ru:1214",
                Enabled = true,
                AccountsPerServer = 1
            }
        ]
    };
}

public sealed class RadarServerConfig
{
    public string Id { get; set; } = "";
    public string Address { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public int AccountsPerServer { get; set; } = 1;
}
