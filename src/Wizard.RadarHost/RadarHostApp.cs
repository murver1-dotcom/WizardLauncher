// layer: ops | responsibility: composition root — store, sessions, poller, ingest, orchestrator
using Wizard.Launcher;

namespace Wizard.RadarHost;

public sealed class RadarHostApp : IDisposable
{
    private readonly HttpClient _http;
    public RadarHostConfig Config { get; }
    public string DataDirectory { get; }
    public ProfileStore Store { get; }
    public IAuthClient Auth { get; }
    public SessionManager Sessions { get; }
    public BotOrchestrator Bots { get; }
    public StatusInfoPoller Poller { get; }
    public RadarStore Radar { get; }
    public DiscordPoster Discord { get; }
    public IngestHttpServer Ingest { get; }
    public RadarOrchestrator Orchestrator { get; }
    public Action<string> Log { get; set; }

    public RadarHostApp(RadarHostConfig config, string dataDirectory, Action<string> log)
    {
        Config = config;
        DataDirectory = dataDirectory;
        var sink = log ?? (_ => { });
        Log = sink;
        Directory.CreateDirectory(dataDirectory);
        Environment.SetEnvironmentVariable("WIZARD_RADARHOST_FEED", Path.Combine(dataDirectory, "feed.json"));

        _http = new HttpClient
        {
            Timeout = Timeout.InfiniteTimeSpan,
            DefaultRequestVersion = System.Net.HttpVersion.Version11,
            DefaultVersionPolicy = System.Net.Http.HttpVersionPolicy.RequestVersionOrLower
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Wizard.RadarHost/1.0");

        Store = new ProfileStore(dataDirectory);
        Auth = new AuthClient(_http);
        var info = new ServerInfoSource(_http);
        var windows = new Win32WindowController();
        var runner = new RealSessionRunner(new ContentCache(_http, dataDirectory));
        Sessions = new SessionManager(Store, Auth, info, runner,
            windows, new EgressPreflight(dataDirectory, sink), sink);
        Bots = new BotOrchestrator(Store, Sessions, dataDirectory);
        Poller = new StatusInfoPoller(config, dataDirectory, sink);
        Radar = new RadarStore(dataDirectory);
        Discord = new DiscordPoster(sink);
        var feedPath = Path.Combine(dataDirectory, "feed.json");
        Ingest = new IngestHttpServer(config, Radar, feedPath, sink);
        Orchestrator = new RadarOrchestrator(
            config, Store, Sessions, Bots, Poller, Radar, Discord,
            ingestBaseUrl: $"http://{config.IngestBind}:{config.IngestPort}",
            dataDir: dataDirectory,
            log: sink);
        EnsureBundledRadarCheatInstalled();
    }

    public void StartServices()
    {
        Ingest.Start();
        Poller.Start();
        Log("RadarHost ready · data=" + DataDirectory);
    }

    /// <summary>Copy Wizard.Cheats.Radar from beside the exe into the launcher cheats folder.</summary>
    public void EnsureBundledRadarCheatInstalled()
    {
        try
        {
            var srcDll = Path.Combine(AppContext.BaseDirectory, "cheats", "Wizard.Cheats.Radar.dll");
            if (!File.Exists(srcDll))
                srcDll = Path.Combine(AppContext.BaseDirectory, "Wizard.Cheats.Radar.dll");
            if (!File.Exists(srcDll))
                return;

            var destDir = CheatPaths.Folder;
            Directory.CreateDirectory(destDir);
            var destDll = Path.Combine(destDir, "Wizard.Cheats.Radar.dll");
            File.Copy(srcDll, destDll, overwrite: true);

            var srcMeta = Path.Combine(Path.GetDirectoryName(srcDll)!, "Wizard.Cheats.Radar.dll.cheat.json");
            if (File.Exists(srcMeta))
                File.Copy(srcMeta, Path.Combine(destDir, "Wizard.Cheats.Radar.dll.cheat.json"), overwrite: true);

            Log("radar cheat installed → " + destDll);
        }
        catch (Exception ex)
        {
            Log("radar cheat install: " + ex.Message);
        }
    }

    public void Dispose()
    {
        try { Orchestrator.Dispose(); } catch { /* ignore */ }
        try { Poller.Dispose(); } catch { /* ignore */ }
        try { Ingest.Dispose(); } catch { /* ignore */ }
        try { Discord.Dispose(); } catch { /* ignore */ }
        try { Sessions.Dispose(); } catch { /* ignore */ }
        _http.Dispose();
    }
}
