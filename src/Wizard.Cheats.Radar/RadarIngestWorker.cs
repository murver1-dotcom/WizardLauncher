// layer: game | responsibility: ECS/PVS mob snapshot → POST /radar/ingest (RadarHost)
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Content.Client.Administration.Systems;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Robust.Client.GameObjects;
using Robust.Client.Player;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Player;

namespace Wizard.Cheats.Radar;

internal static class RadarIngestWorker
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };
    private static readonly HashSet<string> Reported = new(StringComparer.Ordinal);
    private static Action<string>? _log;
    private static long _nextMs;
    private static bool _iocReady;

    public static string? IngestUrl { get; private set; } =
        Environment.GetEnvironmentVariable("WIZARD_RADAR_INGEST_URL");

    public static string? SessionToken { get; private set; } =
        Environment.GetEnvironmentVariable("WIZARD_RADAR_TOKEN");

    public static string? ServerHint { get; private set; } =
        Environment.GetEnvironmentVariable("WIZARD_RADAR_SERVER");

    public static bool Enabled =>
        !string.IsNullOrWhiteSpace(IngestUrl) && !string.IsNullOrWhiteSpace(SessionToken);

    public static void Bind(Action<string> log)
    {
        _log = log;
        IngestUrl ??= Environment.GetEnvironmentVariable("WIZARD_RADAR_INGEST_URL");
        SessionToken ??= Environment.GetEnvironmentVariable("WIZARD_RADAR_TOKEN");
        ServerHint ??= Environment.GetEnvironmentVariable("WIZARD_RADAR_SERVER");
    }

    public static void Shutdown() { }

    public static void OnFrame()
    {
        if (!_iocReady)
        {
            if (IoCManager.Instance is null)
                return;
            _iocReady = true;
            _log?.Invoke("radar: IoC ready · enabled=" + Enabled);
        }

        if (!Enabled)
            return;

        var now = Environment.TickCount64;
        if (now < _nextMs)
            return;
        _nextMs = now + 5000;
        _ = PostAsync();
    }

    public static void ReportOnce(string key, Exception ex)
    {
        lock (Reported)
        {
            if (!Reported.Add(key))
                return;
        }

        _log?.Invoke($"radar:{key}: {ex.GetType().Name}: {ex.Message}");
    }

    private static async Task PostAsync()
    {
        try
        {
            if (IoCManager.Instance is null)
                return;
            var entities = Collect();
            if (entities.Count == 0)
                return;

            var payload = new Dictionary<string, object?>
            {
                ["serverAddress"] = ServerHint,
                ["viewer"] = new { mode = "ghost_or_crew", source = "wizard-radar" },
                ["entities"] = entities
            };
            var json = JsonSerializer.Serialize(payload);
            using var req = new HttpRequestMessage(HttpMethod.Post,
                IngestUrl!.TrimEnd('/') + "/radar/ingest");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", SessionToken);
            req.Content = new StringContent(json, Encoding.UTF8, "application/json");
            using var resp = await Http.SendAsync(req).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                _log?.Invoke($"radar-ingest: HTTP {(int)resp.StatusCode}");
        }
        catch (Exception ex)
        {
            ReportOnce("ingest", ex);
        }
    }

    private static List<Dictionary<string, object?>> Collect()
    {
        var list = new List<Dictionary<string, object?>>();
        var players = IoCManager.Resolve<IPlayerManager>();
        if (players.LocalEntity is null)
            return list;

        var ent = IoCManager.Resolve<IEntityManager>();
        var xforms = ent.System<SharedTransformSystem>();
        AdminSystem? admin = null;
        try { admin = ent.System<AdminSystem>(); } catch { /* optional */ }

        var query = ent.EntityQueryEnumerator<MobStateComponent, TransformComponent>();
        var n = 0;
        while (query.MoveNext(out var uid, out var mob, out _) && n < 120)
        {
            list.Add(BuildRow(ent, xforms, admin, uid, mob.CurrentState));
            n++;
        }

        return list;
    }

    private static Dictionary<string, object?> BuildRow(
        IEntityManager ent,
        SharedTransformSystem xforms,
        AdminSystem? admin,
        EntityUid uid,
        MobState state)
    {
        ent.TryGetComponent(uid, out MetaDataComponent? meta);
        var netEntity = ent.GetNetEntity(uid);
        string? ckey = null;
        string? job = null;
        var antags = new List<string>();
        var isGhost = false;
        var ssd = false;

        if (ent.TryGetComponent(uid, out ActorComponent? actor) && actor.PlayerSession is { } session)
            ckey = session.Name;

        try
        {
            if (admin is not null)
            {
                foreach (var info in admin.PlayerList)
                {
                    if (info.NetEntity is { } ne && ne == netEntity)
                    {
                        ckey ??= info.Username;
                        job = info.RoleProto?.ToString() ?? info.Subtype;
                        if (info.Antag)
                            antags.Add(string.IsNullOrWhiteSpace(info.Subtype) ? "Antag" : info.Subtype!);
                        break;
                    }

                    if (meta is not null &&
                        (string.Equals(info.CharacterName, meta.EntityName, StringComparison.OrdinalIgnoreCase)
                         || string.Equals(info.IdentityName, meta.EntityName, StringComparison.OrdinalIgnoreCase)))
                    {
                        ckey ??= info.Username;
                    }
                }
            }
        }
        catch { /* ignore */ }

        try
        {
            foreach (var comp in ent.GetComponents(uid))
            {
                var tn = comp.GetType().Name;
                if (tn.Contains("Ghost", StringComparison.OrdinalIgnoreCase))
                    isGhost = true;
                if (tn.Contains("SSD", StringComparison.OrdinalIgnoreCase)
                    || tn.Contains("Sleeping", StringComparison.OrdinalIgnoreCase))
                    ssd = true;
            }
        }
        catch { /* ignore */ }

        float? x = null, y = null;
        string? mapName = null;
        try
        {
            if (ent.TryGetComponent(uid, out TransformComponent? xform))
            {
                var pos = xforms.GetWorldPosition(xform);
                x = pos.X;
                y = pos.Y;
                mapName = xform.MapUid.ToString();
            }
        }
        catch { /* ignore */ }

        return new Dictionary<string, object?>
        {
            ["entityKey"] = "net:" + netEntity,
            ["name"] = meta?.EntityName,
            ["ckey"] = ckey,
            ["job"] = job,
            ["antag"] = antags.FirstOrDefault(),
            ["antagBadges"] = antags,
            ["mobState"] = state.ToString(),
            ["ssd"] = ssd,
            ["isGhost"] = isGhost,
            ["x"] = x,
            ["y"] = y,
            ["map"] = mapName,
            ["serverAddress"] = ServerHint
        };
    }
}
