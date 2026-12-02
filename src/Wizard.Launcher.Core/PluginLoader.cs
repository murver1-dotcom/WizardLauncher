// layer: game | responsibility: plugin manifest scan and isolated plugin loading
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Wizard.PluginApi;

namespace Wizard.Launcher;

// Информация о плагине из plugin.json.
public sealed record PluginInfo(string Id, string Name, string Version, string Description, string DllName);

// Загрузка плагинов в процесс клиента (до Main).
// Папка: %LOCALAPPDATA%\WizardLauncher\plugins\<id>\{ plugin.json, <dll>, ... }
public static class PluginLoader
{
    // Найти все плагины (по папкам с plugin.json).
    public static List<PluginInfo> Discover(string pluginsRoot)
    {
        var list = new List<PluginInfo>();
        if (!Directory.Exists(pluginsRoot))
            return list;

        foreach (var dir in Directory.EnumerateDirectories(pluginsRoot))
        {
            var manifestPath = Path.Combine(dir, "plugin.json");
            if (!File.Exists(manifestPath))
                continue;

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
                var root = doc.RootElement;
                var id = Str(root, "id") ?? Path.GetFileName(dir);
                list.Add(new PluginInfo(
                    id,
                    Str(root, "name") ?? id,
                    Str(root, "version") ?? "0.0.0",
                    Str(root, "description") ?? "",
                    Str(root, "entry") ?? id + ".dll"));
            }
            catch (JsonException)
            {
                // Битый plugin.json — папка пропускается (Discover не бросает).
            }
        }

        return list;
    }

    // Загрузить включённые плагины и вернуть список zip-монтажей
    // (порядок = порядок enabledIds: первый — приоритетнее).
    // Саму загрузку делает CheatLoader — один механизм на плагины и читы.
    public static List<string> LoadEnabled(
        string pluginsRoot,
        IEnumerable<string> enabledIds,
        Guid profileId,
        string profileName,
        Assembly clientAssembly,
        Action<string> log)
    {
        var paths = new List<string>();

        foreach (var id in enabledIds)
        {
            var dir = Path.Combine(pluginsRoot, id);
            var manifestPath = Path.Combine(dir, "plugin.json");
            if (!File.Exists(manifestPath))
            {
                log($"plugin {id}: нет plugin.json");
                continue;
            }

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
                var entry = Str(doc.RootElement, "entry") ?? id + ".dll";
                var dllPath = Path.Combine(dir, entry);
                if (!File.Exists(dllPath))
                {
                    log($"plugin {id}: нет файла {entry}");
                    continue;
                }

                paths.Add(dllPath);
            }
            catch (Exception ex)
            {
                // Битый manifest — плагин пропускается, остальные грузятся.
                log($"plugin {id}: error: {Short(ex)}");
            }
        }

        // Включённый plugin.json — уже явное согласие пользователя на этот плагин.
        return CheatLoader.LoadFiles(paths, profileId, profileName, clientAssembly, log,
            allowThirdParty: true);
    }

    private static string? Str(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string Short(Exception ex)
    {
        var message = ex.Message;
        return message.Length > 200 ? message[..200] : message;
    }
}
