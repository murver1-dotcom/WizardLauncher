// layer: ops | responsibility: ScannerHost JSON config
using System.Text.Json;
using Wizard.Launcher;

namespace Wizard.ScannerHost;

public sealed class ScannerHostConfig
{
    private static readonly JsonSerializerOptions Json = new(JsonOpts.Api)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true
    };

    public List<ScannerServerConfig> Servers { get; set; } = [];
    public int ScanIntervalSec { get; set; } = 30;
    public int EcsMergeNoteIntervalSec { get; set; } = 60;
    public bool MinimizeClients { get; set; } = true;
    public string? ScanCheatId { get; set; } = "wizard-scan";
    public string UnifiedLogName { get; set; } = "scan.txt";
    public string? ProxiesFile { get; set; } = "proxies.txt";
    public string? AccountsFile { get; set; } = "accounts.txt";

    public static string DefaultPath =>
        Path.Combine(AppContext.BaseDirectory, "config", "scannerhost.json");

    public static ScannerHostConfig Load(string path)
    {
        if (!File.Exists(path))
        {
            var cfg = new ScannerHostConfig
            {
                Servers =
                [
                    new ScannerServerConfig
                    {
                        Id = "ministation",
                        Address = "ss14://ss14.ministation.ru:1214",
                        Enabled = true,
                        AccountsPerServer = 1
                    }
                ]
            };
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(cfg, Json));
            return cfg;
        }

        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<ScannerHostConfig>(json, Json) ?? new ScannerHostConfig();
    }
}

public sealed class ScannerServerConfig
{
    public string Id { get; set; } = "";
    public string Address { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public int AccountsPerServer { get; set; } = 1;
}
