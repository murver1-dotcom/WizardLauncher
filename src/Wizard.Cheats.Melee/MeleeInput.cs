// layer: game | responsibility: mouse-wheel / MMB select toggle and O clear for melee targets
using System.Numerics;
using System.Reflection;
using Content.Client.Gameplay;
using Content.Shared.Humanoid;
using Content.Shared.Mobs.Components;
using MonoMod.RuntimeDetour;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.State;
using Robust.Client.UserInterface;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Utility;
using Wizard.Cheats.Melee.Logic;
using static Robust.Client.Input.Keyboard;

namespace Wizard.Cheats.Melee;

internal static class MeleeInput
{
    public const Key ClearKey = Key.O;
    private const int WheelCooldownMs = 120;
    /// <summary>World-space fallback radius — wider than local so ping/lerp misses still snap.</summary>
    private const float ProbeWorldRadius = 2.5f;
    /// <summary>Screen-space magnet (px) — picks what the eye sees, not the lagged map point.</summary>
    private const float ProbeScreenRadiusPx = 96f;
    private const float HumanoidScoreBonus = 40f;

    private static Hook? _wheelHook;
    private static bool _clearDown;
    private static readonly Dictionary<Key, bool> _prevDown = new();
    private static long _nextWheelMs;
    private static ModeState<EntityUid>? _state;

    public static void Bind(ModeState<EntityUid> state) => _state = state;

    public static void EnsureHooks()
    {
        if (_wheelHook is not null)
            return;

        try
        {
            var impl = typeof(IUserInterfaceManager).Assembly.GetType("Robust.Client.UserInterface.UserInterfaceManager", true)!;
            var method = impl.GetMethod(
                "MouseWheel",
                BindingFlags.Instance | BindingFlags.Public,
                binder: null,
                types: [typeof(MouseWheelEventArgs)],
                modifiers: null);
            if (method is null)
            {
                MeleeHost.Log("melee: seam missing UserInterfaceManager.MouseWheel");
                return;
            }

            var original = typeof(Action<,>).MakeGenericType(impl, typeof(MouseWheelEventArgs));
            var detour = typeof(Action<,,>).MakeGenericType(original, impl, typeof(MouseWheelEventArgs));
            var body = typeof(MeleeInput).GetMethod(nameof(OnWheel), BindingFlags.Static | BindingFlags.NonPublic)!
                .MakeGenericMethod(impl);
            _wheelHook = new Hook(method, Delegate.CreateDelegate(detour, body));
            MeleeHost.Log("melee: wheel select armed");
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("wheel", ex);
        }
    }

    public static void DisposeHooks()
    {
        _wheelHook?.Dispose();
        _wheelHook = null;
        _state = null;
    }

    /// <summary>
    /// Key toggles only — no content types, no world queries. Called before any fragile
    /// fork seam so the menu (F8) always responds, on any server build.
    /// </summary>
    public static void PollHotkeys()
    {
        if (IoCManager.Instance is null)
            return;

        var input = IoCManager.Resolve<IInputManager>();
        Edge(input, CheatFlags.MenuKey, MeleeHost.ToggleMenu);
        Edge(input, CheatFlags.EspKey, () =>
        {
            CheatFlags.Esp = !CheatFlags.Esp;
            MeleeHost.ApplyEspFlag(CheatFlags.Esp);
        });
        Edge(input, CheatFlags.NickKey, () =>
        {
            CheatFlags.Nick = !CheatFlags.Nick;
            CheatFlags.Notify();
        });
        Edge(input, CheatFlags.CkeyKey, () =>
        {
            CheatFlags.Ckey = !CheatFlags.Ckey;
            CheatFlags.Notify();
        });
        Edge(input, CheatFlags.IpKey, () =>
        {
            CheatFlags.Ip = !CheatFlags.Ip;
            CheatFlags.Notify();
        });
        Edge(input, CheatFlags.EspPlusKey, () =>
        {
            CheatFlags.EspPlus = !CheatFlags.EspPlus;
            MeleeHost.ApplyEspPlusFlag(CheatFlags.EspPlus);
        });
        Edge(input, CheatFlags.FoodWaterKey, () =>
        {
            CheatFlags.FoodWater = !CheatFlags.FoodWater;
            EspVisorHud.Apply();
            CheatFlags.Notify();
        });
        Edge(input, CheatFlags.EyesKey, () =>
        {
            CheatFlags.Eyes = !CheatFlags.Eyes;
            MeleeHost.ApplyEyesFlags();
        });
        Edge(input, CheatFlags.IceKey, () =>
        {
            CheatFlags.Ice = !CheatFlags.Ice;
            if (CheatFlags.Ice)
                CheatFlags.Eyes = true;
            MeleeHost.ApplyEyesFlags();
        });
        Edge(input, CheatFlags.MeleeKey, () => MeleeHost.SetMeleeMaster(!CheatFlags.Melee));
        Edge(input, CheatFlags.AimKey, () => MeleeHost.SetSilentAimMaster(!CheatFlags.SilentAim));
    }

    /// <summary>Capture / clear / world selection — may touch content types, never hotkeys.</summary>
    public static void Poll(ModeState<EntityUid> state)
    {
        _state = state;
        EnsureHooks();

        if (IoCManager.Instance is null)
            return;

        var input = IoCManager.Resolve<IInputManager>();
        var clear = input.IsKeyDown(ClearKey);
        if (clear && !_clearDown && state.HasActive && CheatFlags.CaptureEnabled)
        {
            state.Clear();
            MeleeHost.Log("melee: cleared");
            MeleeHost.SetArmed(false);
        }

        _clearDown = clear;

        if (CheatFlags.ListeningForTargetBind && TryCaptureBind(input, melee: true))
            return;

        // Shared capture bind for melee aim + silent aim.
        if (CheatFlags.CaptureEnabled && !CheatFlags.TargetBindIsWheel && EdgeRaw(input, CheatFlags.TargetBind))
            TryToggleHover(state);
    }

    private static bool TryCaptureBind(IInputManager input, bool melee)
    {
        foreach (Key key in Enum.GetValues(typeof(Key)))
        {
            if (key is Key.Unknown or Key.F8)
                continue;
            if (!input.IsKeyDown(key))
                continue;
            if (_prevDown.TryGetValue(key, out var was) && was)
                continue;

            CheatFlags.TargetBind = key;
            CheatFlags.TargetBindIsWheel = false;
            CheatFlags.ListeningForTargetBind = false;
            CheatConfigStore.SaveBindMelee();
            CheatFlags.Notify();
            MeleeHost.Log($"naki: capture bind → {CheatFlags.TargetBindLabel}");
            _prevDown[key] = true;
            return true;
        }

        // Refresh prev map for keys that are up.
        foreach (Key key in Enum.GetValues(typeof(Key)))
            _prevDown[key] = input.IsKeyDown(key);
        return false;
    }

    private static void Edge(IInputManager input, Key key, Action action)
    {
        if (!EdgeRaw(input, key))
            return;

        // One broken toggle (fork seam inside Apply*) must not swallow the rest of the keys.
        try
        {
            action();
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("hotkey-" + key, ex);
        }
    }

    private static bool EdgeRaw(IInputManager input, Key key)
    {
        var down = input.IsKeyDown(key);
        var was = _prevDown.TryGetValue(key, out var p) && p;
        _prevDown[key] = down;
        return down && !was;
    }

    private static void OnWheel<T>(Action<T, MouseWheelEventArgs> original, T self, MouseWheelEventArgs args)
    {
        try
        {
            var delta = MathF.Abs(args.Delta.Y) + MathF.Abs(args.Delta.X);
            if (CheatFlags.ListeningForTargetBind && delta > 0.01f)
            {
                CheatFlags.TargetBindIsWheel = true;
                CheatFlags.ListeningForTargetBind = false;
                CheatFlags.Notify();
                CheatConfigStore.SaveBindMelee();
                MeleeHost.Log("naki: capture bind → Колесо");
            }
            else if (_state is { } state && delta > 0.01f
                     && CheatFlags.CaptureEnabled && CheatFlags.TargetBindIsWheel)
            {
                var now = Environment.TickCount64;
                if (now >= _nextWheelMs)
                {
                    _nextWheelMs = now + WheelCooldownMs;
                    TryToggleHover(state);
                }
            }
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("wheel-tick", ex);
        }

        original(self, args);
    }

    private static void TryToggleHover(ModeState<EntityUid> state)
    {
        if (!CheatFlags.CaptureEnabled)
            return;
        if (!MeleeWorld.TryGetLocalPlayer(out var player))
            return;

        var states = IoCManager.Resolve<IStateManager>();
        var current = states.CurrentState;
        var gameplay = current as GameplayStateBase;
        if (gameplay is null && (current is null || !IsGameplayStateName(current.GetType())))
        {
            MeleeHost.Log("melee: select ignored (not in gameplay)");
            return;
        }

        var eye = IoCManager.Resolve<IEyeManager>();
        var mouse = IoCManager.Resolve<IInputManager>().MouseScreenPosition;
        MapCoordinates map;
        try
        {
            map = eye.PixelToMap(mouse);
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("pixel-map", ex);
            return;
        }

        if (map.MapId == MapId.Nullspace)
            return;

        if (!TryGetClickables(gameplay, current!, map, out var clickables))
            return;

        // Prefer what is under the cursor on-screen (survives remote lerp); clickables as seed.
        var pick = PickBestMob(player, map, mouse, clickables);

        if (pick is not { } target)
        {
            LogMiss();
            return;
        }

        var downed = MeleeWorld.ReadMobState(target) is Content.Shared.Mobs.MobState.Critical
                     or Content.Shared.Mobs.MobState.Dead;
        // Re-clicking a crit/dead target marks it for gib finish; otherwise standing peers win.
        var added = state.Toggle(target, markFinish: downed);
        if (added)
        {
            var dmg = MeleeWorld.TotalDamage(target);
            var left = MeleeWorld.HpLeft(target);
            var blunt = MeleeWorld.BluntDamage(target);
            var tag = downed ? " (finish/gib)" : "";
            MeleeHost.Log($"melee: target {MeleeWorld.NameOf(target)} dmg={dmg:0.#} hpLeft={left * 100f:0.#}%{tag}");
            // #region agent log
            EspDebugLog.Write(
                "A",
                "MeleeInput.cs:TryToggleHover",
                "selection click",
                "{\"name\":\"" + MeleeWorld.NameOf(target).Replace("\"", "'") +
                "\",\"mob\":\"" + MeleeWorld.ReadMobState(target) +
                "\",\"downed\":" + (downed ? "true" : "false") +
                ",\"finishMark\":" + (downed ? "true" : "false") +
                ",\"totalDmg\":" + dmg.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) +
                ",\"blunt\":" + blunt.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) +
                ",\"hpLeft\":" + left.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) + "}");
            // #endregion
        }
        else
        {
            MeleeHost.Log($"melee: removed {MeleeWorld.NameOf(target)}");
        }

        // Selection ≠ master switch — leave CheatFlags.Melee / SetArmed alone on capture.
    }

    private static bool IsGameplayStateName(Type type)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            if (t.Name is "GameplayStateBase" or "GameplayState")
                return true;
        }

        return false;
    }

    private static bool TryGetClickables(
        GameplayStateBase? gameplay,
        State current,
        MapCoordinates map,
        out List<EntityUid> clickables)
    {
        if (gameplay is not null)
        {
            clickables = gameplay.GetClickableEntities(map, excludeFaded: true).Take(8).ToList();
            return true;
        }

        // ALC mismatch fallback: call GetClickableEntities on the live ModLoader type.
        var method = current.GetType().GetMethod(
            "GetClickableEntities",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.FlattenHierarchy,
            binder: null,
            types: [typeof(MapCoordinates), typeof(bool)],
            modifiers: null);
        if (method is null || method.Invoke(current, [map, true]) is not System.Collections.IEnumerable raw)
        {
            clickables = [];
            return false;
        }

        clickables = raw.Cast<EntityUid>().Take(8).ToList();
        return true;
    }

    private static long _nextMissLog;

    private static void LogMiss()
    {
        var now = Environment.TickCount64;
        if (now < _nextMissLog)
            return;
        _nextMissLog = now + 800;
        MeleeHost.Log("melee: no mob under cursor");
    }

    /// <summary>
    /// Remote servers desync sprite vs map click more than localhost — score by screen
    /// distance (what the player aims at), prefer humanoids, fall back to world probe.
    /// </summary>
    private static EntityUid? PickBestMob(
        EntityUid player,
        MapCoordinates map,
        ScreenCoordinates mouse,
        List<EntityUid> clickables)
    {
        var ent = IoCManager.Resolve<IEntityManager>();
        var eye = IoCManager.Resolve<IEyeManager>();
        var xforms = ent.System<SharedTransformSystem>();
        var mousePx = mouse.Position;

        EntityUid? best = null;
        var bestScore = float.PositiveInfinity;

        void Consider(EntityUid uid)
        {
            if (!MeleeWorld.IsValidTarget(player, uid))
                return;
            if (!ent.TryGetComponent(uid, out TransformComponent? xform) || xform.MapID != map.MapId)
                return;

            Vector2 screen;
            try
            {
                screen = eye.WorldToScreen(xforms.GetWorldPosition(xform));
            }
            catch
            {
                return;
            }

            var screenDist = (screen - mousePx).Length();
            var worldDist = (xforms.GetWorldPosition(xform) - map.Position).Length();
            if (screenDist > ProbeScreenRadiusPx && worldDist > ProbeWorldRadius)
                return;

            // Lower score wins. Humanoids beat animals/mice at equal distance (remote misclicks).
            var score = screenDist;
            if (worldDist <= ProbeWorldRadius)
                score = MathF.Min(score, worldDist * 32f);
            if (!ent.HasComponent<HumanoidAppearanceComponent>(uid))
                score += HumanoidScoreBonus;

            if (score >= bestScore)
                return;
            bestScore = score;
            best = uid;
        }

        foreach (var uid in clickables)
            Consider(uid);

        var query = ent.EntityQueryEnumerator<MobStateComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out _, out _))
            Consider(uid);

        return best;
    }
}
