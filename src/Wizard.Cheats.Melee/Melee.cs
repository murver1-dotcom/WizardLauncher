// layer: game | responsibility: wizard-melee plugin entry that hooks FrameUpdate and owns host lifetime
using System.Reflection;
using MonoMod.RuntimeDetour;
using Robust.Client.Graphics;
using Robust.Shared.Timing;
using Wizard.PluginApi;

namespace Wizard.Cheats.Melee;

public sealed class Melee : IWizardPlugin
{
    public string Id => "wizard-melee";
    public string Name => "Wizard Cheats (Melee + ESP + Aim + Slip)";
    public string Version => "0.11.0";

    private Hook? _hook;
    private Action<string>? _log;

    public void Load(IPluginContext context)
    {
        _log = context.Log;
        MeleeHost.Bind(_log);
        CheatConfigStore.Initialize();
        CheatPipeServer.Start(context.ProfileId);

        try
        {
            // IoC is thread-local and missing in Load — install from the first OverlayManager.FrameUpdate.
            var impl = typeof(Overlay).Assembly.GetType("Robust.Client.Graphics.OverlayManager", true)!;
            var method = impl.GetMethod("FrameUpdate", BindingFlags.Instance | BindingFlags.Public)!;
            var original = typeof(Action<,>).MakeGenericType(impl, typeof(FrameEventArgs));
            var detour = typeof(Action<,,>).MakeGenericType(original, impl, typeof(FrameEventArgs));
            var body = typeof(Melee).GetMethod(nameof(OnFrame), BindingFlags.Static | BindingFlags.NonPublic)!
                .MakeGenericMethod(impl);

            _hook = new Hook(method, Delegate.CreateDelegate(detour, body));
            _log("melee: waiting first frame");
        }
        catch (Exception ex)
        {
            _log($"melee: load failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    public void Shutdown()
    {
        try
        {
            CheatPipeServer.Stop();
            MeleeHost.Shutdown();
        }
        catch
        {
            // fail-open: never throw out of Shutdown
        }

        _hook?.Dispose();
        _hook = null;
    }

    private static void OnFrame<T>(Action<T, FrameEventArgs> original, T self, FrameEventArgs args)
    {
        try
        {
            MeleeHost.OnFrame(args);
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("frame", ex);
        }

        original(self, args);
    }
}
