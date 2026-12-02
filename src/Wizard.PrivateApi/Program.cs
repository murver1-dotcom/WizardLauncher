// layer: backend | responsibility: HTTPS Private API host (sessions, scanner feed, ESP++/radar)
using System.Text.Json;
using Wizard.PrivateApi;

var builder = WebApplication.CreateBuilder(args);
var dataDir = builder.Configuration["DataDir"]
              ?? Path.Combine(builder.Environment.ContentRootPath, "data");
Directory.CreateDirectory(dataDir);

var licenseDb = Path.Combine(dataDir, "licenses.db");
var scannerFeed = builder.Configuration["ScannerFeedPath"]
                  ?? Path.Combine(dataDir, "feed.json");
var licenses = new LicenseStore(licenseDb);
var espFeed = new EspPlusFeedStore();

// Seed keys from env WIZARD_LICENSE_KEYS=key1,key2
var seed = Environment.GetEnvironmentVariable("WIZARD_LICENSE_KEYS");
if (!string.IsNullOrWhiteSpace(seed))
{
    foreach (var key in seed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        licenses.UpsertKey(key);
}

builder.Services.AddSingleton(licenses);
builder.Services.AddSingleton(espFeed);

var app = builder.Build();

app.MapGet("/health", () => Results.Ok(new { ok = true }));

app.MapPost("/session/claim", (ClaimRequest body, LicenseStore store) =>
{
    var result = store.Claim(body.Key ?? "", body.Hwid ?? "");
    if (!result.Success)
        return Results.Json(new { error = result.Error }, statusCode: 403);
    return Results.Ok(new { token = result.Token });
});

app.MapPost("/session/heartbeat", (HeartbeatRequest body, LicenseStore store) =>
{
    if (string.IsNullOrWhiteSpace(body.Token) || !store.Heartbeat(body.Token))
        return Results.Json(new { error = "invalid_session" }, statusCode: 401);
    return Results.Ok(new { ok = true });
});

// Universal scanner feed (file written by tools/wizard-scanner — not launcher-embedded).
app.MapGet("/servers", (IConfiguration cfg) =>
{
    var path = cfg["ScannerFeedPath"] ?? scannerFeed;
    if (!File.Exists(path))
        return Results.Json(new { generatedAt = DateTimeOffset.UtcNow, servers = Array.Empty<object>() });
    var json = File.ReadAllText(path);
    return Results.Content(json, "application/json");
});

app.MapGet("/esp-plus/feed", (HttpRequest req, LicenseStore store, EspPlusFeedStore feed) =>
{
    if (!TryToken(req, out var token) || store.GetSession(token) is null)
        return Results.Json(new { error = "unauthorized" }, statusCode: 401);
    store.Heartbeat(token);
    return Results.Content(feed.ToJson(), "application/json");
});

// Alias used by wizard-scanner / radar bots.
app.MapGet("/radar", (HttpRequest req, LicenseStore store, EspPlusFeedStore feed) =>
{
    if (!TryToken(req, out var token) || store.GetSession(token) is null)
        return Results.Json(new { error = "unauthorized" }, statusCode: 401);
    store.Heartbeat(token);
    return Results.Content(feed.ToJson(), "application/json");
});

app.MapPost("/esp-plus/ingest", IngestRadar);
app.MapPost("/radar/ingest", IngestRadar);

async Task<IResult> IngestRadar(HttpRequest req, LicenseStore store, EspPlusFeedStore feed)
{
    if (!TryToken(req, out var token) || store.GetSession(token) is null)
        return Results.Json(new { error = "unauthorized" }, statusCode: 401);

    IngestRequest? body;
    try
    {
        body = await req.ReadFromJsonAsync<IngestRequest>();
    }
    catch (JsonException)
    {
        return Results.BadRequest(new { error = "invalid_json" });
    }

    if (body?.Entities is null)
        return Results.BadRequest(new { error = "entities_required" });

    var list = new List<EspPlusEntity>();
    foreach (var el in body.Entities)
    {
        if (string.IsNullOrWhiteSpace(el.EntityKey))
            continue;
        list.Add(new EspPlusEntity(
            el.EntityKey,
            el.Name,
            el.Antag,
            el.MindShield,
            el.Wanted,
            el.Carp,
            el.Job,
            el.HpLeft,
            DateTimeOffset.UtcNow,
            el.Ckey,
            el.IsAdmin,
            el.IsGhost,
            el.MobState,
            el.Ssd,
            body.ServerAddress ?? el.ServerAddress,
            el.Map,
            el.X,
            el.Y,
            el.AntagBadges));
    }

    feed.Upsert(list);
    return Results.Ok(new { upserted = list.Count });
}

_ = Task.Run(async () =>
{
    while (true)
    {
        licenses.PurgeStale(TimeSpan.FromMinutes(3));
        await Task.Delay(TimeSpan.FromSeconds(30));
    }
});

app.Run();

static bool TryToken(HttpRequest req, out string token)
{
    token = "";
    if (req.Headers.TryGetValue("Authorization", out var auth))
    {
        var v = auth.ToString();
        if (v.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            token = v["Bearer ".Length..].Trim();
            return token.Length > 0;
        }
    }

    if (req.Headers.TryGetValue("X-Wizard-Session", out var hdr))
    {
        token = hdr.ToString().Trim();
        return token.Length > 0;
    }

    return false;
}

internal sealed record ClaimRequest(string? Key, string? Hwid);
internal sealed record HeartbeatRequest(string? Token);
internal sealed record IngestRequest(List<IngestEntity>? Entities, string? ServerAddress = null);
internal sealed record IngestEntity(
    string? EntityKey,
    string? Name,
    string? Antag,
    bool? MindShield,
    bool? Wanted,
    bool? Carp,
    string? Job,
    float? HpLeft,
    string? Ckey = null,
    bool? IsAdmin = null,
    bool? IsGhost = null,
    string? MobState = null,
    bool? Ssd = null,
    string? ServerAddress = null,
    string? Map = null,
    float? X = null,
    float? Y = null,
    List<string>? AntagBadges = null);

public partial class Program;
