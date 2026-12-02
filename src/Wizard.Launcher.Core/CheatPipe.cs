// layer: backend | responsibility: named-pipe name + JSON protocol launcher ↔ cheat per window
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace Wizard.Launcher;

/// <summary>
/// Pipe name + JSON line protocol for Melee/Eyes/ESP control from the launcher UI.
/// </summary>
public static class CheatPipe
{
    public static string NameForWindow(Guid profileId, int processId) =>
        @"\\.\pipe\WizardCheat-" + profileId.ToString("N") + "-" + processId;

    public static string ShortName(Guid profileId, int processId) =>
        "WizardCheat-" + profileId.ToString("N") + "-" + processId;

    public sealed record Snapshot(
        bool MeleeArmed,
        bool EspEnabled,
        bool EspDetails,
        int EyeLayer,
        bool FaceTarget,
        float EspRange,
        bool AimAssist = false,
        bool SilentAim = false,
        bool AutoSlipWalk = true);

    public sealed record Command(
        string Op,
        bool? MeleeArmed = null,
        bool? EspEnabled = null,
        bool? EspDetails = null,
        int? EyeLayer = null,
        bool? FaceTarget = null,
        string? Text = null,
        bool? AimAssist = null,
        bool? SilentAim = null,
        bool? AutoSlipWalk = null,
        string? EspPlusPlusUrl = null,
        string? EspPlusPlusToken = null,
        string? RadarServerAddress = null);

    public static string Serialize(object value) =>
        JsonSerializer.Serialize(value, JsonOpts.Api) + "\n";

    public static async Task<Snapshot?> QueryAsync(Guid profileId, int processId, CancellationToken ct)
    {
        try
        {
            await using var pipe = new NamedPipeClientStream(".", ShortName(profileId, processId), PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(800, ct);
            var payload = Encoding.UTF8.GetBytes(Serialize(new Command("get")));
            await pipe.WriteAsync(payload, ct);
            await pipe.FlushAsync(ct);
            using var reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
            var line = await reader.ReadLineAsync(ct);
            if (string.IsNullOrWhiteSpace(line))
                return null;
            return JsonSerializer.Deserialize<Snapshot>(line, JsonOpts.Api);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or OperationCanceledException)
        {
            return null;
        }
    }

    public static async Task<Snapshot?> ApplyAsync(Guid profileId, int processId, Command command, CancellationToken ct)
    {
        try
        {
            await using var pipe = new NamedPipeClientStream(".", ShortName(profileId, processId), PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(800, ct);
            var cmd = command with { Op = string.IsNullOrWhiteSpace(command.Op) ? "set" : command.Op };
            var payload = Encoding.UTF8.GetBytes(Serialize(cmd));
            await pipe.WriteAsync(payload, ct);
            await pipe.FlushAsync(ct);
            using var reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
            var line = await reader.ReadLineAsync(ct);
            if (string.IsNullOrWhiteSpace(line))
                return null;
            return JsonSerializer.Deserialize<Snapshot>(line, JsonOpts.Api);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or OperationCanceledException)
        {
            return null;
        }
    }
}
