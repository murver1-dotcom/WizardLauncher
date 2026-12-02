// layer: backend | responsibility: ESP++ / radar premium feed store (merge into client HUD later)
using System.Collections.Concurrent;
using System.Text.Json;

namespace Wizard.PrivateApi;

public sealed class EspPlusFeedStore
{
    private readonly ConcurrentDictionary<string, EspPlusEntity> _byKey = new(StringComparer.OrdinalIgnoreCase);

    public void Upsert(IEnumerable<EspPlusEntity> entities)
    {
        foreach (var e in entities)
            _byKey[e.EntityKey] = e with { UpdatedAt = DateTimeOffset.UtcNow };
    }

    public IReadOnlyList<EspPlusEntity> Snapshot() =>
        _byKey.Values.OrderBy(e => e.EntityKey, StringComparer.OrdinalIgnoreCase).ToList();

    public string ToJson() =>
        JsonSerializer.Serialize(new { generatedAt = DateTimeOffset.UtcNow, entities = Snapshot() },
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
}

/// <summary>Radar / ESP++ entity. Extra fields are optional so old ingest clients keep working.</summary>
public sealed record EspPlusEntity(
    string EntityKey,
    string? Name,
    string? Antag,
    bool? MindShield,
    bool? Wanted,
    bool? Carp,
    string? Job,
    float? HpLeft,
    DateTimeOffset UpdatedAt,
    string? Ckey = null,
    bool? IsAdmin = null,
    bool? IsGhost = null,
    string? MobState = null,
    bool? Ssd = null,
    string? ServerAddress = null,
    string? Map = null,
    float? X = null,
    float? Y = null,
    IReadOnlyList<string>? AntagBadges = null);
