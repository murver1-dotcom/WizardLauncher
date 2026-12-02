// layer: test | responsibility: egress parsing, preflight, relay and tunnel behaviour
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Wizard.Launcher;

namespace Wizard.Launcher.Tests;

[Collection("singbox-executable")]
public sealed class EgressTests
{
    private const string Vless = "vless://11111111-2222-3333-4444-555555555555@example.com:443?security=reality&sni=ya.ru&pbk=K&sid=ab&fp=chrome";
    private const string Wireguard = """
        [Interface]
        PrivateKey = ERERERERERERERERERERERERERERERERERERERERERE=
        Address = 10.7.0.2/32
        [Peer]
        PublicKey = IiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiI=
        Endpoint = 203.0.113.5:51820
        """;

    private static string Dir() => Path.Combine(Path.GetTempPath(), "wizard-egress-" + Guid.NewGuid().ToString("N"));

    // Инбаунд только с логином и паролем: чужой процесс в сети не должен ездить нашим туннелем.
    [Fact]
    public async Task Tunnel_inbound_rejects_missing_credentials()
    {
        var dir = Dir();
        await using var runner = await SingBoxRunner.StartAsync(
            Guid.NewGuid(), new System.Text.Json.Nodes.JsonObject { ["type"] = "direct" }, dir, _ => { }, CancellationToken.None);

        Assert.False(string.IsNullOrWhiteSpace(runner.UserName));
        Assert.False(string.IsNullOrWhiteSpace(runner.Password));
        Assert.Equal(0xFF, await GreetingAsync(runner.Port, anonymous: true));
        Assert.Equal(0x02, await GreetingAsync(runner.Port, anonymous: false));
        Assert.True(await AuthAsync(runner.Port, runner.UserName, runner.Password));
        Assert.False(await AuthAsync(runner.Port, runner.UserName, "wrong"));
    }

    // Проверка с карточки ходит тем же путём, что и запуск: через инбаунд с логином.
    [Fact]
    public async Task Probe_without_credentials_fails_against_the_authenticated_inbound()
    {
        var dir = Dir();
        await using var runner = await SingBoxRunner.StartAsync(
            Guid.NewGuid(), new System.Text.Json.Nodes.JsonObject { ["type"] = "direct" }, dir, _ => { }, CancellationToken.None);

        var anonymous = await ProxyTester.TestAsync(new ProxySettings
        {
            Type = "socks5", Host = "127.0.0.1", Port = runner.Port, Enabled = true
        }, CancellationToken.None);

        var authenticated = await ProxyTester.TestAsync(new ProxySettings
        {
            Type = "socks5", Host = "127.0.0.1", Port = runner.Port,
            Username = runner.UserName, Password = runner.Password, Enabled = true
        }, CancellationToken.None);

        Assert.False(anonymous.Alive);
        Assert.True(authenticated.Alive, authenticated.Error);
    }

    private static async Task<int> GreetingAsync(int port, bool anonymous)
    {
        using var client = new System.Net.Sockets.TcpClient();
        await client.ConnectAsync(System.Net.IPAddress.Loopback, port);
        var stream = client.GetStream();
        var hello = anonymous ? new byte[] { 0x05, 0x01, 0x00 } : new byte[] { 0x05, 0x02, 0x00, 0x02 };
        await stream.WriteAsync(hello);
        var answer = new byte[2];
        await stream.ReadExactlyAsync(answer);
        return answer[1];
    }

    private static async Task<bool> AuthAsync(int port, string user, string password)
    {
        using var client = new System.Net.Sockets.TcpClient();
        await client.ConnectAsync(System.Net.IPAddress.Loopback, port);
        var stream = client.GetStream();
        await stream.WriteAsync(new byte[] { 0x05, 0x01, 0x02 });
        var method = new byte[2];
        await stream.ReadExactlyAsync(method);
        if (method[1] != 0x02)
            return false;

        var u = System.Text.Encoding.UTF8.GetBytes(user);
        var p = System.Text.Encoding.UTF8.GetBytes(password);
        var request = new byte[3 + u.Length + p.Length];
        request[0] = 0x01;
        request[1] = (byte)u.Length;
        u.CopyTo(request, 2);
        request[2 + u.Length] = (byte)p.Length;
        p.CopyTo(request, 3 + u.Length);
        await stream.WriteAsync(request);
        var result = new byte[2];
        await stream.ReadExactlyAsync(result);
        return result[1] == 0x00;
    }

    [Fact]
    public void Api_token_is_masked_for_the_log_but_keeps_its_edges()
    {
        var token = new string('a', 6) + new string('b', 54) + "wxyz";
        var masked = SecretMask.Token(token);

        Assert.Equal("aaaaaa…wxyz", masked);
        Assert.Equal(11, masked.Length);
        Assert.DoesNotContain("bbbb", masked);
        Assert.Equal("", SecretMask.Token(""));
    }

    [Fact]
    public void Egress_types_are_the_locked_closed_set()
    {
        Assert.Equal(
            new[] { "direct", "socks5", "wireguard", "vless", "vmess", "trojan", "shadowsocks", "hysteria2" },
            EgressTypes.All);
        Assert.True(EgressTypes.IsTunnel("vless"));
        Assert.False(EgressTypes.IsTunnel("socks5"));
        Assert.Equal("hysteria2", EgressTypes.Normalize("hy2"));
    }

    [Fact]
    public void Set_egress_rejects_unknown_and_switches_to_direct()
    {
        var dir = Dir();
        try
        {
            var store = new ProfileStore(dir);
            var profile = store.Add(ProfileTypes.Guest, "E");
            var bad = Assert.Throws<ApiException>(() => store.SetEgress(profile.Id, "ftp", null, null));
            Assert.Equal(400, bad.Status);

            store.SetEgress(profile.Id, "vless", null, Vless);
            Assert.Equal("vless", store.Find(profile.Id)!.EgressType);

            store.SetEgress(profile.Id, "direct", null, null);
            var cleared = store.Find(profile.Id)!;
            Assert.Equal("direct", cleared.EgressType);
            Assert.Null(cleared.VpnConfig);
            Assert.False(cleared.VpnEnabled);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void Set_egress_rejects_an_http_proxy_for_socks5()
    {
        // HTTP не умеет UDP: игровой трафик ушёл бы с домашнего IP при зелёной проверке.
        var dir = Dir();
        try
        {
            var store = new ProfileStore(dir);
            var profile = store.Add(ProfileTypes.Guest, "HttpProxy");

            var bad = Assert.Throws<ApiException>(() => store.SetEgress(profile.Id, EgressTypes.Socks5,
                new ProxySettings { Type = "http", Host = "127.0.0.1", Port = 8080 }, null));
            Assert.Equal(400, bad.Status);
            Assert.Equal("udp_required", bad.Code);

            store.SetEgress(profile.Id, EgressTypes.Socks5,
                new ProxySettings { Type = "socks5", Host = "127.0.0.1", Port = 1080 }, null);
            Assert.Equal("socks5", store.Find(profile.Id)!.Proxy!.Type);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void Set_proxy_only_rejects_http_for_a_socks5_egress()
    {
        var dir = Dir();
        try
        {
            var store = new ProfileStore(dir);
            var profile = store.Add(ProfileTypes.Guest, "ProxyOnly");
            store.SetEgress(profile.Id, EgressTypes.Socks5,
                new ProxySettings { Type = "socks5", Host = "127.0.0.1", Port = 1080 }, null);

            var bad = Assert.Throws<ApiException>(() => store.SetProxyOnly(profile.Id,
                new ProxySettings { Type = "http", Host = "127.0.0.1", Port = 8080 }));
            Assert.Equal(400, bad.Status);
            Assert.Equal("udp_required", bad.Code);

            // Туннель + отдельный прокси = split exit — запрещено.
            store.SetEgress(profile.Id, EgressTypes.Vless, null, Vless);
            var split = Assert.Throws<ApiException>(() => store.SetProxyOnly(profile.Id,
                new ProxySettings { Type = "http", Host = "127.0.0.1", Port = 8080 }));
            Assert.Equal(409, split.Status);
            Assert.Equal("split_exit", split.Code);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task Concurrent_first_stores_agree_on_one_key()
    {
        for (var round = 0; round < 5; round++)
        {
            var dir = Dir();
            try
            {
                using var barrier = new Barrier(8);
                var tasks = Enumerable.Range(0, 8)
                    .Select(_ => Task.Run(() =>
                    {
                        barrier.SignalAndWait();
                        return new ProfileStore(dir);
                    }))
                    .ToList();

                // Гонка первых записей может дать IOException на общем tmp — пережившие важны.
                var stores = new List<ProfileStore>();
                foreach (var task in tasks)
                {
                    try
                    {
                        stores.Add(await task);
                    }
                    catch (Exception ex) when (ex is AggregateException or IOException)
                    {
                    }
                }

                Assert.NotEmpty(stores);
                foreach (var store in stores)
                {
                    var profile = store.Add(ProfileTypes.Guest, "Race");
                    // Свежее чтение идёт с ключом, который реально лёг на диск.
                    var reopened = new ProfileStore(dir);
                    Assert.NotNull(reopened.Find(profile.Id));
                }
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); }
                catch (IOException) { }
            }
        }
    }

    [Fact]
    public void Existing_key_is_reused_and_not_overwritten()
    {
        var dir = Dir();
        try
        {
            var first = new ProfileStore(dir);
            var keyPath = Path.Combine(dir, "key.bin");
            var before = File.ReadAllBytes(keyPath);

            var profile = first.Add(ProfileTypes.Guest, "Key");
            var second = new ProfileStore(dir);

            Assert.Equal(before, File.ReadAllBytes(keyPath));
            Assert.NotNull(second.Find(profile.Id));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void Tunnel_config_must_match_the_declared_type()
    {
        var dir = Dir();
        try
        {
            var store = new ProfileStore(dir);
            var profile = store.Add(ProfileTypes.Guest, "M");

            var wrong = Assert.Throws<ApiException>(() => store.SetEgress(profile.Id, "trojan", null, Vless));
            Assert.Contains("trojan", wrong.Message);

            Assert.True(VpnLink.TryBuild("wireguard", Wireguard, null, out _, out _));
            Assert.False(VpnLink.TryBuild("vless", Wireguard, null, out _, out _));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void Vless_without_security_has_no_tls_and_wireguard_uses_outbound_fields()
    {
        // Отсутствие security — это отсутствие TLS по схеме VLESS (раньше тест вынужденно
        // писал security=none, потому что парсер подставлял tls по умолчанию).
        var vless = "vless://11111111-2222-3333-4444-555555555555@www.speedtest.net:80?type=ws&path=%2F";
        Assert.True(VpnLink.TryBuild("vless", vless, null, out var outbound, out var error), error);
        Assert.Null(outbound!["tls"]);
        Assert.Equal("ws", outbound["transport"]!["type"]!.GetValue<string>());

        Assert.True(VpnLink.TryBuild("wireguard", Wireguard, null, out var wg, out var wgError), wgError);
        Assert.Equal("vpn", wg!["tag"]!.GetValue<string>());
        var peer = wg["peers"]![0]!;
        Assert.Equal("203.0.113.5", peer["address"]!.GetValue<string>());
        Assert.Equal(51820, peer["port"]!.GetValue<int>());
    }

    [Fact]
    public void Vless_absent_security_infers_tls_from_tls_signals()
    {
        const string prefix = "vless://11111111-2222-3333-4444-555555555555@example.com:443";

        // Явные TLS-признаки без security означают TLS (старое поведение).
        var sni = prefix + "?sni=cdn.example.com";
        Assert.True(VpnLink.TryBuild("vless", sni, null, out var withSni, out var sniError), sniError);
        Assert.True(withSni!["tls"]!["enabled"]!.GetValue<bool>());
        Assert.Equal("cdn.example.com", withSni["tls"]!["server_name"]!.GetValue<string>());

        // pbk — это Reality.
        var pbk = prefix + "?pbk=K&sid=ab&fp=chrome";
        Assert.True(VpnLink.TryBuild("vless", pbk, null, out var reality, out var pbkError), pbkError);
        Assert.True(reality!["tls"]!["reality"]!["enabled"]!.GetValue<bool>());

        // host — тоже TLS-признак, но только на 443: на 80 это обычный plaintext ws.
        var wsHost = prefix + "?type=ws&path=%2Fws&host=cdn.example.com";
        Assert.True(VpnLink.TryBuild("vless", wsHost, null, out var withHost, out var hostError), hostError);
        Assert.True(withHost!["tls"]!["enabled"]!.GetValue<bool>());
        Assert.Equal("cdn.example.com", withHost["transport"]!["headers"]!["Host"]!.GetValue<string>());

        var plainHost = "vless://11111111-2222-3333-4444-555555555555@example.com:80?type=ws&path=%2Fws&host=cdn.example.com";
        Assert.True(VpnLink.TryBuild("vless", plainHost, null, out var port80, out var port80Error), port80Error);
        Assert.False(port80!.ContainsKey("tls"));

        // Без единого TLS-признака — открытый текст.
        var plain = prefix + "?type=ws&path=%2F";
        Assert.True(VpnLink.TryBuild("vless", plain, null, out var noTls, out var plainError), plainError);
        Assert.False(noTls!.ContainsKey("tls"));

        // Явный security=none сильнее признаков.
        var explicitNone = prefix + "?security=none&sni=cdn.example.com";
        Assert.True(VpnLink.TryBuild("vless", explicitNone, null, out var forcedPlain, out var noneError), noneError);
        Assert.False(forcedPlain!.ContainsKey("tls"));

        // Явный security=tls тоже остаётся явным.
        var explicitTls = prefix + "?security=tls&sni=cdn.example.com";
        Assert.True(VpnLink.TryBuild("vless", explicitTls, null, out var forcedTls, out var tlsError), tlsError);
        Assert.True(forcedTls!["tls"]!["enabled"]!.GetValue<bool>());
    }

    [Fact]
    public void Vmess_uses_server_port_and_ws_transport()
    {
        var json = """{"add":"example.com","port":"443","id":"11111111-2222-3333-4444-555555555555","net":"ws","path":"/x","host":"cdn.example","tls":"tls"}""";
        var link = "vmess://" + Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
        Assert.True(VpnLink.TryBuild("vmess", link, null, out var outbound, out var error), error);
        Assert.Equal(443, outbound!["server_port"]!.GetValue<int>());
        Assert.False(outbound.ContainsKey("port"));
        Assert.Equal("ws", outbound["transport"]!["type"]!.GetValue<string>());
    }

    [Fact]
    public void Legacy_store_backfills_the_egress_type_once()
    {
        var dir = Dir();
        try
        {
            var store = new ProfileStore(dir);
            var profile = store.Add(ProfileTypes.Guest, "Old");
            var snapshot = store.Find(profile.Id)!;
            snapshot.EgressType = null;
            snapshot.VpnConfig = Vless;
            snapshot.VpnEnabled = true;
            store.SaveProfile(snapshot);

            var reopened = new ProfileStore(dir);
            Assert.Equal("vless", reopened.Find(profile.Id)!.EgressType);
            Assert.True(File.Exists(Path.Combine(dir, "profiles.enc.bak")));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    // --- Подпись выхода: проверка помнит, для какого выхода она снята (E7/E23). ---

    private static Profile Egress(string type, string? config = null, ProxySettings? proxy = null) => new()
    {
        EgressType = type,
        VpnConfig = config,
        Proxy = proxy
    };

    [Fact]
    public void Signature_is_stable_for_the_same_egress()
    {
        var profile = Egress(EgressTypes.Socks5, proxy: new ProxySettings { Host = "127.0.0.1", Port = 1080, Username = "u" });
        Assert.Equal(EgressSignature.Of(profile), EgressSignature.Of(profile));
        Assert.StartsWith("socks5|", EgressSignature.Of(profile));
    }

    [Fact]
    public void Signature_changes_with_host_port_user_config_and_type()
    {
        var baseProfile = Egress(EgressTypes.Socks5, proxy: new ProxySettings { Host = "127.0.0.1", Port = 1080, Username = "u" });
        var reference = EgressSignature.Of(baseProfile);

        Assert.NotEqual(reference, EgressSignature.Of(Egress(EgressTypes.Socks5, proxy: new ProxySettings { Host = "127.0.0.2", Port = 1080, Username = "u" })));
        Assert.NotEqual(reference, EgressSignature.Of(Egress(EgressTypes.Socks5, proxy: new ProxySettings { Host = "127.0.0.1", Port = 1081, Username = "u" })));
        Assert.NotEqual(reference, EgressSignature.Of(Egress(EgressTypes.Socks5, proxy: new ProxySettings { Host = "127.0.0.1", Port = 1080, Username = "v" })));
        Assert.NotEqual(reference, EgressSignature.Of(Egress(EgressTypes.Socks5, proxy: new ProxySettings { Host = "127.0.0.1", Port = 1080, Username = "u" })) + "x");
        Assert.NotEqual(EgressSignature.Of(Egress(EgressTypes.Vless, Vless)), EgressSignature.Of(Egress(EgressTypes.Trojan, Vless)));
        Assert.NotEqual(EgressSignature.Of(Egress(EgressTypes.Vless, Vless)), EgressSignature.Of(Egress(EgressTypes.Vless, Vless + "&x=1")));
        Assert.NotEqual(EgressSignature.Of(Egress(EgressTypes.Direct)), reference);
        // Пароль в маршрутную подпись не входит.
        var withPassword = Egress(EgressTypes.Socks5, proxy: new ProxySettings { Host = "127.0.0.1", Port = 1080, Username = "u", Password = "p" });
        Assert.Equal(reference, EgressSignature.Of(withPassword));
    }

    [Fact]
    public void Stale_check_is_dropped_and_fresh_is_kept()
    {
        var dir = Dir();
        try
        {
            var store = new ProfileStore(dir);
            var profile = store.Add(ProfileTypes.Guest, "S");
            store.SetEgress(profile.Id, EgressTypes.Socks5, new ProxySettings { Type = "socks5", Host = "127.0.0.1", Port = 1080 }, null);

            var first = new ProxyStatus { Alive = true, EgressIp = "203.0.113.1" };
            Assert.True(store.SetProxyCheck(profile.Id, first));
            Assert.NotNull(store.Find(profile.Id)!.ProxyCheck!.Signature);

            store.SetEgress(profile.Id, EgressTypes.Socks5, new ProxySettings { Type = "socks5", Host = "127.0.0.1", Port = 1081 }, null);
            Assert.Null(store.Find(profile.Id)!.ProxyCheck);

            Assert.False(store.SetProxyCheck(profile.Id, first)); // подпись от старого выхода
            Assert.Null(store.Find(profile.Id)!.ProxyCheck);

            var fresh = new ProxyStatus { Alive = true, EgressIp = "203.0.113.2" };
            Assert.True(store.SetProxyCheck(profile.Id, fresh));
            Assert.Equal("203.0.113.2", store.Find(profile.Id)!.ProxyCheck!.EgressIp);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    // --- SaveProfile не должен воскрешать чужую проверку и не должен стирать свою (E7). ---

    [Fact]
    public void Save_profile_never_leaves_a_check_from_another_egress()
    {
        var dir = Dir();
        try
        {
            var store = new ProfileStore(dir);
            var profile = store.Add(ProfileTypes.Guest, "SaveStale");
            store.SetEgress(profile.Id, EgressTypes.Socks5, new ProxySettings { Type = "socks5", Host = "127.0.0.1", Port = 1080 }, null);
            Assert.True(store.SetProxyCheck(profile.Id, new ProxyStatus { Alive = true, EgressIp = "203.0.113.1" }));

            var snapshot = store.Find(profile.Id)!; // снимок с зелёной проверкой выхода A
            store.SetEgress(profile.Id, EgressTypes.Socks5, new ProxySettings { Type = "socks5", Host = "127.0.0.1", Port = 1081 }, null);
            Assert.Null(store.Find(profile.Id)!.ProxyCheck);

            // Вызывающий (вход/refresh) правит снимок: выход C, а проверка в нём осталась от A.
            snapshot.Proxy = new ProxySettings { Host = "127.0.0.1", Port = 1082 };
            store.SaveProfile(snapshot);

            var stored = store.Find(profile.Id)!;
            Assert.Equal(1082, stored.Proxy!.Port);
            Assert.Null(stored.ProxyCheck);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void Save_profile_keeps_a_matching_check_it_was_not_given()
    {
        var dir = Dir();
        try
        {
            var store = new ProfileStore(dir);
            var profile = store.Add(ProfileTypes.Guest, "SaveFresh");
            store.SetEgress(profile.Id, EgressTypes.Socks5, new ProxySettings { Type = "socks5", Host = "127.0.0.1", Port = 1080 }, null);

            var snapshot = store.Find(profile.Id)!; // снимок до preflight, ещё без проверки
            Assert.True(store.SetProxyCheck(profile.Id, new ProxyStatus { Alive = true, EgressIp = "203.0.113.2" }));

            store.SaveProfile(snapshot); // refresh токена стирал только что снятую проверку
            Assert.Equal("203.0.113.2", store.Find(profile.Id)!.ProxyCheck!.EgressIp);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    // --- AllowedIPs обязан покрывать сервер, SS obfs и регресс vmess (E17/E18). ---

    private static string WireguardWith(string allowed) => """
        [Interface]
        PrivateKey = ERERERERERERERERERERERERERERERERERERERERERE=
        Address = 10.7.0.2/32
        [Peer]
        PublicKey = IiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiI=
        Endpoint = 203.0.113.5:51820
        AllowedIPs = ALLOWED
        """.Replace("ALLOWED", allowed);

    [Fact]
    public void Wireguard_allowed_ips_must_cover_the_endpoint()
    {
        Assert.Equal(WireGuardCoverage.Covered,
            WireGuardRoutes.Covers(["0.0.0.0/0"], "203.0.113.5"));
        Assert.Equal(WireGuardCoverage.Covered,
            WireGuardRoutes.Covers(["203.0.113.0/24"], "203.0.113.5"));
        Assert.Equal(WireGuardCoverage.Covered,
            WireGuardRoutes.Covers(["203.0.113.5"], "203.0.113.5"));
        Assert.Equal(WireGuardCoverage.NotCovered,
            WireGuardRoutes.Covers(["10.0.0.0/24"], "203.0.113.5"));
        Assert.Equal(WireGuardCoverage.Covered,
            WireGuardRoutes.Covers(["2001:db8::/32"], "2001:db8::5"));
        Assert.Equal(WireGuardCoverage.Unknown,
            WireGuardRoutes.Covers(["10.0.0.0/8"], "vpn.example.com"));
        Assert.Equal(WireGuardCoverage.Unknown,
            WireGuardRoutes.Covers([], "203.0.113.5"));

        Assert.False(VpnLink.TryBuild("wireguard", WireguardWith("10.0.0.0/24"), null, out _, out var error));
        Assert.Contains("AllowedIPs", error);

        Assert.True(VpnLink.TryBuild("wireguard", WireguardWith("203.0.113.0/24"), null, out _, out var okError), okError);
    }

    [Fact]
    public void Wireguard_allowed_ips_accumulate_across_lines()
    {
        // Стандартный dual-stack конфиг: две строки AllowedIPs.
        var config = WireguardWith("0.0.0.0/0\nAllowedIPs = ::/0");
        Assert.True(VpnLink.TryBuild("wireguard", config, null, out var outbound, out var error), error);
        Assert.Equal(2, outbound!["peers"]![0]!["allowed_ips"]!.AsArray().Count);
    }

    [Fact]
    public void Wireguard_allowed_ips_ignore_inline_comments()
    {
        // wg-quick срезает '#' до конца строки: комментарий не должен ни обходить проверку,
        // ни уезжать в sing-box как часть префикса.
        Assert.False(VpnLink.TryBuild("wireguard", WireguardWith("10.0.0.0/24 # lan"), null, out _, out var error));
        Assert.Contains("AllowedIPs", error);

        Assert.True(VpnLink.TryBuild("wireguard", WireguardWith("0.0.0.0/0 # all"), null, out var outbound, out var okError), okError);
        Assert.Equal("0.0.0.0/0", outbound!["peers"]![0]!["allowed_ips"]![0]!.GetValue<string>());
    }

    private static string Shadowsocks(string query) =>
        "ss://" + Convert.ToBase64String("aes-128-gcm:pw"u8.ToArray()) + "@example.com:8388" + query;

    [Fact]
    public void Shadowsocks_plugin_keeps_obfs_options()
    {
        Assert.True(VpnLink.TryBuild("shadowsocks",
            Shadowsocks("?plugin=obfs-local%3Bobfs%3Dhttp%3Bobfs-host%3Dcdn.example"), null, out var outbound, out var error), error);
        Assert.Equal("obfs-local", outbound!["plugin"]!.GetValue<string>());
        Assert.Equal("obfs=http;obfs-host=cdn.example", outbound["plugin_opts"]!.GetValue<string>());
    }

    [Fact]
    public void Shadowsocks_without_plugin_has_no_plugin_keys()
    {
        Assert.True(VpnLink.TryBuild("shadowsocks", Shadowsocks(""), null, out var outbound, out var error), error);
        Assert.False(outbound!.ContainsKey("plugin"));
        Assert.False(outbound.ContainsKey("plugin_opts"));
    }

    [Fact]
    public void Shadowsocks_plugin_handles_literal_semicolons_paths_and_empty_segments()
    {
        // Литеральный ';' в query — тоже разделитель SIP002.
        Assert.True(VpnLink.TryBuild("shadowsocks",
            Shadowsocks("?plugin=obfs-local;obfs=http;obfs-host=cdn.example"), null, out var literal, out var literalError), literalError);
        Assert.Equal("obfs-local", literal!["plugin"]!.GetValue<string>());
        Assert.Equal("obfs=http;obfs-host=cdn.example", literal["plugin_opts"]!.GetValue<string>());

        // Слэш в значении опции (путь) не режется.
        Assert.True(VpnLink.TryBuild("shadowsocks",
            Shadowsocks("?plugin=v2ray-plugin%3Bpath%3D%2Fws"), null, out var path, out var pathError), pathError);
        Assert.Equal("v2ray-plugin", path!["plugin"]!.GetValue<string>());
        Assert.Equal("path=/ws", path["plugin_opts"]!.GetValue<string>());

        // Пустые сегменты не создают plugin.
        Assert.True(VpnLink.TryBuild("shadowsocks", Shadowsocks("?plugin=;%3B;"), null, out var empty, out var emptyError), emptyError);
        Assert.False(empty!.ContainsKey("plugin"));
        Assert.False(empty.ContainsKey("plugin_opts"));
    }

    [Fact]
    public void Shadowsocks_password_may_contain_colons_plain_and_base64()
    {
        // Метод шифра никогда не содержит ':' — делить надо по ПЕРВОМУ ':', иначе 'pa:ss'
        // съедает последний сегмент метода (регресс LastIndexOf).
        var plain = "ss://aes-128-gcm:pa:ss@example.com:8388";
        Assert.True(VpnLink.TryBuild("shadowsocks", plain, null, out var fromPlain, out var plainError), plainError);
        Assert.Equal("aes-128-gcm", fromPlain!["method"]!.GetValue<string>());
        Assert.Equal("pa:ss", fromPlain["password"]!.GetValue<string>());

        var encoded = "ss://" + Convert.ToBase64String(Encoding.UTF8.GetBytes("aes-128-gcm:pa:ss")) + "@example.com:8388";
        Assert.True(VpnLink.TryBuild("shadowsocks", encoded, null, out var fromBase64, out var base64Error), base64Error);
        Assert.Equal("aes-128-gcm", fromBase64!["method"]!.GetValue<string>());
        Assert.Equal("pa:ss", fromBase64["password"]!.GetValue<string>());
    }

    [Fact]
    public void Shadowsocks_legacy_fully_base64_authority_is_decoded()
    {
        // Старый формат: base64(method:password@host:port) целиком, без внешнего '@'.
        // Встречается у провайдеров и в подписках; '=' и '/' раньше ломали Uri-разбор.
        var body = "aes-128-gcm:pw@203.0.113.40:8388";
        var padded = "ss://" + Convert.ToBase64String(Encoding.UTF8.GetBytes(body));

        Assert.True(VpnLink.TryBuild("shadowsocks", padded, null, out var outbound, out var error), error);
        Assert.Equal("aes-128-gcm", outbound!["method"]!.GetValue<string>());
        Assert.Equal("pw", outbound["password"]!.GetValue<string>());
        Assert.Equal("203.0.113.40", outbound["server"]!.GetValue<string>());
        Assert.Equal(8388, outbound["server_port"]!.GetValue<int>());

        var stripped = padded.TrimEnd('=');
        Assert.True(VpnLink.TryBuild("shadowsocks", stripped, null, out var noPad, out var noPadError), noPadError);
        Assert.Equal("aes-128-gcm", noPad!["method"]!.GetValue<string>());

        Assert.True(VpnLink.TryBuild("shadowsocks", padded + "#node1", null, out var tagged, out var tagError), tagError);
        Assert.Equal("203.0.113.40", tagged!["server"]!.GetValue<string>());
        Assert.Equal(8388, tagged["server_port"]!.GetValue<int>());
    }

    [Fact]
    public void Shadowsocks_accepts_the_sip002_slash_before_plugin()
    {
        // SIP002 требует '/' перед ?plugin: путь не часть authority и не должен
        // попадать в текст порта.
        var userinfo = Convert.ToBase64String(Encoding.UTF8.GetBytes("aes-128-gcm:pw"));
        var plugin = "ss://" + userinfo + "@example.com:8388/?plugin=obfs-local%3Bobfs%3Dhttp";
        Assert.True(VpnLink.TryBuild("shadowsocks", plugin, null, out var withPlugin, out var pluginError), pluginError);
        Assert.Equal("example.com", withPlugin!["server"]!.GetValue<string>());
        Assert.Equal(8388, withPlugin["server_port"]!.GetValue<int>());
        Assert.Equal("obfs-local", withPlugin["plugin"]!.GetValue<string>());
        Assert.Equal("obfs=http", withPlugin["plugin_opts"]!.GetValue<string>());

        // Голый путь без плагина тоже допустим.
        Assert.True(VpnLink.TryBuild("shadowsocks", "ss://" + userinfo + "@example.com:8388/", null, out var bare, out var bareError), bareError);
        Assert.Equal(8388, bare!["server_port"]!.GetValue<int>());

        // Легаси-форма с путём и плагином.
        var legacy = "ss://" + Convert.ToBase64String(Encoding.UTF8.GetBytes("aes-128-gcm:pw@203.0.113.40:8388"))
            + "/?plugin=v2ray-plugin%3Bserver";
        Assert.True(VpnLink.TryBuild("shadowsocks", legacy, null, out var legacyOut, out var legacyError), legacyError);
        Assert.Equal("203.0.113.40", legacyOut!["server"]!.GetValue<string>());
        Assert.Equal(8388, legacyOut["server_port"]!.GetValue<int>());
        Assert.Equal("v2ray-plugin", legacyOut["plugin"]!.GetValue<string>());
        Assert.Equal("server", legacyOut["plugin_opts"]!.GetValue<string>());
    }

    [Fact]
    public void Shadowsocks_legacy_padding_stripped_with_path_is_decoded()
    {
        // Без '=' хвостовой '/' делает длину кратной 4: первый декод «успешен»,
        // но даёт мусор. Поэтому путь срезаем до первой попытки декодирования.
        var stripped = Convert.ToBase64String(Encoding.UTF8.GetBytes("aes-128-gcm:pw@203.0.113.40:8388")).TrimEnd('=');
        Assert.DoesNotContain('=', stripped);

        Assert.True(VpnLink.TryBuild("shadowsocks", "ss://" + stripped + "/", null, out var bare, out var bareError), bareError);
        Assert.Equal("aes-128-gcm", bare!["method"]!.GetValue<string>());
        Assert.Equal("203.0.113.40", bare["server"]!.GetValue<string>());
        Assert.Equal(8388, bare["server_port"]!.GetValue<int>());

        var plugin = "ss://" + stripped + "/?plugin=obfs-local%3Bobfs%3Dhttp";
        Assert.True(VpnLink.TryBuild("shadowsocks", plugin, null, out var withPlugin, out var pluginError), pluginError);
        Assert.Equal(8388, withPlugin!["server_port"]!.GetValue<int>());
        Assert.Equal("obfs-local", withPlugin["plugin"]!.GetValue<string>());
        Assert.Equal("obfs=http", withPlugin["plugin_opts"]!.GetValue<string>());

        // Путь мог оказаться и внутри base64 — он тоже не должен попадать в порт.
        var encodedWithSlash = "ss://" + Convert.ToBase64String(Encoding.UTF8.GetBytes("aes-128-gcm:pw@203.0.113.40:8388/"));
        Assert.True(VpnLink.TryBuild("shadowsocks", encodedWithSlash, null, out var inner, out var innerError), innerError);
        Assert.Equal(8388, inner!["server_port"]!.GetValue<int>());
    }

    [Fact]
    public void Shadowsocks_userinfo_may_contain_an_unencoded_slash()
    {
        // '/' в SIP002-userinfo не кодируется и не должен уводить остаток в path.
        var link = "ss://aes-128-gcm:pa/ss@example.com:8388";
        Assert.True(VpnLink.TryBuild("shadowsocks", link, null, out var outbound, out var error), error);
        Assert.Equal("aes-128-gcm", outbound!["method"]!.GetValue<string>());
        Assert.Equal("pa/ss", outbound["password"]!.GetValue<string>());
        Assert.Equal("example.com", outbound["server"]!.GetValue<string>());
    }

    [Fact]
    public void Trojan_is_tls_by_default_and_security_none_disables_it()
    {
        const string prefix = "trojan://passw0rd@example.com:8080";

        // Trojan в обиходе всегда TLS, security в ссылках обычно опущен.
        Assert.True(VpnLink.TryBuild("trojan", prefix, null, out var byDefault, out var defaultError), defaultError);
        Assert.True(byDefault!["tls"]!["enabled"]!.GetValue<bool>());

        // Отключает TLS только точный none; пустое значение, регистр и незнакомые
        // токены (xtls) сохраняют прежнее поведение — TLS.
        foreach (var query in new[] { "?security=", "?security=TLS", "?security=xtls" })
        {
            Assert.True(VpnLink.TryBuild("trojan", prefix + query, null, out var kept, out var keptError), keptError);
            Assert.True(kept!["tls"]!["enabled"]!.GetValue<bool>(), $"'{query}' должен сохранять TLS");
        }

        Assert.True(VpnLink.TryBuild("trojan", prefix + "?security=none", null, out var plain, out var plainError), plainError);
        Assert.False(plain!.ContainsKey("tls"));

        Assert.True(VpnLink.TryBuild("trojan", prefix + "?security=none&type=ws&path=%2Fws", null, out var ws, out var wsError), wsError);
        Assert.False(ws!.ContainsKey("tls"));
        Assert.Equal("ws", ws["transport"]!["type"]!.GetValue<string>());

        // security=reality без pbk — жёсткая ошибка, как у vless (reality без ключа невозможен).
        Assert.False(VpnLink.TryBuild("trojan", prefix + "?security=reality&sni=x", null, out _, out var noPbk));
        Assert.Contains("pbk", noPbk!);

        Assert.False(VpnLink.TryBuild("trojan", prefix + "?security=reality&pbk=", null, out _, out var emptyPbk));
        Assert.Contains("pbk", emptyPbk!);

        // security=reality с pbk обязан дать reality-блок, как у vless.
        Assert.True(VpnLink.TryBuild("trojan", prefix + "?security=reality&pbk=K&sid=ab&fp=chrome", null, out var reality, out var realityError), realityError);
        Assert.True(reality!["tls"]!["reality"]!["enabled"]!.GetValue<bool>());
        Assert.Equal("K", reality["tls"]!["reality"]!["public_key"]!.GetValue<string>());
        Assert.Equal("ab", reality["tls"]!["reality"]!["short_id"]!.GetValue<string>());
        Assert.Equal("chrome", reality["tls"]!["utls"]!["fingerprint"]!.GetValue<string>());

        Assert.True(VpnLink.TryBuild("trojan", prefix + "?security=tls&sni=cdn.example.com&allowInsecure=1", null, out var tls, out var tlsError), tlsError);
        Assert.True(tls!["tls"]!["enabled"]!.GetValue<bool>());
        Assert.Equal("cdn.example.com", tls["tls"]!["server_name"]!.GetValue<string>());
        Assert.True(tls["tls"]!["insecure"]!.GetValue<bool>());
    }

    [Fact]
    public void Vless_maps_supported_non_ws_transports()
    {
        const string prefix = "vless://11111111-2222-3333-4444-555555555555@example.com:443?security=tls";

        var http = prefix + "&type=http&path=%2F&host=a.example";
        Assert.True(VpnLink.TryBuild("vless", http, null, out var httpOut, out var httpError), httpError);
        Assert.Equal("http", httpOut!["transport"]!["type"]!.GetValue<string>());
        Assert.Equal("/", httpOut["transport"]!["path"]!.GetValue<string>());
        Assert.Equal("a.example", httpOut["transport"]!["host"]!.GetValue<string>());

        // tcp с headerType=http — это тот же HTTP-транспорт.
        var tcpHttp = prefix + "&type=tcp&headerType=http&path=%2F&host=a.example";
        Assert.True(VpnLink.TryBuild("vless", tcpHttp, null, out var tcpOut, out var tcpError), tcpError);
        Assert.Equal("http", tcpOut!["transport"]!["type"]!.GetValue<string>());
        Assert.Equal("/", tcpOut["transport"]!["path"]!.GetValue<string>());
        Assert.Equal("a.example", tcpOut["transport"]!["host"]!.GetValue<string>());

        var upgrade = prefix + "&type=httpupgrade&path=%2Fup&host=a.example";
        Assert.True(VpnLink.TryBuild("vless", upgrade, null, out var upgradeOut, out var upgradeError), upgradeError);
        Assert.Equal("httpupgrade", upgradeOut!["transport"]!["type"]!.GetValue<string>());
        Assert.Equal("/up", upgradeOut["transport"]!["path"]!.GetValue<string>());
        Assert.Equal("a.example", upgradeOut["transport"]!["host"]!.GetValue<string>());

        // ws остаётся как был, host едет в заголовке Host.
        var ws = prefix + "&type=ws&path=%2Fws&host=a.example";
        Assert.True(VpnLink.TryBuild("vless", ws, null, out var wsOut, out var wsError), wsError);
        Assert.Equal("ws", wsOut!["transport"]!["type"]!.GetValue<string>());
        Assert.Equal("a.example", wsOut["transport"]!["headers"]!["Host"]!.GetValue<string>());

        // Неизвестный транспорт не выдумываем.
        Assert.True(VpnLink.TryBuild("vless", prefix + "&type=quic", null, out var quic, out var quicError), quicError);
        Assert.False(quic!.ContainsKey("transport"));
    }

    [Fact]
    public void Vmess_maps_grpc_and_http_transports()
    {
        static string Link(string json) => "vmess://" + Convert.ToBase64String(Encoding.UTF8.GetBytes(json));

        var grpc = Link("""{"add":"example.com","port":"443","id":"11111111-2222-3333-4444-555555555555","net":"grpc","path":"svc","tls":"tls"}""");
        Assert.True(VpnLink.TryBuild("vmess", grpc, null, out var grpcOut, out var grpcError), grpcError);
        Assert.Equal("grpc", grpcOut!["transport"]!["type"]!.GetValue<string>());
        Assert.Equal("svc", grpcOut["transport"]!["service_name"]!.GetValue<string>());

        foreach (var net in new[] { "h2", "http" })
        {
            var link = Link($$"""{"add":"example.com","port":"443","id":"11111111-2222-3333-4444-555555555555","net":"{{net}}","path":"/h2","host":"a.example","tls":"tls"}""");
            Assert.True(VpnLink.TryBuild("vmess", link, null, out var outbound, out var error), error);
            Assert.Equal("http", outbound!["transport"]!["type"]!.GetValue<string>());
            Assert.Equal("/h2", outbound["transport"]!["path"]!.GetValue<string>());
            Assert.Equal("a.example", outbound["transport"]!["host"]!.GetValue<string>());
        }

        var upgrade = Link("""{"add":"example.com","port":"443","id":"11111111-2222-3333-4444-555555555555","net":"httpupgrade","path":"/up","host":"a.example","tls":"tls"}""");
        Assert.True(VpnLink.TryBuild("vmess", upgrade, null, out var upgradeOut, out var upgradeError), upgradeError);
        Assert.Equal("httpupgrade", upgradeOut!["transport"]!["type"]!.GetValue<string>());
        Assert.Equal("/up", upgradeOut["transport"]!["path"]!.GetValue<string>());
        Assert.Equal("a.example", upgradeOut["transport"]!["host"]!.GetValue<string>());
    }

    [Fact]
    public void Vmess_numeric_path_host_and_port_do_not_throw()
    {
        static string Link(string json) => "vmess://" + Convert.ToBase64String(Encoding.UTF8.GetBytes(json));

        // Числовые JSON-значения не должны давать InvalidOperationException.
        var link = Link("""{"add":"example.com","port":443,"id":"11111111-2222-3333-4444-555555555555","net":"h2","path":443,"host":6443,"tls":"tls"}""");
        Assert.True(VpnLink.TryBuild("vmess", link, null, out var outbound, out var error), error);
        Assert.Equal(443, outbound!["server_port"]!.GetValue<int>());
        Assert.Equal("443", outbound["transport"]!["path"]!.GetValue<string>());
        Assert.Equal("6443", outbound["transport"]!["host"]!.GetValue<string>());
    }

    [Fact]
    public void Shadowsocks_rejects_empty_password_except_method_none_and_lowercases_method()
    {
        // none — нешифрованный ss: пароль не нужен, пустая строка допустима.
        Assert.True(VpnLink.TryBuild("shadowsocks", "ss://none:@example.com:8388", null, out var none, out var noneError), noneError);
        Assert.Equal("none", none!["method"]!.GetValue<string>());
        Assert.Equal("", none["password"]!.GetValue<string>());

        Assert.True(VpnLink.TryBuild("shadowsocks", "ss://NONE:@example.com:8388", null, out var upperNone, out var upperError), upperError);
        Assert.Equal("none", upperNone!["method"]!.GetValue<string>());

        Assert.False(VpnLink.TryBuild("shadowsocks", "ss://aes-128-gcm:@example.com:8388", null, out _, out var empty));
        Assert.Contains("method:password", empty!);

        Assert.True(VpnLink.TryBuild("shadowsocks", "ss://AES-128-GCM:pw@example.com:8388", null, out var outbound, out var error), error);
        Assert.Equal("aes-128-gcm", outbound!["method"]!.GetValue<string>());
    }

    [Fact]
    public void Shadowsocks_plugin_aliases_simple_obfs_case_insensitively()
    {
        // simple-obfs — клиентское имя того же бинаря, что sing-box зовёт obfs-local.
        Assert.True(VpnLink.TryBuild("shadowsocks", Shadowsocks("?plugin=simple-obfs%3Bobfs%3Dhttp"), null, out var aliased, out var aliasError), aliasError);
        Assert.Equal("obfs-local", aliased!["plugin"]!.GetValue<string>());

        Assert.True(VpnLink.TryBuild("shadowsocks", Shadowsocks("?plugin=Simple-Obfs%3Bobfs%3Dhttp"), null, out var mixed, out var mixedError), mixedError);
        Assert.Equal("obfs-local", mixed!["plugin"]!.GetValue<string>());

        // Остальные имена проходят без изменений.
        Assert.True(VpnLink.TryBuild("shadowsocks", Shadowsocks("?plugin=v2ray-plugin%3Bpath%3D%2Fws"), null, out var other, out var otherError), otherError);
        Assert.Equal("v2ray-plugin", other!["plugin"]!.GetValue<string>());
    }

    [Fact]
    public void Hysteria2_requires_obfs_password()
    {
        // sing-box 1.14.4 считает пустой пароль отсутствующим и падает на старте,
        // поэтому обфускацию без пароля отвергаем при разборе.
        Assert.False(VpnLink.TryBuild("hysteria2", "hysteria2://pw@example.com:8443?obfs=salamander", null, out _, out var missing));
        Assert.Contains("obfs-password", missing!);

        Assert.False(VpnLink.TryBuild("hysteria2", "hysteria2://pw@example.com:8443?obfs=salamander&obfs-password=", null, out _, out var blank));
        Assert.Contains("obfs-password", blank!);

        Assert.True(VpnLink.TryBuild("hysteria2", "hysteria2://pw@example.com:8443?obfs=salamander&obfs-password=op", null, out var outbound, out var error), error);
        Assert.Equal("op", outbound!["obfs"]!["password"]!.GetValue<string>());
    }

    [Fact]
    public void Hysteria2_accepts_allowInsecure_spelling()
    {
        Assert.True(VpnLink.TryBuild("hysteria2", "hysteria2://pw@example.com:8443?allowInsecure=1", null, out var outbound, out var error), error);
        Assert.True(outbound!["tls"]!["insecure"]!.GetValue<bool>());
    }

    [Fact]
    public void Hysteria2_accepts_obfsPassword_aliases()
    {
        foreach (var key in new[] { "obfsPassword", "obfs_password" })
        {
            var link = "hysteria2://pw@example.com:8443?obfs=salamander&" + key + "=obspw";
            Assert.True(VpnLink.TryBuild("hysteria2", link, null, out var outbound, out var error), error);
            Assert.Equal("obspw", outbound!["obfs"]!["password"]!.GetValue<string>());
        }

        // Пустой kebab-ключ не должен затенять заполненный алиас.
        Assert.True(VpnLink.TryBuild("hysteria2", "hysteria2://pw@example.com:8443?obfs=salamander&obfs-password=&obfsPassword=op", null, out var mixed, out var mixedError), mixedError);
        Assert.Equal("op", mixed!["obfs"]!["password"]!.GetValue<string>());
    }

    [Fact]
    public void Vmess_maps_aid_to_alter_id_when_non_zero()
    {
        static string Link(string json) => "vmess://" + Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
        const string head = """{"add":"example.com","port":"443","id":"11111111-2222-3333-4444-555555555555","net":"tcp",""";

        Assert.True(VpnLink.TryBuild("vmess", Link(head + """ "aid":64}"""), null, out var numeric, out var numericError), numericError);
        Assert.Equal(64, numeric!["alter_id"]!.GetValue<int>());

        Assert.True(VpnLink.TryBuild("vmess", Link(head + """ "aid":"64"}"""), null, out var text, out var textError), textError);
        Assert.Equal(64, text!["alter_id"]!.GetValue<int>());

        Assert.True(VpnLink.TryBuild("vmess", Link(head + """ "aid":0}"""), null, out var zero, out var zeroError), zeroError);
        Assert.False(zero!.ContainsKey("alter_id"));

        Assert.True(VpnLink.TryBuild("vmess", Link(head + """ "aid":"junk"}"""), null, out var junk, out var junkError), junkError);
        Assert.False(junk!.ContainsKey("alter_id"));
    }

    [Fact]
    public void Vless_drops_flow_without_tls()
    {
        // XTLS Vision требует TLS: без него flow только путает sing-box.
        const string prefix = "vless://11111111-2222-3333-4444-555555555555@example.com:443";

        Assert.True(VpnLink.TryBuild("vless", prefix + "?security=none&flow=xtls-rprx-vision", null, out var plain, out var plainError), plainError);
        Assert.False(plain!.ContainsKey("flow"));

        Assert.True(VpnLink.TryBuild("vless", prefix + "?security=tls&flow=xtls-rprx-vision", null, out var tls, out var tlsError), tlsError);
        Assert.Equal("xtls-rprx-vision", tls!["flow"]!.GetValue<string>());
    }

    [Fact]
    public void Wireguard_addresses_accumulate_across_lines_and_commas()
    {
        // Dual-stack: и повторные строки, и список через запятую должны сохраняться целиком.
        var lines = WireguardWith("0.0.0.0/0")
            .Replace("Address = 10.7.0.2/32", "Address = 10.7.0.2/32\nAddress = fd00::2/128");
        Assert.True(VpnLink.TryBuild("wireguard", lines, null, out var multiLine, out var multiError), multiError);
        Assert.Equal(2, multiLine!["address"]!.AsArray().Count);

        var commas = WireguardWith("0.0.0.0/0")
            .Replace("Address = 10.7.0.2/32", "Address = 10.7.0.2/32, fd00::2/128");
        Assert.True(VpnLink.TryBuild("wireguard", commas, null, out var commaList, out var commaError), commaError);
        Assert.Equal(2, commaList!["address"]!.AsArray().Count);
    }

    [Theory]
    [InlineData("10.7.0.2")]
    [InlineData("fd00::2")]
    [InlineData("10.7.0.2/")]
    [InlineData("/32")]
    [InlineData("10.7.0.2/33")]
    [InlineData("fd00::2/129")]
    [InlineData("10.7.0.2/32/32")]
    [InlineData("1.2.3/32")]
    [InlineData("fe80::1%12/64")]
    public void Wireguard_address_must_be_a_valid_prefix(string address)
    {
        // sing-box падает на любом из этих Address уже при run — отвергаем при разборе.
        var config = WireguardWith("0.0.0.0/0").Replace("Address = 10.7.0.2/32", "Address = " + address);
        Assert.False(VpnLink.TryBuild("wireguard", config, null, out _, out var error));
        Assert.Contains("префикс", error!);
    }

    [Fact]
    public void Wireguard_ipv4_address_is_normalised()
    {
        var config = WireguardWith("0.0.0.0/0").Replace("Address = 10.7.0.2/32", "Address = 1.2.3.4/32");
        Assert.True(VpnLink.TryBuild("wireguard", config, null, out var outbound, out var error), error);
        Assert.Equal("1.2.3.4/32", outbound!["address"]![0]!.GetValue<string>());
    }

    [Fact]
    public void Wireguard_bracketed_ipv6_address_is_normalised()
    {
        var config = WireguardWith("0.0.0.0/0").Replace("Address = 10.7.0.2/32", "Address = [fd00::2]/128");
        Assert.True(VpnLink.TryBuild("wireguard", config, null, out var outbound, out var error), error);
        Assert.Equal("fd00::2/128", outbound!["address"]![0]!.GetValue<string>());
    }

    [Fact]
    public void Wireguard_keys_must_decode_to_32_bytes()
    {
        var badPrivate = WireguardWith("0.0.0.0/0")
            .Replace("PrivateKey = ERERERERERERERERERERERERERERERERERERERERERE=", "PrivateKey = not-a-real-key");
        Assert.False(VpnLink.TryBuild("wireguard", badPrivate, null, out _, out var privateError));
        Assert.Contains("32", privateError!);

        var badPublic = WireguardWith("0.0.0.0/0")
            .Replace("PublicKey = IiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiI=", "PublicKey = d29ybGQ=");
        Assert.False(VpnLink.TryBuild("wireguard", badPublic, null, out _, out var publicError));
        Assert.Contains("32", publicError!);

        var badPsk = WireguardWith("0.0.0.0/0").Replace("[Peer]", "[Peer]\nPresharedKey = short");
        Assert.False(VpnLink.TryBuild("wireguard", badPsk, null, out _, out var pskError));
        Assert.Contains("32", pskError!);

        var goodPsk = WireguardWith("0.0.0.0/0")
            .Replace("[Peer]", "[Peer]\nPresharedKey = MzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzM=");
        Assert.True(VpnLink.TryBuild("wireguard", goodPsk, null, out var ok, out var okError), okError);
        Assert.Equal("MzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzM=", ok!["peers"]![0]!["pre_shared_key"]!.GetValue<string>());
    }

    public static IEnumerable<object[]> AmneziaKeys => new[]
    {
        "Jc", "Jmin", "Jmax", "S1", "S2", "S3", "S4", "H1", "H2", "H3", "H4",
        "I1", "I2", "I3", "I4", "I5", "HeaderProtectionKey", "ContentPaddingAddition",
        "RekeyAfterTime", "MaxHandshakeAttempts", "RandomTrailers", "DisableCookies"
    }.Select(key => new object[] { key });

    [Theory]
    [MemberData(nameof(AmneziaKeys))]
    public void Wireguard_rejects_amneziawg_keys(string key)
    {
        // Установленный sing-box не знает ни amnezia, ни эти ключи — конфиг нужно упростить.
        var config = WireguardWith("0.0.0.0/0").Replace("[Interface]", "[Interface]\n" + key + " = 4");
        Assert.False(VpnLink.TryBuild("wireguard", config, null, out _, out var error));
        Assert.Contains("AmneziaWG", error!);
        Assert.Contains("sing-box", error!);
    }

    [Fact]
    public void Wireguard_accepts_amneziawg_keys_that_are_disabled()
    {
        // Пусто, 0, 0-0 и off — выключенный механизм: профиль остаётся обычным WireGuard.
        var zeros = WireguardWith("0.0.0.0/0")
            .Replace("[Interface]", "[Interface]\nJc = 0\nJmin = 0\nS1 =\nH1 = 0-0\nI1 = off");
        Assert.True(VpnLink.TryBuild("wireguard", zeros, null, out var outbound, out var error), error);
        Assert.Equal("vpn", outbound!["tag"]!.GetValue<string>());

        // Любое другое значение — включённый механизм.
        var enabled = WireguardWith("0.0.0.0/0").Replace("[Interface]", "[Interface]\nI1 = 1");
        Assert.False(VpnLink.TryBuild("wireguard", enabled, null, out _, out var enabledError));
        Assert.Contains("AmneziaWG", enabledError!);

        // Обычные ключи не задеты.
        var plain = WireguardWith("0.0.0.0/0").Replace("[Interface]", "[Interface]\nMTU = 1420\nDNS = 1.1.1.1");
        Assert.True(VpnLink.TryBuild("wireguard", plain, null, out _, out var plainError), plainError);
    }

    [Fact]
    public void Wg_dns_block_is_emitted()
    {
        var config = WireguardWith("0.0.0.0/0").Replace("[Interface]", "[Interface]\nDNS = 1.1.1.1, 9.9.9.9");
        Assert.True(VpnLink.TryBuild("wireguard", config, null, out var outbound, out var error), error);
        Assert.Equal("1.1.1.1", outbound!["wizard_dns"]![0]!.GetValue<string>());
        Assert.Equal("9.9.9.9", outbound["wizard_dns"]![1]!.GetValue<string>());

        var built = SingBoxRunner.BuildConfig(1080, outbound, "u", "p");
        Assert.Equal("udp", built["dns"]!["servers"]![0]!["type"]!.GetValue<string>());
        Assert.Equal("1.1.1.1", built["dns"]!["servers"]![0]!["server"]!.GetValue<string>());
        Assert.Equal("vpn", built["dns"]!["servers"]![0]!["detour"]!.GetValue<string>());
        Assert.Null(built["dns"]!["servers"]![0]!["address"]);
        Assert.Null(built["endpoints"]![0]!["wizard_dns"]);
    }

    [Fact]
    public void Wg_domain_endpoint_without_cover_is_rejected()
    {
        var domain = WireguardWith("10.0.0.0/8")
            .Replace("Endpoint = 203.0.113.5:51820", "Endpoint = vpn.example.com:51820");
        Assert.False(VpnLink.TryBuild("wireguard", domain, null, out _, out var error));
        Assert.Contains("домен", error!);

        var full = WireguardWith("0.0.0.0/0")
            .Replace("Endpoint = 203.0.113.5:51820", "Endpoint = vpn.example.com:51820");
        Assert.True(VpnLink.TryBuild("wireguard", full, null, out _, out var ok), ok);
    }

    // --- Ассоциация не должна утекать на сбое после handshake (E25). ---

    [Fact]
    public async Task Relay_disposes_association_on_connect_failure()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var tcp = new TcpClient();
            var accept = listener.AcceptTcpClientAsync();
            await tcp.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            using var accepted = await accept;

            // Неразрешимый хост в relay endpoint: UdpClient.Connect падает на DNS.
            var association = new Socks5Association(new Socks5UdpEndpoint("wizard-no-such-host.invalid", 1212, "127.0.0.1"), tcp);
            await Assert.ThrowsAnyAsync<Exception>(() =>
                UdpRelay.StartAsync(association, "127.0.0.1", 1212, null, CancellationToken.None));

            Assert.True(tcp.Client is null); // ассоциация закрыта до rethrow
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Relay_keeps_the_association_on_success()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var remoteUdp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        try
        {
            var tcp = new TcpClient();
            var accept = listener.AcceptTcpClientAsync();
            await tcp.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            using var accepted = await accept;

            var association = new Socks5Association(
                new Socks5UdpEndpoint("127.0.0.1", ((IPEndPoint)remoteUdp.Client.LocalEndPoint!).Port, "127.0.0.1"), tcp);
            await using var relay = await UdpRelay.StartAsync(association, "127.0.0.1", 1212, null, CancellationToken.None);

            Assert.NotNull(tcp.Client); // успех передаёт владение релею, а не закрывает клиент
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Relay_dispose_is_idempotent()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var remoteUdp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        try
        {
            var tcp = new TcpClient();
            var accept = listener.AcceptTcpClientAsync();
            await tcp.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            using var accepted = await accept;

            var association = new Socks5Association(
                new Socks5UdpEndpoint("127.0.0.1", ((IPEndPoint)remoteUdp.Client.LocalEndPoint!).Port, "127.0.0.1"), tcp);
            var relay = await UdpRelay.StartAsync(association, "127.0.0.1", 1212, null, CancellationToken.None);

            await relay.DisposeAsync();
            await relay.DisposeAsync(); // второй Dispose не бросает и не трогает закрытые сокеты

            Assert.True(tcp.Client is null);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Udp_relay_start_failure_is_fatal_for_an_egress_profile()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var server = Task.Run(async () =>
            {
                using var accepted = await listener.AcceptTcpClientAsync();
                var stream = accepted.GetStream();
                await stream.ReadExactlyAsync(new byte[3]);          // приветствие
                await stream.WriteAsync(new byte[] { 0x05, 0x00 });
                await stream.ReadExactlyAsync(new byte[10]);         // UDP ASSOCIATE
                await stream.WriteAsync(new byte[] { 0x05, 0x07, 0x00, 0x01, 0, 0, 0, 0, 0, 0 });
                await Task.Delay(100);
            });

            var proxy = new ProxySettings { Type = "socks5", Host = "127.0.0.1", Port = port, Enabled = true };
            var plan = new LaunchPlan { WindowId = Guid.NewGuid(), ConnectAddress = "udp://example.com:1212", Arguments = [], Environment = [] };
            var progress = new List<string>();

            // Прокси отказал в UDP ASSOCIATE (REP=0x07): окно не должно стартовать напрямую.
            var error = await Assert.ThrowsAsync<ApiException>(() =>
                RealSessionRunner.TryStartUdpRelayAsync(proxy, plan, progress.Add, CancellationToken.None));
            Assert.Equal(502, error.Status);
            Assert.Equal("egress_unreachable", error.Code);
            await server;
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Udp_relay_stays_optional_for_a_loopback_address()
    {
        var proxy = new ProxySettings { Type = "socks5", Host = "127.0.0.1", Port = 1, Enabled = true };
        var plan = new LaunchPlan { WindowId = Guid.NewGuid(), ConnectAddress = "udp://127.0.0.1:1212", Arguments = [], Environment = [] };
        Assert.Null(await RealSessionRunner.TryStartUdpRelayAsync(proxy, plan, _ => { }, CancellationToken.None));
    }

    [Fact]
    public async Task Relay_raises_stopped_once_when_the_control_channel_ends()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var remoteUdp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        try
        {
            var tcp = new TcpClient();
            var accept = listener.AcceptTcpClientAsync();
            await tcp.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            var accepted = await accept;

            var association = new Socks5Association(
                new Socks5UdpEndpoint("127.0.0.1", ((IPEndPoint)remoteUdp.Client.LocalEndPoint!).Port, "127.0.0.1"), tcp);
            await using var relay = await UdpRelay.StartAsync(association, "127.0.0.1", 1212, null, CancellationToken.None);

            var fired = 0;
            relay.Stopped += () => Interlocked.Increment(ref fired);

            accepted.Close(); // прокси закрыл control-канал

            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (Volatile.Read(ref fired) == 0 && DateTime.UtcNow < deadline)
                await Task.Delay(20);
            await Task.Delay(200); // дублей быть не должно

            Assert.Equal(1, fired);
        }
        finally
        {
            listener.Stop();
        }
    }

    // --- Таблица отправителей релея: переподключение с нового порта (E14). ---

    private static IPEndPoint Loop(int port) => new(IPAddress.Loopback, port);

    [Fact]
    public void Relay_client_endpoints_follows_the_newest_sender()
    {
        var table = new ClientEndpoints();
        var t0 = DateTimeOffset.UtcNow;
        Assert.True(table.TryAccept(Loop(5000), t0, out var firstSwitch));
        Assert.Null(firstSwitch);
        Assert.Equal(Loop(5000), table.Current);

        Assert.True(table.TryAccept(Loop(5001), t0.AddSeconds(2), out var switchTo));
        Assert.Equal(Loop(5000), switchTo);
        Assert.Equal(Loop(5001), table.Current);
        Assert.True(table.Contains(Loop(5000)));

        // Известный адрес не вытесняет никого, но становится текущим.
        Assert.True(table.TryAccept(Loop(5000), t0.AddSeconds(4), out var back));
        Assert.Equal(Loop(5001), back);
        Assert.Equal(Loop(5000), table.Current);
        Assert.Equal(2, table.Count);
    }

    [Fact]
    public void Relay_client_endpoints_keeps_the_current_while_it_speaks()
    {
        var table = new ClientEndpoints();
        var t0 = DateTimeOffset.UtcNow;
        Assert.True(table.TryAccept(Loop(5000), t0, out _));

        // Случайный соседний порт в пределах секунды не отбирает ответы у игры.
        Assert.True(table.TryAccept(Loop(5001), t0.AddMilliseconds(300), out var stolen));
        Assert.Null(stolen);
        Assert.Equal(Loop(5000), table.Current);

        Assert.True(table.TryAccept(Loop(5000), t0.AddMilliseconds(600), out _));

        // Игра замолчала больше секунды — это уже переподключение.
        Assert.True(table.TryAccept(Loop(5001), t0.AddSeconds(2), out var switchTo));
        Assert.Equal(Loop(5000), switchTo);
        Assert.Equal(Loop(5001), table.Current);
    }

    [Fact]
    public void Relay_client_endpoints_game_reclaims_after_a_stray_took_the_window()
    {
        var table = new ClientEndpoints();
        var t0 = DateTimeOffset.UtcNow;
        var game = Loop(5000);
        var stray = Loop(6000);

        for (var i = 0; i < 11; i++) // игра говорит 10 Гц
            Assert.True(table.TryAccept(game, t0.AddMilliseconds(i * 100), out _));

        // Игра замолчала дольше секунды: посторонний поток забирает текущий адрес.
        Assert.True(table.TryAccept(stray, t0.AddMilliseconds(2500), out var stole));
        Assert.Equal(game, stole);
        Assert.Equal(stray, table.Current);

        // Игра вернулась: одного пакета мало, два подряд возвращают ответы.
        Assert.True(table.TryAccept(game, t0.AddMilliseconds(3000), out _));
        Assert.Equal(stray, table.Current);
        Assert.True(table.TryAccept(game, t0.AddMilliseconds(3050), out var back));
        Assert.Equal(stray, back);
        Assert.Equal(game, table.Current);

        // Посторонний продолжает шуметь на 2 Гц, но окно остаётся у игры.
        for (var i = 0; i < 10; i++)
        {
            Assert.True(table.TryAccept(game, t0.AddMilliseconds(3100 + i * 100), out _));
            if (i % 5 == 0)
                Assert.True(table.TryAccept(stray, t0.AddMilliseconds(3150 + i * 100), out _));
        }

        Assert.Equal(game, table.Current);
    }

    [Fact]
    public void Relay_client_endpoints_evicts_the_coldest_not_the_speaking_current()
    {
        var table = new ClientEndpoints();
        var t0 = DateTimeOffset.UtcNow;
        var game = Loop(5000);
        Assert.True(table.TryAccept(game, t0, out _));
        for (var port = 5001; port <= 5003; port++)
            Assert.True(table.TryAccept(Loop(port), t0.AddMilliseconds(port - 5000), out _));

        // Игра только что говорила: она самая свежая, хоть и пришла первой.
        Assert.True(table.TryAccept(game, t0.AddMilliseconds(350), out _));
        Assert.True(table.TryAccept(Loop(5004), t0.AddMilliseconds(400), out _));

        Assert.True(table.Contains(game));
        Assert.Equal(game, table.Current);
        Assert.False(table.Contains(Loop(5001))); // вытеснен самый холодный
        Assert.Equal(4, table.Count);

        // Текущий не вытесняется, поэтому шестой адрес не отбирает окно сразу.
        Assert.True(table.TryAccept(Loop(5005), t0.AddMilliseconds(450), out var switched));
        Assert.Null(switched);
        Assert.Equal(game, table.Current);
    }

    [Fact]
    public void Relay_client_endpoints_is_bounded_at_four()
    {
        var table = new ClientEndpoints();
        var t0 = DateTimeOffset.UtcNow;
        for (var port = 5000; port < 5005; port++)
            Assert.True(table.TryAccept(Loop(port), t0.AddSeconds(port - 4999), out _));

        Assert.Equal(4, table.Count);
        Assert.False(table.Contains(Loop(5000))); // самый старый вытеснен
        Assert.Equal(Loop(5004), table.Current);
    }

    [Fact]
    public void Relay_client_endpoints_rejects_foreign_and_null()
    {
        var table = new ClientEndpoints();
        Assert.False(table.TryAccept(null, DateTimeOffset.UtcNow, out _));
        Assert.False(table.TryAccept(new IPEndPoint(IPAddress.Parse("192.0.2.7"), 5000), DateTimeOffset.UtcNow, out _));
        Assert.Null(table.Current);
        Assert.Equal(0, table.Count);
    }

    // --- Нормализация адреса: порт по умолчанию вместо молчаливого прямого запуска (E15). ---

    [Fact]
    public void Egress_address_normalizes_a_missing_port()
    {
        Assert.True(EgressAddress.TryNormalize("ss14://example.com", out var server));
        Assert.Equal(1212, server.Port);
        Assert.Equal("example.com", server.Host);

        Assert.True(EgressAddress.TryNormalize("udp://example.com:1234", out var explicitPort));
        Assert.Equal(1234, explicitPort.Port);

        Assert.True(EgressAddress.TryNormalize("example.com", out var bare));
        Assert.Equal("udp", bare.Scheme);
        Assert.Equal(1212, bare.Port);

        Assert.False(EgressAddress.TryNormalize("", out _));
        Assert.False(EgressAddress.TryNormalize("ss14://", out _));
        Assert.False(EgressAddress.TryNormalize("ftp://example.com", out _));
        Assert.False(EgressAddress.TryNormalize("tcp://example.com", out _));
        Assert.False(EgressAddress.TryNormalize("https://example.com", out _));
    }

    [Fact]
    public void Egress_address_survives_scheme_case_port_zero_and_ipv6()
    {
        Assert.True(EgressAddress.TryNormalize("UDP://Example.COM", out var upper));
        Assert.Equal("udp", upper.Scheme);
        Assert.Equal(1212, upper.Port);

        Assert.True(EgressAddress.TryNormalize("udp://example.com:0", out var zero));
        Assert.Equal(1212, zero.Port);

        Assert.True(EgressAddress.TryNormalize("udp://[::1]:1213", out var v6));
        Assert.Equal(1213, v6.Port);
        Assert.Equal("[::1]", v6.Host);

        Assert.True(EgressAddress.TryNormalize("udp://[::1]", out var v6Bare));
        Assert.Equal(1212, v6Bare.Port);

        Assert.True(EgressAddress.TryNormalize("ss14s://example.com:1212/path", out var path));
        Assert.Equal(1212, path.Port);
        Assert.Equal("example.com", path.Host);
    }

    // --- Лиза порта: держим порт до старта, потерянную гонку повторяем (E3). ---

    [Fact]
    public void Port_lease_holds_the_port_until_release()
    {
        var lease = SingBoxPortLease.Take();
        try
        {
            Assert.InRange(lease.Port, 1, 65535);
            var rival = new TcpListener(IPAddress.Loopback, lease.Port);
            Assert.Throws<SocketException>(() => rival.Start());
        }
        finally
        {
            lease.Release();
        }

        using var after = new TcpListener(IPAddress.Loopback, lease.Port);
        after.Start(); // после Release порт снова свободен
    }

    [Fact]
    public void Port_lease_takes_distinct_ports()
    {
        using var first = SingBoxPortLease.Take();
        using var second = SingBoxPortLease.Take();
        Assert.NotEqual(first.Port, second.Port);
    }

    [Fact]
    public void Port_lease_release_is_idempotent()
    {
        var lease = SingBoxPortLease.Take();
        lease.Release();
        lease.Release();
        lease.Dispose();

        using var after = new TcpListener(IPAddress.Loopback, lease.Port);
        after.Start();
    }

    [Fact]
    public void Sing_box_log_lines_lose_ansi_escapes()
    {
        Assert.Equal("ERROR failed", SingBoxRunner.StripAnsi("\u001b[31mERROR\u001b[0m failed"));
        Assert.Equal("progress 42%", SingBoxRunner.StripAnsi("\u001b[2Kprogress 42%"));
        Assert.Equal("cursor", SingBoxRunner.StripAnsi("\u001b[?25lcursor"));
        Assert.Equal("plain text", SingBoxRunner.StripAnsi("plain text"));
        Assert.Equal("title", SingBoxRunner.StripAnsi("\u001b]0;title\u0007"));

        // Частичная запись: финальный байт CSI не дошёл — ESC-хвост всё равно убираем.
        Assert.Equal("line ends ", SingBoxRunner.StripAnsi("line ends \u001b[3"));
        Assert.Equal("line ends ", SingBoxRunner.StripAnsi("line ends \u001b"));
        // ESC внутри OSC-payload не должен ломать разбор последовательности.
        Assert.Equal("a b z", SingBoxRunner.StripAnsi("\u001b]0;a \u001bb\u0007 z"));
        // Легитимные скобки без ESC не трогаем.
        Assert.Equal("[31m not a colour", SingBoxRunner.StripAnsi("[31m not a colour"));
        Assert.Equal(@"C:\Games\[beta]\x.exe", SingBoxRunner.StripAnsi(@"C:\Games\[beta]\x.exe"));
    }

    [Fact]
    public void Strip_ansi_scales_on_unterminated_osc_runs()
    {
        // Много начал ESC] без терминатора: без |$ в шаблоне это квадратичный обход.
        var many = string.Concat(Enumerable.Repeat("\u001b]0;x", 5000));
        var started = Stopwatch.StartNew();
        var stripped = SingBoxRunner.StripAnsi(many);
        started.Stop();

        Assert.DoesNotContain('\u001b', stripped);
        Assert.True(started.ElapsedMilliseconds < 1000, $"StripAnsi занял {started.ElapsedMilliseconds} мс");

        // Оборванный в конце строки OSC теперь отдаёт свой заголовок.
        Assert.Equal("unterminated", SingBoxRunner.StripAnsi("\u001b]0;unterminated"));
    }

    [Fact]
    public void Retry_classifier_dead_child_is_retryable() =>
        Assert.True(SingBoxRunner.IsRetryableStartFailure(new ApiException(502, "singbox_died", "умер")));

    [Fact]
    public void Retry_classifier_socket_conflict_is_retryable() =>
        Assert.True(SingBoxRunner.IsRetryableStartFailure(new SocketException(10048)));

    [Fact]
    public void Retry_classifier_missing_executable_is_not() =>
        Assert.False(SingBoxRunner.IsRetryableStartFailure(new ApiException(409, "singbox_missing", "нет бинаря")));

    [Fact]
    public void Retry_classifier_timeout_is_not() =>
        Assert.False(SingBoxRunner.IsRetryableStartFailure(new ApiException(502, "singbox_failed", "не открылся")));

    [Fact]
    public void Retry_classifier_cancellation_is_not() =>
        Assert.False(SingBoxRunner.IsRetryableStartFailure(new OperationCanceledException()));

    [Fact]
    public async Task StartAsync_retries_a_dead_child_three_times_and_rethrows()
    {
        var dir = Dir();
        var log = new List<string>();
        SingBoxRunner.ExecutableOverride = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System), "hostname.exe");
        try
        {
            // hostname.exe стартует и сразу выходит: порт не открывается, попытка не засчитана.
            var dead = await Assert.ThrowsAsync<ApiException>(() => SingBoxRunner.StartAsync(
                Guid.NewGuid(), new JsonObject { ["type"] = "direct" }, dir, log.Add, CancellationToken.None));

            Assert.Equal("singbox_died", dead.Code);
            Assert.Equal(3, log.Count(line => line.Contains("попытка")));

            // Каждая попытка обязана взять свежий порт, а не переиспользовать прежний.
            var ports = log.Select(line => System.Text.RegularExpressions.Regex.Match(line, @"порт (\d+)"))
                .Where(m => m.Success)
                .Select(m => int.Parse(m.Groups[1].Value))
                .ToList();
            Assert.Equal(3, ports.Count);
            Assert.Equal(3, ports.Distinct().Count());
        }
        finally
        {
            SingBoxRunner.ExecutableOverride = null;
            SingBoxRunner.ResetExecutableCache();
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task StartAsync_does_not_retry_a_missing_executable()
    {
        var dir = Dir();
        var log = new List<string>();
        SingBoxRunner.ExecutableOverrideMissing = true;
        try
        {
            var missing = await Assert.ThrowsAsync<ApiException>(() => SingBoxRunner.StartAsync(
                Guid.NewGuid(), new JsonObject { ["type"] = "direct" }, dir, log.Add, CancellationToken.None));

            Assert.Equal(409, missing.Status);
            Assert.Equal("singbox_missing", missing.Code);
            Assert.Empty(log);
        }
        finally
        {
            SingBoxRunner.ExecutableOverrideMissing = false;
            SingBoxRunner.ResetExecutableCache();
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    // --- Кеш бинаря, уборка каталога туннеля, сигнал неожиданного выхода (E20, E22, E13). ---

    [Fact]
    public void Executable_cache_returns_the_resolved_path_after_the_file_disappears()
    {
        var dir = Dir();
        Directory.CreateDirectory(dir);
        var fake = Path.Combine(dir, "sing-box.exe");
        File.WriteAllText(fake, "x");
        var oldPath = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", dir);
            SingBoxRunner.ResetExecutableCache();
            Assert.Equal(fake, SingBoxRunner.Executable);

            // Файл удалён: без кеша резолв ушёл бы дальше по PATH/WinGet и вернул другой путь.
            File.Delete(fake);
            Assert.Equal(fake, SingBoxRunner.Executable);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", oldPath);
            SingBoxRunner.ResetExecutableCache();
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task Tunnel_dir_is_removed_on_dispose()
    {
        var real = SingBoxRunner.Executable;
        Assert.NotNull(real);
        var dir = Dir();
        SingBoxRunner.ExecutableOverride = real;
        try
        {
            var profileId = Guid.NewGuid();
            var runner = await SingBoxRunner.StartAsync(profileId, new JsonObject { ["type"] = "direct" },
                dir, _ => { }, CancellationToken.None);
            var tunnelDir = Path.Combine(dir, "tunnels", profileId.ToString("N"));
            Assert.NotEmpty(Directory.GetFiles(tunnelDir, "*.json"));

            await runner.DisposeAsync();

            Assert.False(Directory.Exists(tunnelDir));
        }
        finally
        {
            SingBoxRunner.ExecutableOverride = null;
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task Unexpected_exit_fires_once_for_a_self_terminating_child()
    {
        var real = SingBoxRunner.Executable;
        Assert.NotNull(real);
        var dir = Dir();
        SingBoxRunner.ExecutableOverride = real;
        try
        {
            var runner = await SingBoxRunner.StartAsync(Guid.NewGuid(), new JsonObject { ["type"] = "direct" },
                dir, _ => { }, CancellationToken.None);
            var codes = new List<int>();
            var fired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            runner.UnexpectedExit += code =>
            {
                lock (codes) codes.Add(code);
                fired.TrySetResult();
            };

            using (var child = Process.GetProcessById(runner.ProcessId))
                child.Kill(entireProcessTree: true);
            await fired.Task.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Single(codes);
            Assert.True(runner.HasExited);

            await Task.Delay(300);
            Assert.Single(codes); // без дублей

            await runner.DisposeAsync(); // наш Dispose после чужого убийства событие не добавляет
            await Task.Delay(300);
            Assert.Single(codes);
        }
        finally
        {
            SingBoxRunner.ExecutableOverride = null;
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task Unexpected_exit_survives_a_throwing_subscriber()
    {
        var real = SingBoxRunner.Executable;
        Assert.NotNull(real);
        var dir = Dir();
        SingBoxRunner.ExecutableOverride = real;
        try
        {
            var runner = await SingBoxRunner.StartAsync(Guid.NewGuid(), new JsonObject { ["type"] = "direct" },
                dir, _ => { }, CancellationToken.None);
            var second = 0;
            var fired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            runner.UnexpectedExit += _ => throw new InvalidOperationException("подписчик упал");
            runner.UnexpectedExit += _ =>
            {
                Interlocked.Increment(ref second);
                fired.TrySetResult();
            };

            using (var child = Process.GetProcessById(runner.ProcessId))
                child.Kill(entireProcessTree: true);
            await fired.Task.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(1, Volatile.Read(ref second)); // ошибка первого подписчика не глушит второго
            await runner.DisposeAsync();
        }
        finally
        {
            SingBoxRunner.ExecutableOverride = null;
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task Dispose_kills_the_child_before_returning()
    {
        var real = SingBoxRunner.Executable;
        Assert.NotNull(real);
        var dir = Dir();
        SingBoxRunner.ExecutableOverride = real;
        try
        {
            var runner = await SingBoxRunner.StartAsync(Guid.NewGuid(), new JsonObject { ["type"] = "direct" },
                dir, _ => { }, CancellationToken.None);
            // Свой handle, а не GetProcessById после Dispose: не зависит от переиспользования PID.
            using var child = Process.GetProcessById(runner.ProcessId);

            await runner.DisposeAsync();

            // Без ожидания внутри Dispose процесс на этот момент ещё жил бы: окно-сирота.
            Assert.True(child.HasExited);
        }
        finally
        {
            SingBoxRunner.ExecutableOverride = null;
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task Dispose_reports_the_child_as_exited()
    {
        var real = SingBoxRunner.Executable;
        Assert.NotNull(real);
        var dir = Dir();
        SingBoxRunner.ExecutableOverride = real;
        try
        {
            var runner = await SingBoxRunner.StartAsync(Guid.NewGuid(), new JsonObject { ["type"] = "direct" },
                dir, _ => { }, CancellationToken.None);
            var pid = runner.ProcessId;

            await runner.DisposeAsync();

            Assert.True(runner.HasExited); // после нашего kill процесс обязан считаться мёртвым
            Assert.Equal(pid, runner.ProcessId); // ProcessId больше не бросает после Dispose
        }
        finally
        {
            SingBoxRunner.ExecutableOverride = null;
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task Unexpected_exit_survives_an_immediate_dispose()
    {
        var real = SingBoxRunner.Executable;
        Assert.NotNull(real);
        var dir = Dir();
        SingBoxRunner.ExecutableOverride = real;
        try
        {
            for (var i = 0; i < 5; i++)
            {
                var runner = await SingBoxRunner.StartAsync(Guid.NewGuid(), new JsonObject { ["type"] = "direct" },
                    dir, _ => { }, CancellationToken.None);
                var codes = new List<int>();
                runner.UnexpectedExit += code => { lock (codes) codes.Add(code); };

                // Забиваем пул до смерти ребёнка: колбэк Exited не успеет выполниться до Dispose.
                using var gate = new ManualResetEventSlim(false);
                var blockers = new List<Task>();
                for (var t = 0; t < Math.Max(Environment.ProcessorCount * 2, ThreadPool.ThreadCount + 2); t++)
                    blockers.Add(Task.Run(() => gate.Wait()));
                Thread.Sleep(50);

                using (var child = Process.GetProcessById(runner.ProcessId))
                {
                    child.Kill(entireProcessTree: true);
                    child.WaitForExit();
                }

                await runner.DisposeAsync();
                gate.Set();
                await Task.WhenAll(blockers);
                await Task.Delay(300);

                Assert.Single(codes); // упавший до Dispose туннель виден, и ровно один раз
                Assert.True(runner.HasExited);
            }
        }
        finally
        {
            SingBoxRunner.ExecutableOverride = null;
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }


    [Fact]
    public async Task Unexpected_exit_is_silent_for_a_dispose_kill()
    {
        var real = SingBoxRunner.Executable;
        Assert.NotNull(real);
        var dir = Dir();
        SingBoxRunner.ExecutableOverride = real;
        try
        {
            var runner = await SingBoxRunner.StartAsync(Guid.NewGuid(), new JsonObject { ["type"] = "direct" },
                dir, _ => { }, CancellationToken.None);
            var count = 0;
            runner.UnexpectedExit += _ => Interlocked.Increment(ref count);

            await runner.DisposeAsync();
            await Task.Delay(500); // даём ошибочному событию шанс прийти

            Assert.Equal(0, Volatile.Read(ref count));
        }
        finally
        {
            SingBoxRunner.ExecutableOverride = null;
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task Concurrent_starts_of_the_same_profile_both_reach_ready()
    {
        var real = SingBoxRunner.Executable;
        Assert.NotNull(real);
        var dir = Dir();
        SingBoxRunner.ExecutableOverride = real;
        try
        {
            for (var i = 0; i < 5; i++)
            {
                var profileId = Guid.NewGuid();
                var tasks = new[]
                {
                    SingBoxRunner.StartAsync(profileId, new JsonObject { ["type"] = "direct" },
                        dir, _ => { }, CancellationToken.None),
                    SingBoxRunner.StartAsync(profileId, new JsonObject { ["type"] = "direct" },
                        dir, _ => { }, CancellationToken.None)
                };
                try
                {
                    // WhenAll ждёт обе задачи даже при падении одной — без сирот.
                    var started = await Task.WhenAll(tasks);

                    // Общий каталог профиля: каждый конфиг обязан достаться своему ребёнку.
                    Assert.NotEqual(started[0].Port, started[1].Port);
                }
                finally
                {
                    foreach (var task in tasks)
                        if (task.Status == TaskStatus.RanToCompletion)
                            await (await task).DisposeAsync();
                }
            }
        }
        finally
        {
            SingBoxRunner.ExecutableOverride = null;
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }
}
