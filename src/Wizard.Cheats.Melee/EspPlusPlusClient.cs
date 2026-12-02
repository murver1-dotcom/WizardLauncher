// layer: game | responsibility: ESP++ — poll Private API premium feed (gated by session token)
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Wizard.Cheats.Melee;

/// <summary>
/// Optional premium feed client. Inactive until BaseUrl + SessionToken are set
/// (launcher claims a license session, then pushes token via cheat pipe later).
/// </summary>
internal static class EspPlusPlusClient
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static long _nextPollMs;
    private static EspPlusPlusSnapshot _latest = EspPlusPlusSnapshot.Empty;

    public static string? BaseUrl { get; set; }
    public static string? SessionToken { get; set; }
    public static bool Enabled =>
        !string.IsNullOrWhiteSpace(BaseUrl) && !string.IsNullOrWhiteSpace(SessionToken);

    public static EspPlusPlusSnapshot Latest => _latest;

    public static void Tick()
    {
        if (!Enabled)
            return;
        var now = Environment.TickCount64;
        if (now < _nextPollMs)
            return;
        _nextPollMs = now + 2000;
        _ = PollAsync();
    }

    private static async Task PollAsync()
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, BaseUrl!.TrimEnd('/') + "/esp-plus/feed");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", SessionToken);
            using var resp = await Http.SendAsync(req).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                if ((int)resp.StatusCode is 401 or 403)
                    MeleeHost.Log("esp++: session rejected");
                return;
            }

            await using var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
            var dto = await JsonSerializer.DeserializeAsync<FeedDto>(stream, Json).ConfigureAwait(false);
            if (dto?.Entities is null)
                return;
            _latest = new EspPlusPlusSnapshot(dto.Entities);
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("esp++-poll", ex);
        }
    }

    private sealed class FeedDto
    {
        public List<EspPlusPlusEntity>? Entities { get; set; }
    }
}

internal sealed record EspPlusPlusEntity(
    [property: JsonPropertyName("entityKey")] string EntityKey,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("antag")] string? Antag,
    [property: JsonPropertyName("mindShield")] bool? MindShield,
    [property: JsonPropertyName("wanted")] bool? Wanted,
    [property: JsonPropertyName("carp")] bool? Carp,
    [property: JsonPropertyName("job")] string? Job,
    [property: JsonPropertyName("hpLeft")] float? HpLeft,
    [property: JsonPropertyName("ckey")] string? Ckey = null,
    [property: JsonPropertyName("isAdmin")] bool? IsAdmin = null,
    [property: JsonPropertyName("isGhost")] bool? IsGhost = null,
    [property: JsonPropertyName("mobState")] string? MobState = null,
    [property: JsonPropertyName("ssd")] bool? Ssd = null,
    [property: JsonPropertyName("serverAddress")] string? ServerAddress = null,
    [property: JsonPropertyName("map")] string? Map = null,
    [property: JsonPropertyName("x")] float? X = null,
    [property: JsonPropertyName("y")] float? Y = null,
    [property: JsonPropertyName("antagBadges")] IReadOnlyList<string>? AntagBadges = null);

internal sealed class EspPlusPlusSnapshot
{
    public static EspPlusPlusSnapshot Empty { get; } = new([]);

    private readonly Dictionary<string, EspPlusPlusEntity> _byKey;

    public EspPlusPlusSnapshot(IEnumerable<EspPlusPlusEntity> entities)
    {
        _byKey = new Dictionary<string, EspPlusPlusEntity>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in entities)
        {
            if (!string.IsNullOrWhiteSpace(e.EntityKey))
                _byKey[e.EntityKey] = e;
        }
    }

    public bool TryGet(string entityKey, out EspPlusPlusEntity entity) =>
        _byKey.TryGetValue(entityKey, out entity!);
}
