// layer: game | responsibility: named-pipe server so the launcher can toggle Melee/Eyes/ESP
using System.IO.Pipes;
using System.Text;
using Content.Client.GameTicking;
using System.Text.Json;
using System.Text.Json.Serialization;
using Robust.Client.Console;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;

namespace Wizard.Cheats.Melee;

internal static class CheatPipeServer
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static CancellationTokenSource? _cts;

    public static bool FaceTarget
    {
        get => CheatFlags.FaceTarget;
        set => CheatFlags.FaceTarget = value;
    }

    /// <summary>Deprecated pipe field — maps to SilentAim.</summary>
    public static bool AimAssist
    {
        get => CheatFlags.SilentAim;
        set { if (value) CheatFlags.SilentAim = true; }
    }

    public static bool SilentAim
    {
        get => CheatFlags.SilentAim;
        set => CheatFlags.SilentAim = value;
    }

    public static bool AutoSlipWalk
    {
        get => CheatFlags.AntiSoap;
        set => CheatFlags.AntiSoap = value;
    }

    /// <summary>Pipe mirror of <see cref="CheatFlags.AllowCollateral"/>.</summary>
    public static bool AllowCollateral
    {
        get => CheatFlags.AllowCollateral;
        set => CheatFlags.AllowCollateral = value;
    }

    public static bool AutoFire
    {
        get => CheatFlags.AutoFire;
        set => CheatFlags.AutoFire = value;
    }

    public static void Start(Guid profileId)
    {
        Stop();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        var pid = Environment.ProcessId;
        var name = PipeName(profileId, pid);
        _ = Task.Run(() => ServeLoop(name, token), token);
        MeleeHost.Log($"pipe: listening {name}");
    }

    public static void Stop()
    {
        try { _cts?.Cancel(); } catch { /* ignore */ }
        _cts?.Dispose();
        _cts = null;
    }

    internal static string PipeName(Guid profileId, int processId) =>
        "WizardCheat-" + profileId.ToString("N") + "-" + processId;

    private static async Task ServeLoop(string name, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(ct);
                using var reader = new StreamReader(server, Encoding.UTF8, false, 1024, leaveOpen: true);
                var line = await reader.ReadLineAsync(ct);
                if (!string.IsNullOrWhiteSpace(line))
                {
                    try
                    {
                        var cmd = JsonSerializer.Deserialize<PipeCommand>(line, Json);
                        if (cmd is not null && !string.Equals(cmd.Op, "get", StringComparison.OrdinalIgnoreCase))
                            Apply(cmd);
                    }
                    catch (JsonException) { /* ignore */ }
                }

                var snap = new PipeSnapshot(
                    MeleeHost.Armed,
                    MeleeHost.EspEnabled,
                    MeleeHost.EspDetails,
                    EyeVision.Layer,
                    CheatFlags.FaceTarget,
                    EyeVision.EspRange,
                    CheatFlags.SilentAim,
                    CheatFlags.SilentAim,
                    CheatFlags.AntiSoap,
                    CheatFlags.AllowCollateral,
                    CheatFlags.AutoFire);
                var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(snap, Json) + "\n");
                await server.WriteAsync(bytes, ct);
                await server.FlushAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                MeleeHost.ReportOnce("pipe-loop", ex);
                try { await Task.Delay(250, ct); } catch { break; }
            }
        }
    }

    private static void Apply(PipeCommand cmd)
    {
        var op = cmd.Op ?? "";
        if (string.Equals(op, "say", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(cmd.Text))
                MeleeChat.TrySay(cmd.Text);
        }
        else if (string.Equals(op, "cmd", StringComparison.OrdinalIgnoreCase))
        {
            TryConsole(cmd.Text);
        }
        else if (string.Equals(op, "stations", StringComparison.OrdinalIgnoreCase))
        {
            DumpStations();
        }
        else if (string.Equals(op, "join", StringComparison.OrdinalIgnoreCase))
        {
            TryJoin(cmd.Text);
        }
        else if (!string.IsNullOrWhiteSpace(cmd.Text))
        {
            MeleeChat.TrySay(cmd.Text);
        }

        if (cmd.MeleeArmed is { } armed)
            MeleeHost.SetMeleeMaster(armed);
        if (cmd.EspEnabled is { } esp)
            MeleeHost.SetEsp(esp, cmd.EspDetails);
        else if (cmd.EspDetails is { } details)
            MeleeHost.SetEspDetails(details);
        if (cmd.EyeLayer is { } layer)
            EyeVision.Layer = layer;
        if (cmd.FaceTarget is { } face)
            CheatFlags.FaceTarget = face;
        if (cmd.SilentAim is { } silent)
            CheatFlags.SilentAim = silent;
        else if (cmd.AimAssist is { } legacyAssist && legacyAssist)
            CheatFlags.SilentAim = true;
        if (cmd.AutoFire is { } autoFire)
            CheatFlags.AutoFire = autoFire;
        if (cmd.AutoSlipWalk is { } slip)
            CheatFlags.AntiSoap = slip;
        if (cmd.AllowCollateral is { } collateral)
            CheatFlags.AllowCollateral = collateral;
        if (cmd.SilentAim is not null || cmd.AimAssist is not null || cmd.AutoFire is not null
            || cmd.AllowCollateral is not null || cmd.FaceTarget is not null
            || cmd.AutoSlipWalk is not null)
            CheatConfigStore.SaveMasters();
        if (!string.IsNullOrWhiteSpace(cmd.EspPlusPlusUrl))
            EspPlusPlusClient.BaseUrl = cmd.EspPlusPlusUrl;
        if (cmd.EspPlusPlusToken is not null)
            EspPlusPlusClient.SessionToken = string.IsNullOrWhiteSpace(cmd.EspPlusPlusToken)
                ? null
                : cmd.EspPlusPlusToken;
        // Radar ingest lives in Wizard.Cheats.Radar (env WIZARD_RADAR_*), not Melee.
        // Refresh HUD strip after pipe-driven toggles.
        MeleeHost.RefreshStatus();
    }

    /// <summary>Run any client console command (late-join, toggleready, say, …).</summary>
    private static void TryConsole(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;
        try
        {
            if (IoCManager.Instance is null)
                return;
            IoCManager.Resolve<IClientConsoleHost>().ExecuteCommand(text);
            MeleeHost.Log("cmd: " + text);
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("cmd", ex);
        }
    }

    /// <summary>Log stations and available jobs (line format: job station=&lt;id&gt; id=&lt;job&gt; slots=&lt;n&gt;).</summary>
    private static void DumpStations()
    {
        try
        {
            if (IoCManager.Instance is null)
                return;
            var ticker = ResolveTicker();
            if (ticker is null)
            {
                MeleeHost.Log("stations: ticker not found");
                return;
            }

            var type = ticker.GetType();
            if (type.GetProperty("StationNames")?.GetValue(ticker) is System.Collections.IEnumerable stations)
                foreach (var kv in stations)
                    MeleeHost.Log($"station {KeyOf(kv)} = {ValueOf(kv)}");
            if (type.GetProperty("JobsAvailable")?.GetValue(ticker) is System.Collections.IEnumerable jobs)
                foreach (var kv in jobs)
                {
                    var station = KeyOf(kv);
                    if (ValueOf(kv) is not System.Collections.IEnumerable list)
                        continue;
                    foreach (var jkv in list)
                        MeleeHost.Log($"job station={station} id={KeyOf(jkv)} slots={ValueOf(jkv)}");
                }
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("stations", ex);
        }
    }

    /// <summary>Late-join through the same console path as LateJoinGui: joingame &lt;job&gt; &lt;station&gt;.</summary>
    private static void TryJoin(string? preferredJob)
    {
        try
        {
            if (IoCManager.Instance is null)
                return;
            var ticker = ResolveTicker();
            if (ticker is null)
            {
                MeleeHost.Log("join: ticker not found");
                return;
            }

            if (ticker.GetType().GetProperty("JobsAvailable")?.GetValue(ticker) is not System.Collections.IEnumerable stations)
            {
                MeleeHost.Log("join: no jobs");
                return;
            }

            string? stationId = null;
            string? chosen = null;
            foreach (var kv in stations)
            {
                var station = KeyOf(kv);
                if (ValueOf(kv) is not System.Collections.IEnumerable jobs)
                    continue;
                string? first = null;
                var hasPreferred = false;
                foreach (var jkv in jobs)
                {
                    var id = KeyOf(jkv);
                    if (string.IsNullOrWhiteSpace(id))
                        continue;
                    first ??= id;
                    if (!string.IsNullOrWhiteSpace(preferredJob)
                        && string.Equals(id, preferredJob, StringComparison.OrdinalIgnoreCase))
                    {
                        hasPreferred = true;
                        break;
                    }
                }

                if (first is null)
                    continue;
                stationId = station;
                chosen = hasPreferred ? preferredJob : first;
                if (hasPreferred)
                    break;
            }

            if (string.IsNullOrWhiteSpace(stationId) || string.IsNullOrWhiteSpace(chosen))
            {
                MeleeHost.Log("join: no station/job");
                return;
            }

            var command = $"joingame {chosen} {stationId}";
            IoCManager.Resolve<IClientConsoleHost>().ExecuteCommand(command);
            MeleeHost.Log("join: " + command);
        }
        catch (Exception ex)
        {
            MeleeHost.ReportOnce("join", ex);
        }
    }

    private static object? ResolveTicker()
    {
        var esm = IoCManager.Resolve<IEntitySystemManager>();
        var type = esm.GetEntitySystemTypes().FirstOrDefault(t => t.Name == "ClientGameTicker");
        if (type is null)
            return null;
        return esm.TryGetEntitySystem(type, out var system) ? system : null;
    }

    private static string? KeyOf(object kv) =>
        kv.GetType().GetProperty("Key", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            ?.GetValue(kv)?.ToString();

    private static object? ValueOf(object kv) =>
        kv.GetType().GetProperty("Value", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            ?.GetValue(kv);

    private sealed record PipeCommand(
        string? Op,
        bool? MeleeArmed,
        bool? EspEnabled,
        bool? EspDetails,
        int? EyeLayer,
        bool? FaceTarget,
        string? Text,
        bool? AimAssist,
        bool? SilentAim,
        bool? AutoSlipWalk,
        bool? AllowCollateral,
        bool? AutoFire,
        string? EspPlusPlusUrl,
        string? EspPlusPlusToken,
        string? RadarServerAddress);

    private sealed record PipeSnapshot(
        bool MeleeArmed,
        bool EspEnabled,
        bool EspDetails,
        int EyeLayer,
        bool FaceTarget,
        float EspRange,
        bool AimAssist,
        bool SilentAim,
        bool AutoSlipWalk,
        bool AllowCollateral,
        bool AutoFire);
}
