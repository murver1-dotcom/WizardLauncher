// layer: game | responsibility: resolve live client types/methods by name (Cypher-style soft seams)
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.Loader;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;

namespace Wizard.Cheats.Melee.Seams;

/// <summary>
/// Runtime type/method lookup against assemblies already loaded in the game process.
/// Missing targets return null — never throw (fork portability).
/// </summary>
internal static class LiveSeam
{
    private static readonly ConcurrentDictionary<string, Type?> Types = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, MethodInfo?> Methods = new(StringComparer.Ordinal);
    private static Assembly[]? _assemblies;
    private static long _assembliesAt;

    public static Type? Type(string fullName)
    {
        if (string.IsNullOrWhiteSpace(fullName))
            return null;
        return Types.GetOrAdd(fullName, static name => FindType(name));
    }

    /// <summary>First matching type among aliases (fork renames / moved namespaces).</summary>
    public static Type? TypeAny(params string[] fullNames)
    {
        foreach (var name in fullNames)
        {
            var t = Type(name);
            if (t is not null)
                return t;
        }

        return null;
    }

    public static bool HasComponentAny(IEntityManager ent, EntityUid uid, params string[] componentFullNames)
    {
        foreach (var name in componentFullNames)
        {
            if (HasComponent(ent, uid, name))
                return true;
        }

        return false;
    }

    public static MethodInfo? Method(string typeName, string methodName, int paramCount = -1)
    {
        var key = paramCount < 0 ? $"{typeName}::{methodName}" : $"{typeName}::{methodName}/{paramCount}";
        return Methods.GetOrAdd(key, _ =>
        {
            var t = Type(typeName);
            if (t is null)
                return null;
            foreach (var m in t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (!string.Equals(m.Name, methodName, StringComparison.Ordinal))
                    continue;
                if (paramCount >= 0 && m.GetParameters().Length != paramCount)
                    continue;
                return m;
            }

            return null;
        });
    }

    public static bool HasComponent(IEntityManager ent, EntityUid uid, string componentFullName)
    {
        var t = Type(componentFullName);
        if (t is null)
            return false;
        try
        {
            return ent.HasComponent(uid, t);
        }
        catch
        {
            return false;
        }
    }

    public static bool TryGetComponent(IEntityManager ent, EntityUid uid, string componentFullName, out object? component)
    {
        component = null;
        var t = Type(componentFullName);
        if (t is null)
            return false;
        try
        {
            if (!ent.TryGetComponent(uid, t, out var box) || box is null)
                return false;
            component = box;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static object? GetProp(object target, string name)
    {
        var p = target.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        return p?.GetValue(target);
    }

    public static T GetProp<T>(object target, string name, T fallback = default!)
    {
        try
        {
            var v = GetProp(target, name);
            if (v is T typed)
                return typed;
            if (v is null)
                return fallback;
            return (T)Convert.ChangeType(v, typeof(T));
        }
        catch
        {
            return fallback;
        }
    }

    public static void Invalidate()
    {
        Types.Clear();
        Methods.Clear();
        _assemblies = null;
    }

    private static Type? FindType(string fullName)
    {
        foreach (var asm in SnapshotAssemblies())
        {
            try
            {
                var t = asm.GetType(fullName, throwOnError: false, ignoreCase: false);
                if (t is not null)
                    return t;
            }
            catch
            {
                // skip bad assemblies
            }
        }

        return null;
    }

    private static Assembly[] SnapshotAssemblies()
    {
        var now = Environment.TickCount64;
        if (_assemblies is { } cached && now - _assembliesAt < 5000)
            return cached;

        var list = new List<Assembly>(64);
        try
        {
            foreach (var asm in AssemblyLoadContext.Default.Assemblies)
                list.Add(asm);
        }
        catch
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                list.Add(asm);
        }

        // Also walk IoC entity manager assembly graph if present.
        try
        {
            if (IoCManager.Instance is not null)
            {
                var ent = IoCManager.Resolve<IEntityManager>();
                list.Add(ent.GetType().Assembly);
            }
        }
        catch
        {
            // IoC not ready
        }

        _assemblies = list.Distinct().ToArray();
        _assembliesAt = now;
        return _assemblies;
    }
}
