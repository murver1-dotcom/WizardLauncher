// layer: ops | responsibility: bind profile → server, select scan DLL, launch ghost session
using Wizard.Launcher;

namespace Wizard.ScannerHost;

public sealed class ScannerOrchestrator : IDisposable
{
    private readonly ScannerHostConfig _cfg;
    private readonly ProfileStore _store;
    private readonly SessionManager _sessions;
    private readonly BotOrchestrator _bots;
    private readonly UnifiedTextLog _logFile;
    private readonly string _dataDir;
    private readonly Action<string> _log;
    private CancellationTokenSource? _cts;
    private Guid? _activeProfile;

    public string? SelectedCheatId { get; set; }

    public ScannerOrchestrator(
        ScannerHostConfig cfg,
        ProfileStore store,
        SessionManager sessions,
        BotOrchestrator bots,
        UnifiedTextLog logFile,
        string dataDir,
        Action<string> log)
    {
        _cfg = cfg;
        _store = store;
        _sessions = sessions;
        _bots = bots;
        _logFile = logFile;
        _dataDir = dataDir;
        _log = log;
        SelectedCheatId = cfg.ScanCheatId;
    }

    public bool Running => _cts is not null && !_cts.IsCancellationRequested;

    public async Task StartAsync(Guid profileId, CancellationToken ct)
    {
        await StopAsync();
        var server = _cfg.Servers.FirstOrDefault(s => s.Enabled)
                     ?? throw new InvalidOperationException("No enabled server in config.");
        var profile = _store.Find(profileId) ?? throw new InvalidOperationException("Profile not found.");

        EnsureScanCheat(profile.Id);
        EnsureScenario();

        Environment.SetEnvironmentVariable("WIZARD_SCAN_LOG", _logFile.Path);
        Environment.SetEnvironmentVariable("WIZARD_SCAN_SERVER", server.Address);

        _activeProfile = profileId;
        _cts = new CancellationTokenSource();
        var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);

        _logFile.WriteNote("host", $"scan start profile={profile.Username} server={server.Address} cheat={SelectedCheatId} log={_logFile.Path}");
        _log($"scan: start profile={profile.Username} → {server.Address}");
        await _bots.StartAsync(profileId, server.Address, "scan-ghost", linked.Token);

        _ = Task.Run(() => PipeFollowUpAsync(profileId, linked.Token), CancellationToken.None);
    }

    public async Task StopAsync()
    {
        try { _cts?.Cancel(); } catch { /* ignore */ }
        if (_activeProfile is { } id)
        {
            try { _bots.Stop(id); } catch { /* ignore */ }
            try { _sessions.StopProfile(id); } catch { /* ignore */ }
        }

        _cts?.Dispose();
        _cts = null;
        _activeProfile = null;
        _logFile.WriteNote("host", "scan stopped");
        _log("scan: stopped");
        await Task.CompletedTask;
    }

    public void Dispose() => _ = StopAsync();

    private async Task PipeFollowUpAsync(Guid profileId, CancellationToken ct)
    {
        for (var i = 0; i < 60 && !ct.IsCancellationRequested; i++)
        {
            var session = _sessions.Snapshot().FirstOrDefault(s => s.ProfileId == profileId);
            if (session is not null)
            {
                await CheatPipe.ApplyAsync(profileId, session.ProcessId,
                    new CheatPipe.Command("cmd", Text: "ghost"), ct);
                _log("scan: ghost cmd sent");
                return;
            }

            await Task.Delay(1000, ct);
        }

        _log("scan: pipe follow-up timed out");
    }

    private void EnsureScanCheat(Guid profileId)
    {
        var want = SelectedCheatId ?? _cfg.ScanCheatId ?? "wizard-scan";
        var catalog = CheatPaths.Catalog();
        var entries = catalog.Scan();
        var match = entries.FirstOrDefault(e =>
            string.Equals(e.Id, want, StringComparison.OrdinalIgnoreCase)
            || e.Id.Contains("scan", StringComparison.OrdinalIgnoreCase)
            || e.FileName.Contains("Scan", StringComparison.OrdinalIgnoreCase));

        if (match is null)
        {
            _log("scan: WARNING — scan DLL not in %LOCALAPPDATA%\\WizardLauncher\\cheats (id=" + want + ")");
            _logFile.WriteNote("host", "WARNING missing scan DLL id=" + want);
            return;
        }

        SelectedCheatId = match.Id;
        var profile = _store.Find(profileId);
        if (profile is null)
            return;
        _store.SetCheats(profileId, [match.Id]);
        if (!profile.Patcher)
        {
            profile.Patcher = true;
            _store.SaveProfile(profile);
        }

        _log($"scan: cheat selected {match.Id} ({match.FileName})");
    }

    private void EnsureScenario()
    {
        var destDir = Path.Combine(_dataDir, "bots", "scenarios");
        Directory.CreateDirectory(destDir);
        var dest = Path.Combine(destDir, "scan-ghost.json");
        var src = Path.Combine(AppContext.BaseDirectory, "bots", "scan-ghost.scenario.json");
        if (File.Exists(src))
            File.Copy(src, dest, overwrite: true);
        else if (!File.Exists(dest))
        {
            File.WriteAllText(dest, """
                {"name":"scan-ghost","jitterMs":400,"typoChance":0,"steps":[{"op":"join","pauseMs":0},{"op":"wait","pauseMs":15000},{"op":"cmd","pauseMs":2000,"text":"ghost"},{"op":"wait","pauseMs":3600000}]}
                """);
        }
    }
}
