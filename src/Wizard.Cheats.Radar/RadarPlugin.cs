// layer: game | responsibility: wizard-radar plugin — FrameUpdate → RadarIngestWorker
using System.Reflection;
using MonoMod.RuntimeDetour;
using Robust.Client.Graphics;
using Robust.Shared.Timing;
using Wizard.PluginApi;

namespace Wizard.Cheats.Radar;

public sealed class RadarPlugin : IWizardPlugin
{
    public string Id => "wizard-radar";
    public string Name => "Wizard Radar (ingest)";
    public string Version => "1.0.0";

    private Hook? _hook;
    private Action<string>? _log;

    public void Load(IPluginContext context)
    {
        _log = context.Log;
        RadarIngestWorker.Bind(context.Log);
        try
        {
            var impl = typeof(Overlay).Assembly.GetType("Robust.Client.Graphics.OverlayManager", true)!;
            var method = impl.GetMethod("FrameUpdate", BindingFlags.Instance | BindingFlags.Public)!;
            var original = typeof(Action<,>).MakeGenericType(impl, typeof(FrameEventArgs));
            var detour = typeof(Action<,,>).MakeGenericType(original, impl, typeof(FrameEventArgs));
            var body = typeof(RadarPlugin).GetMethod(nameof(OnFrame), BindingFlags.Static | BindingFlags.NonPublic)!
                .MakeGenericMethod(impl);
            _hook = new Hook(method, Delegate.CreateDelegate(detour, body));
            _log("radar: waiting first frame · ingest=" + (RadarIngestWorker.IngestUrl ?? "(unset)"));
        }
        catch (Exception ex)
        {
            _log($"radar: load failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    public void Shutdown()
    {
        try { RadarIngestWorker.Shutdown(); } catch { /* ignore */ }
        _hook?.Dispose();
        _hook = null;
    }

    private static void OnFrame<T>(Action<T, FrameEventArgs> original, T self, FrameEventArgs args)
    {
        try { RadarIngestWorker.OnFrame(); }
        catch (Exception ex) { RadarIngestWorker.ReportOnce("frame", ex); }
        original(self, args);
    }
}
