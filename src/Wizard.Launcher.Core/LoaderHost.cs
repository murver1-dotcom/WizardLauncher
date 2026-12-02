// layer: game | responsibility: --loader entry — HWID patch, cheat and plugin loading, content backends, engine launch
using System.IO.Compression;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

namespace Wizard.Launcher;

public static class LoaderHost
{
    // Отдельный код: родитель должен отличить «патч HWID не встал» от прочих сбоев загрузчика (3).
    public const int PatchFailureExitCode = 5;

    private static bool ShutdownHooked;

    // Патч HWID необязателен: профиль может его выключить (WIZARD_PATCH=0).
    // При включённом патче неполный результат по-прежнему фатален — fail-closed.
    private static bool PatchEnabled =>
        !string.Equals(Environment.GetEnvironmentVariable("WIZARD_PATCH"), "0", StringComparison.Ordinal);

    /// <summary>
    /// Ставит HWID-патч, если профиль его не выключил. Exit — код выхода, когда патч
    /// обязателен и не встал; Patch — что встало, для маркера сессии.
    /// </summary>
    internal static (int? Exit, HwidPatch.HwidPatchResult? Patch) PatchStage(
        Assembly client, Func<string, Type?> resolver, Action<string> log, string logPath, Guid windowId)
    {
        if (!PatchEnabled)
        {
            log("HWID: патч выключен профилем (WIZARD_PATCH=0).");
            return (null, null);
        }

        HwidPatch.HwidPatchResult patch;
        try
        {
            patch = HwidPatch.Apply(client, resolver, log);
        }
        catch (Exception ex)
        {
            log($"HWID: патч не применён: {ex}");
            AppendLine(logPath, $"HWID: патч не применён: {ex}");
            // Отказ тоже виден в маркере: окно не стартует, но статус не должен врать.
            WriteMarker(windowId, null, false, null);
            return (PatchFailureExitCode, null);
        }

        if (!patch.Complete)
        {
            var reason = $"HWID: патч неполный — подключено {patch.Hooked} из {patch.Sites.Count} мест; окно не запускаем.";
            log(reason);
            AppendLine(logPath, reason);
            // Частичный результат доезжает до маркера (2/4), а не теряется вместе с выходом.
            WriteMarker(windowId, patch, false, null);
            return (PatchFailureExitCode, patch);
        }

        return (null, patch);
    }

    private static void AppendLine(string path, string message) =>
        // Тот же ротируемый лог, swallow-семантика остаётся у LogFile.
        LogFile.Append(path, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");

    /// <summary>
    /// Сводка окна для маркера. Пишется и на отказе, и при выключенном патче, чтобы статус не врал.
    /// </summary>
    internal static void WriteMarker(
        Guid windowId, HwidPatch.HwidPatchResult? patch, bool patchOff, CheatLoadResult? cheats,
        int queued = 0)
    {
        if (patchOff)
        {
            PatchStatus.Write(windowId, "off", 0, "skipped");
            return;
        }

        if (patch is null || !patch.Complete)
        {
            PatchStatus.Write(
                windowId,
                patch?.Hooked ?? 0,
                patch?.Sites.Count ?? HwidPatch.RequiredSites.Length,
                0,
                "changed",
                0,
                "HWID не пропатчен");
            return;
        }

        PatchStatus.Write(
            windowId,
            patch.Hooked,
            patch.Sites.Count,
            cheats?.Loaded ?? 0,
            cheats?.Integrity ?? "skipped",
            cheats?.Skipped ?? 0,
            cheats?.Reason,
            queued);
    }

    public static int Run(string[] args)
    {
        string? engineDir = null;
        string? contentZip = null;
        var engineArgs = new List<string>();
        var pass = false;
        for (var i = 1; i < args.Length; i++)
        {
            if (pass)
            {
                engineArgs.Add(args[i]);
                continue;
            }

            if (args[i] == "--")
            {
                pass = true;
                continue;
            }

            if (args[i] == "--engine-dir" && i + 1 < args.Length)
                engineDir = args[++i];
            else if (args[i] == "--content-zip" && i + 1 < args.Length)
                contentZip = args[++i];
        }

        var logPath = Path.Combine(engineDir ?? AppContext.BaseDirectory, "loader.log");
        AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
            LogFile.Append(logPath, (eventArgs.ExceptionObject?.ToString() ?? "unhandled") + Environment.NewLine);

        // Отдельный лог патчера: папка движка может быть только для чтения, а этот путь всегда наш.
        void PatchLog(string message)
        {
            var path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WizardLauncher",
                "logs",
                "patcher.log");
            LogFile.Append(path, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
        }

        static Func<string, Type?> ResolveClientType(Assembly client)
        {
            var cache = new Dictionary<string, Type?>(StringComparer.Ordinal);
            var referenced = client.GetReferencedAssemblies()
                .Where(name => name.Name == "Robust.Shared")
                .ToArray();

            return name =>
            {
                if (cache.TryGetValue(name, out var cached))
                    return cached;

                var type = client.GetType(name) ?? referenced
                    .Select(Assembly.Load)
                    .Select(assembly => assembly.GetType(name))
                    .FirstOrDefault(found => found != null);
                cache[name] = type;
                return type;
            };
        }

        try
        {
            if (string.IsNullOrWhiteSpace(engineDir) || !Directory.Exists(engineDir))
                throw new InvalidOperationException("Не передана папка движка.");

            var natives = IndexFiles(engineDir);
            AssemblyLoadContextResolver.Install(engineDir, natives);

            var loaderApiPath = Path.Combine(engineDir, "Robust.LoaderApi.dll");
            var clientPath = Path.Combine(engineDir, "Robust.Client.dll");
            if (!File.Exists(clientPath))
                throw new FileNotFoundException("В сборке движка нет Robust.Client.dll.", clientPath);

            var loaderApi = File.Exists(loaderApiPath)
                ? AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(loaderApiPath))
                : null;
            var client = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(clientPath));
            loaderApi ??= client.GetReferencedAssemblies()
                .Where(name => name.Name == "Robust.LoaderApi")
                .Select(Assembly.Load)
                .FirstOrDefault();
            if (loaderApi == null)
                throw new InvalidOperationException("Не найден Robust.LoaderApi.");

            // Патч HWID ставим до Main: клиент читает HWID при подключении к серверу,
            // поэтому подмена в реестре на 3 секунды после старта не работает.
            // Профиль с выключенным патчем (WIZARD_PATCH=0) шаг пропускает и стартует как есть.
            // При включённом патче неполный результат = реальный HWID уйдёт на сервер, поэтому
            // окно не запускаем.
            var profileId = Guid.TryParse(Environment.GetEnvironmentVariable("WIZARD_PROFILE_ID"), out var gid) ? gid : Guid.Empty;
            var profileName = Environment.GetEnvironmentVariable("WIZARD_PROFILE_NAME") ?? "";
            // Ключ маркера — окно. Старый родитель без WIZARD_WINDOW_ID деградирует на профиль.
            var windowId = Guid.TryParse(Environment.GetEnvironmentVariable("WIZARD_WINDOW_ID"), out var wid) && wid != Guid.Empty
                ? wid
                : profileId;

            var stage = PatchStage(client, ResolveClientType(client), PatchLog, logPath, windowId);
            if (stage.Exit is { } patchExit)
                return patchExit;
            var patch = stage.Patch;

            // Плагины — после HWID-патча, до Main. Список включённых — из env
            // WIZARD_PLUGINS (id через ';'); плохой плагин логируется и пропускается.
            var pluginRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WizardLauncher", "plugins");
            var enabledPlugins = (Environment.GetEnvironmentVariable("WIZARD_PLUGINS") ?? "")
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var pluginMounts = PluginLoader.LoadEnabled(pluginRoot, enabledPlugins, profileId, profileName, client, PatchLog);
            PatchLog($"plugins: включено {enabledPlugins.Length}, примонтировано {pluginMounts.Count}");

            // Читы — тот же момент, тот же механизм, но выбор идёт по id через каталог (env WIZARD_CHEATS).
            var enabledCheats = (Environment.GetEnvironmentVariable("WIZARD_CHEATS") ?? "")
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var cheatCatalog = CheatPaths.Catalog();
            cheatCatalog.Log = PatchLog;
            var droppedCheats = (Environment.GetEnvironmentVariable("WIZARD_CHEATS_DROPPED") ?? "")
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            // 0Harmony в процессе = GameController.cctor убивает окно. Глушим до загрузки,
            // если хоть один выбранный чит ссылается на Harmony или является GameClient-модулем.
            if (CheatLoader.AnyNeedsHarmony(cheatCatalog, enabledCheats))
            {
                ContentModuleSideload.InstallHarmonyResolver(PatchLog);
                ContentModuleSideload.MuteGameController(client, PatchLog);
            }

            var allowThirdParty = string.Equals(
                Environment.GetEnvironmentVariable("WIZARD_ALLOW_THIRD_PARTY"), "1", StringComparison.Ordinal);
            var cheats = CheatLoader.Load(cheatCatalog, enabledCheats, profileId, profileName, client,
                PatchLog, droppedCheats, allowThirdParty);
            PatchLog($"cheats: включено {enabledCheats.Length}, загружено {cheats.Loaded}, примонтировано {cheats.Mounts.Count}");
            // GameClient DLL (Cypher): хук TryLoadModules → InitMod. Ставится до Main.
            // Маркер пишется дважды: сейчас — «в очереди», а из postfix — реальный Loaded.
            ContentModuleSideload.Install(client, PatchLog,
                loaded => WriteMarker(windowId, patch, !PatchEnabled,
                    cheats with { Loaded = cheats.Loaded + loaded },
                    ContentModuleSideload.QueuedCount));

            // Маркер для вкладки «Граф»: родитель читает его из файла, env для этого не годится.
            // Выключенный патч — отдельное состояние «off», иначе он неотличим от 0/0.
            WriteMarker(windowId, patch, !PatchEnabled, cheats, ContentModuleSideload.QueuedCount);
            if (!ShutdownHooked)
            {
                ShutdownHooked = true;
                AppDomain.CurrentDomain.ProcessExit += (_, _) => CheatLoader.ShutdownAll(PatchLog);
            }

            var attributeType = loaderApi.GetType("Robust.LoaderApi.LoaderEntryPointAttribute")
                                ?? throw new InvalidOperationException("Нет LoaderEntryPointAttribute.");
            var attribute = client.GetCustomAttributes(attributeType, false).FirstOrDefault()
                            ?? throw new InvalidOperationException("На Robust.Client нет точки входа загрузчика.");
            var entryType = (Type?)attributeType.GetProperty("LoaderEntryPointType")?.GetValue(attribute)
                            ?? throw new InvalidOperationException("Точка входа пустая.");
            var entry = Activator.CreateInstance(entryType)
                        ?? throw new InvalidOperationException("Не удалось создать точку входа.");

            var fileApiType = Require(loaderApi, "Robust.LoaderApi.IFileApi");
            var mainArgsType = Require(loaderApi, "Robust.LoaderApi.IMainArgs");
            var engineApi = Glue.FileApi(fileApiType, new DirectoryBackend(engineDir));

            // Порядок монтирования важен: первый найденный файл побеждает.
            // Плагины ставим ПЕРЕД контентом сервера, чтобы наши текстуры
            // переопределяли серверные; остальное достаётся из контента сервера.
            var mountType = Require(loaderApi, "Robust.LoaderApi.ApiMount");
            object? mounts = null;
            void AddMountBackend(IFileBackend backend)
            {
                var api = Glue.FileApi(fileApiType, backend);
                var mount = Activator.CreateInstance(mountType, api, "/");
                if (mounts is null)
                {
                    var listType = typeof(List<>).MakeGenericType(mountType);
                    mounts = Activator.CreateInstance(listType);
                }
                mounts.GetType().GetMethod("Add")!.Invoke(mounts, [mount]);
            }

            // Ресурсы движка (шейдеры, шрифты движка) лежат в его каталоге корнем:
            // без этого клиент падает на /Shaders/Internal/*.
            AddMountBackend(new DirectoryBackend(engineDir));
            foreach (var zip in pluginMounts)
                AddMountBackend(new ZipBackend(zip));
            if (!string.IsNullOrWhiteSpace(contentZip) && File.Exists(contentZip))
                AddMountBackend(new ZipBackend(contentZip));

            var mainArgs = Glue.MainArgs(mainArgsType, engineArgs.ToArray(), engineApi, mounts);
            var main = entryType.GetMethod("Main")
                       ?? throw new InvalidOperationException("У точки входа нет Main.");
            main.Invoke(entry, [mainArgs]);
            return 0;
        }
        catch (Exception ex)
        {
            // Папка движка может быть только для чтения — LogFile сам глотает отказ.
            LogFile.Append(logPath, ex + Environment.NewLine);

            return 3;
        }
    }

    private static Type Require(Assembly assembly, string name) =>
        assembly.GetType(name) ?? throw new InvalidOperationException($"В движке нет типа {name}.");

    private static Dictionary<string, string> IndexFiles(string root)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}user_data{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                continue;
            map.TryAdd(Path.GetFileName(file), file);
        }

        return map;
    }
}

internal static class AssemblyLoadContextResolver
{
    private static Dictionary<string, string> _files = new(StringComparer.OrdinalIgnoreCase);
    private static string _engineDir = "";

    private static IEnumerable<string> NativeDirs()
    {
        yield return AppContext.BaseDirectory;
        yield return Path.Combine(AppContext.BaseDirectory, "runtimes", "win-x64", "native");
        if (!string.IsNullOrEmpty(_engineDir))
            yield return _engineDir;
    }

    public static void Install(string engineDir, Dictionary<string, string> files)
    {
        _engineDir = engineDir;
        _files = files;
        var nativeDir = Path.Combine(AppContext.BaseDirectory, "runtimes", "win-x64", "native");
        var search = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)
                     + Path.PathSeparator
                     + engineDir
                     + Path.PathSeparator
                     + (Directory.Exists(nativeDir) ? nativeDir + Path.PathSeparator : "")
                     + Environment.GetEnvironmentVariable("PATH");
        Environment.SetEnvironmentVariable("PATH", search);
        AssemblyLoadContext.Default.Resolving += (_, name) =>
        {
            if (string.IsNullOrEmpty(name.Name))
                return null;

            // Уже загружено (в т.ч. Content.* в ALC ModLoader) — отдаём ту же сборку,
            // иначе вторая копия в Default ломает приведения типов у читов.
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (string.Equals(asm.GetName().Name, name.Name, StringComparison.Ordinal))
                    return asm;
            }

            // Content.* принадлежит ModLoader — не сидлоадим в Default с диска движка.
            if (name.Name.StartsWith("Content.", StringComparison.Ordinal))
                return null;

            var path = Path.Combine(_engineDir, name.Name + ".dll");
            if (!File.Exists(path))
                return null;
            try
            {
                return AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
            }
            catch (Exception)
            {
                return null;
            }
        };
        AssemblyLoadContext.Default.ResolvingUnmanagedDll += (_, name) =>
        {
            foreach (var candidate in new[] { name, name + ".dll", name + ".exe" })
            {
                foreach (var dir in NativeDirs())
                {
                    var path = Path.Combine(dir, candidate);
                    if (File.Exists(path) && NativeLibrary.TryLoad(path, out var handle))
                        return handle;
                }

                if (_files.TryGetValue(candidate, out var indexed) && NativeLibrary.TryLoad(indexed, out var indexedHandle))
                    return indexedHandle;
            }

            return IntPtr.Zero;
        };
    }
}

public interface IFileBackend
{
    bool TryOpen(string path, out Stream? stream);
    IEnumerable<string> AllFiles { get; }
}

internal sealed class DirectoryBackend : IFileBackend
{
    private readonly string _root;

    public DirectoryBackend(string root) => _root = root;

    public bool TryOpen(string path, out Stream? stream)
    {
        var relative = Normalize(path);
        if (relative.StartsWith("user_data/", StringComparison.OrdinalIgnoreCase))
        {
            stream = null;
            return false;
        }

        var full = Path.GetFullPath(Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar)));
        // Префикс сравниваем вместе с разделителем, чтобы "C:\data" не совпал
        // с соседней папкой "C:\data-evil".
        var rootFull = Path.GetFullPath(_root);
        if (rootFull.Length == 0 || rootFull[^1] != Path.DirectorySeparatorChar)
            rootFull += Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
        {
            stream = null;
            return false;
        }

        stream = File.OpenRead(full);
        return true;
    }

    public IEnumerable<string> AllFiles =>
        Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(_root, file).Replace('\\', '/'))
            .Where(path => !path.StartsWith("user_data/", StringComparison.OrdinalIgnoreCase));

    private static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');
}

internal sealed class ZipBackend : IFileBackend
{
    private readonly ZipArchive _archive;
    private readonly object _gate = new();
    private readonly Dictionary<string, ZipArchiveEntry> _entries;

    public ZipBackend(string path)
    {
        _archive = new ZipArchive(File.OpenRead(path), ZipArchiveMode.Read, leaveOpen: false);
        _entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in _archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
                continue;
            _entries.TryAdd(entry.FullName.Replace('\\', '/').TrimStart('/'), entry);
        }
    }

    public bool TryOpen(string path, out Stream? stream)
    {
        var key = path.Replace('\\', '/').TrimStart('/');
        if (!_entries.TryGetValue(key, out var entry))
        {
            stream = null;
            return false;
        }

        var memory = new MemoryStream();
        lock (_gate)
        {
            using var zip = entry.Open();
            zip.CopyTo(memory);
        }

        memory.Position = 0;
        stream = memory;
        return true;
    }

    public IEnumerable<string> AllFiles => _entries.Keys;
}

public abstract class GlueBase
{
    public IFileBackend? Backend;
    public string[] Args = [];
    public object? FileApi;
    public object? Mounts;

    public bool TryOpen(string path, out Stream? stream)
    {
        if (Backend == null)
        {
            stream = null;
            return false;
        }

        return Backend.TryOpen(path, out stream);
    }

    public IEnumerable<string> AllFiles => Backend?.AllFiles ?? [];
}

internal static class Glue
{
    public static object FileApi(Type fileApiType, IFileBackend backend)
    {
        var type = Emit(fileApiType, "FileApi", static (tb, iface) =>
        {
            Implement(tb, iface.GetMethod("TryOpen")!, nameof(GlueBase.TryOpen));
            var getter = iface.GetProperty("AllFiles")?.GetGetMethod();
            if (getter != null)
                Implement(tb, getter, "get_" + nameof(GlueBase.AllFiles));
        });
        var obj = (GlueBase)Activator.CreateInstance(type)!;
        obj.Backend = backend;
        return obj;
    }

    public static object MainArgs(Type mainArgsType, string[] args, object fileApi, object? mounts)
    {
        var type = Emit(mainArgsType, "MainArgs", static (tb, iface) =>
        {
            foreach (var property in iface.GetProperties())
            {
                var getter = property.GetGetMethod();
                if (getter == null)
                    continue;
                switch (property.Name)
                {
                    case "Args":
                        ImplementField(tb, getter, nameof(GlueBase.Args), property.PropertyType);
                        break;
                    case "FileApi":
                        ImplementField(tb, getter, nameof(GlueBase.FileApi), property.PropertyType);
                        break;
                    case "ApiMounts":
                        ImplementField(tb, getter, nameof(GlueBase.Mounts), property.PropertyType);
                        break;
                    case "RedialApi":
                        ImplementNull(tb, getter);
                        break;
                }
            }
        });
        var obj = (GlueBase)Activator.CreateInstance(type)!;
        obj.Args = args;
        obj.FileApi = fileApi;
        obj.Mounts = mounts;
        return obj;
    }

    private static Type Emit(Type iface, string name, Action<TypeBuilder, Type> build)
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("Wizard.Glue." + name), AssemblyBuilderAccess.Run);
        var module = assembly.DefineDynamicModule("m");
        var type = module.DefineType(name, TypeAttributes.Public | TypeAttributes.Sealed, typeof(GlueBase));
        type.AddInterfaceImplementation(iface);
        build(type, iface);
        return type.CreateType()!;
    }

    private static void Implement(TypeBuilder type, MethodInfo ifaceMethod, string baseName)
    {
        var parameters = ifaceMethod.GetParameters().Select(p => p.ParameterType).ToArray();
        var method = type.DefineMethod(
            ifaceMethod.Name,
            MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.NewSlot,
            ifaceMethod.ReturnType,
            parameters);
        var il = method.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        for (var i = 1; i <= parameters.Length; i++)
            il.Emit(OpCodes.Ldarg, i);
        var target = typeof(GlueBase).GetMethod(baseName, parameters)
                     ?? typeof(GlueBase).GetProperty(baseName.StartsWith("get_") ? baseName[4..] : baseName)?.GetGetMethod()
                     ?? throw new MissingMethodException(baseName);
        il.Emit(OpCodes.Call, target);
        il.Emit(OpCodes.Ret);
        type.DefineMethodOverride(method, ifaceMethod);
    }

    private static void ImplementField(TypeBuilder type, MethodInfo getter, string fieldName, Type propertyType)
    {
        var method = type.DefineMethod(
            getter.Name,
            MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.NewSlot,
            propertyType,
            Type.EmptyTypes);
        var field = typeof(GlueBase).GetField(fieldName) ?? throw new MissingFieldException(fieldName);
        var il = method.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, field);
        if (field.FieldType != propertyType)
            il.Emit(OpCodes.Castclass, propertyType);
        il.Emit(OpCodes.Ret);
        type.DefineMethodOverride(method, getter);
    }

    private static void ImplementNull(TypeBuilder type, MethodInfo getter)
    {
        var method = type.DefineMethod(
            getter.Name,
            MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.NewSlot,
            getter.ReturnType,
            Type.EmptyTypes);
        var il = method.GetILGenerator();
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Ret);
        type.DefineMethodOverride(method, getter);
    }
}
