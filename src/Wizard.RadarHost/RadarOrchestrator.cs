// layer: ops | responsibility: bind profile→server, launch session, ghost/ESP pipe, Discord merge loop
using Wizard.Launcher;

namespace Wizard.RadarHost;

public sealed class RadarOrchestrator : IDisposable
{
    private readonly RadarHostConfig _cfg;
    private readonly ProfileStore _store;
    private readonly SessionManager _sessions;
    private readonly BotOrchestrator _bots;
    private readonly StatusInfoPoller _poller;
    private readonly RadarStore _radar;
    private readonly DiscordPoster _discord;
    private readonly string _ingestBaseUrl;
    private readonly string _dataDir;
    private readonly Action<string> _log;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private Guid? _activeProfile;

    public RadarOrchestrator(
        RadarHostConfig cfg,
        ProfileStore store,
        SessionManager sessions,
        BotOrchestrator bots,
        StatusInfoPoller poller,
        RadarStore radar,
        DiscordPoster discord,
        string ingestBaseUrl,
        string dataDir,
        Action<string> log)
    {
        _cfg = cfg;
        _store = store;
        _sessions = sessions;
        _bots = bots;
        _poller = poller;
        _radar = radar;
        _discord = discord;
        _ingestBaseUrl = ingestBaseUrl;
        _dataDir = dataDir;
        _log = log;
    }

    public bool Running => _cts is not null && !_cts.IsCancellationRequested;

    public async Task StartAsync(Guid profileId, CancellationToken ct)
    {
        await StopAsync();
        var server = _cfg.Servers.FirstOrDefault(s => s.Enabled)
                     ?? throw new InvalidOperationException("No enabled server in config.");
        var profile = _store.Find(profileId) ?? throw new InvalidOperationException("Profile not found.");

        // Separate radar DLL only — do not load Melee for ingest.
        EnsureRadarCheat(profile.Id);
        Environment.SetEnvironmentVariable("WIZARD_RADAR_INGEST_URL", _ingestBaseUrl);
        Environment.SetEnvironmentVariable("WIZARD_RADAR_TOKEN", _cfg.IngestToken);
        Environment.SetEnvironmentVariable("WIZARD_RADAR_SERVER", server.Address);

        _activeProfile = profileId;
        _cts = new CancellationTokenSource();
        var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);

        // Copy bundled scenario into bot data dir
        EnsureScenario();

        _log($"radar: start profile={profile.Username} → {server.Address} · cheat=wizard-radar");
        await _bots.StartAsync(profileId, server.Address, "radar-ghost", linked.Token);

        // After join, ghost via pipe (ingest config already in env for Wizard.Cheats.Radar).
        _ = Task.Run(() => PipeFollowUpAsync(profileId, linked.Token), CancellationToken.None);
        _loop = Task.Run(() => MergeLoopAsync(server.Id, linked.Token), CancellationToken.None);
    }

    public async Task StopAsync()
    {
        try { _cts?.Cancel(); } catch { /* ignore */ }
        if (_activeProfile is { } id)
        {
            try { _bots.Stop(id); } catch { /* ignore */ }
            try { _sessions.StopProfile(id); } catch { /* ignore */ }
        }

        try { if (_loop is not null) await _loop.WaitAsync(TimeSpan.FromSeconds(3)); } catch { /* ignore */ }
        _cts?.Dispose();
        _cts = null;
        _loop = null;
        _activeProfile = null;
        _log("radar: stopped");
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
                _log("radar: pipe ghost sent · ingest via Wizard.Cheats.Radar env");
                return;
            }

            await Task.Delay(1000, ct);
        }

        _log("radar: pipe follow-up timed out (no session)");
    }

    private async Task MergeLoopAsync(string serverId, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var digest = MergePublisher.FormatDigest(_poller, _radar, serverId);
                await _discord.MaybePostAsync(_cfg.DiscordWebhookUrl, digest, _cfg.DiscordMinIntervalSec, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log("merge: " + ex.Message);
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(5, _cfg.RadarIntervalSec)), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private void EnsureRadarCheat(Guid profileId)
    {
        var catalog = CheatPaths.Catalog();
        var entries = catalog.Scan();
        var match = entries.FirstOrDefault(e =>
            string.Equals(e.Id, "wizard-radar", StringComparison.OrdinalIgnoreCase)
            || e.Id.Contains("radar", StringComparison.OrdinalIgnoreCase)
            || e.FileName.Contains("Radar", StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            _log("radar: WARNING — Wizard.Cheats.Radar.dll not in %LOCALAPPDATA%\\WizardLauncher\\cheats");
            return;
        }

        var profile = _store.Find(profileId);
        if (profile is null)
            return;
        // Only the radar DLL — do not pin Melee for host ingest sessions.
        _store.SetCheats(profileId, [match.Id]);
        if (!profile.Patcher)
        {
            profile.Patcher = true;
            _store.SaveProfile(profile);
        }

        _log($"radar: cheat selected {match.Id} ({match.FileName})");
    }

    private void EnsureScenario()
    {
        var destDir = Path.Combine(_dataDir, "bots", "scenarios");
        Directory.CreateDirectory(destDir);
        var dest = Path.Combine(destDir, "radar-ghost.json");
        var src = Path.Combine(AppContext.BaseDirectory, "bots", "radar-ghost.scenario.json");
        if (File.Exists(src))
            File.Copy(src, dest, overwrite: true);
        else if (!File.Exists(dest))
        {
            File.WriteAllText(dest, """
                {"name":"radar-ghost","jitterMs":400,"typoChance":0,"steps":[{"op":"join","pauseMs":0},{"op":"wait","pauseMs":12000},{"op":"cmd","pauseMs":2000,"text":"ghost"},{"op":"wait","pauseMs":3600000}]}
                """);
        }
    }
}
