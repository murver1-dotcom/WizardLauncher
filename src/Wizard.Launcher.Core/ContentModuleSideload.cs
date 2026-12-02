// layer: game | responsibility: sideload GameClient content modules (e.g. CypherClient) via InitMod
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using MonoMod.RuntimeDetour;

namespace Wizard.Launcher;

/// <summary>
/// Чужие DLL вида <c>EntryPoint : GameClient</c> (CypherClient) нельзя грузить через ALC читов:
/// им нужен <c>BaseModLoader.InitMod</c> после <c>TryLoadModules</c>, как у Marsey Subverse.
/// </summary>
public interface IModuleInstaller
{
    bool Install(Assembly assembly);
}

internal sealed record QueuedModule(string EntryPath, string Root, string Id);

internal sealed class RobustModuleInstaller(object instance, MethodInfo initMod) : IModuleInstaller
{
    public bool Install(Assembly assembly)
    {
        initMod.Invoke(instance, [assembly]);
        return true;
    }
}

public static class ContentModuleSideload
{
    private static readonly object Gate = new();
    private static readonly List<QueuedModule> Queued = [];
    private static readonly List<Hook> Hooks = [];
    private static Action<string>? _log;
    private static Action<int>? _onInstalled;
    private static int _loadedCount;
    private static bool _resolvingInstalled;
    private static bool _cctorMuted;

    private delegate bool TryLoadModulesOrig(object self, object? paths);
    private delegate bool TryLoadModulesHook(TryLoadModulesOrig orig, object self, object? paths);

    /// <summary>PE без загрузки: есть ли тип с базой GameClient.</summary>
    public static bool IsGameClientModule(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata)
                return false;

            var reader = pe.GetMetadataReader();
            foreach (var handle in reader.TypeDefinitions)
            {
                var type = reader.GetTypeDefinition(handle);
                if (type.BaseType.IsNil)
                    continue;
                if (IsEngineGameClient(reader, type.BaseType))
                    return true;
            }
        }
        catch (Exception)
        {
            return false;
        }

        return false;
    }

    /// <summary>Очередь модулей с корнем пакета: резолвер знает, где искать зависимости.</summary>
    public static void Queue(CheatPackage package)
    {
        var full = Path.GetFullPath(package.EntryPath);
        lock (Gate)
        {
            if (!Queued.Any(m => string.Equals(m.EntryPath, full, StringComparison.OrdinalIgnoreCase)))
                Queued.Add(new QueuedModule(full, package.Root, package.Id));
        }
    }

    /// <summary>Совместимость со старыми вызовами по пути (пакет без манифеста).</summary>
    public static void Queue(string path) =>
        Queue(CheatPackage.FromSingleFile(path));

    public static int QueuedCount
    {
        get { lock (Gate) return Queued.Count; }
    }

    public static int LoadedCount
    {
        get { lock (Gate) return _loadedCount; }
    }

    /// <summary>Сброс состояния между тестами. В рабочем процессе не вызывается.</summary>
    public static void Clear()
    {
        lock (Gate)
        {
            Queued.Clear();
            _loadedCount = 0;
            _onInstalled = null;
        }
    }

    /// <summary>
    /// Ставит postfix на ModLoader.TryLoadModules. Вызывать после HWID-патча, до Main.
    /// </summary>
    public static void Install(Assembly clientAssembly, Action<string> log, Action<int>? onInstalled = null)
    {
        lock (Gate)
        {
            _log = log;
            _onInstalled = onInstalled;
            _loadedCount = 0;
            EnsureHarmonyResolver();

            // GameController.cctor убивает процесс при сборке с именем 0Harmony.
            // Cypher и старые Harmony-читы тянут 0Harmony — глушим cctor до Main,
            // иначе окно падает. Мьют идемпотентен: LoaderHost может поставить его
            // ещё до загрузки читов, когда чит ссылается на Harmony.
            MuteGameControllerLocked(clientAssembly, log);

            if (Queued.Count == 0)
                return;

            foreach (var hook in Hooks)
            {
                // Мьют cctor не снимаем: он нужен на весь процесс.
                if (hook == _cctorHook)
                    continue;
                try { hook.Dispose(); } catch { /* ignore */ }
            }

            Hooks.RemoveAll(hook => hook != _cctorHook);

            // TryLoadModules живёт на ModLoader; InitMod — на BaseModLoader.
            var tryLoadType = FindType(clientAssembly, "Robust.Shared.ContentPack.ModLoader");
            var tryLoad = tryLoadType?.GetMethod(
                "TryLoadModules",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (tryLoad is null)
            {
                log("content-module: TryLoadModules не найден.");
                return;
            }

            try
            {
                var hook = new Hook(tryLoad, new TryLoadModulesHook(OnTryLoadModules));
                Hooks.Add(hook);
                log($"content-module: хук TryLoadModules, в очереди {Queued.Count}.");
            }
            catch (Exception ex)
            {
                log($"content-module: не удалось хукнуть TryLoadModules: {ex.Message}");
            }
        }
    }

    private delegate void CctorOrig();
    private delegate void CctorHook(CctorOrig orig);

    private static Hook? _cctorHook;

    /// <summary>
    /// Заглушить GameController.cctor до загрузки читов. Нужно, когда включённый чит
    /// ссылается на 0Harmony: сам факт загрузки такой сборки роняет окно через cctor.
    /// </summary>
    public static void MuteGameController(Assembly clientAssembly, Action<string> log)
    {
        lock (Gate)
        {
            _log = log;
            MuteGameControllerLocked(clientAssembly, log);
        }
    }

    private static bool MuteGameControllerLocked(Assembly clientAssembly, Action<string> log)
    {
        if (_cctorMuted)
            return true;
        if (!TryMuteGameControllerCctor(clientAssembly, log))
        {
            log("content-module: не удалось заглушить GameController.cctor — Cypher может уронить окно.");
            return false;
        }

        _cctorMuted = true;
        return true;
    }

    private static bool TryMuteGameControllerCctor(Assembly clientAssembly, Action<string> log)
    {
        try
        {
            var gc = FindType(clientAssembly, "Robust.Client.GameController");
            var cctor = gc?.TypeInitializer;
            if (cctor is null)
                return false;

            // Prefix: не вызываем orig — анти-Harmony цикл не стартует. Остальной init GameController
            // идёт в instance ctor / Initialize; Marsey так же глушит весь static ctor.
            var hook = new Hook(cctor, new CctorHook(_ => { }));
            Hooks.Add(hook);
            _cctorHook = hook;
            log("content-module: GameController.cctor заглушен (нужен для 0Harmony/Cypher).");
            return true;
        }
        catch (Exception ex)
        {
            log($"content-module: mute GameController.cctor failed: {ex.Message}");
            return false;
        }
    }

    private static bool OnTryLoadModules(TryLoadModulesOrig orig, object self, object? paths)
    {
        var ok = orig(self, paths);
        try
        {
            Sideload(self);
        }
        catch (Exception ex)
        {
            _log?.Invoke($"content-module: sideload error: {Trim(ex)}");
        }

        return ok;
    }

    private static void Sideload(object modLoaderInstance)
    {
        lock (Gate)
        {
            if (Queued.Count == 0)
                return;
        }

        var initMod = modLoaderInstance.GetType().GetMethod(
                          "InitMod",
                          BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                          binder: null,
                          types: [typeof(Assembly)],
                          modifiers: null)
                      ?? modLoaderInstance.GetType().BaseType?.GetMethod(
                          "InitMod",
                          BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                          binder: null,
                          types: [typeof(Assembly)],
                          modifiers: null);

        if (initMod is null)
        {
            _log?.Invoke("content-module: InitMod не найден на экземпляре ModLoader.");
            return;
        }

        InstallModules(new RobustModuleInstaller(modLoaderInstance, initMod), _log ?? (_ => { }));
    }

    /// <summary>
    /// Установка очереди через тестовый seam. Возвращает честное число успешных InitMod —
    /// заqueued, но не установленный модуль загруженным не считается (C3).
    /// </summary>
    public static void InstallModules(IModuleInstaller installer, Action<string> log)
    {
        List<QueuedModule> snapshot;
        Action<int>? callback;
        lock (Gate)
        {
            snapshot = [.. Queued];
            callback = _onInstalled;
            _loadedCount = 0;
        }

        var ok = 0;
        foreach (var module in snapshot)
        {
            var file = Path.GetFileName(module.EntryPath);
            try
            {
                if (!File.Exists(module.EntryPath))
                {
                    log($"content-module {file}: нет файла");
                    continue;
                }

                // Фолбэк на lib\ и нативные DLL. Root-level managed уже покрыт LoadFrom.
                CheatPackageResolver.Install(
                    new CheatPackage(module.Id, module.EntryPath, module.Root, "gameclient", true, null), log);

                // C0: именно LoadFrom регистрирует AppDomain.AssemblyResolve и ищет зависимости
                // в папке entry — это и есть «поддержка папки» у Муси. Не менять на LoadFromAssemblyPath.
                var assembly = Assembly.LoadFrom(module.EntryPath);
                if (!installer.Install(assembly))
                {
                    log($"content-module {file}: InitMod вернул false");
                    continue;
                }

                ok++;
                log($"content-module {file}: InitMod ok ({assembly.GetName().Name})");
            }
            catch (Exception ex)
            {
                log($"content-module {file}: InitMod error: {Trim(ex)}");
            }
        }

        lock (Gate)
            _loadedCount = ok;
        log($"content-module: успешно {ok} из {snapshot.Count}");
        callback?.Invoke(ok);
    }

    /// <summary>Резолвер 0Harmony из папки читов. Нужен до загрузки Harmony-читов.</summary>
    public static void InstallHarmonyResolver(Action<string> log)
    {
        lock (Gate)
            _log = log;
        EnsureHarmonyResolver();
    }

    private static void EnsureHarmonyResolver()
    {
        if (_resolvingInstalled)
            return;
        _resolvingInstalled = true;

        AppDomain.CurrentDomain.AssemblyResolve += (_, args) =>
        {
            var name = new AssemblyName(args.Name).Name;
            if (!string.Equals(name, "0Harmony", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(name, "HarmonyLib", StringComparison.OrdinalIgnoreCase))
                return null;

            foreach (var candidate in HarmonyCandidates())
            {
                if (!File.Exists(candidate))
                    continue;
                try
                {
                    _log?.Invoke($"content-module: 0Harmony ← {candidate}");
                    return Assembly.LoadFrom(candidate);
                }
                catch
                {
                    // try next
                }
            }

            return null;
        };
    }

    private static IEnumerable<string> HarmonyCandidates()
    {
        lock (Gate)
        {
            foreach (var module in Queued)
            {
                var dir = Path.GetDirectoryName(module.EntryPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    yield return Path.Combine(dir, "0Harmony.dll");
                    yield return Path.Combine(dir, "HarmonyLib.dll");
                }
            }
        }

        // Только папка читов — никогда рядом с exe (GameController убивает процесс).
        yield return Path.Combine(CheatPaths.Folder, "0Harmony.dll");
    }

    private static Type? FindType(Assembly client, string name) =>
        client.GetType(name)
        ?? AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType(name))
            .FirstOrDefault(t => t is not null)
        ?? Type.GetType(name);

    /// <summary>
    /// Настоящий базовый тип — Robust.Shared.ContentPack.GameClient, а не просто «GameClient»:
    /// проверяем namespace, иначе любая одноимённая сборка попадёт в InitMod-маршрут.
    /// </summary>
    private static bool IsEngineGameClient(MetadataReader reader, EntityHandle handle)
    {
        string? ns;
        string? name;
        switch (handle.Kind)
        {
            case HandleKind.TypeReference:
                var reference = reader.GetTypeReference((TypeReferenceHandle)handle);
                ns = reader.GetString(reference.Namespace);
                name = reader.GetString(reference.Name);
                break;
            case HandleKind.TypeDefinition:
                var definition = reader.GetTypeDefinition((TypeDefinitionHandle)handle);
                ns = reader.GetString(definition.Namespace);
                name = reader.GetString(definition.Name);
                break;
            default:
                return false;
        }

        return ns == "Robust.Shared.ContentPack" && name == "GameClient";
    }

    private static string Trim(Exception ex)
    {
        var message = ex.GetBaseException().Message;
        return message.Length > 240 ? message[..240] : message;
    }
}
