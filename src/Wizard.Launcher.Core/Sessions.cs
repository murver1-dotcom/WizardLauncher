// layer: backend | responsibility: session lifecycle and the egress policy — raise the exit, build the env, watch and tear down; plus SessionManager and its teardown helpers
using System.Collections.Concurrent;
using System.Net;
using System.Diagnostics;

namespace Wizard.Launcher;

public sealed class LaunchProgress
{
    public bool Busy { get; init; }
    public string? Message { get; init; }
    public string? Error { get; init; }
}

public interface ISessionRunner
{
    Task<Process> StartAsync(
        Profile profile,
        GameServerInfo info,
        LaunchPlan plan,
        string address,
        Action<string> progress,
        CancellationToken cancellationToken,
        PreflightResult? preflight = null);
}

// Менеджер должен уметь дождаться гашения egress после kill (BL-01).
internal interface IEgressTeardownProvider
{
    Task? TeardownFor(int processId);
}

public sealed class RealSessionRunner : ISessionRunner, IEgressTeardownProvider
{
    private readonly ContentCache _cache;
    private readonly ConcurrentDictionary<int, Task> _teardowns = new();

    public RealSessionRunner(ContentCache cache) => _cache = cache;

    public Task? TeardownFor(int processId) =>
        _teardowns.TryGetValue(processId, out var task) ? task : null;

    public async Task<Process> StartAsync(
        Profile profile,
        GameServerInfo info,
        LaunchPlan plan,
        string address,
        Action<string> progress,
        CancellationToken cancellationToken,
        PreflightResult? preflight = null)
    {
        var engineDir = await _cache.PrepareEngineAsync(info, profile.Id, progress, cancellationToken, plan.EgressClient);
        var contentZip = await _cache.PrepareContentAsync(info, Ss14Uris.Parse(address), progress, cancellationToken, plan.EgressClient);
        var exe = Environment.ProcessPath
                  ?? throw new ApiException(500, "client_start_failed", "РќРµ РЅР°Р№РґРµРЅ РёСЃРїРѕР»РЅСЏРµРјС‹Р№ С„Р°Р№Р» Р»Р°СѓРЅС‡РµСЂР°.");
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            WorkingDirectory = engineDir,
            // РљРѕРЅСЃРѕР»СЊ РєР»РёРµРЅС‚Р° (РІСЃРµ sawmill-Р»РѕРіРё) СѓР№РґС‘С‚ РІ С„Р°Р№Р», Р° РЅРµ РІ РЅРёРєСѓРґР°.
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        // UDP-СЂРµР»РµР№ РїРѕРґРЅРёРјР°РµРј РґРѕ СЃС‚Р°СЂС‚Р° РїСЂРѕС†РµСЃСЃР°: РёРіСЂР° РґРѕР»Р¶РЅР° СѓРІРёРґРµС‚СЊ udp://127.0.0.1:РїРѕСЂС‚.
        EgressScope? egress = null;
        try
        {
            egress = await TryStartEgressAsync(profile, plan, progress, cancellationToken, preflight);
            if (egress != null)
                plan = plan.WithConnectAddress(egress.ConnectAddress);
        }
        catch (OperationCanceledException)
        {
            if (egress != null)
                await egress.DisposeAsync();
            throw;
        }

        start.ArgumentList.Add("--loader");
        start.ArgumentList.Add("--engine-dir");
        start.ArgumentList.Add(engineDir);
        if (!string.IsNullOrWhiteSpace(contentZip))
        {
            start.ArgumentList.Add("--content-zip");
            start.ArgumentList.Add(contentZip);
        }

        start.ArgumentList.Add("--");
        foreach (var arg in plan.Arguments)
            start.ArgumentList.Add(arg);
        foreach (var (key, value) in plan.Environment)
            start.Environment[key] = value;

        progress("Р—Р°РїСѓСЃРєР°СЋ РѕРєРЅРѕвЂ¦");
        // HWID Р±РѕР»СЊС€Рµ РЅРµ РїРѕРґРјРµРЅСЏРµРј С‡РµСЂРµР· СЂРµРµСЃС‚СЂ: РѕРЅ СѓС…РѕРґРёС‚ РІ РґРѕС‡РµСЂРЅРёР№ РїСЂРѕС†РµСЃСЃ РІ env WIZARD_HWID,
        // Р° HwidPatch СЃС‚Р°РІРёС‚ РґРµС‚СѓСЂ РґРѕ Main. Р РµРµСЃС‚СЂ РѕР±С‰РёР№ РЅР° РїРѕР»СЊР·РѕРІР°С‚РµР»СЏ, РїРѕСЌС‚РѕРјСѓ 4 РѕРєРЅР° РґСЂР°Р»РёСЃСЊ Р±С‹.
        Process process;
        try
        {
            process = Process.Start(start)
                      ?? throw new ApiException(500, "client_start_failed", "РџСЂРѕС†РµСЃСЃ РєР»РёРµРЅС‚Р° РЅРµ Р·Р°РїСѓСЃС‚РёР»СЃСЏ.");
        }
        catch
        {
            // РџСЂРѕС†РµСЃСЃ РЅРµ Р·Р°РїСѓСЃС‚РёР»СЃСЏ вЂ” Р°СЃСЃРѕС†РёР°С†РёСЋ UDP РЅРµ РѕСЃС‚Р°РІР»СЏРµРј РІРёСЃРµС‚СЊ.
            if (egress != null)
                await egress.DisposeAsync();
            throw;
        }

        // Р›РѕРіРёСЂСѓРµРј РєРѕРЅСЃРѕР»СЊ РєР»РёРµРЅС‚Р°: С‚Р°Рє РІРёРґРЅРѕ С‚РѕС‡РЅСѓСЋ РїСЂРёС‡РёРЅСѓ РѕС€РёР±РєРё В«Р»Р°СѓРЅС‡РµСЂР°В»
        // (СЃРѕСЃС‚РѕСЏРЅРёРµ РїРѕРґРєР»СЋС‡РµРЅРёСЏ, РїСЂРёС‡РёРЅС‹ СЂР°Р·СЂС‹РІР°) Рё С‡С‚Рѕ РіРѕРІРѕСЂРёС‚ РґРІРёР¶РѕРє.
        AttachClientLogging(process, profile);

        // Сторож подписывается сразу после старта клиента, до патча HWID: окно уже соединяется,
        // и смерть туннеля в эти 5 секунд обязана его закрыть (E13).
        // Сторож умеет слушать только sing-box: другой тип туннеля просто не сторожится.
        if (egress?.Tunnel is SingBoxRunner tunnel)
            SessionTeardown.WatchTunnel(tunnel, egress, process, progress, RelayLog);
        // Релей тоже сторожится: его смерть оставляет игру с мёртвым UDP-портом.
        if (egress is { Relay: { } relay })
            SessionTeardown.WatchRelay(relay, egress, process, progress, RelayLog);

        progress("РџСЂРѕРІРµСЂСЏСЋ РїР°С‚С‡ HWIDвЂ¦");
        try
        {
            await EnsurePatchAppliedAsync(process, TimeSpan.FromSeconds(5), cancellationToken);
        }
        catch
        {
            await SessionTeardown.KillTreeAsync(process, RelayLog);
            if (egress != null)
                await egress.DisposeAsync();
            process.Dispose();
            throw;
        }

        // Туннель живёт до конца окна: его смерть обязана закрыть окно (E13).
        // (Сторож уже подписан сразу после старта клиента, до патча HWID.)

        // РћРєРЅРѕ Р·Р°РєСЂС‹С‚Рѕ вЂ” Р°СЃСЃРѕС†РёР°С†РёСЏ UDP Р±РѕР»СЊС€Рµ РЅРµ РЅСѓР¶РЅР°, РѕСЃРІРѕР±РѕР¶РґР°РµРј СЂРµР»РµР№ РїР°СЂР°Р»Р»РµР»СЊРЅРѕ СЃС‚Р°СЂС‚Сѓ СЃРµСЃСЃРёРё.
        if (egress != null)
        {
            var teardown = Task.Run(async () =>
            {
                try
                {
                    await process.WaitForExitAsync();
                }
                catch (Exception)
                {
                    // Process уже забрал менеджер сессий — релей всё равно надо закрыть.
                }

                await egress.DisposeAsync();
            });
            // Задачу гашения храним: StopAll обязан дождаться её, иначе sing-box переживёт лаунчер.
            _teardowns[process.Id] = teardown;
            _ = teardown.ContinueWith(_ => _teardowns.TryRemove(process.Id, out Task? _), TaskScheduler.Default);
        }

        return process;
    }

    // РџР°С‚С‡ HWID Р¶РёРІС‘С‚ РІ РґРѕС‡РµСЂРЅРµРј РїСЂРѕС†РµСЃСЃРµ (--loader). Р•СЃР»Рё РѕРЅ РІС‹С€РµР» СЃ РєРѕРґРѕРј 5,
    // РїР°С‚С‡ РЅРµРїРѕР»РЅС‹Р№: РѕРєРЅРѕ СѓР¶Рµ Р·Р°РєСЂС‹С‚Рѕ, С‡С‚РѕР±С‹ РЅРµ СѓС‚С‘Рє СЂРµР°Р»СЊРЅС‹Р№ HWID.
    public static async Task EnsurePatchAppliedAsync(Process process, TimeSpan window, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + window;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (process.HasExited)
            {
                if (process.ExitCode == LoaderHost.PatchFailureExitCode)
                    throw new ApiException(500, "hwid_patch_failed",
                        "Патч HWID не установился — окно закрыто, чтобы не утёк реальный HWID. " +
                        "Подробности: %LOCALAPPDATA%\\WizardLauncher\\logs\\patcher.log.");
                return;
            }

            await Task.Delay(50, cancellationToken);
        }
    }

    // РљРѕРЅСЃРѕР»СЊ РєР»РёРµРЅС‚Р° (sawmill) РїРёС€РµС‚ С‚СѓРґР°, РєСѓРґР° РїРµСЂРµРЅР°РїСЂР°РІР»РµРЅС‹ stdout/stderr.
    // РћС‚РґРµР»СЊРЅС‹Р№ С„Р°Р№Р» РЅР° РѕРєРЅРѕ: С‚Р°Рє РІРёРґРЅРѕ, РїРѕС‡РµРјСѓ В«Р»Р°СѓРЅС‡РµСЂВ» (СЌРєСЂР°РЅ РїРѕРґРєР»СЋС‡РµРЅРёСЏ)
    // РїРѕРєР°Р·Р°Р» РѕС€РёР±РєСѓ, Рё С‡С‚Рѕ РіРѕРІРѕСЂРёС‚ РґРІРёР¶РѕРє РїСЂРё Р·Р°РїСѓСЃРєРµ.
    private void AttachClientLogging(Process process, Profile profile)
    {
        string logPath;
        try
        {
            var logDir = Path.Combine(_cache.Root, "logs");
            Directory.CreateDirectory(logDir);
            logPath = Path.Combine(logDir, $"client-{profile.Id:N}-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        }
        catch (Exception)
        {
            return; // РќРµ СѓРґР°Р»РѕСЃСЊ РїРѕРґРіРѕС‚РѕРІРёС‚СЊ Р»РѕРі вЂ” РѕРєРЅРѕ РёРіСЂС‹ РІР°Р¶РЅРµРµ.
        }

        var writeLock = new object();
        void Append(string stream, string line)
        {
            try
            {
                lock (writeLock)
                    File.AppendAllText(logPath,
                        $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} [{stream}] {line}{Environment.NewLine}");
            }
            catch (Exception)
            {
                // Р›РѕРі РЅРµ РґРѕР»Р¶РµРЅ СЂРѕРЅСЏС‚СЊ РёРіСЂСѓ.
            }
        }

        process.OutputDataReceived += (_, e) => { if (e.Data != null) Append("out", e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) Append("err", e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
    }

    // Р РµР»РµР№ С‚РѕР»СЊРєРѕ РґР»СЏ РІРєР»СЋС‡С‘РЅРЅРѕРіРѕ SOCKS5. HTTP-РїСЂРѕРєСЃРё UDP РЅРµ СѓРјРµРµС‚ РїСЂРёРЅС†РёРїРёР°Р»СЊРЅРѕ вЂ” С‚Р°Рј СЂРµР»РµСЏ РЅРµ Р±СѓРґРµС‚.
    // Р›СЋР±Р°СЏ РѕС€РёР±РєР° СЂРµР»РµСЏ РЅРµ Р»РѕРјР°РµС‚ Р·Р°РїСѓСЃРє: Р»РѕРі + РёРіСЂР° СЃС‚Р°СЂС‚СѓРµС‚ СЃРѕ СЃС‚Р°СЂС‹Рј Р°РґСЂРµСЃРѕРј.
    // Приоритет: WireGuard-туннель профиля -> SOCKS5 UDP -> напрямую.
    // Провал релея фатален: профиль с выходом не должен молча уйти напрямую (исключение — уже локальный адрес).
    private async Task<EgressScope?> TryStartEgressAsync(Profile profile, LaunchPlan plan,
        Action<string> progress, CancellationToken ct, PreflightResult? preflight = null)
    {
        // Local game host: egress is irrelevant and RejectMissingEgress would abort the join.
        if (Ss14Uris.IsLoopbackConnect(plan.ConnectAddress))
        {
            progress("Локальный сервер — выход профиля не использую.");
            return null;
        }

        SessionTeardown.EnsureNoSplitExit(profile);
        var scope = await StartEgressCoreAsync(profile, plan, progress, ct, preflight);
        if (scope == null)
            SessionTeardown.RejectMissingEgress(profile);
        return scope;
    }

    private async Task<EgressScope?> StartEgressCoreAsync(Profile profile, LaunchPlan plan,
        Action<string> progress, CancellationToken ct, PreflightResult? preflight = null)
    {
        var server = ResolveServer(profile, plan.ConnectAddress);
        if (server == null)
            return null;

        if (SessionTeardown.NeedsTunnel(profile))
        {
            // Preflight уже поднял туннель под гейтом: второй sing-box не нужен (4.1).
            IAsyncDisposable? tunnel = null;
            SingBoxRunner? own = null;
            var local = preflight?.LocalProxy;
            try
            {
                tunnel = preflight?.Take();
                // Забрали чужой туннель, но без локального порта — вернуть и поднять свой.
                if (tunnel is not null && local is null)
                {
                    await tunnel.DisposeAsync();
                    tunnel = null;
                }

                if (tunnel is not null)
                {
                    RelayLog($"профиль {profile.Id:N}: туннель preflight переиспользован, :{local!.Port}.");
                }
                else
                {
                    if (!VpnLink.TryBuild(profile.EgressType, profile.VpnConfig, profile.Proxy, out var outbound, out var error)
                        || outbound == null)
                        throw new ApiException(409, "vpn_invalid", error ?? "Некорректный VPN-конфиг профиля.");

                    own = await SingBoxRunner.StartAsync(profile.Id, outbound, _cache.Root,
                        message =>
                        {
                            RelayLog(message);
                            if (!message.StartsWith("sing-box:", StringComparison.Ordinal))
                                progress(message);
                        }, ct);
                    tunnel = own;
                    local = new ProxySettings
                    {
                        Type = "socks5",
                        Host = "127.0.0.1",
                        Port = own.Port,
                        Username = own.UserName,
                        Password = own.Password,
                        Enabled = true
                    };
                }

                var relay = await UdpRelay.StartAsync(local!, server.Host, server.Port, RelayLog, ct);

                // TCP оставляем на прокси профиля, если он есть: туннель несёт только игровой UDP.
                if (profile.Proxy is not { Enabled: true })
                {
                    var url = ProxyTester.ProxyUrl(local!);
                    plan.Environment["HTTP_PROXY"] = url;
                    plan.Environment["HTTPS_PROXY"] = url;
                    plan.Environment["ALL_PROXY"] = url;
                    plan.Environment["NO_PROXY"] = "127.0.0.1,localhost";
                }

                RelayLog($"профиль {profile.Id:N}: VPN-релей 127.0.0.1:{relay.LocalPort} -> {server.Host}:{server.Port} через sing-box :{local!.Port}.");
                return new EgressScope(relay, tunnel, relay.ConnectAddress);
            }
            catch
            {
                // Свой туннель гасим, забранный у preflight — тоже: он уже наш.
                if (own is not null)
                    await own.DisposeAsync();
                else if (tunnel is not null)
                    await tunnel.DisposeAsync();
                throw;
            }
        }

        EnsureUdpCapable(profile);
        if (profile.Proxy is not { Enabled: true, Type: "socks5" })
            return null;

        var socks = await TryStartUdpRelayAsync(profile.Proxy, plan, progress, ct);
        if (socks == null)
            return null;

        RelayLog($"профиль {profile.Id:N}: SOCKS5 UDP-релей 127.0.0.1:{socks.LocalPort} -> {server.Host}:{server.Port}.");
        return new EgressScope(socks, null, socks.ConnectAddress);
    }
    internal static void RelayLog(string message)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WizardLauncher",
                "logs");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "relay.log"),
                $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch (Exception)
        {
            // Диагностика не должна ронять запуск.
        }
    }

    private sealed class EgressScope : IAsyncDisposable
    {
        private readonly IAsyncDisposable _relay;
        private readonly IAsyncDisposable? _tunnel;

        public EgressScope(IAsyncDisposable relay, IAsyncDisposable? tunnel, string connectAddress)
        {
            _relay = relay;
            _tunnel = tunnel;
            ConnectAddress = connectAddress;
        }

        public string ConnectAddress { get; }
        public IAsyncDisposable? Tunnel => _tunnel;
        public UdpRelay? Relay => _relay as UdpRelay;

        private int _disposed;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1)
                return;
            await _relay.DisposeAsync();
            if (_tunnel != null)
                await _tunnel.DisposeAsync();
        }
    }

    // У socks5-выхода прокси обязан быть включённым SOCKS5: иначе игровой UDP уйдёт напрямую.
    internal static void EnsureUdpCapable(Profile profile)
    {
        SessionTeardown.EnsureNoSplitExit(profile);
        if (profile.EgressType == EgressTypes.Socks5 && profile.Proxy is not { Enabled: true, Type: "socks5" })
            throw new ApiException(409, "udp_required",
                "HTTP-прокси не умеет UDP — игровой трафик ушёл бы с домашнего IP; нужен SOCKS5.");
    }

    // Профиль с выходом не имеет права молча стартовать напрямую на нераспознанном адресе.
    internal static Uri? ResolveServer(Profile profile, string connectAddress)
    {
        if (EgressAddress.TryNormalize(connectAddress, out var server))
            return server;
        if (SessionTeardown.HasEgress(profile))
            throw new ApiException(409, "egress_unsupported",
                "Адрес подключения не распознан — окно не запускаю, чтобы не утечь с домашним IP.");
        return null;
    }

    internal static async Task<UdpRelay?> TryStartUdpRelayAsync(
        ProxySettings? proxy,
        LaunchPlan plan,
        Action<string> progress,
        CancellationToken ct)
    {
        if (proxy is not { Enabled: true, Type: "socks5" } socks5 || string.IsNullOrWhiteSpace(socks5.Host))
            return null;

        if (plan.ConnectAddress.StartsWith("udp://127.0.0.1", StringComparison.OrdinalIgnoreCase)
            || plan.ConnectAddress.StartsWith("udp://localhost", StringComparison.OrdinalIgnoreCase)
            || !EgressAddress.TryNormalize(plan.ConnectAddress, out var server)
            || !string.IsNullOrWhiteSpace(server.UserInfo))
        {
            progress("UDP-СЂРµР»РµР№ РЅРµ РїРѕРґРЅСЏС‚: Р°РґСЂРµСЃ СЃРµСЂРІРµСЂР° РЅРµ IP-Р»РёС‚РµСЂР°Р» Рё РЅРµ РґРѕРјРµРЅ, Р»РёР±Рѕ РѕРЅ СѓР¶Рµ Р»РѕРєР°Р»СЊРЅС‹Р№.");
            return null;
        }

        try
        {
            return await UdpRelay.StartAsync(socks5, server.Host, server.Port, progress, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Провал релея фатален: иначе игра уйдёт с домашнего IP при «настроенном» выходе.
            RelayLog($"SOCKS5 UDP не поднят: {ex.Message}. Окно не стартую.");
            progress($"UDP-релей не поднят ({ex.Message}) — окно не запускаю, чтобы не утечь IP.");
            throw new ApiException(502, "egress_unreachable",
                $"UDP-релей SOCKS5 не поднят — окно не запускаю, чтобы не утечь с домашним IP: {ex.Message}");
        }
    }
}

// Общая разделка сессии: окно не должно пережить свой релей или умереть молча (E5/E13).
internal static class SessionTeardown
{
    // Единственный источник истины — тип выхода; VpnEnabled остаётся лишь кэшем для совместимости.
    internal static bool NeedsTunnel(Profile profile) => EgressTypes.IsTunnel(profile.EgressType);

    // Профиль вообще имеет настроенный выход: туннель или включённый прокси.
    internal static bool HasEgress(Profile profile) => NeedsTunnel(profile) || profile.Proxy is { Enabled: true };

    // Убить дерево и дождаться смерти, но не дольше 2 с.
    public static async Task KillTreeAsync(Process process, Action<string>? log)
    {
        try
        {
            if (process.HasExited)
                return;
            process.Kill(entireProcessTree: true);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await process.WaitForExitAsync(cts.Token);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            log?.Invoke($"клиент не закрылся: {ex.Message}");
        }
        catch (OperationCanceledException)
        {
            log?.Invoke("клиент не закрылся за 2 секунды.");
        }
    }

    // Сторож туннеля: смерть sing-box закрывает окно, иначе оно молча уходит напрямую (E13).
    public static void WatchTunnel(SingBoxRunner tunnel, IAsyncDisposable scope, Process client,
        Action<string> progress, Action<string> log)
    {
        var fired = 0;

        async void OnExit(int code)
        {
            if (Interlocked.Exchange(ref fired, 1) == 1)
                return;
            try
            {
                log($"sing-box завершился (код {code}) — закрываю окно.");
                progress($"sing-box завершился (код {code}) — закрываю окно, чтобы не утечь IP…");
                await KillTreeAsync(client, log);
                await scope.DisposeAsync();
            }
            catch (Exception ex)
            {
                log($"сторож туннеля упал: {ex.Message}");
            }
        }

        tunnel.UnexpectedExit += OnExit;
        // Туннель мог умереть до подписки (патч HWID идёт раньше неё) — событие уже не придёт (E13).
        if (tunnel.HasExited)
            OnExit(tunnel.ExitCode);
        _ = client.WaitForExitAsync().ContinueWith(_ => tunnel.UnexpectedExit -= OnExit,
            TaskScheduler.Default);
    }

    // Сторож релея: остановка UDP-релея закрывает окно, иначе игра шлёт пакеты в пустоту (H7).
    public static void WatchRelay(UdpRelay relay, IAsyncDisposable scope, Process client,
        Action<string> progress, Action<string> log)
    {
        var fired = 0;

        void OnStopped()
        {
            if (Interlocked.Exchange(ref fired, 1) == 1)
                return;
            _ = Task.Run(async () =>
            {
                try
                {
                    log("UDP-релей остановлен — закрываю окно.");
                    progress("UDP-релей остановлен — закрываю окно, чтобы не утечь IP…");
                    await KillTreeAsync(client, log);
                    await scope.DisposeAsync();
                }
                catch (Exception ex)
                {
                    log($"сторож релея упал: {ex.Message}");
                }
            });
        }

        relay.Stopped += OnStopped;
        // Релей мог умереть до подписки (он стартует раньше клиента) — событие уже не придёт.
        if (relay.HasStopped)
            OnStopped();
        _ = client.WaitForExitAsync().ContinueWith(_ => relay.Stopped -= OnStopped,
            TaskScheduler.Default);
    }

    // Туннель + включённый Proxy = разные выходы для TCP и UDP (M12).
    public static void EnsureNoSplitExit(Profile profile)
    {
        if (NeedsTunnel(profile) && profile.Proxy is { Enabled: true })
            throw new ApiException(409, "split_exit",
                "При туннеле отдельный прокси выключен — иначе TCP и UDP уйдут разными выходами.");
    }

    // Профиль с выходом без поднятого egress не стартует напрямую (fail-closed).
    public static void RejectMissingEgress(Profile profile)
    {
        if (!HasEgress(profile))
            return;

        const string line = "Выход не поднялся — окно не запускаю, чтобы не утечь с домашним IP.";
        RealSessionRunner.RelayLog(line);
        throw new ApiException(502, "egress_unreachable", line);
    }

    [Obsolete("Use RejectMissingEgress — soft announce allowed a home-IP launch.")]
    public static void AnnounceNoEgress(Profile profile, Action<string> progress)
    {
        if (!HasEgress(profile))
            return;
        progress("Выход не поднялся — окно не запускаю, чтобы не утечь с домашним IP.");
        RejectMissingEgress(profile);
    }
}

public sealed class SessionManager : IDisposable
{
    private readonly ProfileStore _store;
    private readonly IAuthClient _auth;
    private readonly IServerInfoSource _info;
    private readonly ISessionRunner _runner;
    private readonly IWindowController _windows;
    private readonly IEgressPreflight? _preflight;
    private readonly List<SessionRecord> _sessions = [];
    private readonly Dictionary<Guid, LaunchProgress> _progress = [];
    private readonly Dictionary<Guid, SemaphoreSlim> _profileGates = [];
    // Р’СЃРµ СЃРѕР·РґР°РЅРЅС‹Рµ РіРµР№С‚С‹: СѓРґР°Р»С‘РЅРЅС‹Рµ РёР· _profileGates РѕСЃРІРѕР±РѕР¶РґР°РµРј РЅРµ СЃСЂР°Р·Сѓ вЂ” РёС… РјРѕР¶РµС‚ РґРµСЂР¶Р°С‚СЊ Р·Р°РїСѓСЃРє.
    private readonly List<SemaphoreSlim> _gatePool = [];
    private readonly HashSet<(Guid ProfileId, string ServerKey)> _reserved = [];
    private readonly object _gate = new();
    private readonly Timer _timer;
    private readonly Action<string>? _log;
    private int _disposed;
    private int _stopping;

    public SessionManager(
        ProfileStore store,
        IAuthClient auth,
        IServerInfoSource info,
        ISessionRunner runner,
        IWindowController windows,
        IEgressPreflight? preflight = null,
        Action<string>? log = null)
    {
        _store = store;
        _auth = auth;
        _info = info;
        _runner = runner;
        _windows = windows;
        _preflight = preflight;
        _log = log;
        _timer = new Timer(_ => Sweep(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    public LaunchProgress Progress(Guid profileId)
    {
        lock (_gate)
            return _progress.TryGetValue(profileId, out var progress) ? progress : new LaunchProgress();
    }

    public IReadOnlyList<object> List()
    {
        lock (_gate)
        {
            return _sessions.OrderBy(s => s.StartedAt).Select(s => (object)new
            {
                windowId = s.WindowId,
                profileId = s.ProfileId,
                address = s.ServerAddress,
                processId = s.ProcessId,
                startedAt = s.StartedAt,
                // Окно — ключ маркера; фолбэк на профиль читает маркер, оставленный старым загрузчиком.
                patch = PatchStatus.Read(s.WindowId) ?? PatchStatus.Read(s.ProfileId) ?? PatchSummary.Unknown
            }).ToList();
        }
    }

    // РЎРЅРёРјРѕРє Р°РєС‚РёРІРЅС‹С… СЃРµСЃСЃРёР№ Р±РµР· Process вЂ” РґР»СЏ РІРєР»Р°РґРєРё В«Р“СЂР°С„В» (List() РѕС‚РґР°С‘С‚ Р°РЅРѕРЅРёРјРЅС‹Рµ РѕР±СЉРµРєС‚С‹).
    public IReadOnlyList<SessionRecord> Snapshot()
    {
        lock (_gate)
            return _sessions.OrderBy(s => s.StartedAt).Select(s => new SessionRecord
            {
                WindowId = s.WindowId,
                ProfileId = s.ProfileId,
                ServerAddress = s.ServerAddress,
                ProcessId = s.ProcessId,
                StartedAt = s.StartedAt
            }).ToList();
    }

    public async Task<SessionRecord> StartAsync(Guid profileId, string address, CancellationToken cancellationToken,
        bool minimizeAfterConnect = false)
    {
        var profile = _store.Find(profileId) ?? throw new ApiException(404, "not_found", "Профиль не найден.");
        if (profile.Type == ProfileTypes.Wizard && !profile.TokenValid(DateTimeOffset.UtcNow))
            throw new ApiException(409, "login_required", "Визард без входа не запускается.");
        if (profile.Type == ProfileTypes.Guest && string.IsNullOrWhiteSpace(profile.Username))
        {
            profile.Username = ProfileStore.RandomUsername();
            _store.SaveProfile(profile);
        }

        var serverKey = ServerListMerge.Key(address);
        var gate = ProfileGate(profileId);
        await gate.WaitAsync(cancellationToken);
        // Пока ждали гейт, другой запуск мог обновить токен: берём свежую копию,
        // иначе второй refresh уйдёт со старым (уже отозванным) токеном и обнулит его.
        profile = _store.Find(profileId) ?? throw new ApiException(404, "not_found", "Профиль не найден.");
        var reserved = false;
        PreflightResult? preflight = null;
        HttpClient? egressHttp = null;
        try
        {
            // РЎР»РѕС‚ РґРѕ Р»СЋР±РѕРіРѕ await: РІС‚РѕСЂРѕР№ РїР°СЂР°Р»Р»РµР»СЊРЅС‹Р№ Р·Р°РїСѓСЃРє С‚РѕРіРѕ Р¶Рµ РїСЂРѕС„РёР»СЏ РЅР° С‚РѕС‚ Р¶Рµ СЃРµСЂРІРµСЂ РІРёРґРёС‚ Р·Р°РЅСЏС‚РѕСЃС‚СЊ.
            lock (_gate)
            {
                if (_reserved.Contains((profileId, serverKey))
                    || _sessions.Any(s => s.ProfileId == profileId && ServerListMerge.Key(s.ServerAddress) == serverKey))
                    throw new ApiException(409, "profile_busy", "Р­С‚РѕС‚ Р°РєРєР°СѓРЅС‚ СѓР¶Рµ РѕС‚РєСЂС‹С‚ РЅР° СЌС‚РѕРј СЃРµСЂРІРµСЂРµ.");

                _reserved.Add((profileId, serverKey));
                reserved = true;
            }

            // Local Content.Server: never raise VPN/proxy — /info and UDP stay on the loopback.
            // Otherwise SOCKS skip + RejectMissingEgress blocks auto-join for egress profiles.
            var localGame = Ss14Uris.IsLoopback(address);

            // Preflight под тем же гейтом, что и старт: два клика не поднимут два sing-box (E12).
            // Поднятый туннель не гасим: сессия забирает его себе и освобождает вместе с окном.
            if (!localGame && _preflight != null)
            {
                SetProgress(profileId, true, "Проверяю выход…", null);
                preflight = await _preflight.CheckAsync(profile, cancellationToken);
                if (preflight != null)
                    _store.SetProxyCheck(profileId, preflight.Status);
            }

            SetProgress(profileId, true, "Читаю сервер…", null);
            try
            {
                // Лаунчер тоже идёт через выход профиля: хост игры не должен видеть домашний IP раньше туннеля.
                egressHttp = localGame ? null : EgressClient(preflight, profile);
                var info = await _info.GetInfoAsync(address, cancellationToken, egressHttp);
                await RefreshIfNeededAsync(profile, cancellationToken, egressHttp);
                SetProgress(profileId, true, "Проверяю HWID…", null);
                var plan = LaunchPlan.Build(profile, info, address, DateTimeOffset.UtcNow, _store.Cheats);
                plan.EgressClient = egressHttp;
                var cheatCount = plan.Environment["WIZARD_CHEATS"]
                    .Split(';', StringSplitOptions.RemoveEmptyEntries).Length;
                // Строка перекрывается следующим сообщением сразу же — держим счётчик в каждом
                // сообщении, а не в отдельной строке, которую никто не успевает увидеть.
                var cheatNote = cheatCount > 0 ? $"Читы: {cheatCount}. " : "Читы: нет подходящих. ";
                SetProgress(profileId, true, cheatNote.TrimEnd(), null);
                var process = await _runner.StartAsync(profile, info, plan, address,
                    message => SetProgress(profileId, true, cheatNote + message, null), cancellationToken, preflight);

                var session = new SessionRecord
                {
                    WindowId = plan.WindowId,
                    ProfileId = profile.Id,
                    ServerAddress = address.Trim(),
                    ProcessId = process.Id,
                    StartedAt = DateTimeOffset.UtcNow,
                    Process = process,
                    Teardown = (_runner as IEgressTeardownProvider)?.TeardownFor(process.Id)
                };
                lock (_gate)
                {
                    _reserved.Remove((profileId, serverKey));
                    reserved = false;
                    _sessions.Add(session);
                }

                // WindowId пишем только в это поле: сохранение целого снимка могло бы
                // стереть поля, изменённые параллельно (токен, прокси и т.п.).
                // Профиль мог быть удалён во время запуска — сессия всё равно остаётся учтённой.
                try
                {
                    _store.SetWindowId(profile.Id, session.WindowId);
                }
                catch (ApiException ex) when (ex.Status == 404)
                {
                    SafeLog($"профиль {profile.Id:N} удалён во время запуска — окно остаётся в сессиях.");
                }

                // StopAll мог пройти, пока клиент ещё стартовал: окно уже никому не нужно.
                if (Volatile.Read(ref _stopping) != 0)
                {
                    lock (_gate)
                        _sessions.Remove(session);
                    ReleaseProcess(session);
                    await AwaitTeardownAsync(session.Teardown, DateTime.UtcNow.AddSeconds(2));
                    return session;
                }

                var shortServer = ShortServerLabel(address);
                var title = $"Wizard — {profile.Username} — {shortServer}";
                _ = NativeWindow.DecorateAsync(process.Id, title, minimizeAfterConnect, CancellationToken.None);

                SetProgress(profileId, false, cheatNote + "Окно запущено.", null);
                return session;
            }
            catch (Exception ex)
            {
                lock (_gate)
                {
                    if (reserved)
                        _reserved.Remove((profileId, serverKey));
                    reserved = false;
                }

                SetProgress(profileId, false, null, ex.Message);
                throw;
            }
        }
        finally
        {
            if (reserved)
            {
                lock (_gate)
                    _reserved.Remove((profileId, serverKey));
            }

            // Клиент и туннель живут только на время запуска: гасим то, что сессия не забрала.
            egressHttp?.Dispose();
            if (preflight is not null && !preflight.Taken)
                await preflight.DisposeAsync();

            gate.Release();
        }
    }

    // Клиент лаунчера, привязанный к выходу профиля: туннель preflight или любой включённый прокси.
    internal static IWebProxy? EgressProxy(PreflightResult? preflight, Profile profile)
    {
        // LocalProxy есть всегда, когда туннель поднят; профильный прокси — запасной путь,
        // чтобы при skip-check лаунчер не ушёл напрямую мимо выбранного выхода.
        var exit = preflight?.LocalProxy
            ?? (profile.Proxy is { Enabled: true } proxy ? proxy : null);
        return exit is null ? null : ProxyTester.BuildProxy(exit);
    }

    internal static HttpClient? EgressClient(PreflightResult? preflight, Profile profile)
    {
        var proxy = EgressProxy(preflight, profile);
        if (proxy is null)
            return null;

        var handler = new SocketsHttpHandler
        {
            Proxy = proxy,
            UseProxy = true,
            ConnectTimeout = TimeSpan.FromSeconds(39)
        };
        // Same infinite timeout as the shared launcher HttpClient: content downloads
        // run parallel batches through this egress client; a short Timeout cancels
        // starved VPN streams mid-body. Per-chunk idle abort still guards workers.
        return new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan,
            DefaultRequestVersion = HttpVersion.Version11,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower
        };
    }
    // Клиент для разовой проверки сервера: поднимает выход, отдаёт клиент и гасит всё за собой.
    internal async Task<CheckEgress> CheckEgressAsync(Profile profile, CancellationToken ct)
    {
        PreflightResult? preflight = null;
        if (_preflight is not null)
            preflight = await _preflight.CheckAsync(profile, ct);
        return new CheckEgress(preflight, EgressClient(preflight, profile));
    }

    internal sealed class CheckEgress : IAsyncDisposable
    {
        private readonly PreflightResult? _preflight;

        public CheckEgress(PreflightResult? preflight, HttpClient? client)
        {
            _preflight = preflight;
            Client = client;
        }

        public HttpClient? Client { get; }

        public async ValueTask DisposeAsync()
        {
            Client?.Dispose();
            if (_preflight is not null && !_preflight.Taken)
                await _preflight.DisposeAsync();
        }
    }

    public void Stop(Guid windowId)
    {
        SessionRecord session;
        lock (_gate)
        {
            session = _sessions.FirstOrDefault(s => s.WindowId == windowId)
                      ?? throw new ApiException(404, "not_found", "РћРєРЅРѕ РЅРµ РЅР°Р№РґРµРЅРѕ.");
            _sessions.Remove(session);
            _progress.Remove(session.ProfileId);
        }

        ReleaseProcess(session);
        ClearWindow(session);
    }

    public void StopProfile(Guid profileId)
    {
        List<SessionRecord> sessions;
        lock (_gate)
        {
            sessions = _sessions.Where(s => s.ProfileId == profileId).ToList();
            foreach (var session in sessions)
                _sessions.Remove(session);
            _progress.Remove(profileId);
            // Keep _reserved and _profileGates: an in-flight StartAsync still owns them
            // until it finishes (audit MEDIUM — stop must not open a second launch slot).
        }

        foreach (var session in sessions)
        {
            ReleaseProcess(session);
            ClearWindow(session);
        }
    }

    // Выход из лаунчера: ни одно окно не должно пережить свой релей, а sing-box — остаться сиротой.
    public void StopAll()
    {
        Volatile.Write(ref _stopping, 1);
        List<SessionRecord> sessions;
        lock (_gate)
        {
            sessions = _sessions.ToList();
            _sessions.Clear();
            _progress.Clear();
            _reserved.Clear();
        }

        // Kill clients on this thread; never WaitAll teardowns here — FormClosing would hang (H7).
        var processes = new List<Process>();
        foreach (var session in sessions)
        {
            if (session.Process is { } process)
            {
                processes.Add(process);
                KillTree(process);
            }
        }

        foreach (var process in processes)
            DisposeProcess(process);
        foreach (var session in sessions)
            session.Process = null;

        var teardowns = sessions.Select(session => session.Teardown).Where(task => task != null).Cast<Task>().ToArray();
        if (teardowns.Length == 0)
            return;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.WhenAll(teardowns).WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch (Exception)
            {
                // Background teardown must not surface after the UI has closed.
            }
        });
    }

    private static async Task AwaitTeardownAsync(Task? teardown, DateTime deadline)
    {
        if (teardown == null)
            return;
        var remaining = deadline - DateTime.UtcNow;
        if (remaining <= TimeSpan.Zero)
            return;
        try
        {
            await teardown.WaitAsync(remaining);
        }
        catch (Exception)
        {
            // Ошибка гашения уже залогирована своим сторожем.
        }
    }

    private static bool HasExitedSafe(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch (Exception)
        {
            return true; // Dispose уже забрал handle
        }
    }

    public void Layout(string mode, Guid? windowId)
    {
        List<SessionRecord> sessions;
        lock (_gate)
            sessions = _sessions.OrderBy(s => s.StartedAt).Take(4).ToList();
        _windows.Apply(mode, sessions, windowId);
    }

    public bool Focus(Guid windowId)
    {
        SessionRecord session;
        lock (_gate)
        {
            session = _sessions.FirstOrDefault(s => s.WindowId == windowId)
                      ?? throw new ApiException(404, "not_found", "РћРєРЅРѕ РЅРµ РЅР°Р№РґРµРЅРѕ.");
        }

        return _windows.Focus(session.ProcessId);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _timer.Dispose();
        StopAll();
        lock (_gate)
        {
            // Гейты не Dispose-им: запущенный StartAsync ещё держит свой и позовёт Release.
            _profileGates.Clear();
            _gatePool.Clear();
        }
    }

    private async Task RefreshIfNeededAsync(Profile profile, CancellationToken cancellationToken, HttpClient? http = null)
    {
        if (!ProfileTypes.UsesAuthToken(profile.Type) || string.IsNullOrWhiteSpace(profile.Token) || string.IsNullOrWhiteSpace(profile.AuthUrl))
            return;

        // Токен живёт 30 дней, но сервер может отозвать его раньше (вход в другом лаунчере,
        // refresh там же). Локальный ExpireTime об этом не знает, поэтому обновляем перед
        // каждым запуском: иначе игра получит мёртвый токен и сервер ответит 401 после рукопожатия.
        var stillValid = profile.TokenValid(DateTimeOffset.UtcNow);
        try
        {
            var refreshed = await _auth.RefreshAsync(profile.AuthUrl, profile.Token, cancellationToken, http);
            if (refreshed == null)
            {
                _store.SetAuthSession(profile.Id, null, null);
                profile.Token = null;
                profile.ExpireTime = null;
                return;
            }

            _store.SetAuthSession(profile.Id, refreshed.Token, refreshed.ExpireTime);
            profile.Token = refreshed.Token;
            profile.ExpireTime = refreshed.ExpireTime;
        }
        catch (ApiException) when (stillValid)
        {
            // Сервер авторизации недоступен — оставляем ещё живой по времени токен.
        }
    }

    private SemaphoreSlim ProfileGate(Guid profileId)
    {
        lock (_gate)
        {
            if (!_profileGates.TryGetValue(profileId, out var gate))
            {
                gate = new SemaphoreSlim(1, 1);
                _profileGates[profileId] = gate;
                _gatePool.Add(gate);
            }

            return gate;
        }
    }

    private void Sweep()
    {
        try
        {
            List<SessionRecord> dead;
            lock (_gate)
            {
                dead = _sessions.Where(s => s.Process == null || s.Process.HasExited).ToList();
                foreach (var session in dead)
                {
                    _sessions.Remove(session);
                    _progress.Remove(session.ProfileId);
                }
            }

            foreach (var session in dead)
            {
                // Одна упавшая ClearWindow (профиль удалён) не должна съедать остальные сессии.
                try
                {
                    ReleaseProcess(session);
                    ClearWindow(session);
                }
                catch (Exception ex)
                {
                    SafeLog($"не удалось убрать сессию {session.WindowId:N}: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            // РЎР±РѕР№ sweep (СЃРєР»Р°Рґ РїСЂРѕС„РёР»РµР№ РЅРµРґРѕСЃС‚СѓРїРµРЅ Рё С‚.Рї.) РІ С‚Р°Р№РјРµСЂРµ РЅРµ РґРѕР»Р¶РµРЅ СЂРѕРЅСЏС‚СЊ РїСЂРѕС†РµСЃСЃ.
            SafeLog($"РѕС€РёР±РєР° sweep: {ex.Message}");
        }
    }

    private void SafeLog(string message)
    {
        try
        {
            _log?.Invoke(message);
        }
        catch (Exception)
        {
            // РџР°РґРµРЅРёРµ СЃР°РјРѕРіРѕ Р»РѕРіРµСЂР° РЅРµ РґРѕР»Р¶РЅРѕ Р»РѕРјР°С‚СЊ СЂР°Р±РѕС‚Сѓ СЃРµСЃСЃРёР№.
        }
    }

    private void ClearWindow(SessionRecord session)
    {
        _store.SetWindowId(session.ProfileId, session.WindowId);
    }

    private void ReleaseProcess(SessionRecord session)
    {
        var process = session.Process;
        session.Process = null;
        if (process == null)
            return;
        KillTree(process);
        DisposeProcess(process);
    }

    private void KillTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(2000);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // The process already left.
        }
        catch (Exception ex)
        {
            SafeLog($"не удалось завершить процесс {process.Id}: {ex.Message}");
        }
    }

    private static void DisposeProcess(Process process)
    {
        try
        {
            process.Dispose();
        }
        catch (Exception)
        {
            // Dispose is best-effort after the process is gone.
        }
    }

    private void SetProgress(Guid profileId, bool busy, string? message, string? error)
    {
        lock (_gate)
            _progress[profileId] = new LaunchProgress { Busy = busy, Message = message, Error = error };
    }

    private static string ShortServerLabel(string address)
    {
        try
        {
            var uri = Ss14Uris.Parse(address);
            return string.IsNullOrWhiteSpace(uri.Host) ? address.Trim() : uri.Host;
        }
        catch (ApiException)
        {
            var text = address.Trim();
            return text.Length <= 48 ? text : text[..45] + "…";
        }
    }
}
