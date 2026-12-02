// layer: tool | responsibility: one-off probe of a CDN through HTTP/1.1 vs 2 and a live tunnel
using System.Net;
var url = Environment.GetEnvironmentVariable("PROBE_URL")!;
foreach (var v in new[] { HttpVersion.Version11, HttpVersion.Version20 })
{
    using var handler = new SocketsHttpHandler { UseProxy = false };
    using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) };
    using var req = new HttpRequestMessage(HttpMethod.Get, url) { Version = v, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
    try
    {
        using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
        await using var s = await res.Content.ReadAsStreamAsync();
        var buf = new byte[8192];
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var n = await s.ReadAsync(buf);
        Console.WriteLine($"{v}: {(int)res.StatusCode} first-bytes={n} in {sw.ElapsedMilliseconds}ms");
    }
    catch (Exception ex) { Console.WriteLine($"{v}: fail {ex.GetType().Name}"); }
}
