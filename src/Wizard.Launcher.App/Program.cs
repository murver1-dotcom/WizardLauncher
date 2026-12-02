// layer: frontend | responsibility: process entry — --loader, --api-only, host start and the log sink
using Wizard.Launcher;

namespace Wizard.Launcher.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--loader")
        {
            Environment.ExitCode = LoaderHost.Run(args);
            return;
        }

        var apiOnly = args.Contains("--api-only");
        if (!SingleInstance.TryEnter(out var instanceMutex))
        {
            SingleInstance.FocusExistingHost();
            Environment.ExitCode = SingleInstance.AlreadyRunningExitCode;
            return;
        }

        using var _ = instanceMutex;
        var webRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        var logDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WizardLauncher");
        LauncherHost host;
        try
        {
            host = LauncherHost.Start(LauncherOptions.ForUser(webRoot, log: message => WriteLog(logDirectory, message)));
        }
        catch (ProfileStoreException ex)
        {
            Environment.ExitCode = 1;
            if (apiOnly)
                Console.Error.WriteLine(ex.Message);
            else
            {
                Application.EnableVisualStyles();
                MessageBox.Show(ex.Message, "Wizard", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }

            return;
        }

        WriteLog(logDirectory, "api-token " + SecretMask.Token(host.ApiToken));

        using (host)
        {
            if (apiOnly)
            {
                Console.WriteLine(host.BaseUrl);
                Console.WriteLine(host.ApiToken);
                Thread.Sleep(Timeout.Infinite);
                return;
            }

            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            SelfUpdate.Configure(
                installDir: AppContext.BaseDirectory,
                exeName: "WizardLauncher.exe",
                requestExit: () =>
                {
                    try
                    {
                        if (Application.OpenForms.Count > 0)
                            Application.Exit();
                        else
                            Environment.Exit(0);
                    }
                    catch
                    {
                        Environment.Exit(0);
                    }
                },
                log: message => WriteLog(logDirectory, message));
            Application.Run(new MainForm(host.BaseUrl, host.ApiToken, host.ShutdownSessions));
        }
    }

    private static void WriteLog(string directory, string message)
    {
        LogFile.Append(
            Path.Combine(directory, "launcher.log"),
            $"{DateTimeOffset.Now:u} {message}{Environment.NewLine}");
    }
}
