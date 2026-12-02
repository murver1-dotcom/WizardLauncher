// layer: game | responsibility: thin in-game say for Core AI scenarios via client console
using Robust.Client.Console;
using Robust.Shared.IoC;

namespace Wizard.Cheats.Melee;

internal static class MeleeChat
{
    /// <summary>
    /// Speak on Local via the same path as the chat UI (<c>say "…"</c>).
    /// Fail-open: missing IoC / console never throws into the pipe loop.
    /// </summary>
    public static bool TrySay(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        try
        {
            if (IoCManager.Instance is null)
                return false;

            var host = IoCManager.Resolve<IClientConsoleHost>();
            var escaped = text.Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("\"", "\\\"", StringComparison.Ordinal);
            host.ExecuteCommand($"say \"{escaped}\"");
            MeleeHost.Log("say: " + text);
            return true;
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("say", ex);
            return false;
        }
    }
}
