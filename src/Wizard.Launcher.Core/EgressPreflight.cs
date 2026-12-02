// layer: proxy | responsibility: mandatory preflight — raises the exit and compares the real IP with the direct baseline
using System.Net;

namespace Wizard.Launcher;

// Preflight поднимает выход для проверки; туннель из него переживает вызов и уходит сессии.
public interface IEgressPreflight
{
    Task<PreflightResult?> CheckAsync(Profile profile, CancellationToken ct);
}

/// <summary>
/// Живой результат preflight: статус и, для туннеля, уже поднятый процесс с его локальным портом.
/// Туннель не гасится на выходе из preflight — сессия забирает его себе и освобождает сама.
/// </summary>
public sealed class PreflightResult : IAsyncDisposable
{
    private IAsyncDisposable? _tunnel;
    private bool _disposed;

    public required ProxyStatus Status { get; init; }
    public IAsyncDisposable? Tunnel { get => _tunnel; init => _tunnel = value; }
    public ProxySettings? LocalProxy { get; init; }

    /// <summary>Забрать туннель себе: второй раз он не отдаётся, гасит его забравший.</summary>
    public bool Taken { get; private set; }

    public IAsyncDisposable? Take()
    {
        if (Taken || _tunnel is null)
            return null;
        Taken = true;
        return _tunnel;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_tunnel is not null)
            await _tunnel.DisposeAsync();
    }
}

public delegate Task<ProxyStatus> EgressProbeFunc(ProxySettings? proxy, bool ipv6, CancellationToken ct);

public sealed class EgressPreflight : IEgressPreflight
{
    // Baseline — вспомогательный запрос: не должен добавлять полный 10-секундный бюджет.
    internal static readonly TimeSpan BaselineTimeout = TimeSpan.FromSeconds(4);

    private readonly string _dataDirectory;
    private readonly Action<string>? _log;
    private readonly EgressProbeFunc _probe;

    public EgressPreflight(string dataDirectory, Action<string>? log, EgressProbeFunc? probe = null)
    {
        _dataDirectory = dataDirectory;
        _log = log;
        _probe = probe ?? DefaultProbe;
    }

    private static Task<ProxyStatus> DefaultProbe(ProxySettings? proxy, bool ipv6, CancellationToken ct) =>
        proxy is null ? ProxyTester.TestDirectAsync(ipv6, ct) : ProxyTester.TestEgressAsync(proxy, ct);

    // UDP-релей поднимаем только через SOCKS5-прокси: HTTP его не умеет.
    internal static bool UsesUdpRelay(Profile profile) =>
        profile.EgressType == EgressTypes.Socks5
        && string.Equals(profile.Proxy?.Type, "socks5", StringComparison.OrdinalIgnoreCase);

    // Домашний IP собираем по обеим семьям: v4-baseline не докажет утечку v6.
    private async Task<List<IPAddress>> CollectBaselinesAsync(CancellationToken ct)
    {
        var baselines = new List<IPAddress>();
        foreach (var ipv6 in new[] { false, true })
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(BaselineTimeout);
            try
            {
                var status = await _probe(null, ipv6, timeout.Token);
                if (status.Alive && IPAddress.TryParse(status.EgressIp, out var ip))
                    baselines.Add(ip);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Best effort: семьи без ответа просто нет в наборе.
            }
        }

        return baselines;
    }

    // Reality/VLESS nodes flake under parallel launches (429 / handshake drop).
    // A couple of short retries beats a hard fail that looks like a "leak".
    internal const int EgressProbeAttempts = 3;

    // Сначала прямой baseline, затем выход: совпавший IP значит «выход отдаёт домашний».
    private async Task<ProxyStatus> ProbeEgressAsync(ProxySettings proxy, CancellationToken ct)
    {
        var baselines = await CollectBaselinesAsync(ct);
        ProxyStatus status = new() { Alive = false, Error = "нет ответа" };
        for (var attempt = 1; attempt <= EgressProbeAttempts; attempt++)
        {
            status = await _probe(proxy, false, ct);
            if (status.Alive && !string.IsNullOrWhiteSpace(status.EgressIp))
                break;

            if (attempt < EgressProbeAttempts)
            {
                _log?.Invoke(
                    $"выход не ответил (попытка {attempt}/{EgressProbeAttempts}): {status.Error ?? "нет IP"}");
                await Task.Delay(TimeSpan.FromMilliseconds(350 * attempt), ct);
            }
        }

        if (baselines.Count == 0)
        {
            _log?.Invoke("домашний IP не определён — сравнение пропущено.");
            return status;
        }

        if (!status.Alive || !IPAddress.TryParse(status.EgressIp, out var exitIp))
            return status;

        if (baselines.Any(ip => ip.AddressFamily == exitIp.AddressFamily && ip.Equals(exitIp)))
            throw new ApiException(502, "egress_same_ip",
                "Выход отдаёт домашний IP — окно не запускаю, чтобы не утечь.");

        if (!baselines.Any(ip => ip.AddressFamily == exitIp.AddressFamily))
            _log?.Invoke($"домашний IP семьи {exitIp.AddressFamily} не определён — сравнение пропущено.");
        return status;
    }

    private static string UnreachableMessage(ProxyStatus status)
    {
        if (string.IsNullOrWhiteSpace(status.Error))
            return "IP выхода через VPN не подтвердился — окно не запускаю, чтобы не утечь с домашним IP.";

        var detail = status.Error;
        if (detail.Contains("proxy tunnel", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("establishing a connection to the proxy", StringComparison.OrdinalIgnoreCase))
            detail = "туннель до VPN-ноды не поднялся — проверь конфиг/ноду аккаунта";
        else if (detail.Contains("error occurred while sending", StringComparison.OrdinalIgnoreCase))
            detail = "нода не отвечает";

        return $"IP выхода через VPN не подтвердился ({detail}) — окно не запускаю, чтобы не утечь с домашним IP.";
    }

    public async Task<PreflightResult?> CheckAsync(Profile profile, CancellationToken ct)
    {
        // Skip только с явным вторым флагом (debug). Один SKIP_CHECK в Release игнорируется.
        if (Environment.GetEnvironmentVariable("WIZARD_EGRESS_SKIP_CHECK") == "1")
        {
            if (Environment.GetEnvironmentVariable("WIZARD_EGRESS_ALLOW_SKIP") == "1")
                return null;
            _log?.Invoke("WIZARD_EGRESS_SKIP_CHECK игнорируется без WIZARD_EGRESS_ALLOW_SKIP=1.");
        }

        if (SessionTeardown.NeedsTunnel(profile))
        {
            if (!VpnLink.TryBuild(profile.EgressType, profile.VpnConfig, profile.Proxy, out var outbound, out var error)
                || outbound == null)
                throw new ApiException(400, "vpn_invalid", error ?? "Некорректный VPN-конфиг.");

            // Туннель не в using: он переживает preflight и уходит сессии.
            var runner = await SingBoxRunner.StartAsync(profile.Id, outbound, _dataDirectory,
                message => _log?.Invoke(message), ct);
            try
            {
                var local = new ProxySettings
                {
                    Type = "socks5",
                    Host = "127.0.0.1",
                    Port = runner.Port,
                    Username = runner.UserName,
                    Password = runner.Password,
                    Enabled = true
                };
                var status = await ProbeEgressAsync(local, ct);
                status.Signature = EgressSignature.Of(profile);
                if (!status.Alive || string.IsNullOrWhiteSpace(status.EgressIp))
                    throw new ApiException(502, "egress_unreachable", UnreachableMessage(status));
                return new PreflightResult { Status = status, Tunnel = runner, LocalProxy = local };
            }
            catch
            {
                // Провал проверки не должен оставлять живой sing-box.
                await runner.DisposeAsync();
                throw;
            }
        }

        if (profile.EgressType == EgressTypes.Socks5)
        {
            if (profile.Proxy is null)
                throw new ApiException(409, "no_proxy", "У профиля выбран SOCKS5, но прокси не задан.");

            ProxyStatus status;
            try
            {
                status = await ProbeEgressAsync(profile.Proxy, ct);
                if (UsesUdpRelay(profile))
                    await Socks5Probe.AssociateUdpAsync(profile.Proxy, ct);
            }
            catch (ApiException ex) when (ex.Code == "egress_same_ip")
            {
                throw; // свою диагностику не переупаковываем
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new ApiException(502, "egress_unreachable",
                    UsesUdpRelay(profile)
                        ? $"SOCKS5 без UDP ASSOCIATE или недоступен — окно не запускаю: {ex.Message}"
                        : $"HTTP-прокси недоступен — окно не запускаю: {ex.Message}");
            }

            status.Signature = EgressSignature.Of(profile);
            if (!status.Alive)
                throw new ApiException(502, "egress_unreachable", "Прокси не подтвердил выход — окно не запускаю.");
            return new PreflightResult { Status = status };
        }

        return null; // direct
    }
}
