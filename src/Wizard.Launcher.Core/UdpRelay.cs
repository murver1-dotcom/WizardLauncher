// layer: proxy | responsibility: loopback-only SOCKS5 UDP relay for the game client, four-address cap
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Wizard.Launcher;

// Релей игрового UDP-трафика через SOCKS5 UDP ASSOCIATE (RFC 1928):
// клиент игры шлёт в 127.0.0.1:{LocalPort}, релей оборачивает датаграммы в заголовок
// SOCKS5 UDP и пересылает их на relay endpoint прокси, и в обратную сторону так же.
public sealed class UdpRelay : IAsyncDisposable
{
    private readonly Socks5UdpEndpoint _endpoint;
    private readonly TcpClient _tcp;
    private readonly UdpClient _local;   // сторона игры: привязан к 127.0.0.1
    private readonly UdpClient _remote;  // сторона прокси: шлёт в relay endpoint
    private readonly string _serverHost;
    private readonly IPAddress? _serverIp; // если сервер задан IP-литералом, иначе фреймим доменом
    private readonly int _serverPort;
    private readonly Action<string>? _log;
    private readonly CancellationTokenSource _cts = new();
    private readonly ClientEndpoints _clients = new();
    private long _packetsToServer;
    private long _packetsToClient;
    private int _disposed;
    private int _stopped;

    private UdpRelay(Socks5Association association, string serverHost, int serverPort, Action<string>? log)
    {
        _endpoint = association.Endpoint;
        _tcp = association.Tcp;
        _serverHost = serverHost.Trim();
        // Uri отдаёт IPv6 в скобках, фреймингу и анализу литерала они мешают.
        if (_serverHost.StartsWith('[') && _serverHost.EndsWith(']'))
            _serverHost = _serverHost[1..^1];
        _serverPort = serverPort;
        _log = log;
        _serverIp = IPAddress.TryParse(_serverHost, out var ip) ? ip : null;

        // Сторона игры принимает только loopback: посторонние датаграммы в этот порт не пройдут.
        _local = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        _remote = new UdpClient(_endpoint.Port != 0 && _endpoint.Host.IndexOf(':') >= 0
            ? AddressFamily.InterNetworkV6
            : AddressFamily.InterNetwork);

        LocalPort = ((IPEndPoint)_local.Client.LocalEndPoint!).Port;
        ConnectAddress = $"udp://127.0.0.1:{LocalPort}";
    }

    public int LocalPort { get; }
    public string ConnectAddress { get; }
    public long PacketsToServer => Interlocked.Read(ref _packetsToServer);
    public long PacketsToClient => Interlocked.Read(ref _packetsToClient);
    public bool HasStopped => Volatile.Read(ref _stopped) != 0;

    // Релей умер сам (control-канал или насос): окно обязано закрыться, иначе игра шлёт в пустоту.
    public event Action? Stopped;

    public static async Task<UdpRelay> StartAsync(
        ProxySettings proxy,
        string serverHost,
        int serverPort,
        Action<string>? log,
        CancellationToken ct)
    {
        var association = await Socks5Probe.AssociateAsync(proxy, ct);
        return await StartAsync(association, serverHost, serverPort, log, ct);
    }

    // Отдельная перегрузка: тест может отдать готовую ассоциацию, а сбой после handshake
    // обязан её закрыть, иначе повторный старт сжигает соединение прокси (E25).
    internal static async Task<UdpRelay> StartAsync(
        Socks5Association association,
        string serverHost,
        int serverPort,
        Action<string>? log,
        CancellationToken ct)
    {
        UdpRelay? relay = null;
        try
        {
            if (string.IsNullOrWhiteSpace(serverHost) || serverPort is <= 0 or > 65535)
                throw new ApiException(502, "proxy_udp_unavailable", "Непонятный адрес игрового сервера для UDP-релея.");

            relay = new UdpRelay(association, serverHost, serverPort, log);
            // UdpClient.ConnectAsync в API нет; DNS здесь не блокирует UI — вызов в Task-контексте.
            relay._remote.Connect(relay._endpoint.Host, relay._endpoint.Port);
            relay.StartPumps();
            log?.Invoke($"SOCKS5 UDP ASSOCIATE: {relay._endpoint.Host}:{relay._endpoint.Port}, локальный порт {relay.LocalPort}.");
            return relay;
        }
        catch
        {
            if (relay != null)
                await relay.DisposeAsync();
            else
                association.Dispose();
            throw;
        }
    }

    private void StartPumps()
    {
        _ = Task.Run(() => SafeLoop(PumpClientToServerAsync, "приёме от игры"), CancellationToken.None);
        _ = Task.Run(() => SafeLoop(PumpRelayToClientAsync, "приёме от прокси"), CancellationToken.None);
        _ = Task.Run(() => SafeLoop(WatchTcpAsync, "контроле TCP"), CancellationToken.None);
    }

    // Игра → прокси: каждый датаграмм оборачиваем в заголовок SOCKS5 UDP.
    private async Task PumpClientToServerAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            var result = await _local.ReceiveAsync(_cts.Token);
            var from = result.RemoteEndPoint;
            if (!IPAddress.IsLoopback(from.Address))
                continue;

            if (!_clients.TryAccept(from, DateTimeOffset.UtcNow, out var previous))
                continue;
            if (previous != null)
                Log($"UDP-клиент сменил порт: {previous}.");

            var packet = _serverIp != null
                ? BuildPacket(_serverIp, _serverPort, result.Buffer)
                : BuildPacket(_serverHost, _serverPort, result.Buffer);
            await _remote.SendAsync(packet, CancellationToken.None);
            Interlocked.Increment(ref _packetsToServer);
        }
    }

    // Прокси → игра: разбираем заголовок, отдаём только payload.
    private async Task PumpRelayToClientAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            var result = await _remote.ReceiveAsync(_cts.Token);
            if (!TryParsePacket(result.Buffer, out _, out _, out _, out var payload))
            {
                Log("Отбросил битый пакет от прокси.");
                continue;
            }

            var client = _clients.Current;
            if (client == null)
                continue; // игрок ещё ничего не послал — ответ некуда доставить

            await _local.SendAsync(payload.ToArray(), client, CancellationToken.None);
            Interlocked.Increment(ref _packetsToClient);
        }
    }

    // Keep-alive: control-канал жизненно важен для ассоциации. Inline-данных по RFC 1928
    // быть не должно — зато обычное чтение замечает разрыв TCP (0 байт) или ошибку сокета.
    private async Task WatchTcpAsync()
    {
        var buffer = new byte[64];
        try
        {
            var stream = _tcp.GetStream();
            while (await stream.ReadAsync(buffer, _cts.Token) > 0)
            {
                // Молчаливое игнорирование: данных по control-каналу не ждём.
            }
        }
        catch (Exception) when (_disposed != 0 || _cts.IsCancellationRequested)
        {
            // Нормальное завершение: релей закрывается сам.
            return;
        }
        catch (Exception ex)
        {
            Log($"TCP-канал прокси разорван: {Short(ex.Message)}.");
        }

        Log("TCP-канал SOCKS5 закрыт — UDP-релей остановлен.");
        await _cts.CancelAsync().ConfigureAwait(false);
        RaiseStopped();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        await _cts.CancelAsync().ConfigureAwait(false);
        TryClose(() => _local.Dispose());
        TryClose(() => _remote.Dispose());
        TryClose(_tcp.Dispose);
        TryClose(_cts.Dispose);
        GC.SuppressFinalize(this);
    }

    private void TryClose(Action close)
    {
        try
        {
            close();
        }
        catch (Exception)
        {
            // Сокет уже мёртв — это норма при завершении релея.
        }
    }

    private async Task SafeLoop(Func<Task> loop, string where)
    {
        try
        {
            await loop();
        }
        catch (Exception) when (_disposed != 0 || _cts.IsCancellationRequested)
        {
            // Shutdown релея — не ошибка.
        }
        catch (Exception ex)
        {
            Log($"Остановка релея при {where}: {Short(ex.Message)}.");
            await _cts.CancelAsync().ConfigureAwait(false);
            RaiseStopped();
        }
    }

    private void RaiseStopped()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0)
            return;
        try
        {
            Stopped?.Invoke();
        }
        catch (Exception)
        {
            // Падение подписчика не должно ронять релей.
        }
    }

    private void Log(string message)
    {
        try
        {
            _log?.Invoke(message);
        }
        catch (Exception)
        {
            // Падение логера не должно ронять релей.
        }
    }

    // ------- Фрейминг RFC 1928 (public static, чтобы тестировать без сети) -------

    public static byte[] BuildPacket(IPAddress destination, int port, ReadOnlySpan<byte> payload)
    {
        var address = destination.GetAddressBytes();
        var packet = new byte[4 + address.Length + 2 + payload.Length];
        WriteAddress(packet, address.Length == 4 ? (byte)0x01 : (byte)0x04, address, port);
        payload.CopyTo(packet.AsSpan(4 + address.Length + 2));
        return packet;
    }

    // host — IPv4/IPv6-литерал или домен (ATYP 3, ASCII, длина ≤ 255); DNS при сборке не нужен.
    public static byte[] BuildPacket(string host, int port, ReadOnlySpan<byte> payload)
    {
        var name = host.Trim();
        if (IPAddress.TryParse(name, out var ip))
            return BuildPacket(ip, port, payload);

        var asciiLength = Encoding.ASCII.GetByteCount(name);
        if (asciiLength is 0 or > 255)
            throw new ArgumentException("Домен должен быть длиной от 1 до 255 ASCII-символов.", nameof(host));

        var packet = new byte[4 + 1 + asciiLength + 2 + payload.Length];
        packet[4] = (byte)asciiLength;
        WriteAddress(packet, 0x03, Encoding.ASCII.GetBytes(name), port, addressOffset: 5);
        payload.CopyTo(packet.AsSpan(4 + 1 + asciiLength + 2));
        return packet;
    }

    public static bool TryParsePacket(
        ReadOnlySpan<byte> packet,
        out IPAddress? source,
        out int port,
        out ReadOnlySpan<byte> payload)
    {
        var ok = TryParsePacket(packet, out source, out var host, out port, out payload);
        return ok && host == null; // домен через эту перегрузку не выражается
    }

    public static bool TryParsePacket(
        ReadOnlySpan<byte> packet,
        out IPAddress? source,
        out string? host,
        out int port,
        out ReadOnlySpan<byte> payload)
    {
        source = null;
        host = null;
        port = 0;
        payload = default;

        if (packet.Length < 4)
            return false;
        if (packet[0] != 0x00 || packet[1] != 0x00) // RSV
            return false;
        if (packet[2] != 0x00) // FRAG: фрагментация не поддерживаем
            return false;

        var atyp = packet[3];
        switch (atyp)
        {
            case 0x01:
                if (packet.Length < 4 + 4 + 2)
                    return false;
                source = new IPAddress(packet.Slice(4, 4));
                break;
            case 0x04:
                if (packet.Length < 4 + 16 + 2)
                    return false;
                source = new IPAddress(packet.Slice(4, 16));
                break;
            case 0x03:
                if (packet.Length < 5)
                    return false;
                var length = packet[4];
                if (length == 0 || packet.Length < 5 + length + 2)
                    return false;
                host = Encoding.ASCII.GetString(packet.Slice(5, length));
                break;
            default:
                return false;
        }

        // headerSize — индекс старшего байта порта: после VER/RSV/FRAG/ATYP и адреса.
        var headerSize = atyp switch
        {
            0x01 => 8,
            0x04 => 20,
            _ => 5 + packet[4] // после 4 байтов заголовка и байта длины домена
        };
        port = (packet[headerSize] << 8) | packet[headerSize + 1];
        payload = packet[(headerSize + 2)..];
        return true;
    }

    private static void WriteAddress(byte[] packet, byte atyp, byte[] address, int port, int addressOffset = 4)
    {
        packet[3] = atyp;
        address.CopyTo(packet, addressOffset);
        var offset = addressOffset + address.Length;
        packet[offset] = (byte)(port >> 8);
        packet[offset + 1] = (byte)port;
    }

    private static string Short(string text) =>
        text.Length <= 200 ? text : text[..200] + "…";
}

// Таблица принятых отправителей: игра может переподключиться с нового локального порта (E14).
// Держим не больше четырёх; текущий меняется, только если прежний молчит дольше секунды
// или новый отправитель прислал два пакета подряд — иначе одна случайная loopback-датаграмма
// уводила бы ответы сервера с окна игры, а непрерывный посторонний поток уводил бы их навсегда.
internal sealed class ClientEndpoints
{
    private const int Capacity = 4;
    private static readonly TimeSpan Sticky = TimeSpan.FromSeconds(1);
    private readonly object _gate = new();
    private readonly List<(IPEndPoint Endpoint, DateTimeOffset Seen)> _entries = [];
    private IPEndPoint? _current;
    private IPEndPoint? _lastAccepted;
    private DateTimeOffset _lastAcceptedAt;
    private int _streak;

    public IPEndPoint? Current
    {
        get
        {
            lock (_gate)
                return _current;
        }
    }

    public int Count
    {
        get
        {
            lock (_gate)
                return _entries.Count;
        }
    }

    public bool Contains(IPEndPoint endpoint)
    {
        lock (_gate)
            return _entries.Any(entry => entry.Endpoint.Equals(endpoint));
    }

    // false — отправитель не принят; switchedFrom != null — текущий сменился с этого адреса.
    public bool TryAccept(IPEndPoint? endpoint, DateTimeOffset now, out IPEndPoint? switchedFrom)
    {
        switchedFrom = null;
        if (endpoint == null || !IPAddress.IsLoopback(endpoint.Address))
            return false;

        lock (_gate)
        {
            var index = _entries.FindIndex(entry => entry.Endpoint.Equals(endpoint));
            if (index >= 0)
                _entries[index] = (endpoint, now);
            else
            {
                if (_entries.Count >= Capacity)
                    _entries.RemoveAt(ColdestIndex());
                _entries.Add((endpoint, now));
            }

            // Два пакета подряд в пределах окна: отправитель действительно говорит, а не мигнул.
            _streak = _lastAccepted != null && _lastAccepted.Equals(endpoint) && now - _lastAcceptedAt < Sticky
                ? _streak + 1
                : 1;
            _lastAccepted = endpoint;
            _lastAcceptedAt = now;

            if (_current == null)
                _current = endpoint;
            else if (!_current.Equals(endpoint))
            {
                var currentIndex = _entries.FindIndex(entry => entry.Endpoint.Equals(_current));
                if (currentIndex < 0 || now - _entries[currentIndex].Seen >= Sticky || _streak >= 2)
                {
                    switchedFrom = _current;
                    _current = endpoint;
                }
            }

            return true;
        }
    }

    // Самый холодный среди не-текущих: говорящий текущий не вытесняется пятью случайными адресами.
    private int ColdestIndex()
    {
        var coldest = 0;
        var coldestSeen = DateTimeOffset.MaxValue;
        for (var i = 0; i < _entries.Count; i++)
        {
            if (_entries[i].Endpoint.Equals(_current))
                continue;
            if (_entries[i].Seen < coldestSeen)
            {
                coldestSeen = _entries[i].Seen;
                coldest = i;
            }
        }

        return coldest;
    }
}
