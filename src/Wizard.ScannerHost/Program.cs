// layer: ops | responsibility: ScannerHost entry — --loader, --headless, WinForms
using Wizard.Launcher;

namespace Wizard.ScannerHost;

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

        var headless = args.Contains("--headless", StringComparer.OrdinalIgnoreCase);
        var dataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WizardScannerHost");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(Path.Combine(dataDir, "logs"));

        var cfgPath = args.SkipWhile(a => a != "--config").Skip(1).FirstOrDefault()
                      ?? ScannerHostConfig.DefaultPath;
        if (!File.Exists(cfgPath))
        {
            var bundled = Path.Combine(AppContext.BaseDirectory, "config", "scannerhost.json");
            cfgPath = File.Exists(bundled) ? bundled : cfgPath;
        }

        var cfg = ScannerHostConfig.Load(cfgPath);
        MainForm? ui = null;
        void Log(string msg)
        {
            var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} {msg}";
            try
            {
                File.AppendAllText(Path.Combine(dataDir, "logs", "scannerhost.log"), line + Environment.NewLine);
            }
            catch { /* ignore */ }

            if (headless)
                Console.WriteLine(line);
            ui?.AppendLog(msg);
        }

        using var app = new ScannerHostApp(cfg, dataDir, Log);
        try
        {
            app.StartServices();
        }
        catch (Exception ex)
        {
            Log("fatal start: " + ex);
            if (headless)
            {
                Console.Error.WriteLine(ex);
                Environment.ExitCode = 1;
                return;
            }

            MessageBox.Show(ex.Message, "ScannerHost");
            return;
        }

        if (headless)
        {
            Log("headless · Ctrl+C to stop · HTTP poller writing " + app.UnifiedLog.Path);
            var profileArg = args.SkipWhile(a => a != "--profile").Skip(1).FirstOrDefault();
            if (Guid.TryParse(profileArg, out var profileId))
            {
                try
                {
                    app.Orchestrator.StartAsync(profileId, CancellationToken.None).GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    Log("headless start: " + ex.Message);
                }
            }

            Thread.Sleep(Timeout.Infinite);
            return;
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        ui = new MainForm(app);
        Application.Run(ui);
        app.Orchestrator.StopAsync().GetAwaiter().GetResult();
    }
}
