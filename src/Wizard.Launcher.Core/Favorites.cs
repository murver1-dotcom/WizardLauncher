// layer: backend | responsibility: machine-wide favorites file outside profiles — lock-guarded load/toggle, atomic tmp write, a corrupt file reads as empty
using System.Text.Json;

namespace Wizard.Launcher;

/// <summary>Избранные серверы — глобальный список на машину, вне профилей.</summary>
public sealed class FavoritesStore
{
    private readonly string _path;
    private readonly object _lock = new();

    public FavoritesStore(string dataDirectory)
    {
        _path = Path.Combine(dataDirectory, "favorites.json");
    }

    public List<string> Load()
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(_path)) return new List<string>();
                var list = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(_path), JsonOpts.Api);
                return NormalizeAll(list);
            }
            catch
            {
                // Битый файл не должен ронять лаунчер — читаем как пустой.
                return new List<string>();
            }
        }
    }

    public List<string> Toggle(string address)
    {
        lock (_lock)
        {
            var key = Normalize(address);
            var list = Load();
            var existing = list.FindIndex(item => string.Equals(item, key, StringComparison.OrdinalIgnoreCase));
            if (existing >= 0) list.RemoveAt(existing);
            else if (!string.IsNullOrEmpty(key)) list.Add(key);
            Save(list);
            return list;
        }
    }

    private static string Normalize(string address)
    {
        var value = (address ?? string.Empty).Trim().TrimEnd('/');
        return value.ToLowerInvariant();
    }

    private static List<string> NormalizeAll(List<string>? list)
    {
        if (list is null || list.Count == 0) return new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var item in list)
        {
            var key = Normalize(item);
            if (string.IsNullOrEmpty(key) || !seen.Add(key)) continue;
            result.Add(key);
        }
        return result;
    }

    private void Save(List<string> list)
    {
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(list, JsonOpts.Api));
        File.Move(tmp, _path, true);
    }
}