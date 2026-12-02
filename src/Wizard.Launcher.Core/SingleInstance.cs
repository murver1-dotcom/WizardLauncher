// layer: backend | responsibility: named mutex so only one launcher host owns profiles.enc
using System.Diagnostics;

namespace Wizard.Launcher;

public static class SingleInstance
{
    public const string MutexName = @"Local\WizardLauncher.SingleInstance";
    public const int AlreadyRunningExitCode = 2;

    // True when this process owns the mutex. Caller must Dispose the held mutex on exit.
    // `name` is for tests only; production always uses MutexName.
    public static bool TryEnter(out Mutex? held, string? name = null)
    {
        var mutex = new Mutex(initiallyOwned: true, name ?? MutexName, out var createdNew);
        if (createdNew)
        {
            held = mutex;
            return true;
        }

        mutex.Dispose();
        held = null;
        return false;
    }

    public static void FocusExistingHost()
    {
        foreach (var process in Process.GetProcessesByName("Wizard.Launcher.App"))
        {
            try
            {
                if (process.Id == Environment.ProcessId)
                    continue;
                var hwnd = NativeWindow.FindMainWindow(process.Id);
                if (hwnd == IntPtr.Zero)
                    continue;
                NativeWindow.Focus(hwnd);
                return;
            }
            catch (InvalidOperationException)
            {
                // Process exited between enumerate and focus.
            }
            finally
            {
                process.Dispose();
            }
        }
    }
}
