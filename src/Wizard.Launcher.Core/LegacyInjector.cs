// layer: game | responsibility: legacy MarseyLoader-style injector — Harmony PatchAll + Bootstrap entry for foreign DLLs
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Wizard.Launcher;

/// <summary>
/// Альтернативный («старый») инжектор в духе MarseyLoader: чужой DLL грузится в процесс,
/// его Harmony-патчи применяются через PatchAll, затем вызывается статическая точка входа
/// (Bootstrap.Attach / Load / Init / Start). GameClient-модули (CypherClient) уходят в
/// <see cref="ContentModuleSideload"/> — тот же InitMod-путь, что у Marsey Subverse.
/// </summary>
public static class LegacyInjector
{
    private static readonly string[] EntryTypeNames = ["Bootstrap", "EntryPoint", "Loader", "Plugin"];
    private static readonly string[] EntryMethodNames = ["Attach", "Load", "Init", "Initialize", "Start", "Main"];

    /// <summary>Понадобится ли 0Harmony: ссылка в PE или файл рядом с DLL.</summary>
    public static bool NeedsHarmony(string path)
    {
        try
        {
            if (ContentModuleSideload.IsGameClientModule(path))
                return true;

            var dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir)
                && (File.Exists(Path.Combine(dir, "0Harmony.dll"))
                    || File.Exists(Path.Combine(dir, "HarmonyLib.dll"))))
                return true;

            return References(path, "0Harmony") || References(path, "HarmonyLib");
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Попытка инжекта уже загруженной сборки. false — у DLL нет ни Harmony-патчей,
    /// ни точки входа: её не за что держать в процессе.
    /// </summary>
    public static bool TryInject(Assembly assembly, Type[] types, string label, Action<string> log)
    {
        var patched = 0;
        try
        {
            patched = PatchAll(assembly, types, log);
        }
        catch (Exception ex)
        {
            log($"legacy {label}: Harmony не применился: {Short(ex)}");
        }

        var entry = false;
        try
        {
            entry = InvokeEntry(types, log, label);
        }
        catch (Exception ex)
        {
            log($"legacy {label}: entry error: {Short(ex)}");
        }

        if (patched == 0 && !entry)
            return false;

        log($"legacy {label}: старый инжектор — Harmony {patched}, entry {(entry ? "вызван" : "нет")}");
        return true;
    }

    private static int PatchAll(Assembly assembly, Type[] types, Action<string> log)
    {
        var harmonyType = AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType("HarmonyLib.Harmony"))
            .FirstOrDefault(t => t is not null);
        if (harmonyType is null)
            return 0;

        var patchCount = types.Count(t => t.GetCustomAttributes(inherit: false)
            .Any(a => a.GetType().Name is "HarmonyPatch" or "HarmonyPatchAll"));
        if (patchCount == 0)
            return 0;

        var harmony = Activator.CreateInstance(harmonyType, "wizard.legacy");
        var patchAll = harmonyType.GetMethod("PatchAll", [typeof(Assembly)])
                       ?? harmonyType.GetMethod("PatchAll", Type.EmptyTypes);
        if (patchAll is null)
            return 0;

        patchAll.Invoke(harmony, patchAll.GetParameters().Length == 0 ? null : [assembly]);
        log($"legacy {Path.GetFileName(assembly.Location)}: PatchAll ({patchCount} типов с [HarmonyPatch])");
        return patchCount;
    }

    private static bool InvokeEntry(Type[] types, Action<string> log, string label)
    {
        foreach (var typeName in EntryTypeNames)
        {
            foreach (var type in types.Where(t => string.Equals(t.Name, typeName, StringComparison.Ordinal)))
            {
                foreach (var method in type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (!EntryMethodNames.Contains(method.Name, StringComparer.Ordinal)
                        || method.GetParameters().Length != 0)
                        continue;

                    method.Invoke(null, null);
                    log($"legacy {label}: {type.Name}.{method.Name}()");
                    return true;
                }
            }
        }

        return false;
    }

    private static bool References(string path, string name)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata)
                return false;

            var reader = pe.GetMetadataReader();
            foreach (var handle in reader.AssemblyReferences)
            {
                var reference = reader.GetAssemblyReference(handle);
                if (string.Equals(reader.GetString(reference.Name), name, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch
        {
            // Не PE или файл занят — считаем, что ссылки нет.
        }

        return false;
    }

    private static string Short(Exception ex)
    {
        var message = ex.GetBaseException().Message;
        return message.Length > 240 ? message[..240] : message;
    }
}
