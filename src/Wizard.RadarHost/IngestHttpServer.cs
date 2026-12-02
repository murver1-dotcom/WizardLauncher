// layer: ops | responsibility: local HTTP ingest/feed for Melee radar worker + health
using System.Net;
using System.Text;
using System.Text.Json;
using Wizard.Launcher;

namespace Wizard.RadarHost;

public sealed class IngestHttpServer : IDisposable
{
    private readonly RadarHostConfig _cfg;
    private readonly RadarStore _radar;
    private readonly string _feedPath;
    private readonly Action<string> _log;
    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public string BaseUrl { get; private set; } = "";

    public IngestHttpServer(RadarHostConfig cfg, RadarStore radar, string feedPath, Action<string> log)
    {
        _cfg = cfg;
        _radar = radar;
        _feedPath = feedPath;
        _log = log;
    }

    public void Start()
    {
        Stop();
        var prefix = $"http://{_cfg.IngestBind}:{_cfg.IngestPort}/";
        _listener = new HttpListener();
        _listener.Prefixes.Add(prefix);
        _listener.Start();
        BaseUrl = prefix.TrimEnd('/');
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => ServeAsync(_cts.Token));
        _log("ingest: " + BaseUrl);
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { /* ignore */ }
        try { _listener?.Stop(); } catch { /* ignore */ }
        try { _listener?.Close(); } catch { /* ignore */ }
        try { _loop?.Wait(TimeSpan.FromSeconds(2)); } catch { /* ignore */ }
        _cts?.Dispose();
        _cts = null;
        _listener = null;
        _loop = null;
    }

    public void Dispose() => Stop();

    private async Task ServeAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is { IsListening: true })
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _listener.GetContextAsync().WaitAsync(ct);
            }
            catch (Exception) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                continue;
            }

            _ = Task.Run(() => HandleAsync(ctx), CancellationToken.None);
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx)
    {
        try
        {
            var path = ctx.Request.Url?.AbsolutePath?.TrimEnd('/') ?? "/";
            if (path.Length == 0)
                path = "/";

            if (ctx.Request.HttpMethod == "GET" && path is "/" or "/health")
            {
                await WriteJson(ctx, 200, new { ok = true });
                return;
            }

            if (!AuthOk(ctx.Request))
            {
                await WriteJson(ctx, 401, new { error = "unauthorized" });
                return;
            }

            if (ctx.Request.HttpMethod == "GET" && path is "/servers" or "/v1/servers")
            {
                if (File.Exists(_feedPath))
                {
                    var bytes = await File.ReadAllBytesAsync(_feedPath);
                    ctx.Response.StatusCode = 200;
                    ctx.Response.ContentType = "application/json; charset=utf-8";
                    ctx.Response.ContentLength64 = bytes.Length;
                    await ctx.Response.OutputStream.WriteAsync(bytes);
                    ctx.Response.Close();
                    return;
                }

                await WriteJson(ctx, 200, new { generated_at = DateTimeOffset.UtcNow, servers = Array.Empty<object>() });
                return;
            }

            if (ctx.Request.HttpMethod == "GET" && path is "/radar" or "/esp-plus/feed")
            {
                await WriteJson(ctx, 200, _radar.Snapshot());
                return;
            }

            if (ctx.Request.HttpMethod == "POST" && path is "/radar/ingest" or "/esp-plus/ingest")
            {
                using var doc = await JsonDocument.ParseAsync(ctx.Request.InputStream);
                if (!doc.RootElement.TryGetProperty("entities", out var ents) || ents.ValueKind != JsonValueKind.Array)
                {
                    await WriteJson(ctx, 400, new { error = "entities_required" });
                    return;
                }

                var server = doc.RootElement.TryGetProperty("serverAddress", out var sa)
                    ? sa.GetString()
                    : doc.RootElement.TryGetProperty("server_address", out var sa2) ? sa2.GetString() : null;
                var list = ents.EnumerateArray().Select(e => e.Clone()).ToList();
                var n = _radar.Upsert(list, server);
                await WriteJson(ctx, 200, new { ok = true, upserted = n });
                return;
            }

            await WriteJson(ctx, 404, new { error = "not_found" });
        }
        catch (Exception ex)
        {
            _log("ingest handler: " + ex.Message);
            try { await WriteJson(ctx, 500, new { error = "internal" }); } catch { /* ignore */ }
        }
    }

    private bool AuthOk(HttpListenerRequest req)
    {
        if (string.IsNullOrWhiteSpace(_cfg.IngestToken))
            return true;
        var auth = req.Headers["Authorization"] ?? "";
        if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            && auth["Bearer ".Length..].Trim() == _cfg.IngestToken)
            return true;
        return string.Equals(req.Headers["X-Wizard-Scanner"], _cfg.IngestToken, StringComparison.Ordinal);
    }

    private static async Task WriteJson(HttpListenerContext ctx, int status, object body)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body, JsonOpts.Api));
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.ContentLength64 = bytes.Length;
        await ctx.Response.OutputStream.WriteAsync(bytes);
        ctx.Response.Close();
    }
}
