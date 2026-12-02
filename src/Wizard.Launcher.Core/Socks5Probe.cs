// layer: proxy | responsibility: SOCKS5 greeting and UDP ASSOCIATE probe that keeps the TCP association alive
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Wizard.Launcher;

// Результат рукопожатия SOCKS5: адрес и порт, на которые релей шлёт UDP-датаграммы.
// TcpPeer — IP, с которого мы соединились по TCP (нужен, когда прокси вернул 0.0.0.0).
public sealed record Socks5UdpEndpoint(string Host, int Port, string TcpPeer);

// Ассоциация вместе с живым TCP-соединением: закрытие TCP завершает UDP ASSOCIATE,
// поэтому релей держит TcpClient открытым всё время работы.
public sealed record Socks5Association(Socks5UdpEndpoint Endpoint, TcpClient Tcp) : IDisposable
{
    public void Dispose() => Tcp.Dispose();
}

// Собственная реализация SOCKS5-рукопожатия по RFC 1928: приветствие (no-auth и
// username/password), запрос UDP ASSOCIATE и разбор ответа.
// Пароль прокси используется только внутри пакета аутентификации и никогда не попадает в лог.
public static class Socks5Probe
{
    public const int TimeoutMs = 5000;

    private const byte Ver = 0x05;
    private const byte CmdUdpAssociate = 0x03;

    // Получить endpoint UDP-ретрансляции без релея: TCP-соединение сразу закрывается,
    // значит ассоциация живёт ровно до этого момента.
    public static async Task<Socks5UdpEndpoint> AssociateUdpAsync(ProxySettings proxy, CancellationToken ct)
    {
        var association = await AssociateAsync(proxy, ct);
        association.Tcp.Dispose();
        return association.Endpoint;
    }

    // Полное рукопожатие: вернёт endpoint и открытый TcpClient — релей обязан его держать.
    public static async Task<Socks5Association> AssociateAsync(ProxySettings proxy, CancellationToken ct)
    {
        try
        {
            var host = proxy.Host.Trim();
            if (string.IsNullOrWhiteSpace(host) || proxy.Port is <= 0 or > 65535)
                throw Fail("Неверный адрес SOCKS5-прокси.");

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeoutMs);

            var tcp = new TcpClient { NoDelay = true };
            try
            {
                await tcp.ConnectAsync(host, proxy.Port, timeout.Token);
                var stream = tcp.GetStream();

                var method = await GreetAsync(stream, proxy, timeout.Token);
                if (method == 0x02)
                    await AuthenticateAsync(stream, proxy, timeout.Token);

                var (replyHost, replyPort) = await UdpAssociateAsync(stream, timeout.Token);

                // 0.0.0.0 (или ::) в BND.ADDR — реальный адрес подскажет только IP TCP-соединения.
                var peer = ((IPEndPoint)tcp.Client.RemoteEndPoint!).Address;
                var endpointHost = IsAnyAddress(replyHost) ? peer.ToString() : replyHost;
                var endpoint = new Socks5UdpEndpoint(endpointHost, replyPort, peer.ToString());
                return new Socks5Association(endpoint, tcp);
            }
            catch
            {
                tcp.Dispose();
                throw;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw Fail("Прокси не ответил за 5 секунд.");
        }
        catch (ApiException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw Fail(Short(ex.Message));
        }
    }

    private static async Task<byte> GreetAsync(NetworkStream stream, ProxySettings proxy, CancellationToken ct)
    {
        var wantAuth = !string.IsNullOrWhiteSpace(proxy.Username);
        byte[] hello = wantAuth ? [Ver, 0x02, 0x00, 0x02] : [Ver, 0x01, 0x00];
        await stream.WriteAsync(hello, ct);
        var reply = await ReadExactlyAsync(stream, 2, ct);
        if (reply[0] != Ver)
            throw Fail("Прокси не говорит на SOCKS5.");
        return reply[1] switch
        {
            0x00 => 0x00,
            0x02 when wantAuth => 0x02,
            0xFF => throw Fail("Прокси не принимает ни no-auth, ни username/password."),
            _ => throw Fail("Прокси выбрал неподдерживаемый метод.")
        };
    }

    private static async Task AuthenticateAsync(NetworkStream stream, ProxySettings proxy, CancellationToken ct)
    {
        var user = Encoding.UTF8.GetBytes(proxy.Username ?? "");
        var pass = Encoding.UTF8.GetBytes(proxy.Password ?? "");
        if (user.Length > 255 || pass.Length > 255)
            throw Fail("Логин или пароль прокси длиннее 255 байт.");

        var auth = new byte[3 + user.Length + pass.Length];
        auth[0] = 0x01;
        auth[1] = (byte)user.Length;
        user.CopyTo(auth, 2);
        auth[2 + user.Length] = (byte)pass.Length;
        pass.CopyTo(auth, 3 + user.Length);

        await stream.WriteAsync(auth, ct);
        var reply = await ReadExactlyAsync(stream, 2, ct);
        if (reply[0] != 0x01 || reply[1] != 0x00)
            throw Fail("Прокси не принял логин и пароль.");
    }

    private static async Task<(string Host, int Port)> UdpAssociateAsync(NetworkStream stream, CancellationToken ct)
    {
        // ATYP IPv4, DST.ADDR 0.0.0.0, DST.PORT 0 — прокси сам назначит ретранслятор.
        await stream.WriteAsync(new byte[] { Ver, CmdUdpAssociate, 0x00, 0x01, 0, 0, 0, 0, 0, 0 }, ct);
        var head = await ReadExactlyAsync(stream, 4, ct);
        if (head[0] != Ver)
            throw Fail("Прокси ответил не по SOCKS5.");
        if (head[1] != 0x00)
            throw Fail($"Прокси отклонил UDP ASSOCIATE: {ReplyText(head[1])}.");

        var atyp = head[3];
        int addrLength = atyp switch
        {
            0x01 => 4,
            0x03 => -1, // домен: сначала байт длины
            0x04 => 16,
            _ => throw Fail("Прокси вернул неизвестный тип адреса.")
        };

        string addrHost;
        if (addrLength == -1)
        {
            var lenBuf = await ReadExactlyAsync(stream, 1, ct);
            var name = await ReadExactlyAsync(stream, lenBuf[0], ct);
            addrHost = Encoding.ASCII.GetString(name);
        }
        else
        {
            var addr = await ReadExactlyAsync(stream, addrLength, ct);
            addrHost = new IPAddress(addr.AsSpan(0, addrLength)).ToString();
        }

        var tail = await ReadExactlyAsync(stream, 2, ct);
        var port = (tail[0] << 8) | tail[1];
        if (port == 0)
            throw Fail("Прокси вернул нулевой порт UDP.");
        return (addrHost, port);
    }

    private static async Task<byte[]> ReadExactlyAsync(NetworkStream stream, int count, CancellationToken ct)
    {
        var buffer = new byte[count];
        var read = 0;
        while (read < count)
        {
            var got = await stream.ReadAsync(buffer.AsMemory(read), ct);
            if (got == 0)
                throw Fail("Прокси закрыл соединение среди рукопожатия.");
            read += got;
        }

        return buffer;
    }

    private static bool IsAnyAddress(string host) =>
        (IPAddress.TryParse(host, out var ip) && ip.Equals(IPAddress.Any)) || host is "::";

    private static string ReplyText(byte rep) => rep switch
    {
        0x01 => "общий сбой SOCKS",
        0x02 => "запрещено правилами",
        0x03 => "сеть недоступна",
        0x04 => "хост недоступен",
        0x05 => "отказ в соединении",
        0x06 => "истёк TTL",
        0x07 => "команда не поддерживается",
        0x08 => "адрес не поддерживается",
        _ => $"код {rep}"
    };

    private static ApiException Fail(string text) =>
        new(502, "proxy_udp_unavailable", text);

    private static string Short(string text) =>
        text.Length <= 200 ? text : text[..200] + "…";
}
