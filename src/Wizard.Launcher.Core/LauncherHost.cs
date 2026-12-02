// layer: backend | responsibility: composition root — options, listener bind and port, wiring of store, sessions, browser
using System.Net;
using System.Net.Sockets;

namespace Wizard.Launcher;

public sealed class LauncherOptions
{
    public required string DataDirectory { get; init; }
    public string? WebRoot { get; init; }
    public int Port { get; init; }
    public IAuthClient? Auth { get; init; }
    public IHubSource? Hubs { get; init; }
    public IServerInfoSource? ServerInfo { get; init; }
    public ISessionRunner? Runner { get; init; }
    public IWindowController? Windows { get; init; }
    public HttpClient? Http { get; init; }
    // Куда SessionManager пишет ошибки sweep/kill, чтобы они не пропадали молча.
    public Action<string>? Log { get; init; }

    public static LauncherOptions ForUser(string? webRoot, int port = 47821, Action<string>? log = null) => new()
    {
        DataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WizardLauncher"),
        WebRoot = webRoot,
        Port = port,
        Log = log
    };
}

public sealed class LauncherHost : IDisposable
{
    private readonly HttpClient? _ownedHttp;
    private readonly LauncherServer _server;
    private readonly SessionManager _sessions;

    private LauncherHost(HttpClient? ownedHttp, LauncherServer server, SessionManager sessions, ProfileStore store, ServerBrowser browser)
    {
        _ownedHttp = ownedHttp;
        _server = server;
        _sessions = sessions;
        Store = store;
        Browser = browser;
        BaseUrl = server.Prefix.TrimEnd('/');
    }

    public ProfileStore Store { get; }
    public ServerBrowser Browser { get; }
    public string BaseUrl { get; }
    public string ApiToken => _server.ApiToken;

    public static LauncherHost Start(LauncherOptions options)
    {
        var http = options.Http ?? new HttpClient
        {
            Timeout = System.Threading.Timeout.InfiniteTimeSpan,
            // Часть CDN (например ministation) отдаёт заголовки по HTTP/2 и молчит в теле:
            // по 1.1 тот же запрос идёт сразу. Версию фиксируем на уровне клиента.
            DefaultRequestVersion = HttpVersion.Version11,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower
        };
        if (options.Http == null)
            http.DefaultRequestHeaders.UserAgent.ParseAdd("WizardLauncher/1.0");
        var store = new ProfileStore(options.DataDirectory);
        SingBoxRunner.CleanStaleTunnelFiles(options.DataDirectory);
        var auth = options.Auth ?? new AuthClient(http);
        var hubs = options.Hubs ?? new HubSource(http);
        var info = options.ServerInfo ?? new ServerInfoSource(http);
        var windows = options.Windows ?? new Win32WindowController();
        var runner = options.Runner ?? new RealSessionRunner(new ContentCache(http, options.DataDirectory));
        var sessions = new SessionManager(store, auth, info, runner, windows,
            new EgressPreflight(options.DataDirectory, options.Log), options.Log);
        var browser = new ServerBrowser(store, hubs, info) { Sessions = sessions };
        var port = options.Port == 0 ? FreePort() : Bindable(options.Port);
        var server = new LauncherServer(store, auth, browser, sessions, store.Cheats, options.WebRoot, options.DataDirectory, port, http);
        var host = new LauncherHost(options.Http == null ? http : null, server, sessions, store, browser);
        server.Start();
        return host;
    }

    public void ShutdownSessions() => _sessions.StopAll();

    public void Dispose()
    {
        _server.Dispose();
        _sessions.Dispose();
        _ownedHttp?.Dispose();
    }

    private static int Bindable(int preferred)
    {
        for (var port = preferred; port < preferred + 20; port++)
        {
            try
            {
                var listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
                listener.Stop();
                return port;
            }
            catch (SocketException)
            {
                // Try the next port.
            }
        }

        return FreePort();
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
