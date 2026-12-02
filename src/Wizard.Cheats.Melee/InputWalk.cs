// layer: game | responsibility: shared Walk key injection for anti-soap / anti-afk
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.Player;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.IoC;
using Robust.Shared.Map;
using Robust.Shared.Timing;
using InputSystem = Robust.Client.GameObjects.InputSystem;

namespace Wizard.Cheats.Melee;

internal static class InputWalk
{
    /// <summary>Sent: the call reached the input system. Applied: CmdState actually changed (duplicate states are dropped).</summary>
    public readonly record struct Result(bool Sent, bool Applied);

    public static Result Send(BoundKeyState state)
    {
        if (IoCManager.Instance is null)
            return default;

        var timing = IoCManager.Resolve<IGameTiming>();
        if (!timing.IsFirstTimePredicted)
            return default;

        var players = IoCManager.Resolve<IPlayerManager>();
        if (players.LocalSession is null || players.LocalEntity is not { } player)
            return default;

        var ent = IoCManager.Resolve<IEntityManager>();
        var inputManager = IoCManager.Resolve<IInputManager>();
        var input = ent.System<InputSystem>();
        var eye = IoCManager.Resolve<IEyeManager>();
        var xforms = ent.System<SharedTransformSystem>();
        var func = EngineKeyFunctions.Walk;
        var funcId = inputManager.NetworkBindMap.KeyFunctionID(func);

        EntityCoordinates coords = default;
        ScreenCoordinates screen = default;
        try
        {
            coords = xforms.GetMoverCoordinates(player);
            screen = eye.CoordinatesToScreen(coords);
        }
        catch
        {
            // optional
        }

        var before = input.CmdStates.GetState(func);
        if (before == state)
            return new Result(true, false);

        var msg = new ClientFullInputCmdMessage(
            timing.CurTick,
            timing.TickFraction,
            funcId,
            coords,
            screen,
            state,
            EntityUid.Invalid);
        input.HandleInputCommand(players.LocalSession, func, msg);
        return new Result(true, input.CmdStates.GetState(func) == state);
    }
}
