// layer: game | responsibility: collect ECS/PVS mob rows → append unified text log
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

namespace Wizard.Cheats.Scan;

internal static class ScanWorker
{
    private static readonly object Gate = new();
    private static readonly HashSet<string> Reported = new(StringComparer.Ordinal);
    private static Action<string>? _log;
    private static long _nextMs;
    private static bool _iocReady;

    public static string LogPath { get; private set; } =
        Environment.GetEnvironmentVariable("WIZARD_SCAN_LOG")
        ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WizardScannerHost", "logs", "scan.txt");

    public static string? ServerHint { get; private set; } =
        Environment.GetEnvironmentVariable("WIZARD_SCAN_SERVER");

    public static void Bind(Action<string> log)
    {
        _log = log;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
        }
        catch { /* ignore */ }
    }

    public static void Shutdown() { }

    public static void OnFrame()
    {
        if (!_iocReady)
        {
            if (IoCManager.Instance is null)
                return;
            _iocReady = true;
            _log?.Invoke("scan: IoC ready");
        }

        var now = Environment.TickCount64;
        if (now < _nextMs)
            return;
        _nextMs = now + 4000;
        try
        {
            var rows = Collect();
            AppendSnapshot(rows);
        }
        catch (Exception ex)
        {
            ReportOnce("collect", ex);
        }
    }

    public static void ReportOnce(string key, Exception ex)
    {
        lock (Reported)
        {
            if (!Reported.Add(key))
                return;
        }

        _log?.Invoke($"scan:{key}: {ex.GetType().Name}: {ex.Message}");
    }

    private static void AppendSnapshot(List<Dictionary<string, object?>> rows)
    {
        var ts = DateTimeOffset.UtcNow.ToString("O");
        var sb = new StringBuilder();
        sb.Append(ts).Append(" [ecs] server=")
            .Append(ServerHint ?? "?")
            .Append(" count=").Append(rows.Count)
            .AppendLine();
        foreach (var row in rows)
            sb.Append(ts).Append(" [entity] ")
                .Append(JsonSerializer.Serialize(row))
                .AppendLine();
        lock (Gate)
        {
            File.AppendAllText(LogPath, sb.ToString(), Encoding.UTF8);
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
            // GhostComponent may not exist on all forks — soft check by type name.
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
