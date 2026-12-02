// layer: backend | responsibility: Core AI — bot account orchestration, scenarios, reports
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;

namespace Wizard.Launcher;

public sealed class BotOrchestrator
{
    private readonly ProfileStore _store;
    private readonly SessionManager _sessions;
    private readonly string _root;
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<Guid, BotRuntime> _running = new();
    private readonly ConcurrentDictionary<Guid, BotReport> _reports = new();

    public BotOrchestrator(ProfileStore store, SessionManager sessions, string dataDirectory)
    {
        _store = store;
        _sessions = sessions;
        _root = Path.Combine(dataDirectory, "bots");
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(Path.Combine(_root, "scenarios"));
        EnsureDefaultScenarios();
        LoadReports();
    }

    public IReadOnlyList<object> List()
    {
        lock (_gate)
        {
            return _store.Profiles.Select(p =>
            {
                _running.TryGetValue(p.Id, out var rt);
                _reports.TryGetValue(p.Id, out var rep);
                return (object)new
                {
                    profileId = p.Id,
                    username = p.Username,
                    running = rt is { Cts.IsCancellationRequested: false },
                    address = rt?.Address,
                    scenario = rt?.ScenarioName ?? "idle",
                    report = rep is null ? null : new
                    {
                        status = rep.Status,
                        totalMs = rep.TotalMs,
                        lastActivity = rep.LastActivity,
                        lastError = rep.LastError
                    }
                };
            }).ToList();
        }
    }

    public IReadOnlyList<object> Reports() =>
        _reports.Values
            .OrderByDescending(r => r.LastActivity)
            .Select(r => (object)new
            {
                profileId = r.ProfileId,
                username = r.Username,
                status = r.Status,
                totalMs = r.TotalMs,
                lastActivity = r.LastActivity,
                lastError = r.LastError
            }).ToList();

    public async Task<object> StartAsync(Guid profileId, string address, string? scenarioName, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(address))
            throw new ApiException(400, "bad_request", "Нужен address сервера.");

        var profile = _store.Find(profileId)
                      ?? throw new ApiException(404, "not_found", "Профиль не найден.");

        Stop(profileId);

        var scenario = LoadScenario(scenarioName);
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var runtime = new BotRuntime(profileId, profile.Username, address.Trim(), scenario.Name, cts, Stopwatch.StartNew());
        _running[profileId] = runtime;
        Touch(profileId, profile.Username, "starting", null);

        _ = Task.Run(() => RunAsync(runtime, scenario, cts.Token), CancellationToken.None);
        return new { ok = true, profileId, address = runtime.Address, scenario = scenario.Name };
    }

    public object Stop(Guid profileId)
    {
        if (_running.TryRemove(profileId, out var rt))
        {
            try { rt.Cts.Cancel(); } catch { /* ignore */ }
            rt.Cts.Dispose();
            try { _sessions.StopProfile(profileId); } catch { /* ignore */ }
            Touch(profileId, rt.Username, "stopped", null, rt.Clock.ElapsedMilliseconds);
        }

        return new { ok = true, profileId };
    }

    private async Task RunAsync(BotRuntime runtime, BotScenario scenario, CancellationToken ct)
    {
        try
        {
            Touch(runtime.ProfileId, runtime.Username, "alive", null);
            foreach (var step in BotScenario.OrderSteps(scenario.Steps))
            {
                ct.ThrowIfCancellationRequested();
                var delay = BotScenario.WithJitter(step.PauseMs, scenario.JitterMs);
                if (delay > 0)
                    await Task.Delay(delay, ct);

                switch (step.Op.ToLowerInvariant())
                {
                    case "join":
                        await _sessions.StartAsync(runtime.ProfileId, runtime.Address, ct, minimizeAfterConnect: true);
                        Touch(runtime.ProfileId, runtime.Username, "alive", null);
                        break;
                    case "wait":
                        await Task.Delay(BotScenario.WithJitter(step.PauseMs <= 0 ? 5000 : step.PauseMs, scenario.JitterMs), ct);
                        Touch(runtime.ProfileId, runtime.Username, "alive", null);
                        break;
                    case "leave":
                        _sessions.StopProfile(runtime.ProfileId);
                        Touch(runtime.ProfileId, runtime.Username, "idle", null);
                        break;
                    case "say":
                    {
                        var text = BotScenario.MaybeTypo(step.Text ?? "", scenario.TypoChance);
                        var session = LatestSession(runtime.ProfileId);
                        if (session is not null && !string.IsNullOrWhiteSpace(text))
                        {
                            await CheatPipe.ApplyAsync(
                                runtime.ProfileId,
                                session.ProcessId,
                                new CheatPipe.Command("say", Text: text),
                                ct);
                        }

                        Touch(runtime.ProfileId, runtime.Username, "alive", "say:" + text);
                        break;
                    }
                    case "cmd":
                    {
                        var session = LatestSession(runtime.ProfileId);
                        if (session is not null && !string.IsNullOrWhiteSpace(step.Text))
                        {
                            await CheatPipe.ApplyAsync(
                                runtime.ProfileId,
                                session.ProcessId,
                                new CheatPipe.Command("cmd", Text: step.Text),
                                ct);
                        }

                        Touch(runtime.ProfileId, runtime.Username, "alive", "cmd:" + step.Text);
                        break;
                    }
                    case "set":
                    {
                        var session = LatestSession(runtime.ProfileId);
                        if (session is not null)
                        {
                            var flag = (step.Text ?? "").Trim().ToLowerInvariant();
                            var cmd = flag switch
                            {
                                "esp+" or "espplus" or "esp_plus" =>
                                    new CheatPipe.Command("set", EspEnabled: true, EspDetails: true),
                                "esp" => new CheatPipe.Command("set", EspEnabled: true),
                                _ => new CheatPipe.Command("set", EspEnabled: true, EspDetails: true)
                            };
                            await CheatPipe.ApplyAsync(runtime.ProfileId, session.ProcessId, cmd, ct);
                        }

                        Touch(runtime.ProfileId, runtime.Username, "alive", "set:" + step.Text);
                        break;
                    }
                    default:
                        Touch(runtime.ProfileId, runtime.Username, "alive", "skip:" + step.Op);
                        break;
                }
            }

            Touch(runtime.ProfileId, runtime.Username, "done", null, runtime.Clock.ElapsedMilliseconds);
        }
        catch (OperationCanceledException)
        {
            Touch(runtime.ProfileId, runtime.Username, "stopped", null, runtime.Clock.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            var status = ex is ApiException { Code: "banned" } ? "banned" : "error";
            Touch(runtime.ProfileId, runtime.Username, status, ex.Message, runtime.Clock.ElapsedMilliseconds);
        }
        finally
        {
            _running.TryRemove(runtime.ProfileId, out _);
            runtime.Cts.Dispose();
        }
    }

    private BotScenario LoadScenario(string? name)
    {
        var id = string.IsNullOrWhiteSpace(name) ? "idle" : name.Trim();
        var path = Path.Combine(_root, "scenarios", id + ".json");
        if (File.Exists(path))
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<BotScenario>(File.ReadAllText(path), JsonOpts.Api);
                if (loaded is { Steps.Count: > 0 })
                    return loaded with { Name = id };
            }
            catch (JsonException) { /* fall through */ }
        }

        return BotScenario.DefaultIdle(id);
    }

    private void EnsureDefaultScenarios()
    {
        var idlePath = Path.Combine(_root, "scenarios", "idle.json");
        if (File.Exists(idlePath))
            return;
        try
        {
            var bundled = Path.Combine(AppContext.BaseDirectory, "bots", "idle.scenario.json");
            if (!File.Exists(bundled))
            {
                // Dev checkout: docs/bots next to repo content root.
                var alt = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "docs", "bots", "idle.scenario.json"));
                if (File.Exists(alt))
                    bundled = alt;
            }

            if (File.Exists(bundled))
                File.Copy(bundled, idlePath);
            else
                File.WriteAllText(idlePath, JsonSerializer.Serialize(BotScenario.DefaultIdle("idle"), JsonOpts.Api));
        }
        catch (IOException) { /* ignore */ }
    }

    private SessionRecord? LatestSession(Guid profileId) =>
        _sessions.Snapshot()
            .Where(s => s.ProfileId == profileId)
            .OrderByDescending(s => s.StartedAt)
            .FirstOrDefault();

    private void Touch(Guid profileId, string username, string status, string? error, long? addMs = null)
    {
        var now = DateTimeOffset.UtcNow;
        _reports.AddOrUpdate(profileId,
            _ => new BotReport(profileId, username, status, addMs ?? 0, now, error),
            (_, prev) => prev with
            {
                Username = username,
                Status = status,
                TotalMs = prev.TotalMs + (addMs ?? 0),
                LastActivity = now,
                LastError = error
            });
        SaveReports();
    }

    private void LoadReports()
    {
        var path = Path.Combine(_root, "reports.json");
        if (!File.Exists(path))
            return;
        try
        {
            var list = JsonSerializer.Deserialize<List<BotReport>>(File.ReadAllText(path), JsonOpts.Api);
            if (list is null)
                return;
            foreach (var r in list)
                _reports[r.ProfileId] = r;
        }
        catch (JsonException) { /* ignore */ }
    }

    private void SaveReports()
    {
        try
        {
            var path = Path.Combine(_root, "reports.json");
            File.WriteAllText(path, JsonSerializer.Serialize(_reports.Values.ToList(), JsonOpts.Api));
        }
        catch (IOException) { /* ignore */ }
    }

    private sealed record BotRuntime(
        Guid ProfileId,
        string Username,
        string Address,
        string ScenarioName,
        CancellationTokenSource Cts,
        Stopwatch Clock);
}

public sealed record BotReport(
    Guid ProfileId,
    string Username,
    string Status,
    long TotalMs,
    DateTimeOffset LastActivity,
    string? LastError);

public sealed record BotScenario(string Name, int JitterMs, double TypoChance, List<BotStep> Steps)
{
    public static BotScenario DefaultIdle(string name) => new(
        name,
        JitterMs: 400,
        TypoChance: 0.08,
        Steps:
        [
            new BotStep("join", 0, null, Optional: false),
            new BotStep("wait", 15000, null, Optional: true),
            new BotStep("say", 2000, "привет", Optional: true),
            new BotStep("wait", 30000, null, Optional: true)
        ]);

    /// <summary>Keep required steps in place; shuffle contiguous optional runs so grids desync.</summary>
    public static List<BotStep> OrderSteps(IReadOnlyList<BotStep> steps)
    {
        var result = new List<BotStep>(steps.Count);
        var i = 0;
        while (i < steps.Count)
        {
            if (!steps[i].Optional)
            {
                result.Add(steps[i]);
                i++;
                continue;
            }

            var batch = new List<BotStep>();
            while (i < steps.Count && steps[i].Optional)
            {
                batch.Add(steps[i]);
                i++;
            }

            for (var j = batch.Count - 1; j > 0; j--)
            {
                var k = Random.Shared.Next(j + 1);
                (batch[j], batch[k]) = (batch[k], batch[j]);
            }

            result.AddRange(batch);
        }

        return result;
    }

    public static int WithJitter(int baseMs, int jitter)
    {
        if (baseMs <= 0)
            return 0;
        if (jitter <= 0)
            return baseMs;
        var delta = Random.Shared.Next(-jitter, jitter + 1);
        return Math.Max(0, baseMs + delta);
    }

    public static string MaybeTypo(string text, double chance)
    {
        if (string.IsNullOrEmpty(text) || chance <= 0 || Random.Shared.NextDouble() > chance)
            return text;
        var chars = text.ToCharArray();
        var i = Random.Shared.Next(chars.Length);
        chars[i] = (char)('а' + Random.Shared.Next(0, 32));
        return new string(chars);
    }
}

public sealed record BotStep(string Op, int PauseMs, string? Text, bool Optional = false);
