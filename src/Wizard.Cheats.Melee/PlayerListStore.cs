// layer: game | responsibility: online players + join/leave log for NAKI players tab
using Robust.Client.Player;
using Robust.Shared.Enums;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Player;

namespace Wizard.Cheats.Melee;

internal static class PlayerListStore
{
    public readonly record struct Row(string Ckey, string Name, SessionStatus Status);

    private static readonly List<string> LogLines = new(64);
    private static readonly HashSet<string> Seen = new(StringComparer.OrdinalIgnoreCase);
    private static long _nextScanMs;
    private static string _signature = "";
    private static int _revision;

    public static IReadOnlyList<string> Logs => LogLines;

    /// <summary>Bumps when the online list, names, or join/leave log changes so the players tab can refresh.</summary>
    public static int Revision => _revision;

    /// <summary>Sessions the client actually has, plus Actor bodies in PVS. No admin player list.</summary>
    public static List<Row> Snapshot()
    {
        var rows = new Dictionary<string, Row>(StringComparer.OrdinalIgnoreCase);
        if (IoCManager.Instance is null)
            return [];

        try
        {
            var players = IoCManager.Resolve<IPlayerManager>();
            foreach (var session in players.Sessions)
            {
                var ckey = session.Name ?? "?";
                var name = session.AttachedEntity is { } ent
                    ? MeleeWorld.NameOf(ent)
                    : "—";
                rows[ckey] = new Row(ckey, name, session.Status);
            }
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("players-snap-sessions", ex);
        }

        try
        {
            var entMan = IoCManager.Resolve<IEntityManager>();
            var query = entMan.EntityQueryEnumerator<ActorComponent, MetaDataComponent>();
            while (query.MoveNext(out var uid, out var actor, out var meta))
            {
                var ckey = actor.PlayerSession?.Name;
                if (string.IsNullOrWhiteSpace(ckey))
                    continue;
                var name = string.IsNullOrWhiteSpace(meta.EntityName)
                    ? MeleeWorld.NameOf(uid)
                    : meta.EntityName;
                var status = actor.PlayerSession?.Status ?? SessionStatus.InGame;
                if (!rows.ContainsKey(ckey) || rows[ckey].Name is "—" or "?")
                    rows[ckey] = new Row(ckey, name, status);
            }
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("players-snap-actors", ex);
        }

        var list = rows.Values.ToList();
        list.Sort(static (a, b) => string.Compare(a.Ckey, b.Ckey, StringComparison.OrdinalIgnoreCase));
        return list;
    }

    public static void Tick()
    {
        var now = Environment.TickCount64;
        if (now < _nextScanMs)
            return;
        _nextScanMs = now + 250;
        if (IoCManager.Instance is null)
            return;

        try
        {
            var live = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sig = new System.Text.StringBuilder();
            foreach (var row in Snapshot())
            {
                live.Add(row.Ckey);
                sig.Append(row.Ckey).Append('|').Append(row.Name).Append('|').Append((int)row.Status).Append('\n');
                if (Seen.Add(row.Ckey))
                    Push($"JOIN: {row.Ckey}");
            }

            var signature = sig.ToString();
            if (!string.Equals(signature, _signature, StringComparison.Ordinal))
            {
                _signature = signature;
                _revision++;
            }

            foreach (var was in Seen.ToList())
            {
                if (live.Contains(was))
                    continue;
                Seen.Remove(was);
                Push($"ОТКЛ: {was}");
            }
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("players-tick", ex);
        }
    }

    public static HashSet<string> Friends { get; } = new(StringComparer.OrdinalIgnoreCase);
    public static HashSet<string> Priority { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static void ToggleFriend(string ckey)
    {
        if (string.IsNullOrWhiteSpace(ckey))
            return;
        if (!Friends.Add(ckey))
            Friends.Remove(ckey);
        _revision++;
        CheatConfigStore.SaveMasters();
    }

    public static void TogglePriority(string ckey)
    {
        if (string.IsNullOrWhiteSpace(ckey))
            return;
        if (!Priority.Add(ckey))
            Priority.Remove(ckey);
        _revision++;
        CheatConfigStore.SaveMasters();
    }

    private static void Push(string line)
    {
        var stamp = DateTime.Now.ToString("HH:mm:ss");
        LogLines.Insert(0, $"[{stamp}] {line}");
        while (LogLines.Count > 40)
            LogLines.RemoveAt(LogLines.Count - 1);
        _revision++;
    }
}
