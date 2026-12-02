// layer: backend | responsibility: list and launch local Content.Server builds from local-servers next to the exe
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;

namespace Wizard.Launcher;

/// <summary>
/// Lightweight local SS14 server launcher. Builds live under
/// &lt;exe&gt;/local-servers/&lt;name&gt;/ — either a flat portable folder with Content.Server.exe,
/// or a mini-repo layout: bin/Content.Server + RobustToolbox/Resources + Resources (+ optional client.zip).
/// Falls back to %LOCALAPPDATA%\WizardLauncher\servers when the portable folder is absent.
/// </summary>
public sealed class LocalServerHost : IDisposable
{
    private readonly string _root;
    private readonly object _gate = new();
    private Process? _process;
    private string? _runningId;
    private string? _lastError;
    private string? _logPath;
    private HttpListener? _contentHttp;
    private string? _contentZip;

    public LocalServerHost(string dataDirectory)
    {
        var beside = Path.Combine(AppContext.BaseDirectory, "local-servers");
        _root = Directory.Exists(beside)
            ? beside
            : Path.Combine(dataDirectory, "servers");
        Directory.CreateDirectory(_root);
    }

    public string Root => _root;

    public IReadOnlyList<object> ListBuilds()
    {
        Directory.CreateDirectory(_root);
        // Pull pack folders from older Wizard zips / AppData / reference into this root.
        ForeignLauncherCache.ImportMissingLocalPacks(_root);
        var list = new List<object>();
        // wizard-en is the same upstream pack as wizards-vanilla — show one entry.
        var skipAlias = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(Path.Combine(_root, "wizards-vanilla"))
            && Directory.Exists(Path.Combine(_root, "wizard-en")))
            skipAlias.Add("wizard-en");

        foreach (var dir in Directory.EnumerateDirectories(_root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var id = Path.GetFileName(dir);
            if (id.Equals("README.md", StringComparison.OrdinalIgnoreCase))
                continue;
            if (skipAlias.Contains(id))
                continue;
            var exe = ResolveExe(dir);
            // Slim / Debug packs: Resources + RobustToolbox from any ready build on this PC.
            EnsureHydrated(dir, id, exe);
            exe = ResolveExe(dir);
            var layout = DescribeLayout(dir, exe);
            list.Add(new
            {
                id,
                name = id,
                ready = exe != null && layout.Ok,
                exe = exe == null ? null : Path.GetFileName(exe),
                running = string.Equals(_runningId, id, StringComparison.OrdinalIgnoreCase) && IsAlive(),
                hint = layout.Ok ? null : layout.Hint
            });
        }

        return list;
    }

    public object Status()
    {
        var alive = IsAlive();
        if (!alive)
        {
            lock (_gate)
            {
                if (_process is not null)
                {
                    // Process died under us — keep lastError from WatchExit if set.
                    if (string.IsNullOrWhiteSpace(_lastError))
                        _lastError = ReadCrashHint(_logPath) ?? "Локальный сервер завершился.";
                    _process.Dispose();
                    _process = null;
                    _runningId = null;
                    StopContentHttp();
                }
            }
        }

        return new
        {
            running = alive,
            id = alive ? _runningId : null,
            root = _root,
            address = DefaultAddress,
            lastError = _lastError,
            logPath = _logPath
        };
    }

    public object Launch(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || id.Contains('/') || id.Contains('\\') || id is "." or "..")
            throw new ApiException(400, "bad_request", "Некорректный id сборки.");

        var packDir = Path.Combine(_root, id);
        if (!Directory.Exists(packDir))
            throw new ApiException(404, "not_found", "Сборка не найдена. Положите Content.Server в local-servers\\<имя>.");

        var exe = ResolveExe(packDir)
            ?? throw new ApiException(400, "not_ready", "В папке нет Content.Server.exe / Robust.Server.exe.");

        EnsureHydrated(packDir, id, exe);
        exe = ResolveExe(packDir)
            ?? throw new ApiException(400, "not_ready", "В папке нет Content.Server.exe / Robust.Server.exe.");

        var layout = DescribeLayout(packDir, exe);
        if (!layout.Ok)
            throw new ApiException(400, "not_ready", layout.Hint ?? "Сборка неполная.");

        lock (_gate)
        {
            if (IsAlive())
                throw new ApiException(409, "already_running", "Локальный сервер уже запущен. Сначала остановите его.");

            _lastError = null;
            // Previous smoke / crashed launcher leave Content.Server on UDP 1212 → "Can not start server".
            KillOrphanServers(keepPid: null);
            var workDir = Path.GetDirectoryName(exe)!;
            var logDir = Path.Combine(packDir, "logs");
            Directory.CreateDirectory(logDir);
            _logPath = Path.Combine(logDir, "wizard-local-server.log");
            try { File.WriteAllText(_logPath, $"# start {DateTimeOffset.Now:u}{Environment.NewLine}"); }
            catch (IOException) { /* best-effort */ }

            var start = new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = workDir,
                UseShellExecute = false,
                // Redirected IO + visible console → Robust SystemConsoleManager throws Invalid handle forever.
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            var process = Process.Start(start)
                ?? throw new ApiException(500, "launch_failed", "Не удалось запустить сервер.");

            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data != null)
                    AppendLog(_logPath, e.Data);
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data != null)
                    AppendLog(_logPath, e.Data);
            };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            // Dev packs die in <2s when RobustToolbox/Resources/bin layout is wrong.
            Thread.Sleep(1500);
            if (process.HasExited)
            {
                var hint = ReadCrashHint(_logPath)
                           ?? $"Content.Server сразу вышел (код {SafeExit(process)}).";
                _lastError = hint;
                process.Dispose();
                throw new ApiException(500, "launch_failed", hint);
            }

            _process = process;
            _runningId = id;
            TryStartContentHttp(packDir);
            return new { ok = true, id, pid = process.Id, address = DefaultAddress, logPath = _logPath };
        }
    }

    public object Stop()
    {
        lock (_gate)
        {
            StopContentHttp();
            if (_process is null)
                return new { ok = true, stopped = false };

            try
            {
                if (!_process.HasExited)
                {
                    _process.Kill(entireProcessTree: true);
                    _process.WaitForExit(5000);
                }
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            finally
            {
                _process.Dispose();
                _process = null;
                _runningId = null;
            }

            return new { ok = true, stopped = true };
        }
    }

    private bool IsAlive()
    {
        lock (_gate)
        {
            try { return _process is { HasExited: false }; }
            catch (InvalidOperationException) { return false; }
        }
    }

    /// <summary>Default Robust net.port — clients connect here after Content.Server boots.</summary>
    public const string DefaultAddress = "ss14://127.0.0.1:1212";

    private void TryStartContentHttp(string packDir)
    {
        StopContentHttp();
        EnsurePackClientZip(packDir);
        var zip = Path.Combine(packDir, "client.zip");
        if (!File.Exists(zip))
            return;

        try
        {
            var listener = new HttpListener();
            listener.Prefixes.Add("http://127.0.0.1:8000/");
            listener.Start();
            _contentHttp = listener;
            _contentZip = zip;
            _ = Task.Run(() => ServeContentLoop(listener, zip));
        }
        catch (Exception ex)
        {
            AppendLog(_logPath, "content http :8000 failed: " + ex.Message);
        }
    }

    private void StopContentHttp()
    {
        var listener = _contentHttp;
        _contentHttp = null;
        _contentZip = null;
        if (listener is null)
            return;
        try { listener.Stop(); }
        catch (ObjectDisposedException) { }
        try { listener.Close(); }
        catch (ObjectDisposedException) { }
    }

    private static async Task ServeContentLoop(HttpListener listener, string zipPath)
    {
        while (listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await listener.GetContextAsync(); }
            catch (Exception) { break; }

            try
            {
                var path = ctx.Request.Url?.AbsolutePath ?? "/";
                if (path.Equals("/client.zip", StringComparison.OrdinalIgnoreCase)
                    || path.Equals("/", StringComparison.OrdinalIgnoreCase))
                {
                    ctx.Response.StatusCode = 200;
                    ctx.Response.ContentType = "application/zip";
                    await using var file = File.OpenRead(zipPath);
                    ctx.Response.ContentLength64 = file.Length;
                    await file.CopyToAsync(ctx.Response.OutputStream);
                }
                else
                {
                    ctx.Response.StatusCode = 404;
                }
            }
            catch (Exception)
            {
                try { ctx.Response.StatusCode = 500; } catch { /* ignore */ }
            }
            finally
            {
                try { ctx.Response.Close(); } catch { /* ignore */ }
            }
        }
    }

    private static void EnsureHydrated(string packDir, string id, string? exe)
    {
        ForeignLauncherCache.TryHydrateLocalPack(packDir, id);
        // Content.Server always resolves ../../RobustToolbox/Resources from the exe folder.
        // Flat packs (exe at pack root) therefore look in <launcher>/RobustToolbox — normalize to mini-repo.
        NormalizeFlatPackToMiniRepo(packDir);
        EnsurePackClientZip(packDir);
        var layout = DescribeLayout(packDir, ResolveExe(packDir));
        if (!layout.Ok)
            ForeignLauncherCache.TryHydrateLocalPack(packDir, id);
    }

    /// <summary>
    /// Keep pack client.zip Assemblies in sync with bin/Content.Client (local-dev has no CDN hash).
    /// </summary>
    internal static void EnsurePackClientZip(string packDir)
    {
        var clientDir = Path.Combine(packDir, "bin", "Content.Client");
        var zipPath = Path.Combine(packDir, "client.zip");
        if (!Directory.Exists(clientDir) || !File.Exists(Path.Combine(clientDir, "Content.Client.dll")))
            return;

        // Slim GitHub zips omit client.zip; pull the same pack id from another Wizard tree on this PC.
        if (!File.Exists(zipPath))
            TryCopyPeerClientZip(packDir, zipPath);

        var stampPath = zipPath + ".assemblies-stamp";
        var stamp = BuildClientAssembliesStamp(clientDir);
        if (File.Exists(zipPath) && File.Exists(stampPath)
            && string.Equals(File.ReadAllText(stampPath).Trim(), stamp, StringComparison.Ordinal))
            return;

        try
        {
            if (File.Exists(zipPath))
                PatchClientZipAssemblies(zipPath, clientDir);
            else
            {
                var resources = Path.Combine(packDir, "Resources");
                if (Directory.Exists(resources)
                    && (Directory.Exists(Path.Combine(resources, "Prototypes"))
                        || Directory.Exists(Path.Combine(resources, "Textures"))))
                {
                    // Slim GitHub zip omitted client.zip; Resources were hydrated — build a pack zip once.
                    BuildClientZipFromPack(zipPath, clientDir, resources);
                }
                else
                {
                    return; // No base zip+Resources yet — JOIN-NEEDS-CLIENT; don't invent a half pack.
                }
            }

            File.WriteAllText(stampPath, stamp);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Best-effort: join may still use a stale cache; surface via missing :8000.
            _ = ex;
        }
    }

    private static void TryCopyPeerClientZip(string packDir, string zipPath)
    {
        var id = Path.GetFileName(packDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(id))
            return;
        var destFull = Path.GetFullPath(packDir);
        foreach (var (foundId, srcPack) in ForeignLauncherCache.DiscoverLocalServerPacks())
        {
            if (!string.Equals(foundId, id, StringComparison.OrdinalIgnoreCase))
                continue;
            if (string.Equals(Path.GetFullPath(srcPack), destFull, StringComparison.OrdinalIgnoreCase))
                continue;
            var srcZip = Path.Combine(srcPack, "client.zip");
            if (!File.Exists(srcZip) || new FileInfo(srcZip).Length < 1024)
                continue;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);
                File.Copy(srcZip, zipPath, overwrite: false);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _ = ex;
            }
        }
    }

    private static string BuildClientAssembliesStamp(string clientDir)
    {
        using var sha = SHA256.Create();
        foreach (var file in Directory.EnumerateFiles(clientDir, "Content.*.dll").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(file);
            sha.TransformBlock(System.Text.Encoding.UTF8.GetBytes(name), 0, name.Length, null, 0);
            var bytes = File.ReadAllBytes(file);
            sha.TransformBlock(bytes, 0, bytes.Length, null, 0);
        }
        sha.TransformFinalBlock([], 0, 0);
        return Convert.ToHexString(sha.Hash!);
    }

    private static void PatchClientZipAssemblies(string zipPath, string clientDir)
    {
        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Update);
        foreach (var file in Directory.EnumerateFiles(clientDir, "Content.*.dll"))
        {
            var entryName = "Assemblies/" + Path.GetFileName(file);
            archive.GetEntry(entryName)?.Delete();
            archive.CreateEntryFromFile(file, entryName, CompressionLevel.Optimal);
        }
    }

    /// <summary>
    /// Build SS14 client.zip = Assemblies/* from Content.Client + Resources/* (hydrated slim packs).
    /// </summary>
    private static void BuildClientZipFromPack(string zipPath, string clientDir, string resourcesDir)
    {
        var partial = zipPath + ".partial";
        try
        {
            if (File.Exists(partial))
                File.Delete(partial);
            using (var archive = ZipFile.Open(partial, ZipArchiveMode.Create))
            {
                foreach (var file in Directory.EnumerateFiles(clientDir, "*.dll"))
                {
                    archive.CreateEntryFromFile(file, "Assemblies/" + Path.GetFileName(file),
                        CompressionLevel.Fastest);
                }

                foreach (var file in Directory.EnumerateFiles(resourcesDir, "*", SearchOption.AllDirectories))
                {
                    var relative = Path.GetRelativePath(resourcesDir, file).Replace('\\', '/');
                    if (string.IsNullOrWhiteSpace(relative) || relative.StartsWith("..", StringComparison.Ordinal))
                        continue;
                    archive.CreateEntryFromFile(file, relative, CompressionLevel.Fastest);
                }
            }

            if (File.Exists(zipPath))
                File.Delete(zipPath);
            File.Move(partial, zipPath);
        }
        catch
        {
            try { if (File.Exists(partial)) File.Delete(partial); } catch { /* ignore */ }
            throw;
        }
    }

    /// <summary>
    /// Move flat Content.Server.exe (+ deps) into bin/Content.Server so ../../ hits pack-root Resources.
    /// </summary>
    private static void NormalizeFlatPackToMiniRepo(string packDir)
    {
        var flatExe = Path.Combine(packDir, "Content.Server.exe");
        var nestedExe = Path.Combine(packDir, "bin", "Content.Server", "Content.Server.exe");
        if (!File.Exists(flatExe) || File.Exists(nestedExe))
            return;

        var dest = Path.Combine(packDir, "bin", "Content.Server");
        Directory.CreateDirectory(dest);

        // Keep Resources / RobustToolbox / client.zip / logs / bin at pack root.
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "bin", "Resources", "RobustToolbox", "client.zip", "logs",
            "Resources.MISSING.md", "JOIN-NEEDS-CLIENT.md"
        };

        foreach (var entry in Directory.EnumerateFileSystemEntries(packDir))
        {
            var name = Path.GetFileName(entry);
            if (keep.Contains(name))
                continue;
            var target = Path.Combine(dest, name);
            try
            {
                if (Directory.Exists(entry))
                {
                    if (!Directory.Exists(target))
                        Directory.Move(entry, target);
                }
                else if (File.Exists(entry))
                {
                    if (!File.Exists(target))
                        File.Move(entry, target);
                }
            }
            catch (IOException)
            {
                // File locked — leave in place; launch may still fail and surface the hint.
            }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static (bool Ok, string? Hint) DescribeLayout(string packDir, string? exe)
    {
        if (exe is null)
            return (false, "Нет Content.Server.exe / Robust.Server.exe.");

        var workDir = Path.GetDirectoryName(exe)!;
        // Dev Content.Server resolves ../../RobustToolbox/Resources and ../../Resources from the exe dir.
        var robust = Path.GetFullPath(Path.Combine(workDir, "..", "..", "RobustToolbox", "Resources"));
        var contentRes = Path.GetFullPath(Path.Combine(workDir, "..", "..", "Resources"));
        // Only the exe path decides mini-repo — a stray bin/Content.Client must not force ../../ checks.
        var nested = workDir.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}",
            StringComparison.OrdinalIgnoreCase);

        // Flat portable: Resources next to Content.Server.exe (also covers packs that also have bin/Client).
        if (Directory.Exists(Path.Combine(workDir, "Resources"))
            || Directory.Exists(Path.Combine(packDir, "Resources")))
            return (true, null);

        if (nested)
        {
            if (!Directory.Exists(robust) && !Directory.Exists(Path.Combine(packDir, "RobustToolbox", "Resources")))
                return (false, "Нет RobustToolbox\\Resources (mini-repo). Нужен релиз ≥1.2.8.");
            if (!Directory.Exists(contentRes) && !Directory.Exists(Path.Combine(packDir, "Resources")))
                return (false, "Нет Resources контента (mini-repo). Нужен релиз ≥1.2.8.");
            return (true, null);
        }

        // Flat pack with RobustToolbox two levels up (legacy).
        if (Directory.Exists(robust)
            || Directory.Exists(Path.Combine(packDir, "RobustToolbox", "Resources")))
            return (true, null);

        return (false,
            "Сырой Content.Server без Resources — сервер падает сразу. Нужен полный пак или автокэш Resources.");
    }

    private static string? ResolveExe(string dir)
    {
        foreach (var relative in new[]
                 {
                     Path.Combine("bin", "Content.Server", "Content.Server.exe"),
                     Path.Combine("bin", "Content.Server", "Robust.Server.exe"),
                     "Content.Server.exe",
                     "Robust.Server.exe"
                 })
        {
            var path = Path.Combine(dir, relative);
            if (File.Exists(path))
                return path;
        }

        // Nested bin/*/Content.*.Server.exe
        var bin = Path.Combine(dir, "bin");
        if (Directory.Exists(bin))
        {
            foreach (var sub in Directory.EnumerateDirectories(bin))
            {
                foreach (var name in new[] { "Content.Server.exe", "Robust.Server.exe" })
                {
                    var path = Path.Combine(sub, name);
                    if (File.Exists(path))
                        return path;
                }

                foreach (var path in Directory.EnumerateFiles(sub, "*Server.exe"))
                {
                    var file = Path.GetFileName(path);
                    if (file.Contains("Client", StringComparison.OrdinalIgnoreCase)
                        || file.Contains("Packaging", StringComparison.OrdinalIgnoreCase))
                        continue;
                    return path;
                }
            }
        }

        foreach (var path in Directory.EnumerateFiles(dir, "*.exe"))
        {
            var file = Path.GetFileName(path);
            if (file.Equals("Content.Packaging.exe", StringComparison.OrdinalIgnoreCase)
                || file.Equals("Robust.Packaging.exe", StringComparison.OrdinalIgnoreCase)
                || file.Contains("Client", StringComparison.OrdinalIgnoreCase))
                continue;
            if (file.EndsWith("Server.exe", StringComparison.OrdinalIgnoreCase)
                || file.Equals("Robust.Server.exe", StringComparison.OrdinalIgnoreCase))
                return path;
        }

        return null;
    }

    private static void AppendLog(string? path, string line)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;
        LogFile.Append(path, line + Environment.NewLine);
    }

    /// <summary>Kill stray Content.Server / Robust.Server so default UDP 1212 is free.</summary>
    private static void KillOrphanServers(int? keepPid)
    {
        foreach (var name in new[] { "Content.Server", "Robust.Server" })
        {
            Process[] procs;
            try { procs = Process.GetProcessesByName(name); }
            catch { continue; }

            foreach (var p in procs)
            {
                try
                {
                    if (keepPid is int k && p.Id == k)
                        continue;
                    if (!p.HasExited)
                    {
                        p.Kill(entireProcessTree: true);
                        p.WaitForExit(3000);
                    }
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
                finally
                {
                    try { p.Dispose(); } catch { /* ignore */ }
                }
            }
        }
    }

    private static string? ReadCrashHint(string? logPath)
    {
        if (string.IsNullOrWhiteSpace(logPath) || !File.Exists(logPath))
            return null;
        try
        {
            var lines = File.ReadAllLines(logPath);
            string? pick = null;
            for (var i = lines.Length - 1; i >= 0; i--)
            {
                var line = lines[i];
                if (line.Contains("port 1212", StringComparison.OrdinalIgnoreCase)
                    || line.Contains("Unable to setup networking", StringComparison.OrdinalIgnoreCase)
                    || line.Contains("DirectoryNotFoundException", StringComparison.Ordinal)
                    || line.Contains("Specified directory does not exist", StringComparison.Ordinal)
                    || line.Contains("Unhandled exception", StringComparison.OrdinalIgnoreCase))
                {
                    if (line.Contains("port 1212", StringComparison.OrdinalIgnoreCase)
                        || line.Contains("Unable to setup networking", StringComparison.OrdinalIgnoreCase))
                        return "Порт 1212 занят — останови другой локальный сервер и попробуй снова.";
                    pick ??= TrimHint(line);
                }
                else if (pick is null
                         && line.Contains("FATL", StringComparison.Ordinal)
                         && !line.Contains("Can not start server", StringComparison.OrdinalIgnoreCase))
                {
                    pick = TrimHint(line);
                }
            }

            if (pick is not null)
                return pick;

            var tail = string.Join(" | ", lines.Reverse().Take(3).Reverse());
            return string.IsNullOrWhiteSpace(tail) ? null : TrimHint(tail);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static string TrimHint(string line)
    {
        line = line.Trim();
        if (line.Length > 280)
            line = line[..277] + "…";
        return line;
    }

    private static int SafeExit(Process process)
    {
        try { return process.ExitCode; }
        catch { return -1; }
    }

    public void Dispose() => Stop();
}
