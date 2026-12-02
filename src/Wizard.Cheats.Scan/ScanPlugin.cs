// layer: game | responsibility: wizard-scan plugin — FrameUpdate hook → ScanWorker
using System.Reflection;
using MonoMod.RuntimeDetour;
using Robust.Client.Graphics;
using Robust.Shared.Timing;
using Wizard.PluginApi;

namespace Wizard.Cheats.Scan;

public sealed class ScanPlugin : IWizardPlugin
{
    public string Id => "wizard-scan";
    public string Name => "Wizard Scan (ECS/PVS log)";
    public string Version => "1.0.0";

    private Hook? _hook;
    private Action<string>? _log;

    public void Load(IPluginContext context)
    {
        _log = context.Log;
        ScanWorker.Bind(context.Log);
        try
        {
            var impl = typeof(Overlay).Assembly.GetType("Robust.Client.Graphics.OverlayManager", true)!;
            var method = impl.GetMethod("FrameUpdate", BindingFlags.Instance | BindingFlags.Public)!;
            var original = typeof(Action<,>).MakeGenericType(impl, typeof(FrameEventArgs));
            var detour = typeof(Action<,,>).MakeGenericType(original, impl, typeof(FrameEventArgs));
            var body = typeof(ScanPlugin).GetMethod(nameof(OnFrame), BindingFlags.Static | BindingFlags.NonPublic)!
                .MakeGenericMethod(impl);
            _hook = new Hook(method, Delegate.CreateDelegate(detour, body));
            _log("scan: waiting first frame · log=" + ScanWorker.LogPath);
        }
        catch (Exception ex)
        {
            _log($"scan: load failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    public void Shutdown()
    {
        try { ScanWorker.Shutdown(); } catch { /* ignore */ }
        _hook?.Dispose();
        _hook = null;
    }

    private static void OnFrame<T>(Action<T, FrameEventArgs> original, T self, FrameEventArgs args)
    {
        try { ScanWorker.OnFrame(); }
        catch (Exception ex) { ScanWorker.ReportOnce("frame", ex); }
        original(self, args);
    }
}
