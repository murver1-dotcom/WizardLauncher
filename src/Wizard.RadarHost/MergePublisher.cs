// layer: ops | responsibility: merge scanner feed + radar entities → Discord digest
using System.Text;
using System.Text.Json;

namespace Wizard.RadarHost;

public static class MergePublisher
{
    public static string FormatDigest(StatusInfoPoller poller, RadarStore radar, string serverId)
    {
        var sb = new StringBuilder();
        sb.AppendLine("**Wizard RadarHost** · `" + serverId + "`");

        if (poller.Latest.TryGetValue(serverId, out var server))
        {
            var name = PropStr(server, "name") ?? serverId;
            var online = server.TryGetProperty("online", out var o) && o.ValueKind == JsonValueKind.True;
            var players = PropStr(server, "players") ?? "?";
            var soft = PropStr(server, "soft_max_players");
            var map = PropStr(server, "map") ?? "—";
            var preset = PropStr(server, "preset") ?? "—";
            var round = PropStr(server, "round_id") ?? "—";
            var connect = PropStr(server, "connect_address") ?? "—";
            var fork = server.TryGetProperty("build", out var b) && b.ValueKind == JsonValueKind.Object
                ? PropStr(b, "fork_id")
                : null;
            sb.AppendLine(
                $"• **{name}**: {(online ? "online" : "offline")} · {players}" +
                (soft is not null ? "/" + soft : "") +
                $" · map `{map}` · `{preset}` · round #{round}");
            sb.AppendLine($"• connect: `{connect}` · fork: `{fork ?? "—"}`");
        }
        else
        {
            sb.AppendLine("• scanner: no data yet");
        }

        var ents = radar.Entities();
        sb.AppendLine($"• radar entities: **{ents.Count}**");
        var shown = 0;
        foreach (var e in ents)
        {
            if (shown >= 25)
            {
                sb.AppendLine($"… +{ents.Count - shown} more");
                break;
            }

            var name = ElementStr(e, "name") ?? "?";
            var job = ElementStr(e, "job") ?? "—";
            var antag = ElementStr(e, "antag") ?? "—";
            var ckey = ElementStr(e, "ckey") ?? "—";
            sb.AppendLine($"  – {name} · job `{job}` · antag `{antag}` · `{ckey}`");
            shown++;
        }

        return sb.ToString();
    }

    private static string? PropStr(JsonElement el, string name) =>
        el.TryGetProperty(name, out var p)
            ? p.ValueKind switch
            {
                JsonValueKind.String => p.GetString(),
                JsonValueKind.Number => p.ToString(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => null
            }
            : null;

    private static string? ElementStr(Dictionary<string, JsonElement> map, string name) =>
        map.TryGetValue(name, out var p)
            ? p.ValueKind switch
            {
                JsonValueKind.String => p.GetString(),
                JsonValueKind.Number => p.ToString(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => null
            }
            : null;
}
