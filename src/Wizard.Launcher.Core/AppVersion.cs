// layer: backend | responsibility: local version stamp and cached GitHub latest release probe
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;

namespace Wizard.Launcher;

public sealed record VersionCheckResult(
    string Version,
    string? Latest,
    string? Url,
    string? DownloadUrl,
    bool UpdateAvailable,
    string? Error);

public static class AppVersion
{
    private static readonly object Gate = new();
    private static DateTimeOffset _fetchedAt = DateTimeOffset.MinValue;
    private static VersionCheckResult? _cached;

    public static string Local
    {
        get
        {
            var asm = typeof(AppVersion).Assembly;
            var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info))
                return info.Split('+')[0].Trim();
            return asm.GetName().Version?.ToString(3) ?? "1.2.0";
        }
    }

    public static void InvalidateCache()
    {
        lock (Gate)
        {
            _cached = null;
            _fetchedAt = DateTimeOffset.MinValue;
        }
    }

    /// <summary>
    /// Optional bearer for private product repos / CI. End-user portable builds expect a public
    /// <c>WizardLauncher/WizardLauncheralpha-</c> so anonymous <c>/releases/latest</c> works.
    /// </summary>
    internal static string? GitHubToken =>
        FirstNonEmpty(
            Environment.GetEnvironmentVariable("WIZARD_GITHUB_TOKEN"),
            Environment.GetEnvironmentVariable("GITHUB_TOKEN"));

    internal static void ApplyGitHubAuth(HttpClient http)
    {
        var token = GitHubToken;
        if (string.IsNullOrWhiteSpace(token))
            return;
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
    }

    public static async Task<VersionCheckResult> CheckLatestAsync(CancellationToken ct)
    {
        lock (Gate)
        {
            if (_cached != null && DateTimeOffset.UtcNow - _fetchedAt < TimeSpan.FromMinutes(15))
                return _cached;
        }

        string? latest = null;
        string? url = null;
        string? downloadUrl = null;
        string? error = null;
        var usedToken = !string.IsNullOrWhiteSpace(GitHubToken);
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(39) };
            http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("WizardLauncher", Local));
            http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            ApplyGitHubAuth(http);
            using var res = await http.GetAsync(
                "https://api.github.com/repos/WizardLauncher/WizardLauncheralpha-/releases/latest", ct);
            if (res.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                // GitHub returns 404 for both "no releases" and "private / invisible repo".
                error = usedToken ? "no_releases" : "releases_unavailable";
            }
            else if (!res.IsSuccessStatusCode)
            {
                error = "github_" + (int)res.StatusCode;
            }
            else
            {
                await using var stream = await res.Content.ReadAsStreamAsync(ct);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                latest = doc.RootElement.TryGetProperty("tag_name", out var tag)
                    ? tag.GetString()?.TrimStart('v')
                    : null;
                url = doc.RootElement.TryGetProperty("html_url", out var href) ? href.GetString() : null;
                downloadUrl = FindZipAsset(doc.RootElement);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            error = "unreachable";
        }

        var payload = new VersionCheckResult(
            Version: Local,
            Latest: latest,
            Url: url,
            DownloadUrl: downloadUrl,
            UpdateAvailable: IsUpdateAvailable(latest, Local),
            Error: error);
        lock (Gate)
        {
            _cached = payload;
            _fetchedAt = DateTimeOffset.UtcNow;
        }

        return payload;
    }

    /// <summary>True when GitHub latest tag differs from the running stamp (after trimming a leading v).</summary>
    internal static bool IsUpdateAvailable(string? latest, string? local)
    {
        var a = Normalize(latest);
        var b = Normalize(local);
        return !string.IsNullOrWhiteSpace(a)
               && !string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Keep prerelease suffixes (e.g. -beta). Only strip a leading v and whitespace.</summary>
    internal static string Normalize(string? value)
    {
        var text = (value ?? "").Trim();
        if (text.StartsWith('v') || text.StartsWith('V'))
            text = text[1..].Trim();
        return text;
    }

    private static string? FindZipAsset(JsonElement root)
    {
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            return null;

        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
            if (string.IsNullOrWhiteSpace(name)
                || !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                continue;
            if (asset.TryGetProperty("browser_download_url", out var href))
                return href.GetString();
        }

        return null;
    }

    private static string? FirstNonEmpty(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }

        return null;
    }
}
