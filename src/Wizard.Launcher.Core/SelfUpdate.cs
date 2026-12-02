// layer: backend | responsibility: download GitHub portable zip and apply it after the host exits
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Wizard.Launcher;

/// <summary>
/// Portable self-update: download the latest Wizard-Launcher zip, stage it, then spawn a
/// wait-pid helper that copies over <see cref="InstallDir"/> after this process exits.
/// Sound pattern from Musya (helper + --wait-pid); no separate Updater.exe required.
/// </summary>
public static class SelfUpdate
{
    private static readonly object Gate = new();
    private static string _phase = "idle";
    private static string? _message;
    private static string? _error;
    private static string? _latest;
    private static long _bytesReceived;
    private static long _bytesTotal;
    private static bool _busy;
    private static Action? _requestExit;
    private static Action<string>? _log;
    private static string _installDir = AppContext.BaseDirectory;
    private static string _exeName = "WizardLauncher.exe";

    public static void Configure(string installDir, string exeName, Action requestExit, Action<string>? log = null)
    {
        _installDir = Path.GetFullPath(installDir);
        _exeName = string.IsNullOrWhiteSpace(exeName) ? "WizardLauncher.exe" : exeName;
        _requestExit = requestExit;
        _log = log;
    }

    public static object Status()
    {
        lock (Gate)
        {
            return new
            {
                phase = _phase,
                message = _message,
                error = _error,
                latest = _latest,
                bytesReceived = _bytesReceived,
                bytesTotal = _bytesTotal,
                busy = _busy
            };
        }
    }

    public static object Start()
    {
        lock (Gate)
        {
            if (_busy)
                throw new ApiException(409, "update_busy", "Обновление уже идёт.");
            _busy = true;
            _phase = "checking";
            _message = "Проверяю GitHub…";
            _error = null;
            _bytesReceived = 0;
            _bytesTotal = 0;
        }

        _ = Task.Run(RunAsync);
        return Status();
    }

    private static async Task RunAsync()
    {
        string? staging = null;
        string? zipPath = null;
        try
        {
            // Bust the 15-minute AppVersion cache so Apply sees a fresh release probe.
            AppVersion.InvalidateCache();
            var check = await AppVersion.CheckLatestAsync(CancellationToken.None);
            if (!string.IsNullOrWhiteSpace(check.Error) && string.IsNullOrWhiteSpace(check.Latest))
                throw new ApiException(502, "update_check_failed", "Не удалось проверить обновления: " + check.Error);
            if (!check.UpdateAvailable || string.IsNullOrWhiteSpace(check.Latest))
                throw new ApiException(409, "up_to_date", "Уже установлена последняя версия (" + check.Version + ").");
            if (string.IsNullOrWhiteSpace(check.DownloadUrl))
                throw new ApiException(502, "no_asset", "В релизе нет zip-ассета для скачивания.");
            if (!IsAllowedDownload(check.DownloadUrl, out var downloadUri))
                throw new ApiException(400, "bad_download", "URL обновления не с GitHub Releases.");

            Set("downloading", "Скачиваю v" + check.Latest + "…", check.Latest);

            var work = Path.Combine(Path.GetTempPath(), "WizardLauncher-update-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            zipPath = Path.Combine(work, "update.zip");
            staging = Path.Combine(work, "staging");
            Directory.CreateDirectory(staging);

            await DownloadAsync(downloadUri, zipPath, CancellationToken.None);

            Set("extracting", "Распаковываю…", check.Latest);
            ZipExtract.Extract(zipPath, staging);
            NormalizeStagingRoot(staging);

            var exe = Path.Combine(staging, _exeName);
            if (!File.Exists(exe))
                throw new ApiException(502, "bad_zip", "В архиве нет " + _exeName + ".");

            Set("restarting", "Закрываю лаунчер и подменяю файлы…", check.Latest);
            LaunchApplyHelper(staging);
            _log?.Invoke("self-update: helper spawned for v" + check.Latest + "; exiting host");
            try { _requestExit?.Invoke(); }
            catch (Exception ex)
            {
                _log?.Invoke("self-update: requestExit failed: " + ex.Message);
                throw new ApiException(500, "exit_failed", "Файлы готовы, но не удалось закрыть лаунчер: " + ex.Message);
            }
        }
        catch (ApiException ex)
        {
            Fail(ex.Message);
            Cleanup(zipPath, staging);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException
                                       or TaskCanceledException or InvalidDataException or JsonException)
        {
            Fail(ex.Message);
            Cleanup(zipPath, staging);
        }
    }

    private static async Task DownloadAsync(Uri url, string dest, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("WizardLauncher", AppVersion.Local));
        // Same optional token as AppVersion — private release assets 404/401 without it.
        AppVersion.ApplyGitHubAuth(http);
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength ?? -1;
        lock (Gate) { _bytesTotal = total; _bytesReceived = 0; }

        await using var input = await response.Content.ReadAsStreamAsync(ct);
        await using var output = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        var buffer = new byte[81920];
        long readTotal = 0;
        while (true)
        {
            var read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), ct);
            if (read <= 0)
                break;
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
            readTotal += read;
            lock (Gate) { _bytesReceived = readTotal; }
        }
    }

    private static void LaunchApplyHelper(string stagingDir)
    {
        var target = _installDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var exePath = Path.Combine(target, _exeName);
        var script = Path.Combine(Path.GetTempPath(), "wizard-apply-" + Guid.NewGuid().ToString("N") + ".cmd");
        var pid = Environment.ProcessId;

        // cmd wait-pid → robocopy → start launcher → cleanup staging + script
        var body = new StringBuilder();
        body.AppendLine("@echo off");
        body.AppendLine("setlocal");
        body.AppendLine($":wait");
        body.AppendLine($"tasklist /FI \"PID eq {pid}\" | find \"{pid}\" >NUL");
        body.AppendLine("if not errorlevel 1 (");
        body.AppendLine("  timeout /t 1 /nobreak >NUL");
        body.AppendLine("  goto wait");
        body.AppendLine(")");
        body.AppendLine($"robocopy \"{stagingDir}\" \"{target}\" /E /IS /IT /R:2 /W:1 /NFL /NDL /NJH /NJS /NP");
        // robocopy exit 0-7 = success-ish
        body.AppendLine($"start \"\" \"{exePath}\"");
        body.AppendLine($"rmdir /s /q \"{Path.GetDirectoryName(stagingDir)}\"");
        body.AppendLine($"del \"%~f0\"");
        File.WriteAllText(script, body.ToString(), Encoding.ASCII);

        Process.Start(new ProcessStartInfo
        {
            FileName = script,
            UseShellExecute = true,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        });
    }

    /// <summary>Zip may contain a single top-level folder — promote its children.</summary>
    internal static void NormalizeStagingRoot(string staging)
    {
        var entries = Directory.GetFileSystemEntries(staging);
        if (entries.Length != 1 || !Directory.Exists(entries[0]))
            return;
        var root = entries[0];
        if (File.Exists(Path.Combine(root, _exeName)) || File.Exists(Path.Combine(root, "Wizard.Launcher.App.exe")))
        {
            foreach (var child in Directory.GetFileSystemEntries(root))
            {
                var name = Path.GetFileName(child);
                var dest = Path.Combine(staging, name);
                if (Directory.Exists(child))
                {
                    if (Directory.Exists(dest))
                        Directory.Delete(dest, recursive: true);
                    Directory.Move(child, dest);
                }
                else
                {
                    if (File.Exists(dest))
                        File.Delete(dest);
                    File.Move(child, dest);
                }
            }
            Directory.Delete(root, recursive: true);
        }
    }

    internal static bool IsAllowedDownload(string? url, out Uri uri)
    {
        uri = null!;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) || parsed.Scheme != Uri.UriSchemeHttps)
            return false;
        var host = parsed.Host;
        if (!host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            && !host.Equals("objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
            && !host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase))
            return false;
        // Direct release asset path on github.com must be our public portable repo.
        if (host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
        {
            var path = parsed.AbsolutePath;
            if (!path.Contains("/WizardLauncher/WizardLauncheralpha-/", StringComparison.OrdinalIgnoreCase))
                return false;
        }

        uri = parsed;
        return true;
    }

    private static void Set(string phase, string message, string? latest)
    {
        lock (Gate)
        {
            _phase = phase;
            _message = message;
            _latest = latest;
            _error = null;
        }
        _log?.Invoke("self-update: " + message);
    }

    private static void Fail(string message)
    {
        lock (Gate)
        {
            _phase = "error";
            _error = message;
            _message = message;
            _busy = false;
        }
        _log?.Invoke("self-update: error: " + message);
    }

    private static void Cleanup(string? zipPath, string? staging)
    {
        try
        {
            var root = staging is not null ? Path.GetDirectoryName(staging) : null;
            if (root is not null && Directory.Exists(root))
                Directory.Delete(root, recursive: true);
            else if (zipPath is not null && File.Exists(zipPath))
                File.Delete(zipPath);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
