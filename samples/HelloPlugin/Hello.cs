// layer: game | responsibility: sample plugin that logs on load, used by the loader tests
using System.Reflection;
using Wizard.PluginApi;

namespace HelloPlugin;

// Простейший плагин: пишет строку в patcher.log.
// Показывает, как писать свои плагины (шаг 2.1).
public class Hello : IWizardPlugin
{
    public string Id => "wiz-hello";
    public string Name => "Hello";

    public void Load(IPluginContext context)
    {
        context.Log($"hello: plugin loaded, profile {context.ProfileName}, client {context.ClientAssembly.GetName().Name}");
    }
}
