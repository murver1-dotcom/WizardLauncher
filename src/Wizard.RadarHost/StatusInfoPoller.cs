// layer: ops | responsibility: poll configured servers /status + /info → feed.json
using System.Text.Json;
using Wizard.Launcher;

namespace Wizard.RadarHost;

public sealed class StatusInfoPoller : IDisposable
{
    private readonly RadarHostConfig _cfg;
    private readonly string _feedPath;
    private readonly HttpClient _http;
    private readonly Action<string> _log;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private readonly object _gate = new();
    private Dictionary<string, JsonElement> _latest = new(StringComparer.OrdinalIgnoreCase);

    public StatusInfoPoller(RadarHostConfig cfg, string dataDir, Action<string> log)
    {
        _cfg = cfg;
        _feedPath = Path.Combine(dataDir, "feed.json");
        _log = log;
        _http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15),
            DefaultRequestVersion = System.Net.HttpVersion.Version11,
            DefaultVersionPolicy = System.Net.Http.HttpVersionPolicy.RequestVersionOrLower
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Wizard.RadarHost/1.0");
    }

    public IReadOnlyDictionary<string, JsonElement> Latest
    {
        get { lock (_gate) return new Dictionary<string, JsonElement>(_latest, StringComparer.OrdinalIgnoreCase); }
    }

    public void Start()
    {
        Stop();
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => LoopAsync(_cts.Token));
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { /* ignore */ }
        try { _loop?.Wait(TimeSpan.FromSeconds(2)); } catch { /* ignore */ }
        _cts?.Dispose();
        _cts = null;
        _loop = null;
    }

    public void Dispose()
    {
        Stop();
        _http.Dispose();
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await PollOnceAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _log("scan: " + ex.Message);
            }

            var delay = Math.Max(5, _cfg.ScanIntervalSec);
            try { await Task.Delay(TimeSpan.FromSeconds(delay), ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
        }
    }

    public async Task PollOnceAsync(CancellationToken ct)
    {
        var servers = new List<object>();
        var map = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in _cfg.Servers.Where(x => x.Enabled))
        {
            ct.ThrowIfCancellationRequested();
            var row = await PollServerAsync(s, ct);
            servers.Add(row.Dto);
            map[s.Id] = JsonSerializer.SerializeToElement(row.Dto, JsonOpts.Api);
        }

        var feed = new
        {
            generated_at = DateTimeOffset.UtcNow,
            schema = "wizard-radarhost.feed.v1",
            summary = new { servers = servers.Count },
            servers
        };
        Directory.CreateDirectory(Path.GetDirectoryName(_feedPath)!);
        var tmp = _feedPath + ".tmp";
        await File.WriteAllTextAsync(tmp, JsonSerializer.Serialize(feed, new JsonSerializerOptions(JsonOpts.Api) { WriteIndented = true }), ct);
        File.Move(tmp, _feedPath, overwrite: true);
        lock (_gate) _latest = map;
        _log($"scan: {servers.Count} server(s) → {_feedPath}");
    }

    private async Task<(object Dto, bool Online)> PollServerAsync(RadarServerConfig cfg, CancellationToken ct)
    {
        string? statusErr = null, infoErr = null;
        JsonElement? status = null, info = null;
        try
        {
            var statusUri = new Uri(Ss14Uris.ApiBase(Ss14Uris.Parse(cfg.Address)), "status");
            using var resp = await _http.GetAsync(statusUri, ct);
            resp.EnsureSuccessStatusCode();
            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            status = doc.RootElement.Clone();
        }
        catch (Exception ex)
        {
            statusErr = ex.Message;
        }

        try
        {
            var infoUri = Ss14Uris.Info(cfg.Address);
            using var resp = await _http.GetAsync(infoUri, ct);
            resp.EnsureSuccessStatusCode();
            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            info = doc.RootElement.Clone();
        }
        catch (Exception ex)
        {
            infoErr = ex.Message;
        }

        string? name = cfg.Id;
        int? players = null, softMax = null, roundId = null;
        string? map = null, preset = null, roundStart = null, connect = null;
        string? forkId = null, engine = null;
        bool? panic = null;
        int? runLevel = null;

        if (status is { } st)
        {
            name = Str(st, "name") ?? Str(st, "short_name") ?? name;
            players = Int(st, "players") ?? Int(st, "playerCount");
            softMax = Int(st, "soft_max_players");
            map = Str(st, "map");
            preset = Str(st, "preset");
            roundId = Int(st, "round_id");
            roundStart = Str(st, "round_start_time");
            if (st.TryGetProperty("panic_bunker", out var pb) && pb.ValueKind is JsonValueKind.True or JsonValueKind.False)
                panic = pb.GetBoolean();
            runLevel = Int(st, "run_level");
        }

        if (info is { } inf)
        {
            connect = Str(inf, "connect_address") ?? Str(inf, "connect_addrees");
            if (inf.TryGetProperty("build", out var build) && build.ValueKind == JsonValueKind.Object)
            {
                forkId = Str(build, "fork_id");
                engine = Str(build, "engine_version");
            }
        }

        if (string.IsNullOrWhiteSpace(connect))
        {
            try
            {
                var parsed = Ss14Uris.Parse(cfg.Address);
                connect = Ss14Uris.ConnectAddress(new GameServerInfo(), parsed);
            }
            catch { /* leave null */ }
        }

        var dto = new
        {
            id = cfg.Id,
            address = cfg.Address,
            name,
            online = status is not null && statusErr is null,
            players,
            soft_max_players = softMax,
            map,
            preset,
            round_id = roundId,
            round_start_time = roundStart,
            panic_bunker = panic,
            run_level = runLevel,
            connect_address = connect,
            has_connect_address_from_info = info is not null && !string.IsNullOrWhiteSpace(Str(info.Value, "connect_address")),
            build = new { fork_id = forkId, engine_version = engine },
            fetched_at = DateTimeOffset.UtcNow,
            errors = new { status = statusErr, info = infoErr },
            raw = new { status, info }
        };
        return (dto, dto.online);
    }

    private static string? Str(JsonElement el, string name) =>
        el.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static int? Int(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var p))
            return null;
        if (p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var n))
            return n;
        if (p.ValueKind == JsonValueKind.String && int.TryParse(p.GetString(), out n))
            return n;
        return null;
    }
}
