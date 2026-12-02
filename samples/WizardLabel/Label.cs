// layer: game | responsibility: sample cheat that paints a corner label over the game, used to prove injection
using System.Numerics;
using System.Reflection;
using Content.Client.Resources;
using MonoMod.RuntimeDetour;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Shared.Enums;
using Robust.Shared.IoC;
using Robust.Shared.Maths;
using Robust.Shared.Timing;
using Wizard.PluginApi;

namespace WizardLabel;

/// <summary>
/// Простейший чит-образец: поверх игры в правом верхнем углу горит зелёная плашка
/// «WIZARD ACTIVE». Нужен ровно для одного — доказать, что патчер впрыснул DLL в клиент.
/// </summary>
public sealed class Label : IWizardPlugin
{
    public string Id => "wizard-label";
    public string Name => "Wizard Label";

    // Контейнер зависимостей клиента живёт на игровом потоке, поэтому оверлей ставится
    // из первого кадра, а не из Load.
    private static readonly object Gate = new();
    private static Overlay? _overlay;
    private static IOverlayManager? _overlays;
    private static Action<string>? _log;

    private Hook? _hook;

    public void Load(IPluginContext context)
    {
        _log = context.Log;

        // FrameUpdate объявлен на внутреннем интерфейсе: берём его рефлексией
        // и собираем делегат под фактический тип.
        // Интерфейсный метод без тела — детур ставим на конкретную реализацию,
        // тип берём рефлексией и собираем делегат под него.
        var impl = typeof(Overlay).Assembly.GetType("Robust.Client.Graphics.OverlayManager", true)!;
        var method = impl.GetMethod("FrameUpdate", BindingFlags.Instance | BindingFlags.Public)!;
        var original = typeof(Action<,>).MakeGenericType(impl, typeof(FrameEventArgs));
        var detour = typeof(Action<,,>).MakeGenericType(original, impl, typeof(FrameEventArgs));
        var body = typeof(Label).GetMethod(nameof(OnFrame), BindingFlags.Static | BindingFlags.NonPublic)!
            .MakeGenericMethod(impl);

        _hook = new Hook(method, Delegate.CreateDelegate(detour, body));
        _log("wizard-label: жду первый кадр");
    }

    public void Shutdown()
    {
        lock (Gate)
        {
            if (_overlay is not null)
                _overlays?.RemoveOverlay(_overlay);
            _overlay = null;
        }

        _hook?.Dispose();
        _hook = null;
    }

    private static void OnFrame<T>(Action<T, FrameEventArgs> original, T self, FrameEventArgs args)
    {
        Install();
        original(self, args);
    }

    private static void Install()
    {
        if (_overlay is not null || IoCManager.Instance is null)
            return;

        lock (Gate)
        {
            if (_overlay is not null)
                return;

            _overlays = IoCManager.Resolve<IOverlayManager>();
            _overlay = new CornerLabel();
            _overlays.AddOverlay(_overlay);
            _log?.Invoke("wizard-label: оверлей добавлен");
        }
    }

    private sealed class CornerLabel : Overlay
    {
        private const string Text = "WIZARD ACTIVE";
        private Font? _font;

        public override OverlaySpace Space => OverlaySpace.ScreenSpace;

        protected override void Draw(in OverlayDrawArgs args)
        {
            _font ??= IoCManager.Resolve<IResourceCache>()
                .GetFont("/Fonts/NotoSans/NotoSans-Regular.ttf", 12);

            var handle = args.ScreenHandle;
            var width = handle.GetDimensions(_font, Text, 1f).X;
            var pos = new Vector2(args.ViewportBounds.Right - 16 - width, 16);

            handle.DrawRect(new UIBox2(pos - new Vector2(10, 6), pos + new Vector2(width + 10, 22)),
                new Color(0f, 0f, 0f, 0.6f));
            handle.DrawRect(new UIBox2(pos - new Vector2(10, 6), pos + new Vector2(-4, 22)),
                new Color(0.24f, 0.84f, 0.55f, 1f));
            handle.DrawString(_font, pos, Text, new Color(0.24f, 0.84f, 0.55f, 1f));
        }
    }
}
