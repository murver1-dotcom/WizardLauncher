// layer: ops | responsibility: in-memory radar entities + radar.json persistence
using System.Collections.Concurrent;
using System.Text.Json;
using Wizard.Launcher;

namespace Wizard.RadarHost;

public sealed class RadarStore
{
    private readonly string _path;
    private readonly ConcurrentDictionary<string, Dictionary<string, JsonElement>> _byKey = new(StringComparer.OrdinalIgnoreCase);

    public RadarStore(string dataDir)
    {
        _path = Path.Combine(dataDir, "radar.json");
        if (!File.Exists(_path))
            return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(_path));
            if (!doc.RootElement.TryGetProperty("entities", out var ents) || ents.ValueKind != JsonValueKind.Array)
                return;
            foreach (var e in ents.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object)
                    continue;
                var key = e.TryGetProperty("entityKey", out var k) ? k.GetString() : null;
                if (string.IsNullOrWhiteSpace(key))
                    continue;
                var map = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in e.EnumerateObject())
                    map[p.Name] = p.Value.Clone();
                _byKey[key] = map;
            }
        }
        catch
        {
            // corrupt file — start empty
        }
    }

    public int Upsert(IEnumerable<JsonElement> entities, string? serverAddress)
    {
        var now = DateTimeOffset.UtcNow.ToString("O");
        var n = 0;
        foreach (var el in entities)
        {
            if (el.ValueKind != JsonValueKind.Object)
                continue;
            if (!el.TryGetProperty("entityKey", out var keyEl))
                continue;
            var key = keyEl.GetString();
            if (string.IsNullOrWhiteSpace(key))
                continue;
            var map = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in el.EnumerateObject())
                map[p.Name] = p.Value.Clone();
            map["updatedAt"] = JsonSerializer.SerializeToElement(now);
            if (!string.IsNullOrWhiteSpace(serverAddress) && !map.ContainsKey("serverAddress"))
                map["serverAddress"] = JsonSerializer.SerializeToElement(serverAddress);
            _byKey[key] = map;
            n++;
        }

        Persist();
        return n;
    }

    public object Snapshot()
    {
        var ents = _byKey.Values
            .OrderBy(m => m.TryGetValue("entityKey", out var k) ? k.ToString() : "", StringComparer.OrdinalIgnoreCase)
            .Select(m => m.ToDictionary(kv => kv.Key, kv => (object?)JsonSerializer.Deserialize<object>(kv.Value.GetRawText()), StringComparer.OrdinalIgnoreCase))
            .ToList();
        return new
        {
            generated_at = DateTimeOffset.UtcNow,
            schema = "wizard-radarhost.radar.v1",
            count = ents.Count,
            entities = ents
        };
    }

    public IReadOnlyList<Dictionary<string, JsonElement>> Entities() =>
        _byKey.Values.OrderBy(m => m.TryGetValue("entityKey", out var k) ? k.ToString() : "").ToList();

    private void Persist()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var json = JsonSerializer.Serialize(Snapshot(), new JsonSerializerOptions(JsonOpts.Api) { WriteIndented = true });
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, _path, overwrite: true);
    }
}
