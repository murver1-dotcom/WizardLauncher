// layer: ops | responsibility: RadarHost entry — --loader, --headless, WinForms UI
using Wizard.Launcher;

namespace Wizard.RadarHost;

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
            "WizardRadarHost");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(Path.Combine(dataDir, "logs"));

        var cfgPath = args.SkipWhile(a => a != "--config").Skip(1).FirstOrDefault()
                      ?? RadarHostConfig.DefaultPath;
        // Prefer exe-local config; fall back to creating MiniStation default beside exe.
        if (!File.Exists(cfgPath))
        {
            var bundled = Path.Combine(AppContext.BaseDirectory, "config", "radarhost.json");
            cfgPath = File.Exists(bundled) ? bundled : cfgPath;
        }

        var cfg = RadarHostConfig.Load(cfgPath);
        MainForm? ui = null;
        void Log(string msg)
        {
            var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} {msg}";
            try
            {
                File.AppendAllText(Path.Combine(dataDir, "logs", "radarhost.log"), line + Environment.NewLine);
            }
            catch { /* ignore */ }

            if (headless)
                Console.WriteLine(line);
            ui?.AppendLog(msg);
        }

        using var app = new RadarHostApp(cfg, dataDir, Log);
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

            MessageBox.Show(ex.Message, "RadarHost");
            return;
        }

        if (headless)
        {
            Log("headless mode — Ctrl+C to stop");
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
            else
            {
                Log("headless: pass --profile {guid} to auto-start radar (scanner+ingest still run)");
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
