// layer: ops | responsibility: composition root for ScannerHost
using Wizard.Launcher;

namespace Wizard.ScannerHost;

public sealed class ScannerHostApp : IDisposable
{
    private readonly HttpClient _http;
    public ScannerHostConfig Config { get; }
    public string DataDirectory { get; }
    public ProfileStore Store { get; }
    public IAuthClient Auth { get; }
    public SessionManager Sessions { get; }
    public BotOrchestrator Bots { get; }
    public UnifiedTextLog UnifiedLog { get; }
    public HttpStatusPoller HttpPoller { get; }
    public ScannerOrchestrator Orchestrator { get; }
    public Action<string> Log { get; set; }

    public ScannerHostApp(ScannerHostConfig config, string dataDirectory, Action<string> log)
    {
        Config = config;
        DataDirectory = dataDirectory;
        var sink = log ?? (_ => { });
        Log = sink;
        Directory.CreateDirectory(dataDirectory);
        Directory.CreateDirectory(Path.Combine(dataDirectory, "logs"));

        var logPath = Path.Combine(dataDirectory, "logs", config.UnifiedLogName);
        UnifiedLog = new UnifiedTextLog(logPath);
        Environment.SetEnvironmentVariable("WIZARD_SCAN_LOG", logPath);

        _http = new HttpClient
        {
            Timeout = Timeout.InfiniteTimeSpan,
            DefaultRequestVersion = System.Net.HttpVersion.Version11,
            DefaultVersionPolicy = System.Net.Http.HttpVersionPolicy.RequestVersionOrLower
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Wizard.ScannerHost/1.0");

        Store = new ProfileStore(dataDirectory);
        Auth = new AuthClient(_http);
        var info = new ServerInfoSource(_http);
        var windows = new Win32WindowController();
        var runner = new RealSessionRunner(new ContentCache(_http, dataDirectory));
        Sessions = new SessionManager(Store, Auth, info, runner,
            windows, new EgressPreflight(dataDirectory, sink), sink);
        Bots = new BotOrchestrator(Store, Sessions, dataDirectory);
        HttpPoller = new HttpStatusPoller(config, UnifiedLog, sink);
        Orchestrator = new ScannerOrchestrator(config, Store, Sessions, Bots, UnifiedLog, dataDirectory, sink);
        SeedConfigSideFiles();
        EnsureBundledScanCheatInstalled();
    }

    public void StartServices()
    {
        HttpPoller.Start();
        UnifiedLog.WriteNote("host", "ScannerHost ready · log=" + UnifiedLog.Path);
        Log("ScannerHost ready · data=" + DataDirectory + " · log=" + UnifiedLog.Path);
    }

    /// <summary>Copy scan DLL from beside the exe into the launcher cheats folder if present.</summary>
    public void EnsureBundledScanCheatInstalled()
    {
        try
        {
            var srcDll = Path.Combine(AppContext.BaseDirectory, "cheats", "Wizard.Cheats.Scan.dll");
            if (!File.Exists(srcDll))
                srcDll = Path.Combine(AppContext.BaseDirectory, "Wizard.Cheats.Scan.dll");
            if (!File.Exists(srcDll))
                return;

            var destDir = CheatPaths.Folder;
            Directory.CreateDirectory(destDir);
            var destDll = Path.Combine(destDir, "Wizard.Cheats.Scan.dll");
            File.Copy(srcDll, destDll, overwrite: true);

            var srcMeta = Path.ChangeExtension(srcDll, null) + ".dll.cheat.json";
            if (!File.Exists(srcMeta))
                srcMeta = Path.Combine(Path.GetDirectoryName(srcDll)!, "Wizard.Cheats.Scan.dll.cheat.json");
            if (File.Exists(srcMeta))
                File.Copy(srcMeta, Path.Combine(destDir, "Wizard.Cheats.Scan.dll.cheat.json"), overwrite: true);

            Log("scan cheat installed → " + destDll);
        }
        catch (Exception ex)
        {
            Log("scan cheat install: " + ex.Message);
        }
    }

    private void SeedConfigSideFiles()
    {
        try
        {
            var cfgDir = Path.Combine(AppContext.BaseDirectory, "config");
            Directory.CreateDirectory(cfgDir);
            var proxies = Path.Combine(cfgDir, "proxies.txt");
            var proxiesEx = Path.Combine(cfgDir, "proxies.example.txt");
            if (!File.Exists(proxies) && File.Exists(proxiesEx))
                File.Copy(proxiesEx, proxies);
            var accounts = Path.Combine(cfgDir, "accounts.txt");
            var accountsEx = Path.Combine(cfgDir, "accounts.example.txt");
            if (!File.Exists(accounts) && File.Exists(accountsEx))
                File.Copy(accountsEx, accounts);
        }
        catch { /* ignore */ }
    }

    public IReadOnlyList<CheatEntry> ListCheats()
    {
        try { return CheatPaths.Catalog().Scan(); }
        catch { return []; }
    }

    public IReadOnlyList<string> LoadProxyLines()
    {
        var path = ResolveConfigSideFile(Config.ProxiesFile ?? "proxies.txt");
        if (!File.Exists(path))
            return [];
        return File.ReadAllLines(path)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToList();
    }

    public string ResolveConfigSideFile(string name)
    {
        if (Path.IsPathRooted(name))
            return name;
        var beside = Path.Combine(AppContext.BaseDirectory, "config", name);
        if (File.Exists(beside))
            return beside;
        return Path.Combine(DataDirectory, name);
    }

    public void Dispose()
    {
        try { Orchestrator.Dispose(); } catch { /* ignore */ }
        try { HttpPoller.Dispose(); } catch { /* ignore */ }
        try { Sessions.Dispose(); } catch { /* ignore */ }
        _http.Dispose();
    }
}
