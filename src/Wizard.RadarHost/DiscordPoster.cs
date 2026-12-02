// layer: ops | responsibility: rate-limited Discord webhook digests for merged radar snapshots
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Wizard.Launcher;

namespace Wizard.RadarHost;

public sealed class DiscordPoster : IDisposable
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly Action<string> _log;
    private DateTimeOffset _lastPost = DateTimeOffset.MinValue;

    public DiscordPoster(Action<string> log) => _log = log;

    public async Task MaybePostAsync(string webhookUrl, string content, int minIntervalSec, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(webhookUrl))
            return;
        var now = DateTimeOffset.UtcNow;
        if ((now - _lastPost).TotalSeconds < Math.Max(15, minIntervalSec))
            return;

        var body = JsonSerializer.Serialize(new { content = Truncate(content, 1900) }, JsonOpts.Api);
        using var req = new HttpRequestMessage(HttpMethod.Post, webhookUrl)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        req.Headers.UserAgent.ParseAdd("Wizard.RadarHost/1.0");
        try
        {
            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
            {
                _log($"discord: HTTP {(int)resp.StatusCode}");
                return;
            }

            _lastPost = now;
            _log("discord: posted");
        }
        catch (Exception ex)
        {
            _log("discord: " + ex.Message);
        }
    }

    public void Dispose() => _http.Dispose();

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..(max - 1)] + "…";
}
