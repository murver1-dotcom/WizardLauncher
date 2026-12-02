// layer: ops | responsibility: poll /status + /info → unified text log
using System.Text.Json;
using Wizard.Launcher;

namespace Wizard.ScannerHost;

public sealed class HttpStatusPoller : IDisposable
{
    private readonly ScannerHostConfig _cfg;
    private readonly UnifiedTextLog _logFile;
    private readonly HttpClient _http;
    private readonly Action<string> _log;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public HttpStatusPoller(ScannerHostConfig cfg, UnifiedTextLog logFile, Action<string> log)
    {
        _cfg = cfg;
        _logFile = logFile;
        _log = log;
        _http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15),
            DefaultRequestVersion = System.Net.HttpVersion.Version11,
            DefaultVersionPolicy = System.Net.Http.HttpVersionPolicy.RequestVersionOrLower
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Wizard.ScannerHost/1.0");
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
            try { await PollOnceAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) { _log("http-scan: " + ex.Message); }

            try { await Task.Delay(TimeSpan.FromSeconds(Math.Max(5, _cfg.ScanIntervalSec)), ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
        }
    }

    public async Task PollOnceAsync(CancellationToken ct)
    {
        foreach (var s in _cfg.Servers.Where(x => x.Enabled))
        {
            ct.ThrowIfCancellationRequested();
            object? statusObj = null, infoObj = null;
            string? statusErr = null, infoErr = null;
            try
            {
                var statusUri = new Uri(Ss14Uris.ApiBase(Ss14Uris.Parse(s.Address)), "status");
                using var resp = await _http.GetAsync(statusUri, ct);
                resp.EnsureSuccessStatusCode();
                await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                statusObj = JsonSerializer.Deserialize<object>(doc.RootElement.GetRawText());
            }
            catch (Exception ex) { statusErr = ex.Message; }

            try
            {
                var infoUri = Ss14Uris.Info(s.Address);
                using var resp = await _http.GetAsync(infoUri, ct);
                resp.EnsureSuccessStatusCode();
                await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                infoObj = JsonSerializer.Deserialize<object>(doc.RootElement.GetRawText());
            }
            catch (Exception ex) { infoErr = ex.Message; }

            _logFile.WriteHttp(s.Id, s.Address, statusObj, infoObj, statusErr, infoErr);
            _log($"http-scan: {s.Id} status={(statusErr is null ? "ok" : "err")} info={(infoErr is null ? "ok" : "err")}");
        }
    }
}
