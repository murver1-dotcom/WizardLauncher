// layer: game | responsibility: anti-AFK — tiny walk pulse so the server does not idle-kick
using Robust.Shared.Input;

namespace Wizard.Cheats.Melee;

internal static class AntiAfk
{
    private static long _nextPulseMs;
    private static bool _down;

    public static void Tick()
    {
        var now = Environment.TickCount64;
        if (!CheatFlags.AntiAfk)
        {
            if (_down && !SlipWalk.HoldingWalk)
                InputWalk.Send(BoundKeyState.Up);
            _down = false;
            return;
        }

        // SlipWalk owns Walk for the whole approach/contact. Forget our pulse so we
        // do not send Up under a hold, or Down the moment soap releases.
        if (SlipWalk.HoldingWalk)
        {
            _down = false;
            _nextPulseMs = now + 45_000;
            return;
        }
        if (now < _nextPulseMs)
            return;

        _nextPulseMs = now + (_down ? 80 : 45_000);
        _down = !_down;
        InputWalk.Send(_down ? BoundKeyState.Down : BoundKeyState.Up);
    }
}
