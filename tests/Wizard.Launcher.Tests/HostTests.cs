// layer: test | responsibility: proves the test assembly can reach the WinForms host types

namespace Wizard.Launcher.Tests;

public sealed class HostTests
{
    [Fact]
    public void App_assembly_is_referenced()
    {
        Assert.Equal("WizardLauncher", typeof(Wizard.Launcher.App.MainForm).Assembly.GetName().Name);
        Assert.True(typeof(Wizard.Launcher.App.MainForm).IsSubclassOf(typeof(Form)));
    }

    [Fact]
    public void Second_instance_exits_with_code()
    {
        var name = @"Local\WizardLauncher.Test." + Guid.NewGuid().ToString("N");
        Assert.True(SingleInstance.TryEnter(out var first, name));
        using (first)
        {
            Assert.False(SingleInstance.TryEnter(out var second, name));
            Assert.Null(second);
            Assert.Equal(2, SingleInstance.AlreadyRunningExitCode);
        }
    }

    [Fact]
    public void First_instance_survives()
    {
        var name = @"Local\WizardLauncher.Test." + Guid.NewGuid().ToString("N");
        Assert.True(SingleInstance.TryEnter(out var first, name));
        using (first)
            Assert.False(SingleInstance.TryEnter(out _, name));

        Assert.True(SingleInstance.TryEnter(out var after, name));
        after!.Dispose();
    }
}
