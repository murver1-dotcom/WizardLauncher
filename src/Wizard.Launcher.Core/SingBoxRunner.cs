// layer: proxy | responsibility: runs one sing-box per profile with its own config, port lease and cleanup
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Wizard.Launcher;

// Запускает sing-box с локальным SOCKS5-инбаундом на случайном порту и нужным outbound.
// Дальше игра ходит через обычный UdpRelay на 127.0.0.1, то есть UDP остаётся нашим.
public sealed class SingBoxRunner : IAsyncDisposable
{
    private readonly Process _process;
    private readonly string _dir;
    private readonly string _pidPath;
    private readonly string _configPath = "";
    private readonly int _processId;
    private int _disposed;
    private int _hasExited;
    private int _reported;
    private int _exitCode;
    private volatile bool _expectedExit;

    private SingBoxRunner(Process process, string dir, int port, string user, string password, string attempt, string configPath)
    {
        _process = process;
        _dir = dir;
        // Pid рядом со своим конфигом: у профиля может быть два живых туннеля на разных серверах.
        _pidPath = Path.Combine(dir, $"sing-box-{attempt}.pid");
        _configPath = configPath;
        _processId = process.Id; // после Dispose() _process.Id бросает, поэтому кешируем
        Port = port;
        UserName = user;
        Password = password;
        _process.EnableRaisingEvents = true;
        _process.Exited += OnProcessExited;
    }

    public int Port { get; }

    // Логин и пароль локального инбаунда: чужой процесс не должен ездить нашим туннелем.
    public string UserName { get; }
    public string Password { get; }

    public int ProcessId => _processId;
    public bool HasExited => Volatile.Read(ref _hasExited) == 1;
    public int ExitCode => Volatile.Read(ref _exitCode);
    public event Action<int>? UnexpectedExit;

    // Смерть ребёнка вне нашего Dispose — сигнал сессионному сторожу (03.1-03).
    // Ошибка одного подписчика не должна глушить остальных и поток событий Process.
    private void OnProcessExited(object? sender, EventArgs e)
    {
        Interlocked.Exchange(ref _hasExited, 1);
        try
        {
            if (_expectedExit)
                return;
            // Dispose мог успеть освободить Process до нас — тогда код берём из снимка.
            var code = ExitCodeSnapshot();
            Volatile.Write(ref _exitCode, code);
            if (Interlocked.Exchange(ref _reported, 1) == 1)
                return; // Dispose уже сообщил об этом выходе
            RaiseUnexpectedExit(code);
        }
        catch (Exception) { }
    }

    private int ExitCodeSnapshot()
    {
        try { return _process.ExitCode; }
        catch (InvalidOperationException) { return Volatile.Read(ref _exitCode); }
    }

    private void RaiseUnexpectedExit(int code)
    {
        if (UnexpectedExit is not { } handlers)
            return;
        foreach (var handler in handlers.GetInvocationList().Cast<Action<int>>())
        {
            try { handler(code); }
            catch (Exception) { }
        }
    }

    // Тестовые швы: подменить путь к бинарю или принудить промах.
    internal static string? ExecutableOverride;
    internal static bool ExecutableOverrideMissing;

    private static readonly object ExecutableLock = new();
    private static string? _executableCache;

    public static string? Executable
    {
        get
        {
            if (ExecutableOverrideMissing)
                return null;
            if (ExecutableOverride is { } forced)
                return forced;

            lock (ExecutableLock)
            {
                if (_executableCache != null)
                    return _executableCache;
            }

            var path = ResolveExecutable();
            if (path == null)
                return null; // промах не кешируем: поздний winget install должен подхватиться

            lock (ExecutableLock)
                return _executableCache ??= path;
        }
    }

    private static string? ResolveExecutable()
    {
        var path = Environment.GetEnvironmentVariable("PATH")?
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(dir => Path.Combine(dir, "sing-box.exe"))
            .FirstOrDefault(File.Exists);
        if (path != null)
            return path;

        var packages = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "WinGet", "Packages");
        if (!Directory.Exists(packages))
            return null;

        return Directory.EnumerateFiles(packages, "sing-box.exe", SearchOption.AllDirectories).FirstOrDefault();
    }

    // Конфиги туннелей содержат ключи: после падения они не должны переживать перезапуск.
    // Оставшиеся pid-файлы указывают на осиротевшие sing-box — их добиваем.
    public static void CleanStaleTunnelFiles(string dataDirectory)
    {
        try
        {
            var root = Path.Combine(dataDirectory, "tunnels");
            if (!Directory.Exists(root))
                return;

            foreach (var pidFile in Directory.EnumerateFiles(root, "*.pid", SearchOption.AllDirectories))
            {
                KillStaleSingBox(pidFile);
                TryDelete(pidFile);
            }

            foreach (var file in Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories))
                TryDelete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Уборка не должна мешать старту хоста.
        }
    }

    private static void KillStaleSingBox(string pidFile)
    {
        try
        {
            if (!int.TryParse(File.ReadAllText(pidFile).Trim(), out var pid))
                return;
            using var process = Process.GetProcessById(pid);
            // PID мог переиспользоваться чужим процессом — трогаем только sing-box.
            if (!process.ProcessName.Equals("sing-box", StringComparison.OrdinalIgnoreCase) || process.HasExited)
                return;
            process.Kill(entireProcessTree: true);
            process.WaitForExit(2000);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException
            or System.ComponentModel.Win32Exception)
        {
            // Процесс уже умер или pid-файл битый.
        }
    }

    private static void TryDelete(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return;
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Занятый файл живого туннеля не критичен.
        }
    }

    // Сброс кеша (тесты); промахи не кешируются, чтобы поздний winget install подхватился.
    internal static void ResetExecutableCache()
    {
        lock (ExecutableLock)
            _executableCache = null;
    }

    private const int StartAttempts = 3;
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(39);

    public static async Task<SingBoxRunner> StartAsync(Guid profileId, JsonObject outbound, string dataDirectory,
        Action<string> log, CancellationToken ct)
    {
        var exe = Executable ?? throw new ApiException(409, "singbox_missing",
            "Не найден sing-box. Установите: winget install SagerNet.sing-box.");

        for (var attempt = 1; attempt <= StartAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();

            var lease = SingBoxPortLease.Take();
            SingBoxRunner? runner = null;
            string? dir = null;
            string? configPath = null;
            var port = 0;
            try
            {
                port = lease.Port;
                var user = "wiz-" + Guid.NewGuid().ToString("N")[..8];
                var password = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
                var config = BuildConfig(port, outbound, user, password);
                var json = config.ToJsonString();
                dir = Path.Combine(dataDirectory, "tunnels", profileId.ToString("N"));
                Directory.CreateDirectory(dir);
                // Имя на попытку: параллельный старт того же профиля не перезаписывает чужой конфиг.
                var attemptId = Guid.NewGuid().ToString("N");
                configPath = Path.Combine(dir, $"sing-box-{attemptId}.json");
                try
                {
                    await File.WriteAllTextAsync(configPath, json, ct);
                }
                catch (DirectoryNotFoundException) when (!ct.IsCancellationRequested)
                {
                    // Параллельный Dispose успел удалить пустой каталог между CreateDirectory и записью.
                    Directory.CreateDirectory(dir);
                    await File.WriteAllTextAsync(configPath, json, ct);
                }

                var start = new ProcessStartInfo(exe, $"run -c \"{configPath}\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                // Лиза отпускается ровно перед стартом: окно, в котором порт свободен, минимально.
                lease.Release();
                var process = Process.Start(start)
                              ?? throw new ApiException(500, "singbox_failed", "sing-box не запустился.");

                runner = new SingBoxRunner(process, dir, port, user, password, attemptId, configPath);
                try
                {
                    // PID рядом с конфигом: после жёсткого падения уборка найдёт сироту.
                    await File.WriteAllTextAsync(runner._pidPath, process.Id.ToString(), ct);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Без pid-файла конфиг всё равно удалится при следующем старте.
                }
                runner.PumpLogAsync(log);
                await WaitReadyAsync(port, ReadyTimeout, process, user, password, ct);
                log($"sing-box готов, локальный SOCKS5 127.0.0.1:{port}, логин {user}, пароль {password} — для leak-check.");
                return runner;
            }
            catch (Exception ex)
            {
                if (runner != null)
                    await runner.DisposeAsync();
                else
                    CleanupFiles(dir, configPath, null);

                var retryable = IsRetryableStartFailure(ex);
                if (retryable)
                    log($"sing-box: попытка {attempt}/{StartAttempts} (порт {port}) не удалась: {ex.Message}");
                if (retryable && attempt < StartAttempts)
                    continue;
                throw;
            }
            finally
            {
                lease.Release();
            }
        }

        throw new ApiException(500, "singbox_failed", "sing-box не запустился.");
    }

    internal static JsonObject BuildConfig(int port, JsonObject outbound, string user, string password)
    {
        // Клон: при повторе исходный узел уже привязан к прошлому конфигу (NodeAlreadyHasParent).
        var node = outbound.DeepClone().AsObject();
        var config = new JsonObject
        {
            ["log"] = new JsonObject { ["level"] = "warn" },
            ["inbounds"] = new JsonArray(new JsonObject
            {
                ["type"] = "socks",
                ["tag"] = "wizard-in",
                ["listen"] = "127.0.0.1",
                ["listen_port"] = port,
                // Инбаунд только с логином и паролем: чужой процесс не проедет.
                ["users"] = new JsonArray(new JsonObject
                {
                    ["username"] = user,
                    ["password"] = password
                })
            })
        };

        // С 1.13 WireGuard живёт только как endpoint, обычный outbound удалён.
        if (node["type"]?.GetValue<string>() == "wireguard")
        {
            if (node.Remove("wizard_dns", out var dnsNode) && dnsNode is JsonArray dnsServers && dnsServers.Count > 0)
            {
                var servers = new JsonArray();
                string? finalTag = null;
                var index = 0;
                foreach (var entry in dnsServers)
                {
                    var address = entry?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(address))
                        continue;
                    var tag = index == 0 ? "wg-dns" : "wg-dns-" + index;
                    finalTag ??= tag;
                    // sing-box 1.12+ removed legacy {address,detour}; 1.14 FATAL on it.
                    // New form: type=udp + server (+ dial fields like detour).
                    servers.Add(new JsonObject
                    {
                        ["type"] = "udp",
                        ["tag"] = tag,
                        ["server"] = address,
                        ["detour"] = "vpn"
                    });
                    index++;
                }

                if (finalTag != null)
                {
                    config["dns"] = new JsonObject
                    {
                        ["servers"] = servers,
                        ["final"] = finalTag
                    };
                }
            }

            config["endpoints"] = new JsonArray(node);
            config["route"] = new JsonObject { ["final"] = "vpn" };
        }
        else
        {
            config["outbounds"] = new JsonArray(node);
        }

        return config;
    }

    private void PumpLogAsync(Action<string> log)
    {
        _process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
                log("sing-box: " + StripAnsi(e.Data.Trim()));
        };
        _process.OutputDataReceived += (_, _) => { };
        _process.BeginErrorReadLine();
        _process.BeginOutputReadLine();
    }

    // stderr sing-box раскрашен ANSI: relay.log должен оставаться читаемым текстом.
    internal static string StripAnsi(string text)
    {
        if (text.IndexOf('\u001b') < 0)
            return text;
        // Финальный байт CSI мог не дойти при частичной записи — конец строки тоже терминатор.
        var stripped = Regex.Replace(text, @"\x1B\[[0-9;?]*[ -/]*[@-~]?", "");
        // OSC-заголовок: payload не жадный, ESC внутри payload не ломает разбор.
        stripped = Regex.Replace(stripped, @"\x1B\][0-9]+;(.*?)(?:\x07|\x1B\\|$)", "$1");
        stripped = Regex.Replace(stripped, @"\x1B\][^\x07]*?(?:\x07|\x1B\\)|\x1B\][^\x07]*$", "");
        // Одиночный ESC (в том числе в конце строки).
        return Regex.Replace(stripped, @"\x1B", "");
    }

    private static async Task WaitReadyAsync(int port, TimeSpan timeout, Process process, string userName, string password, CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (process.HasExited)
                throw new ApiException(502, "singbox_died",
                    $"sing-box завершился при старте (код {process.ExitCode}). Проверьте конфиг.");

            try
            {
                using var tcp = new TcpClient();
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(500);
                await tcp.ConnectAsync(IPAddress.Loopback, port, cts.Token);
                var stream = tcp.GetStream();
                // Оба метода: инбаунд с логином выберет 0x02, и приветствие без пароля не докажет готовность.
                await stream.WriteAsync(new byte[] { 0x05, 0x02, 0x00, 0x02 }, cts.Token);
                var answer = new byte[2];
                var read = await stream.ReadAsync(answer, cts.Token);
                if (read != 2 || answer[0] != 0x05 || answer[1] != 0x02)
                    continue;

                // RFC 1929: проверяем, что наши же креды принимаются, а не просто «кто-то слушает».
                var user = System.Text.Encoding.UTF8.GetBytes(userName);
                var pass = System.Text.Encoding.UTF8.GetBytes(password);
                var auth = new byte[3 + user.Length + pass.Length];
                auth[0] = 0x01;
                auth[1] = (byte)user.Length;
                user.CopyTo(auth, 2);
                auth[2 + user.Length] = (byte)pass.Length;
                pass.CopyTo(auth, 3 + user.Length);
                await stream.WriteAsync(auth, cts.Token);
                var verdict = new byte[2];
                if (await stream.ReadAsync(verdict, cts.Token) != 2 || verdict[1] != 0x00)
                    continue;

                {
                    // Приветствие мог отдать чужой слушатель, если порт увели из-под нас:
                    // наш процесс обязан быть жив после ответа, иначе попытка не засчитана (E3).
                    if (process.HasExited)
                        throw new ApiException(502, "singbox_died",
                            $"sing-box завершился сразу после приветствия (код {process.ExitCode}).");
                    return;
                }
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException or IOException)
            {
                // Ещё не поднялся.
            }

            await Task.Delay(150, ct);
        }

        throw new ApiException(502, "singbox_failed", "sing-box не открыл локальный SOCKS5 за 8 секунд.");
    }

    // Повторяем только смерть ребёнка при старте и конфликт порта; отсутствие бинаря и отмена — нет.
    internal static bool IsRetryableStartFailure(Exception ex) => ex switch
    {
        OperationCanceledException => false,
        ApiException api => api.Code == "singbox_died",
        SocketException => true,
        _ => false
    };

    private static void CleanupFiles(string? dir, string? configPath, string? pidPath)
    {
        if (dir == null)
            return;
        try
        {
            if (!Directory.Exists(dir))
                return;
            // Только своя пара: чужой живой туннель того же профиля не должен потерять конфиг и pid.
            TryDelete(configPath);
            TryDelete(pidPath);
            Directory.Delete(dir); // не рекурсивно: непустой каталог оставляем соседу
        }
        catch (Exception) { }
    }


    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        // Если ребёнок умер сам до Dispose, событие Exited могло ещё не дойти до пула потоков.
        // Такой выход надо классифицировать здесь, иначе он теряется (и HasExited остаётся false).
        var natural = false;
        try
        {
            natural = _process.HasExited;
            if (natural)
                Volatile.Write(ref _exitCode, _process.ExitCode);
        }
        catch (Exception) { natural = true; } // процесса уже нет

        if (!natural)
        {
            _expectedExit = true; // дальше смерть — наша
            try
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(2000); // ждём смерть, чтобы не оставить сироту (E13)
                if (_process.HasExited)
                    Volatile.Write(ref _exitCode, _process.ExitCode);
            }
            catch (InvalidOperationException)
            {
                natural = true; // умер между проверкой и Kill — это не наш kill
                _expectedExit = false;
            }
            catch (Exception) { }
        }

        Interlocked.Exchange(ref _hasExited, 1);
        if (natural && Interlocked.Exchange(ref _reported, 1) == 0)
            RaiseUnexpectedExit(Volatile.Read(ref _exitCode));

        try { _process.Dispose(); } catch (Exception) { }
        try { File.Delete(_pidPath); } catch (Exception) { }
        CleanupFiles(_dir, _configPath, _pidPath); // ключи и UUID не копятся в %LOCALAPPDATA% (E20)
        await Task.CompletedTask;
    }
}

// Лиза loopback-порта: держим порт занятым до последнего момента.
// Гонку не закрывает полностью — окно между Release и стартом остаётся;
// настоящая гарантия — повтор с новым портом (E3).
internal sealed class SingBoxPortLease : IDisposable
{
    private TcpListener? _listener;

    private SingBoxPortLease(TcpListener listener, int port)
    {
        _listener = listener;
        Port = port;
    }

    public int Port { get; }

    public static SingBoxPortLease Take()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return new SingBoxPortLease(listener, ((IPEndPoint)listener.LocalEndpoint).Port);
    }

    public void Release()
    {
        Interlocked.Exchange(ref _listener, null)?.Stop();
    }

    public void Dispose() => Release();
}
