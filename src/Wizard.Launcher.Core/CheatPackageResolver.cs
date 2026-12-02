// layer: game | responsibility: package-rooted fallback probing for managed and native dependencies
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

namespace Wizard.Launcher;

/// <summary>
/// Дополняет встроенный <c>Assembly.LoadFrom</c>: он сам ищет managed-зависимости рядом с entry,
/// но не заглядывает в <c>lib\</c>, не различает регистр имён файлов и не грузит нативные DLL
/// из <c>runtimes\win-x64\native\</c>. Это резолвер-фолбэк, а не замена LoadFrom (C0).
/// </summary>
public static class CheatPackageResolver
{
    private static readonly string[] ManagedDirs = ["", "lib"];
    private static readonly string[] NativeDirs = ["", "runtimes", "runtimes/win-x64/native"];

    // Эти сборки обязаны быть одной на процесс: вторая копия ломает identity и is/as для MonoMod/Harmony.
    private static readonly string[] SharedPrefixes =
    [
        "Robust.", "Content.", "MonoMod", "Wizard.PluginApi", "0Harmony", "HarmonyLib"
    ];

    private static readonly HashSet<string> Installed = new(StringComparer.OrdinalIgnoreCase);

    public static string? ProbeManaged(string root, AssemblyName name)
    {
        var simple = name.Name;
        if (string.IsNullOrWhiteSpace(simple)
            || SharedPrefixes.Any(p => simple.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
            return null;

        try
        {
            foreach (var rel in ManagedDirs)
            {
                var dir = Path.Combine(root, rel);
                if (!Directory.Exists(dir))
                    continue;

                foreach (var file in Directory.EnumerateFiles(dir, "*.dll"))
                {
                    if (string.Equals(Path.GetFileNameWithoutExtension(file), simple,
                            StringComparison.OrdinalIgnoreCase))
                        return Path.GetFullPath(file);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Пакет мог исчезнуть или быть занятым — один пропущенный резолв не роняет игру.
        }

        return null;
    }

    public static string? ProbeNative(string root, string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        var file = name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? name : name + ".dll";
        try
        {
            foreach (var rel in NativeDirs)
            {
                var candidate = Path.Combine(
                    root, rel.Replace('/', Path.DirectorySeparatorChar), file);
                if (File.Exists(candidate))
                    return Path.GetFullPath(candidate);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // См. ProbeManaged.
        }

        return null;
    }

    /// <summary>
    /// Ставит обработчики на процесс один раз на корень пакета. Остаются на весь процесс:
    /// зависимости могут резолвиться лениво при JIT, уже после InitMod (first-loaded-wins).
    /// </summary>
    public static void Install(CheatPackage package, Action<string> log)
    {
        lock (Installed)
        {
            if (!Installed.Add(package.Root))
                return;
        }

        AppDomain.CurrentDomain.AssemblyResolve += (_, args) =>
        {
            var path = ProbeManaged(package.Root, new AssemblyName(args.Name));
            if (path is null)
                return null;

            log($"package {package.Id}: managed ← {Path.GetFileName(path)}");
            return Assembly.LoadFrom(path);
        };

        AssemblyLoadContext.Default.ResolvingUnmanagedDll += (_, name) =>
        {
            var path = ProbeNative(package.Root, name);
            if (path is null)
                return IntPtr.Zero;

            log($"package {package.Id}: native ← {Path.GetFileName(path)}");
            return NativeLibrary.TryLoad(path, out var handle) ? handle : IntPtr.Zero;
        };
    }
}
