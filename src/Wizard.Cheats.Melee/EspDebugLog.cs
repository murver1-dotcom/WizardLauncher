// layer: debug | responsibility: NDJSON debug ingest for ESP+/hit/bounds hypotheses
using System.Globalization;
using System.IO;
using System.Text;

namespace Wizard.Cheats.Melee;

internal static class EspDebugLog
{
    private const string SessionId = "676a5f";
    private static readonly string[] Paths =
    [
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WizardLauncher",
            "debug-676a5f.log")
    ];

    private static readonly object Gate = new();
    private static long _lastBoundsMs;
    private static long _lastEspMs;
    private static string? _lastHitKey;
    private static bool _bootstrapped;

    public static void Bootstrap()
    {
        if (_bootstrapped)
            return;
        _bootstrapped = true;
        Write("BOOT", "EspDebugLog.cs:Bootstrap", "debug log online", "{\"ok\":true}");
        MeleeHost.Log("melee: debug-log online → %LOCALAPPDATA%\\WizardLauncher\\debug-676a5f.log");
    }

    public static void Write(string hypothesisId, string location, string message, string dataJson)
    {
        try
        {
            var ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var id = $"log_{ts}_{hypothesisId}";
            var line =
                "{\"sessionId\":\"" + SessionId +
                "\",\"id\":\"" + id +
                "\",\"timestamp\":" + ts.ToString(CultureInfo.InvariantCulture) +
                ",\"location\":\"" + Escape(location) +
                "\",\"message\":\"" + Escape(message) +
                "\",\"data\":" + dataJson +
                ",\"hypothesisId\":\"" + Escape(hypothesisId) +
                "\",\"runId\":\"pre-fix\"}\n";
            lock (Gate)
            {
                foreach (var path in Paths)
                {
                    try
                    {
                        var dir = Path.GetDirectoryName(path);
                        if (!string.IsNullOrEmpty(dir))
                            Directory.CreateDirectory(dir);
                        File.AppendAllText(path, line, Encoding.UTF8);
                    }
                    catch
                    {
                        // try next path
                    }
                }
            }
        }
        catch
        {
            // never break combat for debug I/O
        }
    }

    public static void HitOnce(string key, string hypothesisId, string location, string message, string dataJson)
    {
        if (string.Equals(_lastHitKey, key, StringComparison.Ordinal))
            return;
        _lastHitKey = key;
        Write(hypothesisId, location, message, dataJson);
        MeleeHost.Log($"dbg[{hypothesisId}] {message}");
    }

    public static void EspThrottle(string hypothesisId, string location, string message, string dataJson)
    {
        var now = Environment.TickCount64;
        if (now - _lastEspMs < 1500)
            return;
        _lastEspMs = now;
        Write(hypothesisId, location, message, dataJson);
    }

    public static void BoundsThrottle(string hypothesisId, string location, string message, string dataJson)
    {
        var now = Environment.TickCount64;
        if (now - _lastBoundsMs < 800)
            return;
        _lastBoundsMs = now;
        Write(hypothesisId, location, message, dataJson);
    }

    private static string Escape(string s) =>
        s.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Replace("\r", " ", StringComparison.Ordinal);
}
