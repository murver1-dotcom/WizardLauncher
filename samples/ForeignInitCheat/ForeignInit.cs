// layer: game | responsibility: sample foreign cheat with only a module initializer (no IWizardPlugin)
using System.Runtime.CompilerServices;

namespace ForeignInitCheat;

/// <summary>
/// Чужой DLL без контракта Wizard: грузится через GetTypes → ModuleInitializer.
/// </summary>
public static class ForeignInit
{
    public static bool Ran { get; private set; }

    [ModuleInitializer]
    public static void Init() => Ran = true;
}
