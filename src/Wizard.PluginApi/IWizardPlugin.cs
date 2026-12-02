// layer: game | responsibility: plugin contract handed to loaded plugin assemblies
using System.Reflection;

namespace Wizard.PluginApi;

/// <summary>
/// Contract for launcher plugins and first-party cheats.
/// Full authoring guide: <c>docs/plugin-api.md</c>.
/// The launcher finds the type (plugin.json <c>entryType</c> or scan) and calls
/// <see cref="Load"/> after <c>Robust.Client</c> is loaded and before client <c>Main</c>.
/// </summary>
public interface IWizardPlugin
{
    /// <summary>Stable id; must match <c>plugin.json</c> <c>id</c> when using the plugins folder.</summary>
    string Id { get; }

    /// <summary>Human-readable name for the launcher UI.</summary>
    string Name { get; }

    /// <summary>Version string for UI. Default <c>0.0.0</c> for older plugins.</summary>
    string Version => "0.0.0";

    /// <summary>
    /// Called once per game window. Exceptions are logged to patcher.log and do not crash the game.
    /// Do not touch Robust IoC here — defer hooks until the first client frame (see docs/plugin-api.md).
    /// </summary>
    void Load(IPluginContext context);

    /// <summary>Tear down hooks on process exit. Default is a no-op.</summary>
    void Shutdown()
    {
    }
}

/// <summary>
/// Host-provided context for <see cref="IWizardPlugin.Load"/>.
/// Exposes profile identity and the client assembly only — never auth tokens, HWID, or VPN secrets.
/// </summary>
public interface IPluginContext
{
    /// <summary>Append a line to %LOCALAPPDATA%\WizardLauncher\logs\patcher.log. Do not log secrets.</summary>
    Action<string> Log { get; }

    /// <summary>Profile that owns this window.</summary>
    Guid ProfileId { get; }

    /// <summary>Display name of that profile.</summary>
    string ProfileName { get; }

    /// <summary>Loaded <c>Robust.Client</c> assembly for reflection / MonoMod.</summary>
    Assembly ClientAssembly { get; }

    /// <summary>
    /// Mount a plugin resource zip before server content so plugin files override when present.
    /// </summary>
    void AddContentMount(string zipPath);
}
