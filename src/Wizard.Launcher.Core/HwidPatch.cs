// layer: game | responsibility: detours on the four HWID sites, fail-closed when a site is not hooked
using System.Reflection;
using MonoMod.RuntimeDetour;

namespace Wizard.Launcher;

// Патч HWID в процессе клиента: подменяет BasicHWId.GetLegacy/GetModern и DummyHWId (Robust.Shared).
// Harmony здесь не используется специально: GameController ищет сборку с именем "0Harmony"
// и убивает процесс, а MonoMod такой строки не содержит.
//
// Легаси-значение уходит игровому серверу, modern — auth-серверу; поэтому закрываются оба.
// Если хоть одно из четырёх мест не удалось перехватить, результат неполный и окно
// запускать нельзя: иначе сервер увидит реальный HWID машины.
public static class HwidPatch
{
    private delegate byte[] OrigGetHwid(object self);
    private delegate byte[] HookGetHwid(OrigGetHwid orig, object self);

    public static readonly (string TypeName, string Method)[] RequiredSites =
    [
        ("Robust.Client.HWId.BasicHWId", "GetLegacy"),
        ("Robust.Client.HWId.BasicHWId", "GetModern"),
        ("Robust.Shared.Network.DummyHWId", "GetLegacy"),
        ("Robust.Shared.Network.DummyHWId", "GetModern")
    ];

    private static readonly List<Hook> Hooks = [];
    private static readonly object Gate = new();
    private static byte[]? _hwid;
    private static Action<string>? _log;

    public sealed record HwidPatchSite(string TypeName, string Method, bool Hooked, string? OriginalHex);

    public sealed class HwidPatchResult
    {
        public HwidPatchResult(string appliedHex, IReadOnlyList<HwidPatchSite> sites)
        {
            AppliedHex = appliedHex;
            Sites = sites;
        }

        public string AppliedHex { get; }
        public IReadOnlyList<HwidPatchSite> Sites { get; }
        public int Hooked => Sites.Count(site => site.Hooked);
        public bool Complete => Hooked == Sites.Count;
    }

    public static HwidPatchResult Apply(Assembly clientAssembly, Action<string> log) =>
        Apply(clientAssembly, null, log);

    public static HwidPatchResult Apply(Assembly clientAssembly, Func<string, Type?>? resolver, Action<string> log)
    {
        lock (Gate)
        {
            UnhookAllLocked();
            _log = log;

            var sites = RequiredSites
                .Select(site => new MutableSite(site.TypeName, site.Method))
                .ToList();

            var hex = Environment.GetEnvironmentVariable("WIZARD_HWID");
            if (string.IsNullOrWhiteSpace(hex))
            {
                log("HWID: WIZARD_HWID не задан, патч неполный.");
                return Result("", sites);
            }

            if (!Hwid.Validate(hex))
            {
                log("HWID: WIZARD_HWID невалиден (нужно 64 hex-символа), патч неполный.");
                return Result("", sites);
            }

            var appliedHex = hex.Trim().ToLowerInvariant();
            _hwid = Hwid.ToBytes(appliedHex);
            log($"HWID: профиль {SecretMask.Hwid(appliedHex)}, ставлю патч.");

            var instances = new Dictionary<Type, object?>();
            foreach (var site in sites)
            {
                var type = Resolve(resolver, clientAssembly, site.TypeName);
                if (type == null)
                {
                    log($"HWID: тип {site.TypeName} не найден — {site.TypeName}.{site.Method} не перехвачен.");
                    continue;
                }

                var method = type.GetMethod(site.Method, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (method == null || method.ReturnType != typeof(byte[]))
                {
                    log($"HWID: метод {site.TypeName}.{site.Method} не найден или не byte[].");
                    continue;
                }

                site.OriginalHex = ReadOriginal(type, method, instances);
                if (!Install(type, method, site))
                    continue;

                site.Hooked = true;
            }

            var result = Result(appliedHex, sites);
            log($"HWID: патч применён к {result.Hooked} из {result.Sites.Count} мест.");
            return result;
        }
    }

    public static void UnhookAll()
    {
        lock (Gate)
            UnhookAllLocked();
    }

    private static void UnhookAllLocked()
    {
        foreach (var hook in Hooks)
        {
            try { hook.Dispose(); }
            catch (Exception ex) { _log?.Invoke($"HWID: не удалось снять хук: {ex.Message}"); }
        }

        Hooks.Clear();
        _hwid = null;
    }

    private static HwidPatchResult Result(string appliedHex, List<MutableSite> sites) =>
        new(appliedHex, sites.Select(site => new HwidPatchSite(site.TypeName, site.Method, site.Hooked, site.OriginalHex)).ToList());

    private static Type? Resolve(Func<string, Type?>? resolver, Assembly client, string typeName)
    {
        if (resolver != null)
            return resolver(typeName);

        return client.GetType(typeName)
               ?? AppDomain.CurrentDomain.GetAssemblies()
                   .Select(assembly => assembly.GetType(typeName))
                   .FirstOrDefault(type => type != null);
    }

    // Реальное значение читаем до установки хука: строка в логе — доказательство подмены.
    private static string? ReadOriginal(Type type, MethodInfo method, Dictionary<Type, object?> instances)
    {
        try
        {
            if (!instances.TryGetValue(type, out var instance))
            {
                instance = Activator.CreateInstance(type, nonPublic: true);
                instances[type] = instance;
            }

            if (instance == null)
                return null;
            var raw = (byte[]?)method.Invoke(instance, null);
            var hex = raw == null ? "null" : SecretMask.Hwid(Hwid.ToHex(raw));
            _log?.Invoke($"HWID: реальный {type.FullName}.{method.Name} до патча = {hex}");
            return hex;
        }
        catch (Exception ex)
        {
            _log?.Invoke($"HWID: не удалось прочитать {type.FullName}.{method.Name}: {ex.Message}");
            return null;
        }
    }

    private static bool Install(Type type, MethodInfo method, MutableSite site)
    {
        var legacy = site.Method == "GetLegacy";
        try
        {
            var hook = legacy
                ? new Hook(method, new HookGetHwid((orig, self) => LegacyHook(orig, self, site)))
                : new Hook(method, new HookGetHwid((orig, self) => ModernHook(orig, self, site)));
            Hooks.Add(hook);
            _log?.Invoke($"HWID: патч на {site.TypeName}.{site.Method} установлен.");
            return true;
        }
        catch (Exception ex)
        {
            _log?.Invoke($"HWID: не удалось поставить патч на {site.TypeName}.{site.Method}: {ex.Message}");
            return false;
        }
    }

    private static byte[] LegacyHook(OrigGetHwid orig, object self, MutableSite site)
    {
        var hwid = _hwid;
        if (hwid == null)
            return orig(self);
        var original = orig(self);
        _log?.Invoke($"HWID: {site.TypeName}.{site.Method}: оригинал {SecretMask.Hwid(Hwid.ToHex(original))}, подставлено {SecretMask.Hwid(Hwid.ToHex(hwid))}.");
        return (byte[])hwid.Clone();
    }

    private static byte[] ModernHook(OrigGetHwid orig, object self, MutableSite site)
    {
        var hwid = _hwid;
        if (hwid == null)
            return orig(self);
        var original = orig(self);
        _log?.Invoke($"HWID: {site.TypeName}.{site.Method}: оригинал {SecretMask.Hwid(Hwid.ToHex(original))}, подставлено {SecretMask.Hwid(Hwid.ToHex(hwid))}.");
        // Modern HWID у Robust: ведущий ноль + 32 байта (33 байта всего).
        var result = new byte[hwid.Length + 1];
        Buffer.BlockCopy(hwid, 0, result, 1, hwid.Length);
        return result;
    }

    private sealed class MutableSite
    {
        public MutableSite(string typeName, string method)
        {
            TypeName = typeName;
            Method = method;
        }

        public string TypeName { get; }
        public string Method { get; }
        public bool Hooked { get; set; }
        public string? OriginalHex { get; set; }
    }
}
