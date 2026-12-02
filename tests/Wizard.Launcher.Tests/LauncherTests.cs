// layer: test | responsibility: API, store, auth, HWID patch and launch plan behaviour
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wizard.Launcher;

namespace Wizard.Launcher.Tests;

[Collection("singbox-executable")]
public sealed class LauncherTests : IDisposable
{
    private readonly string _dir;
    private readonly FakeAuth _auth = new();
    private readonly FakeHubs _hubs = new();
    private readonly FakeInfo _info = new();
    private readonly FakeRunner _runner = new();
    private readonly FakeWindows _windows = new();
    private readonly LauncherHost _host;
    private readonly HttpClient _http;

    public LauncherTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "wizard-tests-" + Guid.NewGuid().ToString("N"));
        _host = LauncherHost.Start(new LauncherOptions
        {
            DataDirectory = _dir,
            Port = 0,
            Auth = _auth,
            Hubs = _hubs,
            ServerInfo = _info,
            Runner = _runner,
            Windows = _windows
        });
        _http = new HttpClient { BaseAddress = new Uri(_host.BaseUrl) };
        _http.DefaultRequestHeaders.Add(ApiAuth.Header, _host.ApiToken);
    }

    [Fact]
    public async Task Profiles_guest_and_switch_and_hide_secrets()
    {
        var guest = await Post("/v1/profiles", new { type = "guest", username = "Ada" });
        Assert.Equal("guest", guest.GetProperty("type").GetString());
        Assert.Equal("Ada", guest.GetProperty("username").GetString());
        Assert.False(guest.GetProperty("tokenValid").GetBoolean());
        Assert.False(guest.TryGetProperty("token", out _));
        Assert.False(guest.TryGetProperty("hwid", out _));

        var random = await Post("/v1/profiles", new { type = "guest" });
        Assert.False(string.IsNullOrWhiteSpace(random.GetProperty("username").GetString()));

        var list = await Get("/v1/profiles");
        Assert.Equal(2, list.GetArrayLength());
        var renamed = await Send(HttpMethod.Patch, "/v1/profiles/" + guest.GetProperty("id").GetGuid(), new { username = "Ada_2" });
        Assert.Equal("Ada_2", renamed.GetProperty("username").GetString());

        var wizard = await Post("/v1/profiles", new { type = "wizard", username = "Pilot" });
        var wizardId = wizard.GetProperty("id").GetGuid();
        Assert.False(wizard.GetProperty("tokenValid").GetBoolean());
        var pasted = await Send(HttpMethod.Patch, "/v1/profiles/" + wizardId, new { token = "pasted-token-value" });
        Assert.True(pasted.GetProperty("tokenValid").GetBoolean());
        Assert.False(pasted.TryGetProperty("token", out _));
        Assert.DoesNotContain("pasted-token-value", File.ReadAllText(Path.Combine(_dir, "profiles.enc")));
        var cleared = await Send(HttpMethod.Patch, "/v1/profiles/" + wizardId, new { token = "" });
        Assert.False(cleared.GetProperty("tokenValid").GetBoolean());
        var denied = await SendRaw(HttpMethod.Patch, "/v1/profiles/" + guest.GetProperty("id").GetGuid(), new { token = "nope" });
        Assert.Equal(HttpStatusCode.Conflict, denied.Status);
        Assert.Equal("wrong_type", denied.Body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Wizard_login_stores_real_token_shape_and_not_the_password()
    {
        var created = await Post("/v1/profiles", new { type = "wizard", username = "temp" });
        var id = created.GetProperty("id").GetGuid();
        var login = await Post("/v1/profiles/" + id + "/login", new
        {
            username = "Pilot",
            password = "hunter2-password",
            authUrl = "https://auth.spacestation14.com/"
        });
        Assert.Equal("11111111-1111-1111-1111-111111111111", login.GetProperty("userId").GetGuid().ToString());
        Assert.True(login.TryGetProperty("expireTime", out _));
        Assert.False(login.TryGetProperty("token", out _));

        var listed = await Get("/v1/profiles");
        var text = listed.GetRawText();
        Assert.DoesNotContain("secret-token-value", text);
        Assert.DoesNotContain("hunter2-password", text);
        var detail = await Get("/v1/profiles/" + id);
        Assert.True(detail.GetProperty("tokenValid").GetBoolean());
        Assert.Equal("Pilot", detail.GetProperty("username").GetString());
        Assert.DoesNotContain("secret-token-value", detail.GetRawText());

        var raw = File.ReadAllText(Path.Combine(_dir, "profiles.enc"));
        Assert.DoesNotContain("secret-token-value", raw);
        Assert.DoesNotContain("hunter2-password", raw);

        var logout = await _http.PostAsync("/v1/profiles/" + id + "/logout", null);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        detail = await Get("/v1/profiles/" + id);
        Assert.False(detail.GetProperty("tokenValid").GetBoolean());
    }

    [Fact]
    public async Task Alt_hub_login_uses_its_auth_url()
    {
        var created = await Post("/v1/profiles", new { type = "alt_hub" });
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal(KnownUrls.WizardsAuth, created.GetProperty("authUrl").GetString());

        await Post("/v1/profiles/" + id + "/login", new { username = "A", password = "B" });
        Assert.Equal(KnownUrls.WizardsAuth, _auth.LastAuthUrl);

        await Post("/v1/profiles/" + id + "/login", new
        {
            username = "Alt",
            password = "secret",
            authUrl = "https://auth.example.com/"
        });
        Assert.Equal("https://auth.example.com/", _auth.LastAuthUrl);
        var detail = await Get("/v1/profiles/" + id);
        Assert.Equal("https://auth.example.com/", detail.GetProperty("authUrl").GetString());
    }

    [Fact]
    public async Task Multiverse_key_is_a_real_p256_key_and_private_key_stays_off_the_list()
    {
        var created = await Post("/v1/profiles", new { type = "multiverse" });
        var id = created.GetProperty("id").GetGuid();
        var made = await Post("/v1/profiles/" + id + "/mv-key", new { username = "Key_User" });
        Assert.Equal("Key_User", made.GetProperty("username").GetString());
        var publicPem = made.GetProperty("publicKey").GetString();
        Assert.Contains("BEGIN PUBLIC KEY", publicPem);
        Assert.False(made.TryGetProperty("privateKey", out _));

        var list = await Get("/v1/profiles");
        Assert.DoesNotContain("BEGIN EC PRIVATE KEY", list.GetRawText());
        var backup = await Get("/v1/profiles/" + id + "/mv-key");
        Assert.True(backup.GetProperty("hasKey").GetBoolean());
        Assert.Equal(publicPem, backup.GetProperty("publicKey").GetString());
        Assert.False(backup.TryGetProperty("privateKey", out _));
        Assert.DoesNotContain("BEGIN EC PRIVATE KEY", backup.GetRawText());

        var again = await SendRaw(HttpMethod.Post, "/v1/profiles/" + id + "/mv-key", new { username = "Other" });
        Assert.Equal(HttpStatusCode.Conflict, again.Status);
        Assert.Equal("key_exists", again.Body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Rejects_hwid_proxy_and_guest_token_routes()
    {
        var denied = await SendRaw(HttpMethod.Post, "/v1/profiles", new { type = "guest", username = "A", hwid = "nope" });
        Assert.Equal(HttpStatusCode.BadRequest, denied.Status);
        Assert.Equal("rejected_field", denied.Body.GetProperty("error").GetString());

        var guest = await Post("/v1/profiles", new { type = "guest", username = "Bee" });
        var id = guest.GetProperty("id").GetGuid();
        foreach (var path in new[]
                 {
                     "/v1/profiles/" + id + "/hwid/generate",
                     "/v1/profiles/" + id + "/guest-token/generate",
                     "/v1/proxy/test",
                     "/v1/proxy",
                     "/v1/geoip"
                 })
        {
            var response = await SendRaw(HttpMethod.Post, path, new { });
            Assert.Equal(HttpStatusCode.NotFound, response.Status);
        }
    }

    [Fact]
    public async Task Hubs_merge_and_require_a_trailing_slash()
    {
        var bad = await SendRaw(HttpMethod.Post, "/v1/hubs", new { url = "https://example.com/hub" });
        Assert.Equal("invalid_hub", bad.Body.GetProperty("error").GetString());

        var added = await Post("/v1/hubs", new { url = "https://example.com/hub/" });
        Assert.Equal("https://example.com/hub/", added.GetProperty("url").GetString());

        var servers = await Get("/v1/servers");
        var shared = servers.EnumerateArray().Single(s => s.GetProperty("address").GetString()!.StartsWith("ss14://shared"));
        Assert.Equal(KnownUrls.DefaultHubs.Length + 1, shared.GetProperty("hubs").GetArrayLength());
        Assert.Equal("Shared", shared.GetProperty("name").GetString());
    }

    [Fact]
    public async Task Graph_endpoint_returns_nodes_links_and_no_secrets()
    {
        var hub = await Post("/v1/hubs", new { url = "https://example.com/hub/" });
        var hubId = hub.GetProperty("id").GetGuid();
        await Get("/v1/servers"); // заполняем кэш браузера серверов
        var guest = await Post("/v1/profiles", new { type = "guest", username = "Graphy" });
        var guestId = guest.GetProperty("id").GetGuid();
        var session = await Post("/v1/sessions", new { profileId = guestId, address = "ss14://alpha.example" });
        try
        {
            var raw = await SendRaw(HttpMethod.Get, "/v1/graph", null);
            Assert.Equal(HttpStatusCode.OK, raw.Status);
            var graph = raw.Body;
            Assert.Equal(JsonValueKind.Array, graph.GetProperty("nodes").ValueKind);
            Assert.Equal(JsonValueKind.Array, graph.GetProperty("links").ValueKind);
            Assert.True(graph.GetProperty("nodes").GetArrayLength() <= 300);

            var text = graph.GetRawText();
            Assert.DoesNotContain("token", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("password", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("mvPrivateKey", text, StringComparison.OrdinalIgnoreCase);

            var nodes = graph.GetProperty("nodes");
            var hubNode = nodes.EnumerateArray().Single(n => n.GetProperty("id").GetString() == "hub:" + hubId);
            Assert.True(hubNode.GetProperty("active").GetBoolean());
            var serverNode = nodes.EnumerateArray().Single(n =>
                n.GetProperty("id").GetString() == "server:ss14://alpha.example");
            Assert.Equal(2, serverNode.GetProperty("players").GetInt32());
            var profileNode = nodes.EnumerateArray().Single(n =>
                n.GetProperty("id").GetString() == "profile:" + guestId);
            Assert.Equal("guest", profileNode.GetProperty("kind").GetString());
            var sessionNode = nodes.EnumerateArray().Single(n =>
                n.GetProperty("id").GetString() == "session:" + session.GetProperty("windowId").GetGuid());
            Assert.Contains("Graphy @ Alpha", sessionNode.GetProperty("label").GetString());

            var links = graph.GetProperty("links");
            Assert.Contains(links.EnumerateArray(), l =>
                l.GetProperty("kind").GetString() == "hub"
                && l.GetProperty("source").GetString() == "hub:" + hubId
                && l.GetProperty("target").GetString() == "server:ss14://alpha.example");
            Assert.Contains(links.EnumerateArray(), l =>
                l.GetProperty("kind").GetString() == "played"
                && l.GetProperty("target").GetString() == "profile:" + guestId);
            Assert.Contains(links.EnumerateArray(), l =>
                l.GetProperty("kind").GetString() == "running"
                && l.GetProperty("source").GetString() == "profile:" + guestId
                && l.GetProperty("target").GetString() == "session:" + session.GetProperty("windowId").GetGuid());
        }
        finally
        {
            await _http.DeleteAsync("/v1/sessions/" + session.GetProperty("windowId").GetGuid());
        }
    }

    [Fact]
    public async Task Two_profiles_keep_distinct_hwid_proxy_window_and_process()
    {
        var first = await Post("/v1/profiles", new { type = "guest", username = "IsoA" });
        var second = await Post("/v1/profiles", new { type = "guest", username = "IsoB" });
        var firstId = first.GetProperty("id").GetGuid();
        var secondId = second.GetProperty("id").GetGuid();

        // Live SOCKS5 would preflight against a dead host — assert proxy env via LaunchPlan.Build.
        var detailA = await Get("/v1/profiles/" + firstId);
        var detailB = await Get("/v1/profiles/" + secondId);
        var hwidA = _host.Store.Find(firstId)!.Hwid!;
        var hwidB = _host.Store.Find(secondId)!.Hwid!;
        Assert.NotEqual(hwidA, hwidB);

        var proxyPlanA = LaunchPlan.Build(
            new Profile
            {
                Id = firstId, Type = ProfileTypes.Guest, Username = "IsoA", Hwid = hwidA,
                Proxy = new ProxySettings
                {
                    Type = "socks5", Host = "10.0.0.1", Port = 1080, Username = "a-user", Password = "a-pass",
                    Enabled = true
                }
            },
            new GameServerInfo { AuthMode = "Disabled" }, "ss14://alpha.example", DateTimeOffset.UtcNow,
            TempCheatCatalog());
        var proxyPlanB = LaunchPlan.Build(
            new Profile
            {
                Id = secondId, Type = ProfileTypes.Guest, Username = "IsoB", Hwid = hwidB,
                Proxy = new ProxySettings
                {
                    Type = "socks5", Host = "10.0.0.2", Port = 1081, Username = "b-user", Password = "b-pass",
                    Enabled = true
                }
            },
            new GameServerInfo { AuthMode = "Disabled" }, "ss14://alpha.example", DateTimeOffset.UtcNow,
            TempCheatCatalog());
        Assert.Contains("10.0.0.1:1080", proxyPlanA.Environment["ALL_PROXY"]);
        Assert.Contains("10.0.0.2:1081", proxyPlanB.Environment["ALL_PROXY"]);
        Assert.DoesNotContain("10.0.0.2", proxyPlanA.Environment["ALL_PROXY"]);
        Assert.DoesNotContain("10.0.0.1", proxyPlanB.Environment["ALL_PROXY"]);
        Assert.NotEqual(proxyPlanA.Environment["WIZARD_HWID"], proxyPlanB.Environment["WIZARD_HWID"]);

        var a = await Post("/v1/sessions", new { profileId = firstId, address = "ss14://alpha.example" });
        var b = await Post("/v1/sessions", new { profileId = secondId, address = "ss14://alpha.example" });

        Assert.NotEqual(a.GetProperty("windowId").GetGuid(), b.GetProperty("windowId").GetGuid());
        Assert.NotEqual(a.GetProperty("processId").GetInt32(), b.GetProperty("processId").GetInt32());
        Assert.Equal(2, _runner.Plans.Count);

        var planA = _runner.Plans.Single(p => p.Environment["WIZARD_PROFILE_ID"] == firstId.ToString("N"));
        var planB = _runner.Plans.Single(p => p.Environment["WIZARD_PROFILE_ID"] == secondId.ToString("N"));
        Assert.Equal(hwidA, planA.Environment["WIZARD_HWID"]);
        Assert.Equal(hwidB, planB.Environment["WIZARD_HWID"]);
        Assert.NotEqual(planA.Environment["WIZARD_WINDOW_ID"], planB.Environment["WIZARD_WINDOW_ID"]);
        Assert.Equal("IsoA", planA.Environment["WIZARD_PROFILE_NAME"]);
        Assert.Equal("IsoB", planB.Environment["WIZARD_PROFILE_NAME"]);
        _ = detailA;
        _ = detailB;
    }

    [Fact]
    public async Task Two_profiles_can_join_one_server_and_a_guest_cannot_join_required()
    {
        var first = await Post("/v1/profiles", new { type = "guest", username = "One" });
        var second = await Post("/v1/profiles", new { type = "guest", username = "Two" });
        var a = await Post("/v1/sessions", new { profileId = first.GetProperty("id").GetGuid(), address = "ss14://alpha.example" });
        var b = await Post("/v1/sessions", new { profileId = second.GetProperty("id").GetGuid(), address = "ss14://alpha.example" });
        Assert.NotEqual(a.GetProperty("processId").GetInt32(), b.GetProperty("processId").GetInt32());
        Assert.Equal(2, _runner.Plans.Count);
        Assert.False(_runner.Plans[0].Environment.ContainsKey("ROBUST_AUTH_TOKEN"));

        var busy = await SendRaw(HttpMethod.Post, "/v1/sessions", new { profileId = first.GetProperty("id").GetGuid(), address = "ss14://alpha.example" });
        Assert.Equal(HttpStatusCode.Conflict, busy.Status);
        Assert.Equal("profile_busy", busy.Body.GetProperty("error").GetString());

        await Post("/v1/sessions/layout", new { mode = "tile4", windowId = a.GetProperty("windowId").GetGuid() });
        Assert.Equal("tile4", _windows.LastMode);
        Assert.Equal(2, _windows.LastCount);

        var other = await Post("/v1/sessions", new { profileId = first.GetProperty("id").GetGuid(), address = "ss14://other" });
        Assert.NotEqual(a.GetProperty("processId").GetInt32(), other.GetProperty("processId").GetInt32());

        _info.Info = new GameServerInfo { AuthMode = "Required", EngineVersion = "294.0.0" };
        var third = await Post("/v1/profiles", new { type = "guest", username = "Three" });
        var blocked = await SendRaw(HttpMethod.Post, "/v1/sessions", new { profileId = third.GetProperty("id").GetGuid(), address = "ss14s://locked.example" });
        Assert.Equal(HttpStatusCode.Conflict, blocked.Status);
        Assert.Equal("incompatible", blocked.Body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Alt_hub_accounts_keep_a_real_auth_url()
    {
        var hubs = await Get("/v1/hubs");
        var simple = hubs.EnumerateArray().Single(h => h.GetProperty("url").GetString()!.Contains("simplestation.org", StringComparison.OrdinalIgnoreCase));
        Assert.True(simple.GetProperty("alt").GetBoolean());
        Assert.Equal(KnownUrls.SimpleStationAuth, simple.GetProperty("authUrl").GetString());
        var blep = hubs.EnumerateArray().Single(h => h.GetProperty("url").GetString()!.Contains("blepstation.com", StringComparison.OrdinalIgnoreCase));
        Assert.True(blep.GetProperty("alt").GetBoolean());
        Assert.Equal(KnownUrls.WizardsAuth, blep.GetProperty("authUrl").GetString());
        Assert.False(hubs.EnumerateArray().Single(h => h.GetProperty("url").GetString()!.Contains("hub.spacestation14.com", StringComparison.OrdinalIgnoreCase)).GetProperty("alt").GetBoolean());
        Assert.False(hubs.EnumerateArray().Single(h => h.GetProperty("url").GetString()!.Contains("spacestationmultiverse.com", StringComparison.OrdinalIgnoreCase)).GetProperty("alt").GetBoolean());

        var created = await Post("/v1/profiles", new { type = "alt_hub", authUrl = KnownUrls.SimpleStationAuth });
        Assert.Equal("alt_hub", created.GetProperty("type").GetString());
        Assert.Equal(KnownUrls.SimpleStationAuth, created.GetProperty("authUrl").GetString());

        var fallback = await Post("/v1/profiles", new { type = "alt_hub" });
        Assert.Equal(KnownUrls.WizardsAuth, fallback.GetProperty("authUrl").GetString());

        var bad = await SendRaw(HttpMethod.Post, "/v1/profiles", new { type = "alt_hub", authUrl = "ftp://nope/" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.Status);
        Assert.Equal("bad_request", bad.Body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Empty_guest_gets_a_random_nick_and_a_logged_out_wizard_does_not_launch()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-nick-" + Guid.NewGuid().ToString("N"));
        var store = new ProfileStore(dir);
        var guest = store.Add(ProfileTypes.Guest, "Hold");
        guest.Username = "";
        store.SaveProfile(guest);
        var wizard = store.Add(ProfileTypes.Wizard, "");
        var info = new FakeInfo
        {
            Info = new GameServerInfo { AuthMode = "Disabled", EngineVersion = "294.0.0" }
        };
        var runner = new FakeRunner();
        var sessions = new SessionManager(store, new FakeAuth(), info, runner, new FakeWindows());
        try
        {
            await sessions.StartAsync(guest.Id, "ss14://alpha.example", CancellationToken.None);
            var saved = store.Find(guest.Id);
            Assert.NotNull(saved);
            Assert.False(string.IsNullOrWhiteSpace(saved!.Username));
            Assert.NotEqual("Guest", saved.Username);
            var args = runner.Plans[0].Arguments.ToList();
            Assert.Equal(saved.Username, args[args.IndexOf("--username") + 1]);

            var denied = await Assert.ThrowsAsync<ApiException>(() =>
                sessions.StartAsync(wizard.Id, "ss14://alpha.example", CancellationToken.None));
            Assert.Equal("login_required", denied.Code);
            Assert.Single(runner.Plans);
        }
        finally
        {
            foreach (var process in runner.Processes)
            {
                try
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                }
                catch (Exception)
                {
                    // The test process may already have exited.
                }
            }

            sessions.Dispose();
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void Hub_tags_normalize_medium_rp()
    {
        using var doc = JsonDocument.Parse("""
            [{ "address": "ss14://ministation.example", "statusData": { "name": "Mini", "players": 1, "tags": ["rp:medium", "lang:ru"] } }]
            """);
        var tags = ServerListMerge.ReadHub(doc.RootElement)[0].Tags;
        Assert.Contains("rp:med", tags);
        Assert.DoesNotContain("rp:medium", tags);
    }

    [Fact]
    public void Layout_splits_the_work_area_into_four()
    {
        var rects = WindowLayout.Tile(new PixelRect(0, 0, 1000, 800), 4, "tile4");
        Assert.Equal(4, rects.Count);
        Assert.Equal(new PixelRect(0, 0, 500, 400), rects[0]);
        Assert.Equal(new PixelRect(500, 400, 500, 400), rects[3]);
        var full = WindowLayout.Tile(new PixelRect(10, 20, 100, 50), 3, "fullscreen");
        Assert.Single(full);
    }

    [Fact]
    public void Compatibility_matches_engine_and_account()
    {
        var now = DateTimeOffset.UtcNow;
        var guest = new Profile { Type = ProfileTypes.Guest, Username = "G" };
        var wizard = new Profile
        {
            Type = ProfileTypes.Wizard,
            Username = "W",
            Token = "t",
            ExpireTime = now.AddDays(1),
            UserId = Guid.NewGuid(),
            AuthUrl = KnownUrls.WizardsAuth
        };
        var key = new Profile
        {
            Type = ProfileTypes.Multiverse,
            Username = "K",
            MvPublicKey = "pub",
            MvPrivateKey = "priv"
        };
        Assert.False(Compatibility.Check(guest, new GameServerInfo { AuthMode = "Required" }, now).Ok);
        Assert.True(Compatibility.Check(wizard, new GameServerInfo { AuthMode = "Required", EngineVersion = "294.0.0" }, now).Ok);
        Assert.False(Compatibility.Check(wizard, new GameServerInfo { AuthMode = "Required", EngineType = "Multiverse", EngineVersion = "mv-1" }, now).Ok);
        Assert.True(Compatibility.Check(key, new GameServerInfo { AuthMode = "Required", EngineType = "Multiverse" }, now).Ok);
        Assert.False(Compatibility.Check(key, new GameServerInfo { AuthMode = "Required", EngineVersion = "294.0.0" }, now).Ok);
    }

    [Fact]
    [Trait("Category", "Network")]
    public async Task Published_engine_zip_matches_the_wizards_signing_key()
    {
        // Живой движок из сети: в обычном dotnet test скипаем,
        // включаем только с переменной окружения WIZARD_NETWORK_TESTS=1.
        if (Environment.GetEnvironmentVariable("WIZARD_NETWORK_TESTS") != "1")
            return;

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        var manifest = await http.GetStringAsync(KnownUrls.WizardsEngineManifest);
        using var doc = JsonDocument.Parse(manifest);
        var build = ServerListMerge.FindEngine(doc.RootElement, "294.0.1");
        Assert.NotNull(build);
        var bytes = await http.GetByteArrayAsync(build!.Url);
        Assert.True(EngineSignature.VerifyAny(bytes, build.Signature));
    }

    [Fact]
    public async Task Http_auth_url_is_allowed_only_for_localhost()
    {
        var created = await Post("/v1/profiles", new { type = "wizard", username = "Local" });
        var id = created.GetProperty("id").GetGuid();

        // Локальный http разрешён.
        await Post("/v1/profiles/" + id + "/login", new
        {
            username = "Pilot",
            password = "secret",
            authUrl = "http://127.0.0.1:8123/"
        });
        Assert.Equal("http://127.0.0.1:8123/", _auth.LastAuthUrl);

        // Внешний http запрещён: пароль не должен уходить открытым текстом.
        var denied = await SendRaw(HttpMethod.Post, "/v1/profiles/" + id + "/login", new
        {
            username = "Pilot",
            password = "secret",
            authUrl = "http://evil.example/"
        });
        Assert.Equal(HttpStatusCode.BadRequest, denied.Status);
        Assert.Equal("bad_request", denied.Body.GetProperty("error").GetString());

        // И сохранить такой authUrl нельзя тоже.
        var badAdd = await SendRaw(HttpMethod.Post, "/v1/profiles", new { type = "alt_hub", authUrl = "http://evil.example/" });
        Assert.Equal(HttpStatusCode.BadRequest, badAdd.Status);
        Assert.Equal("bad_request", badAdd.Body.GetProperty("error").GetString());
    }

    [Fact]
    public void Engine_manifest_finds_win_x64()
    {
        using var doc = JsonDocument.Parse("""
            {
              "1.0.0": { "redirect": "1.0.1" },
              "1.0.1": {
                "insecure": false,
                "platforms": { "win-x64": { "url": "https://example/engine.zip", "sig": "AA", "sha256": "BB" } }
              }
            }
            """);
        var build = ServerListMerge.FindEngine(doc.RootElement, "1.0.0");
        Assert.NotNull(build);
        Assert.Equal("https://example/engine.zip", build!.Url);
        Assert.Equal("AA", build.Signature);
    }

    [Fact]
    public async Task Version_endpoint_returns_local_stamp_without_github_in_ui_path()
    {
        var version = await Get("/v1/version");
        Assert.False(string.IsNullOrWhiteSpace(version.GetProperty("version").GetString()));
        var check = await Get("/v1/version/check");
        Assert.Equal(version.GetProperty("version").GetString(), check.GetProperty("version").GetString());
        Assert.True(check.TryGetProperty("updateAvailable", out _));
        Assert.True(check.TryGetProperty("downloadUrl", out _));
    }

    [Fact]
    public void AppVersion_update_compare_keeps_prerelease_and_trims_v()
    {
        Assert.Equal("1.2.0-beta", AppVersion.Normalize("v1.2.0-beta"));
        Assert.False(AppVersion.IsUpdateAvailable("1.2.0-beta", "1.2.0-beta"));
        Assert.False(AppVersion.IsUpdateAvailable("v1.2.0-beta", "1.2.0-beta"));
        Assert.True(AppVersion.IsUpdateAvailable("1.2.1-beta", "1.2.0-beta"));
        Assert.True(AppVersion.IsUpdateAvailable("1.2.0", "1.2.0-beta"));
        Assert.False(AppVersion.IsUpdateAvailable(null, "1.2.0-beta"));
    }

    [Fact]
    public void Ss14Uris_detects_loopback_for_local_auto_join()
    {
        Assert.True(Ss14Uris.IsLoopback("ss14://127.0.0.1:1212"));
        Assert.True(Ss14Uris.IsLoopback("ss14://localhost:1212"));
        Assert.True(Ss14Uris.IsLoopbackConnect("udp://127.0.0.1:1212"));
        Assert.False(Ss14Uris.IsLoopback("ss14://wizards.local:1212"));
        Assert.False(Ss14Uris.IsLoopbackConnect("udp://10.0.0.5:1212"));
    }

    [Fact]
    public void SelfUpdate_allows_only_public_wizard_launcher_release_zips()
    {
        Assert.True(SelfUpdate.IsAllowedDownload(
            "https://github.com/WizardLauncher/WizardLauncheralpha-/releases/download/v1.5.0/WizardLauncher-1.5.0-win-x64.zip",
            out _));
        Assert.True(SelfUpdate.IsAllowedDownload(
            "https://objects.githubusercontent.com/github-production-release-asset-2e65be/foo",
            out _));
        Assert.False(SelfUpdate.IsAllowedDownload("https://evil.example/update.zip", out _));
        Assert.False(SelfUpdate.IsAllowedDownload(
            "https://github.com/other/repo/releases/download/v1/x.zip", out _));
        Assert.False(SelfUpdate.IsAllowedDownload("http://github.com/WizardLauncher/WizardLauncheralpha-/releases/download/v1/x.zip", out _));
    }

    [Fact]
    public void Cheat_pipe_name_is_stable_per_window()
    {
        var id = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        Assert.Equal(@"\\.\pipe\WizardCheat-aaaaaaaabbbbccccddddeeeeeeeeeeee-42", CheatPipe.NameForWindow(id, 42));
    }

    [Fact]
    public async Task Requests_without_token_get_403_but_health_stays_open()
    {
        using var raw = new HttpClient { BaseAddress = new Uri(_host.BaseUrl) };

        var denied = await raw.GetAsync("/v1/profiles");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        // Чужой fetch: Origin чужой страницы и нет токена, в том числе на mv-key.
        var foreign = await SendAsync(raw, request =>
            request.Headers.TryAddWithoutValidation("Origin", "http://evil.example/"));
        Assert.Equal(HttpStatusCode.Forbidden, foreign.Status);

        var foreignKey = await SendAsync(raw, request =>
        {
            request.RequestUri = new Uri("/v1/profiles/" + Guid.NewGuid() + "/mv-key", UriKind.Relative);
            request.Headers.TryAddWithoutValidation("Origin", "http://evil.example/");
        });
        Assert.Equal(HttpStatusCode.Forbidden, foreignKey.Status);

        var forged = await SendAsync(raw, request => request.Headers.Add(ApiAuth.Header, "not-the-token"));
        Assert.Equal(HttpStatusCode.Forbidden, forged.Status);

        var forgedPost = await SendAsync(raw, request =>
        {
            request.Method = HttpMethod.Post;
            request.Content = JsonContent.Create(new { type = "guest" });
            request.Headers.Add(ApiAuth.Header, "not-the-token");
        });
        Assert.Equal(HttpStatusCode.Forbidden, forgedPost.Status);

        // health — единственный маршрут без токена.
        var health = await raw.GetAsync("/v1/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }

    [Fact]
    public async Task Health_reports_missing_web_assets()
    {
        var data = Path.Combine(Path.GetTempPath(), "wizard-health-" + Guid.NewGuid().ToString("N"));
        var web = Path.Combine(data, "wwwroot");
        Directory.CreateDirectory(web);
        File.WriteAllText(Path.Combine(web, "index.html"), "<!doctype html>");
        using var host = LauncherHost.Start(new LauncherOptions
        {
            DataDirectory = data,
            WebRoot = web,
            Port = 0,
            Auth = _auth,
            Hubs = _hubs,
            ServerInfo = _info,
            Runner = _runner,
            Windows = _windows
        });
        using var http = new HttpClient { BaseAddress = new Uri(host.BaseUrl) };
        try
        {
            using var doc = JsonDocument.Parse(await http.GetStringAsync("/v1/health"));
            var missing = doc.RootElement.GetProperty("webAssets").GetProperty("missing")
                .EnumerateArray().Select(e => e.GetString()).ToList();

            Assert.Contains("app.js", missing);
            Assert.DoesNotContain("index.html", missing);
        }
        finally
        {
            try { Directory.Delete(data, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task Requests_with_foreign_origin_get_403()
    {
        using var raw = new HttpClient { BaseAddress = new Uri(_host.BaseUrl), Timeout = TimeSpan.FromSeconds(10) };

        var posted = await SendAsync(raw, request =>
        {
            request.Method = HttpMethod.Post;
            request.Content = JsonContent.Create(new { type = "guest", username = "Evil" });
            request.Headers.Add(ApiAuth.Header, _host.ApiToken);
            request.Headers.Add("Origin", "http://evil.example/");
        });
        Assert.Equal(HttpStatusCode.Forbidden, posted.Status);

        var wrongPort = await SendAsync(raw, request =>
        {
            request.Headers.Add(ApiAuth.Header, _host.ApiToken);
            request.Headers.Add("Origin", "http://127.0.0.1:1/");
        });
        Assert.Equal(HttpStatusCode.Forbidden, wrongPort.Status);

        // Свой origin (как у WebView2) работает.
        var own = await SendAsync(raw, request =>
        {
            request.Headers.Add(ApiAuth.Header, _host.ApiToken);
            request.Headers.Add("Origin", _host.BaseUrl.TrimEnd('/'));
        });
        Assert.Equal(HttpStatusCode.OK, own.Status);
    }

    [Fact]
    public async Task Posts_without_json_content_type_get_415()
    {
        using var raw = new HttpClient { BaseAddress = new Uri(_host.BaseUrl), Timeout = TimeSpan.FromSeconds(10) };
        raw.DefaultRequestHeaders.Add(ApiAuth.Header, _host.ApiToken);

        // ByteArrayContent без явного Content-Type — заголовок не уходит вовсе.
        var noType = await SendAsync(raw, request =>
        {
            request.Method = HttpMethod.Post;
            request.Content = new ByteArrayContent("[1,2,3]"u8.ToArray());
        });
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, noType.Status);

        var wrongType = await SendAsync(raw, request =>
        {
            request.Method = HttpMethod.Post;
            request.Content = new StringContent("form=1", Encoding.UTF8, "text/plain");
        });
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, wrongType.Status);
    }

    [Fact]
    public async Task Oversized_body_gets_413_without_being_read()
    {
        var big = JsonSerializer.Serialize(new { data = new string('a', 1_100_000) });
        var response = await _http.PostAsync("/v1/profiles", new StringContent(big, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task Parallel_posts_for_one_profile_start_one_process()
    {
        var created = await Post("/v1/profiles", new { type = "guest", username = "Race" });
        var id = created.GetProperty("id").GetGuid();
        _runner.Hold = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var first = SendRaw(HttpMethod.Post, "/v1/sessions", new { profileId = id, address = "ss14://alpha.example" });
            var second = SendRaw(HttpMethod.Post, "/v1/sessions", new { profileId = id, address = "ss14://alpha.example" });
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (Volatile.Read(ref _runner.Started) < 1 && DateTime.UtcNow < deadline)
                await Task.Delay(20);
            Assert.Equal(1, Volatile.Read(ref _runner.Started));
            _runner.Hold.TrySetResult(true);
            var results = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(1, results.Count(result => result.Status == HttpStatusCode.OK));
            var denied = results.Single(result => result.Status == HttpStatusCode.Conflict);
            Assert.Equal("profile_busy", denied.Body.GetProperty("error").GetString());
            Assert.Single(_runner.Processes);

            var windowId = results.Single(result => result.Status == HttpStatusCode.OK).Body.GetProperty("windowId").GetGuid();
            var deleted = await _http.DeleteAsync("/v1/sessions/" + windowId);
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            var status = await Get("/v1/profiles/" + id + "/launch-status");
            Assert.False(status.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String);
        }
        finally
        {
            _runner.Hold?.TrySetResult(true);
        }
    }

    [Fact]
    public async Task Sweep_keeps_running_when_the_profile_disk_is_gone()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-sweep-" + Guid.NewGuid().ToString("N"));
        var store = new ProfileStore(dir);
        var guest = store.Add(ProfileTypes.Guest, "Sweep");
        var runner = new FakeRunner();
        var sessions = new SessionManager(store, new FakeAuth(), new FakeInfo(), runner, new FakeWindows());
        try
        {
            var session = await sessions.StartAsync(guest.Id, "ss14://alpha.example", CancellationToken.None);
            Directory.Delete(dir, recursive: true);
            var process = runner.Processes.Single(p => p.Id == session.ProcessId);
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
                process.WaitForExit(2000);
            }
            catch (Exception)
            {
                // Sweep may already have disposed the handle.
            }
            await Task.Delay(2500);
            Assert.Empty(sessions.List());
            _ = sessions.Progress(guest.Id);
        }
        finally
        {
            foreach (var process in runner.Processes)
            {
                try
                {
                    if (!process.HasExited)
                        process.Kill(entireProcessTree: true);
                }
                catch (Exception)
                {
                    // Sweep already disposed the handle.
                }
            }

            sessions.Dispose();
        }
    }

    [Fact]
    public void Find_returns_a_snapshot_until_save()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-snap-" + Guid.NewGuid().ToString("N"));
        var store = new ProfileStore(dir);
        try
        {
            var created = store.Add(ProfileTypes.Guest, "Live");
            var found = store.Find(created.Id);
            Assert.NotNull(found);
            Assert.NotSame(created, found);
            found!.Username = "Dirty";
            Assert.Equal("Live", store.Find(created.Id)!.Username);
            store.SaveProfile(found);
            Assert.Equal("Dirty", store.Find(created.Id)!.Username);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void Old_profile_file_opens_and_replace_keeps_a_bak()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-bak-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ProfileStore(dir);
            var created = store.Add(ProfileTypes.Guest, "Ada");
            var edited = store.Find(created.Id)!;
            var windowId = Guid.NewGuid();
            edited.WindowId = windowId;
            store.SaveProfile(edited);
            var before = File.ReadAllBytes(Path.Combine(dir, "profiles.enc"));

            var reopened = new ProfileStore(dir);
            var loaded = reopened.Find(created.Id);
            Assert.NotNull(loaded);
            Assert.Equal("Ada", loaded!.Username);
            Assert.Null(loaded.WindowId);
            var bak = File.ReadAllBytes(Path.Combine(dir, "profiles.enc.bak"));
            Assert.Equal(before, bak);
            Assert.NotEqual(before, File.ReadAllBytes(Path.Combine(dir, "profiles.enc")));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void Migration_is_skipped_when_bak_cannot_be_written()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-nobak-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ProfileStore(dir);
            var created = store.Add(ProfileTypes.Guest, "Ada");
            var edited = store.Find(created.Id)!;
            var windowId = Guid.NewGuid();
            edited.WindowId = windowId;
            store.SaveProfile(edited);
            var before = File.ReadAllBytes(Path.Combine(dir, "profiles.enc"));
            var bak = Path.Combine(dir, "profiles.enc.bak");
            File.Delete(bak);
            Directory.CreateDirectory(bak);

            var reopened = new ProfileStore(dir);
            var loaded = reopened.Find(created.Id);
            Assert.Equal(windowId, loaded!.WindowId);
            Assert.Equal("Ada", loaded.Username);
            Assert.Equal(before, File.ReadAllBytes(Path.Combine(dir, "profiles.enc")));
        }
        finally
        {
            var bak = Path.Combine(dir, "profiles.enc.bak");
            if (Directory.Exists(bak))
                Directory.Delete(bak);
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void Corrupt_profile_file_throws_a_clear_error_and_is_left_in_place()
    {
        var garbageDir = Path.Combine(Path.GetTempPath(), "wizard-bad-" + Guid.NewGuid().ToString("N"));
        var flippedDir = Path.Combine(Path.GetTempPath(), "wizard-flip-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ProfileStore(garbageDir);
            store.Add(ProfileTypes.Guest, "Ada");
            var path = Path.Combine(garbageDir, "profiles.enc");
            var broken = "nope"u8.ToArray();
            File.WriteAllBytes(path, broken);

            var ex = Assert.Throws<ProfileStoreException>(() => new ProfileStore(garbageDir));
            Assert.Equal(ProfileStore.CorruptFileMessage, ex.Message);
            Assert.Equal(broken, File.ReadAllBytes(path));

            var good = new ProfileStore(flippedDir);
            good.Add(ProfileTypes.Guest, "Bee");
            var flippedPath = Path.Combine(flippedDir, "profiles.enc");
            var bytes = File.ReadAllBytes(flippedPath);
            bytes[^1] ^= 0x5A;
            File.WriteAllBytes(flippedPath, bytes);
            var crypto = Assert.Throws<ProfileStoreException>(() => new ProfileStore(flippedDir));
            Assert.Equal(ProfileStore.CorruptFileMessage, crypto.Message);
            Assert.IsAssignableFrom<CryptographicException>(crypto.InnerException);
            Assert.Equal(bytes, File.ReadAllBytes(flippedPath));
        }
        finally
        {
            foreach (var dir in new[] { garbageDir, flippedDir })
            {
                try { Directory.Delete(dir, recursive: true); }
                catch (IOException) { }
            }
        }
    }

    [Fact]
    public async Task Auth_timeout_is_502_and_caller_cancel_is_not()
    {
        using var http = new HttpClient(new TimeoutHandler()) { Timeout = TimeSpan.FromSeconds(5) };
        var auth = new AuthClient(http);
        var timedOut = await Assert.ThrowsAsync<ApiException>(() =>
            auth.LoginAsync("https://auth.example/", "Pilot", "secret", null, CancellationToken.None));
        Assert.Equal(502, timedOut.Status);
        Assert.Equal("auth_unreachable", timedOut.Code);

        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            auth.LoginAsync("https://auth.example/", "Pilot", "secret", null, cancel.Token));
    }

    [Fact]
    public async Task Server_browser_accepts_parallel_cache_updates()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-browser-" + Guid.NewGuid().ToString("N"));
        var store = new ProfileStore(dir);
        var browser = new ServerBrowser(store, new FakeHubs(), new FakeInfo());
        try
        {
            var tasks = Enumerable.Range(0, 24).Select<int, Task>(i => i % 2 == 0
                ? browser.ServersAsync(i % 4 == 0 ? "alpha" : null, null, CancellationToken.None)
                : browser.InspectAsync("ss14://alpha.example", null, CancellationToken.None));
            await Task.WhenAll(tasks);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task Forged_host_gets_403_on_api_and_static()
    {
        using var raw = new HttpClient { BaseAddress = new Uri(_host.BaseUrl) };

        var evil = new HttpRequestMessage(HttpMethod.Get, _host.BaseUrl + "/v1/health");
        evil.Headers.Host = "evil.example";
        using var evilResponse = await raw.SendAsync(evil);
        Assert.Equal(HttpStatusCode.Forbidden, evilResponse.StatusCode);

        var wrongPort = new HttpRequestMessage(HttpMethod.Get, _host.BaseUrl + "/v1/health");
        wrongPort.Headers.Host = "127.0.0.1:1";
        using var portResponse = await raw.SendAsync(wrongPort);
        Assert.Equal(HttpStatusCode.Forbidden, portResponse.StatusCode);

        var page = new HttpRequestMessage(HttpMethod.Get, _host.BaseUrl + "/");
        page.Headers.Host = "evil.example";
        using var pageResponse = await raw.SendAsync(page);
        Assert.Equal(HttpStatusCode.Forbidden, pageResponse.StatusCode);
    }

    [Fact]
    public async Task Body_without_content_length_gets_413_and_is_not_applied()
    {
        using var raw = new HttpClient { BaseAddress = new Uri(_host.BaseUrl) };
        raw.DefaultRequestHeaders.TryAddWithoutValidation(ApiAuth.Header, _host.ApiToken);
        var bytes = Encoding.UTF8.GetBytes("""{"type":"guest","username":"Nope"}""");
        var content = new StreamContent(new UnseekableStream(new MemoryStream(bytes)));
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        using var response = await raw.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/v1/profiles") { Content = content });
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        var list = await Get("/v1/profiles");
        Assert.Equal(0, list.GetArrayLength());
    }

    [Fact]
    public async Task Hwid_endpoint_generates_rotates_and_hides_value_from_list()
    {
        var created = await Post("/v1/profiles", new { type = "guest", username = "Hex" });
        var id = created.GetProperty("id").GetGuid();

        var first = await Send(HttpMethod.Post, "/v1/profiles/" + id + "/hwid", new { });
        var hwid = first.GetProperty("hwid").GetString()!;
        Assert.Equal(64, hwid.Length);
        Assert.All(hwid, c => Assert.True(Uri.IsHexDigit(c)));
        Assert.Equal("generated", first.GetProperty("hwidSource").GetString());
        Assert.True(first.TryGetProperty("generatedAt", out _));

        // Список не отдаёт значение HWID — только факт.
        var list = await Get("/v1/profiles");
        var listed = list.EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == id);
        Assert.True(listed.GetProperty("hasHwid").GetBoolean());
        Assert.False(listed.TryGetProperty("hwid", out _));

        var detail = await Get("/v1/profiles/" + id);
        Assert.Equal(hwid, detail.GetProperty("hwid").GetString());

        // Повторная генерация даёт другое значение.
        var second = await Send(HttpMethod.Post, "/v1/profiles/" + id + "/hwid", new { });
        Assert.NotEqual(hwid, second.GetProperty("hwid").GetString());
    }

    [Fact]
    public async Task Patch_rejects_bad_hwid_and_accepts_manual_one()
    {
        var created = await Post("/v1/profiles", new { type = "guest", username = "Manual" });
        var id = created.GetProperty("id").GetGuid();

        var bad = await SendRaw(HttpMethod.Patch, "/v1/profiles/" + id, new { hwid = "zz" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.Status);
        Assert.Equal("bad_request", bad.Body.GetProperty("error").GetString());

        var shortHex = await SendRaw(HttpMethod.Patch, "/v1/profiles/" + id, new { hwid = "abab" });
        Assert.Equal(HttpStatusCode.BadRequest, shortHex.Status);

        var manual = await Send(HttpMethod.Patch, "/v1/profiles/" + id, new { hwid = new string('a', 64) });
        Assert.Equal("manual", manual.GetProperty("hwidSource").GetString());
        var detail = await Get("/v1/profiles/" + id);
        Assert.Equal(new string('a', 64), detail.GetProperty("hwid").GetString());
        Assert.Equal(new string('a', 64).ToLowerInvariant(), detail.GetProperty("hwid").GetString());
    }

    [Fact]
    public async Task Patch_proxy_stores_settings_without_password()
    {
        var created = await Post("/v1/profiles", new { type = "guest", username = "Prox" });
        var id = created.GetProperty("id").GetGuid();

        var patched = await Send(HttpMethod.Patch, "/v1/profiles/" + id, new
        {
            proxy = new { type = "socks5", host = "10.0.0.1", port = 1080, username = "u", password = "sekret-proxy-pass", enabled = true }
        });
        var proxy = patched.GetProperty("proxy");
        Assert.Equal("socks5", proxy.GetProperty("type").GetString());
        Assert.Equal(1080, proxy.GetProperty("port").GetInt32());
        Assert.Equal("u", proxy.GetProperty("username").GetString());
        Assert.True(proxy.GetProperty("hasPassword").GetBoolean());
        Assert.False(proxy.TryGetProperty("password", out _));
        Assert.DoesNotContain("sekret-proxy-pass", patched.GetRawText());

        var detail = await Get("/v1/profiles/" + id);
        Assert.True(detail.GetProperty("proxy").GetProperty("enabled").GetBoolean());
        Assert.DoesNotContain("sekret-proxy-pass", detail.GetRawText());

        var badType = await SendRaw(HttpMethod.Patch, "/v1/profiles/" + id, new { proxy = new { type = "ftp", host = "h", port = 1 } });
        Assert.Equal(HttpStatusCode.BadRequest, badType.Status);
        Assert.Equal("bad_request", badType.Body.GetProperty("error").GetString());

        var badPort = await SendRaw(HttpMethod.Patch, "/v1/profiles/" + id, new { proxy = new { type = "http", host = "h", port = 70000 } });
        Assert.Equal(HttpStatusCode.BadRequest, badPort.Status);

        var badHost = await SendRaw(HttpMethod.Patch, "/v1/profiles/" + id, new { proxy = new { type = "http", host = "  ", port = 8080 } });
        Assert.Equal(HttpStatusCode.BadRequest, badHost.Status);
    }

    [Fact]
    public async Task Profile_detail_with_secrets_is_not_cached()
    {
        var created = await Post("/v1/profiles", new { type = "guest", username = "NoCache" });
        var id = created.GetProperty("id").GetGuid();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/profiles/" + id);
        using var response = await _http.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.TryGetValues("Cache-Control", out var cache));
        Assert.Contains("no-store", cache!);
        Assert.True(response.Headers.TryGetValues("Pragma", out var pragma));
        Assert.Contains("no-cache", pragma!);
    }

    [Fact]
    public async Task Delete_proxy_clears_proxy_and_check()
    {
        var created = await Post("/v1/profiles", new { type = "guest", username = "Gone" });
        var id = created.GetProperty("id").GetGuid();
        await Send(HttpMethod.Patch, "/v1/profiles/" + id, new
        {
            // Прокси у не-туннельного профиля включает socks5-выход, а HTTP там больше не проходит.
            proxy = new { type = "socks5", host = "proxy.example", port = 1080, enabled = false }
        });
        _host.Store.SetProxyCheck(id, new ProxyStatus { Alive = true, LatencyMs = 10, EgressIp = "5.5.5.5", CheckedAt = DateTimeOffset.UtcNow });

        var deleted = await SendRaw(HttpMethod.Delete, "/v1/profiles/" + id + "/proxy", null);
        Assert.Equal(HttpStatusCode.OK, deleted.Status);

        var detail = await Get("/v1/profiles/" + id);
        Assert.True(detail.TryGetProperty("proxy", out var proxy) && proxy.ValueKind == JsonValueKind.Null);
        Assert.True(detail.TryGetProperty("proxyCheck", out var check) && check.ValueKind == JsonValueKind.Null);
    }

    [Fact]
    public async Task Proxy_test_without_proxy_checks_the_direct_route()
    {
        var created = await Post("/v1/profiles", new { type = "guest", username = "Nox" });
        var id = created.GetProperty("id").GetGuid();
        var response = await SendRaw(HttpMethod.Post, "/v1/profiles/" + id + "/proxy/test", new { });
        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.True(response.Body.TryGetProperty("alive", out _));
    }

    [Fact]
    public async Task Geoip_rejects_values_that_are_not_an_ip()
    {
        var notIp = await SendRaw(HttpMethod.Get, "/v1/geoip?ip=not-an-ip", null);
        Assert.Equal(HttpStatusCode.BadRequest, notIp.Status);
        Assert.Equal("bad_request", notIp.Body.GetProperty("error").GetString());

        var empty = await SendRaw(HttpMethod.Get, "/v1/geoip", null);
        Assert.Equal(HttpStatusCode.BadRequest, empty.Status);
    }

    [Fact]
    public void Hwid_generate_is_64_hex_and_two_calls_differ()
    {
        var a = Hwid.Generate();
        var b = Hwid.Generate();
        Assert.Equal(64, a.Length);
        Assert.All(a, c => Assert.True(Uri.IsHexDigit(c)));
        Assert.NotEqual(a, b);
        Assert.True(Hwid.Validate(a));
        Assert.False(Hwid.Validate(new string('0', 63)));
        Assert.False(Hwid.Validate("zzzz"));
        Assert.False(Hwid.Validate(null));
        Assert.Equal(a, Hwid.ToHex(Hwid.ToBytes(a)));
    }

    [Fact]
    public void Hwid_generate_unique_retries_and_gives_up_on_taken_values()
    {
        var rejected = new HashSet<string>();
        var attempts = 0;
        var value = Hwid.GenerateUnique(candidate =>
        {
            attempts++;
            if (attempts > 3)
                return false;
            rejected.Add(candidate);
            return true;
        });

        Assert.Equal(4, attempts);
        Assert.True(Hwid.Validate(value));
        Assert.DoesNotContain(value, rejected);
    }

    [Fact]
    public void Hwid_generate_unique_gives_up_after_max_attempts()
    {
        var ex = Assert.Throws<ApiException>(() => Hwid.GenerateUnique(_ => true));
        Assert.Equal(500, ex.Status);
        Assert.Equal("hwid_failed", ex.Code);
        Assert.Contains("HWID", ex.Message);
    }

    [Fact]
    public void Hwid_generate_unique_accepts_the_first_candidate()
    {
        var calls = 0;
        var value = Hwid.GenerateUnique(_ =>
        {
            calls++;
            return false;
        });

        Assert.Equal(1, calls);
        Assert.True(Hwid.Validate(value));
    }

    [Fact]
    public void New_profile_gets_a_unique_hwid_every_time()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-hwidnew-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ProfileStore(dir);
            var made = Enumerable.Range(0, 5)
                .Select(i => store.Add(ProfileTypes.Guest, "P" + i))
                .ToList();

            Assert.All(made, profile =>
            {
                Assert.True(Hwid.Validate(profile.Hwid));
                Assert.Equal("generated", profile.HwidSource);
                Assert.NotNull(profile.HwidGeneratedAt);
            });
            Assert.Equal(5, made.Select(p => p.Hwid).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task Manual_hwid_duplicate_is_rejected_with_409()
    {
        var first = await Post("/v1/profiles", new { type = "guest", username = "Alpha" });
        var second = await Post("/v1/profiles", new { type = "guest", username = "Beta" });
        var firstId = first.GetProperty("id").GetGuid();
        var secondId = second.GetProperty("id").GetGuid();
        var taken = (await Get("/v1/profiles/" + firstId)).GetProperty("hwid").GetString()!;

        var denied = await SendRaw(HttpMethod.Patch, "/v1/profiles/" + secondId, new { hwid = taken });
        Assert.Equal(HttpStatusCode.Conflict, denied.Status);
        Assert.Equal("duplicate_hwid", denied.Body.GetProperty("error").GetString());
        Assert.Contains("Alpha", denied.Body.GetProperty("message").GetString());

        var both = await Get("/v1/profiles/" + secondId);
        Assert.NotEqual(taken, both.GetProperty("hwid").GetString());
    }

    [Fact]
    public async Task Manual_hwid_is_accepted_when_it_is_free()
    {
        var created = await Post("/v1/profiles", new { type = "guest", username = "Free" });
        var id = created.GetProperty("id").GetGuid();
        var fresh = new string('b', 64);

        var ok = await Send(HttpMethod.Patch, "/v1/profiles/" + id, new { hwid = fresh.ToUpperInvariant() });
        Assert.Equal("manual", ok.GetProperty("hwidSource").GetString());
        var detail = await Get("/v1/profiles/" + id);
        Assert.Equal(fresh, detail.GetProperty("hwid").GetString());
    }

    [Fact]
    public void Save_profile_rejects_a_duplicate_hwid()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-hwidsave-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ProfileStore(dir);
            var first = store.Add(ProfileTypes.Guest, "Alpha");
            var second = store.Add(ProfileTypes.Guest, "Beta");
            var snapshot = store.Find(second.Id)!;
            snapshot.Hwid = first.Hwid;

            var ex = Assert.Throws<ApiException>(() => store.SaveProfile(snapshot));
            Assert.Equal(409, ex.Status);
            Assert.Equal("duplicate_hwid", ex.Code);
            Assert.NotEqual(first.Hwid, store.Find(second.Id)!.Hwid);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void Set_generated_hwid_rejects_a_duplicate()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-hwidgen-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ProfileStore(dir);
            var first = store.Add(ProfileTypes.Guest, "Alpha");
            var second = store.Add(ProfileTypes.Guest, "Beta");
            var before = second.Hwid;

            var ex = Assert.Throws<ApiException>(() => store.SetGeneratedHwid(second.Id, first.Hwid!));
            Assert.Equal(409, ex.Status);
            Assert.Equal(before, store.Find(second.Id)!.Hwid);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void Legacy_profiles_without_hwid_are_backfilled_once_with_a_bak()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-backfill-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ProfileStore(dir);
            var created = store.Add(ProfileTypes.Guest, "Old");
            var snapshot = store.Find(created.Id)!;
            snapshot.Hwid = null;
            snapshot.HwidSource = null;
            snapshot.HwidGeneratedAt = null;
            store.SaveProfile(snapshot);
            var before = File.ReadAllBytes(Path.Combine(dir, "profiles.enc"));

            var reopened = new ProfileStore(dir);
            var repaired = reopened.Find(created.Id)!;
            Assert.True(Hwid.Validate(repaired.Hwid));
            Assert.Equal("generated", repaired.HwidSource);
            var bak = File.ReadAllBytes(Path.Combine(dir, "profiles.enc.bak"));
            Assert.Equal(before, bak);
            Assert.NotEqual(before, File.ReadAllBytes(Path.Combine(dir, "profiles.enc")));

            var again = new ProfileStore(dir);
            Assert.Equal(repaired.Hwid, again.Find(created.Id)!.Hwid);
            Assert.Equal(bak, File.ReadAllBytes(Path.Combine(dir, "profiles.enc.bak")));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void Backfill_repairs_duplicate_hwids()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-backfilldup-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ProfileStore(dir);
            var first = store.Add(ProfileTypes.Guest, "One");
            var second = store.Add(ProfileTypes.Guest, "Two");
            var model = (StoreModel)typeof(ProfileStore)
                .GetField("_model", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .GetValue(store)!;
            model.Profiles.Single(p => p.Id == second.Id).Hwid = first.Hwid;
            typeof(ProfileStore)
                .GetMethod("Save", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .Invoke(store, [false]);

            var reopened = new ProfileStore(dir);
            var one = reopened.Find(first.Id)!.Hwid;
            var two = reopened.Find(second.Id)!.Hwid;
            Assert.True(Hwid.Validate(one));
            Assert.True(Hwid.Validate(two));
            Assert.NotEqual(one, two, StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void Backfill_is_skipped_when_bak_cannot_be_written()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-backfillnobak-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ProfileStore(dir);
            var created = store.Add(ProfileTypes.Guest, "NoBak");
            var snapshot = store.Find(created.Id)!;
            snapshot.Hwid = null;
            store.SaveProfile(snapshot);
            var before = File.ReadAllBytes(Path.Combine(dir, "profiles.enc"));
            var bak = Path.Combine(dir, "profiles.enc.bak");
            File.Delete(bak);
            Directory.CreateDirectory(bak);

            var reopened = new ProfileStore(dir);
            var loaded = reopened.Find(created.Id)!;
            Assert.True(Hwid.Validate(loaded.Hwid));
            Assert.Equal(before, File.ReadAllBytes(Path.Combine(dir, "profiles.enc")));
        }
        finally
        {
            var bak = Path.Combine(dir, "profiles.enc.bak");
            if (Directory.Exists(bak))
                Directory.Delete(bak);
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void Backfill_replaces_an_invalid_hwid()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-backfillbad-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ProfileStore(dir);
            var created = store.Add(ProfileTypes.Guest, "Bad");
            var model = (StoreModel)typeof(ProfileStore)
                .GetField("_model", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .GetValue(store)!;
            model.Profiles.Single(p => p.Id == created.Id).Hwid = "zz";
            typeof(ProfileStore)
                .GetMethod("Save", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .Invoke(store, [false]);

            var reopened = new ProfileStore(dir);
            Assert.True(Hwid.Validate(reopened.Find(created.Id)!.Hwid));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void Patch_hooks_all_four_sites_across_assemblies()
    {
        WithHwidEnv(Hwid.Generate(), () =>
        {
            try
            {
                var (client, shared, resolve) = HwidHarness();
                var result = HwidPatch.Apply(client, resolve, _ => { });
                Assert.True(result.Complete);
                Assert.Equal(4, result.Hooked);
                Assert.Equal(
                    new[] { "Robust.Client.HWId.BasicHWId.GetLegacy", "Robust.Client.HWId.BasicHWId.GetModern", "Robust.Shared.Network.DummyHWId.GetLegacy", "Robust.Shared.Network.DummyHWId.GetModern" },
                    result.Sites.Select(s => s.TypeName + "." + s.Method));
            }
            finally { HwidPatch.UnhookAll(); }
        });
    }

    [Fact]
    public void Patch_reports_incomplete_when_dummy_type_is_missing()
    {
        WithHwidEnv(Hwid.Generate(), () =>
        {
            try
            {
                var log = new List<string>();
                var client = HwidAssembly("Robust.Client.HWId.BasicHWId", 32);
                var clientTypes = client.GetTypes().ToDictionary(t => t.FullName!, t => t);
                var result = HwidPatch.Apply(client, name => clientTypes.GetValueOrDefault(name), log.Add);
                Assert.False(result.Complete);
                Assert.Equal(2, result.Hooked);
                Assert.Contains(result.Sites, s => s.TypeName == "Robust.Shared.Network.DummyHWId" && !s.Hooked);
                Assert.Contains(log, line => line.Contains("Robust.Shared.Network.DummyHWId"));
            }
            finally { HwidPatch.UnhookAll(); }
        });
    }

    [Fact]
    public void Patch_reports_incomplete_without_a_hwid()
    {
        WithHwidEnv(null, () =>
        {
            var log = new List<string>();
            var (client, _, resolve) = HwidHarness();
            var result = HwidPatch.Apply(client, resolve, log.Add);
            Assert.False(result.Complete);
            Assert.Equal(0, result.Hooked);
            Assert.Equal(4, result.Sites.Count);
            Assert.Contains(log, line => line.Contains("WIZARD_HWID"));
        });
    }

    [Fact]
    public void Patch_reports_incomplete_for_a_bad_hwid()
    {
        WithHwidEnv("zz", () =>
        {
            var (client, _, resolve) = HwidHarness();
            var result = HwidPatch.Apply(client, resolve, _ => { });
            Assert.False(result.Complete);
            Assert.Equal(0, result.Hooked);
        });
    }

    [Fact]
    public void Patch_logs_original_and_applied_for_each_call()
    {
        var applied = Hwid.Generate();
        WithHwidEnv(applied, () =>
        {
            try
            {
                var log = new List<string>();
                var (client, _, resolve) = HwidHarness();
                Assert.True(HwidPatch.Apply(client, resolve, log.Add).Complete);
                var real = SecretMask.Hwid(Hwid.ToHex(Enumerable.Repeat((byte)0xAA, 32).ToArray()));

                InvokeHwid(client, "Robust.Client.HWId.BasicHWId", "GetLegacy");
                var afterFirst = log.Count(line => line.Contains(real) && line.Contains(SecretMask.Hwid(applied)));
                InvokeHwid(client, "Robust.Client.HWId.BasicHWId", "GetLegacy");
                var afterSecond = log.Count(line => line.Contains(real) && line.Contains(SecretMask.Hwid(applied)));

                Assert.True(afterFirst >= 1);
                Assert.True(afterSecond > afterFirst);
            }
            finally { HwidPatch.UnhookAll(); }
        });
    }

    [Fact]
    public void Patch_logs_the_real_value_before_hooking()
    {
        WithHwidEnv(Hwid.Generate(), () =>
        {
            try
            {
                var log = new List<string>();
                var (client, _, resolve) = HwidHarness();
                HwidPatch.Apply(client, resolve, log.Add);
                var real = Hwid.ToHex(Enumerable.Repeat((byte)0xAA, 32).ToArray());
                Assert.Equal(4, log.Count(line => line.Contains(SecretMask.Hwid(real))));
            }
            finally { HwidPatch.UnhookAll(); }
        });
    }

    [Fact]
    public void Patch_log_has_no_full_hwid()
    {
        var applied = Hwid.Generate();
        WithHwidEnv(applied, () =>
        {
            try
            {
                var log = new List<string>();
                var (client, _, resolve) = HwidHarness();
                Assert.True(HwidPatch.Apply(client, resolve, log.Add).Complete);
                InvokeHwid(client, "Robust.Client.HWId.BasicHWId", "GetLegacy");
                InvokeHwid(client, "Robust.Client.HWId.BasicHWId", "GetLegacy");

                var real = Hwid.ToHex(Enumerable.Repeat((byte)0xAA, 32).ToArray());
                Assert.NotEmpty(log);
                Assert.All(log, line => Assert.False(line.Contains(applied, StringComparison.Ordinal)));
                Assert.All(log, line => Assert.False(line.Contains(real, StringComparison.Ordinal)));
                Assert.Contains(log, line => line.Contains(SecretMask.Hwid(applied)));
            }
            finally { HwidPatch.UnhookAll(); }
        });
    }

    [Fact]
    public void Patch_modern_hook_prefixes_a_zero_byte()
    {
        var applied = Hwid.Generate();
        WithHwidEnv(applied, () =>
        {
            try
            {
                var (client, _, resolve) = HwidHarness();
                Assert.True(HwidPatch.Apply(client, resolve, _ => { }).Complete);

                var legacy = InvokeHwid(client, "Robust.Client.HWId.BasicHWId", "GetLegacy");
                Assert.Equal(32, legacy.Length);
                Assert.Equal(applied, Hwid.ToHex(legacy));

                var modern = InvokeHwid(client, "Robust.Client.HWId.BasicHWId", "GetModern");
                Assert.Equal(33, modern.Length);
                Assert.Equal(0, modern[0]);
                Assert.Equal(applied, Hwid.ToHex(modern[1..]));
            }
            finally { HwidPatch.UnhookAll(); }
        });
    }

    [Fact]
    public void Patch_log_has_no_auth_token()
    {
        WithHwidEnv(Hwid.Generate(), () =>
        {
            var previous = Environment.GetEnvironmentVariable("ROBUST_AUTH_TOKEN");
            Environment.SetEnvironmentVariable("ROBUST_AUTH_TOKEN", "secret-token-value");
            try
            {
                var log = new List<string>();
                var (client, _, resolve) = HwidHarness();
                HwidPatch.Apply(client, resolve, log.Add);
                InvokeHwid(client, "Robust.Client.HWId.BasicHWId", "GetLegacy");
                Assert.DoesNotContain(log, line => line.Contains("secret-token-value"));
            }
            finally
            {
                HwidPatch.UnhookAll();
                Environment.SetEnvironmentVariable("ROBUST_AUTH_TOKEN", previous);
            }
        });
    }

    [Fact]
    public void Patch_unhook_all_lets_apply_run_again()
    {
        var applied = Hwid.Generate();
        WithHwidEnv(applied, () =>
        {
            try
            {
                var (client, _, resolve) = HwidHarness();
                Assert.True(HwidPatch.Apply(client, resolve, _ => { }).Complete);
                Assert.Equal(applied, Hwid.ToHex(InvokeHwid(client, "Robust.Client.HWId.BasicHWId", "GetLegacy")));

                HwidPatch.UnhookAll();
                var real = Hwid.ToHex(Enumerable.Repeat((byte)0xAA, 32).ToArray());
                Assert.Equal(real, Hwid.ToHex(InvokeHwid(client, "Robust.Client.HWId.BasicHWId", "GetLegacy")));

                Assert.True(HwidPatch.Apply(client, resolve, _ => { }).Complete);
                Assert.Equal(applied, Hwid.ToHex(InvokeHwid(client, "Robust.Client.HWId.BasicHWId", "GetLegacy")));
            }
            finally { HwidPatch.UnhookAll(); }
        });
    }

    [Fact]
    public void Patch_unhook_all_is_idempotent()
    {
        HwidPatch.UnhookAll();
        HwidPatch.UnhookAll();
    }

    [Fact]
    public void Patch_apply_twice_without_unhook_does_not_double_prefix_modern()
    {
        var applied = Hwid.Generate();
        WithHwidEnv(applied, () =>
        {
            try
            {
                var (client, _, resolve) = HwidHarness();
                HwidPatch.Apply(client, resolve, _ => { });
                HwidPatch.Apply(client, resolve, _ => { });

                var modern = InvokeHwid(client, "Robust.Client.HWId.BasicHWId", "GetModern");
                Assert.Equal(33, modern.Length);
                Assert.Equal(0, modern[0]);
                Assert.Equal(applied, Hwid.ToHex(modern[1..]));
            }
            finally { HwidPatch.UnhookAll(); }
        });
    }

    private static byte[] InvokeHwid(Assembly assembly, string typeName, string method)
    {
        var type = assembly.GetType(typeName)!;
        var instance = Activator.CreateInstance(type, nonPublic: true)!;
        return (byte[])type.GetMethod(method)!.Invoke(instance, null)!;
    }

    private static void WithHwidEnv(string? value, Action body)
    {
        var previous = Environment.GetEnvironmentVariable("WIZARD_HWID");
        Environment.SetEnvironmentVariable("WIZARD_HWID", value);
        try { body(); }
        finally { Environment.SetEnvironmentVariable("WIZARD_HWID", previous); }
    }

    private static (Assembly Client, Assembly Shared, Func<string, Type?> Resolve) HwidHarness()
    {
        var client = HwidAssembly("Robust.Client.HWId.BasicHWId", 32);
        var shared = HwidAssembly("Robust.Shared.Network.DummyHWId", 32);
        var map = client.GetTypes().Concat(shared.GetTypes()).ToDictionary(t => t.FullName!, t => t);
        return (client, shared, name => map.GetValueOrDefault(name));
    }

    private static Assembly HwidAssembly(string typeName, int length)
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName("HwidHarness_" + Guid.NewGuid().ToString("N")), AssemblyBuilderAccess.Run);
        var module = assembly.DefineDynamicModule("main");
        var type = module.DefineType(typeName, TypeAttributes.Public | TypeAttributes.Class);
        foreach (var methodName in new[] { "GetLegacy", "GetModern" })
        {
            var method = type.DefineMethod(methodName, MethodAttributes.Public, typeof(byte[]), Type.EmptyTypes);
            var il = method.GetILGenerator();
            il.Emit(OpCodes.Ldc_I4, length);
            il.Emit(OpCodes.Newarr, typeof(byte));
            for (var i = 0; i < length; i++)
            {
                il.Emit(OpCodes.Dup);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldc_I4, 0xAA);
                il.Emit(OpCodes.Stelem_I1);
            }

            il.Emit(OpCodes.Ret);
        }

        return type.CreateType()!.Assembly;
    }

    [Fact]
    public void Vpn_link_parses_vless_reality_and_hysteria2()
    {
        var vless = "vless://11111111-2222-3333-4444-555555555555@example.com:443?security=reality&sni=ya.ru&pbk=PUBKEY&sid=ab12&fp=chrome&flow=xtls-rprx-vision&type=tcp#Node";
        Assert.True(VpnLink.TryBuild(vless, out var outbound, out var error), error);
        Assert.Equal("vless", outbound!["type"]!.GetValue<string>());
        Assert.Equal("example.com", outbound["server"]!.GetValue<string>());
        Assert.Equal(443, outbound["server_port"]!.GetValue<int>());
        Assert.Equal("ya.ru", outbound["tls"]!["server_name"]!.GetValue<string>());
        Assert.Equal("PUBKEY", outbound["tls"]!["reality"]!["public_key"]!.GetValue<string>());
        Assert.Equal("xtls-rprx-vision", outbound["flow"]!.GetValue<string>());

        var hy2 = "hysteria2://secret@example.com:443?sni=example.com&insecure=1#H";
        Assert.True(VpnLink.TryBuild(hy2, out var hy, out var hyError), hyError);
        Assert.Equal("hysteria2", hy!["type"]!.GetValue<string>());
        Assert.True(hy["tls"]!["insecure"]!.GetValue<bool>());

        var ss = "ss://" + Convert.ToBase64String(Encoding.UTF8.GetBytes("aes-256-gcm:pass")) + "@example.com:8388#S";
        Assert.True(VpnLink.TryBuild(ss, out var ssOut, out var ssError), ssError);
        Assert.Equal("aes-256-gcm", ssOut!["method"]!.GetValue<string>());
        Assert.Equal("pass", ssOut["password"]!.GetValue<string>());

        Assert.False(VpnLink.TryBuild("ftp://example.com", out _, out var badScheme));
        Assert.NotNull(badScheme);
    }

    [Fact]
    public void Vpn_link_rejects_reality_without_public_key()
    {
        var link = "vless://11111111-2222-3333-4444-555555555555@example.com:443?security=reality&sni=ya.ru";
        Assert.False(VpnLink.TryBuild(link, out _, out var error));
        Assert.Contains("pbk", error!);
    }

    [Fact]
    public async Task Vpn_patch_stores_config_and_delete_clears_it()
    {
        var created = await Post("/v1/profiles", new { type = "guest", username = "Wg" });
        var id = created.GetProperty("id").GetGuid();

        var noConfig = await SendRaw(HttpMethod.Patch, "/v1/profiles/" + id, new { vpn = new { enabled = true } });
        Assert.Equal(HttpStatusCode.BadRequest, noConfig.Status);

        var bad = await SendRaw(HttpMethod.Patch, "/v1/profiles/" + id, new { vpn = new { config = "nope" } });
        Assert.Equal(HttpStatusCode.BadRequest, bad.Status);

        var config = """
            [Interface]
            PrivateKey = ERERERERERERERERERERERERERERERERERERERERERE=
            Address = 10.7.0.2/32

            [Peer]
            PublicKey = IiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiIiI=
            Endpoint = 203.0.113.5:51820
            AllowedIPs = 0.0.0.0/0
            """;
        var ok = await Send(HttpMethod.Patch, "/v1/profiles/" + id, new { vpn = new { enabled = true, config } });
        Assert.True(ok.GetProperty("vpnEnabled").GetBoolean());

        var list = await Get("/v1/profiles");
        var listed = list.EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == id);
        Assert.True(listed.GetProperty("hasVpn").GetBoolean());
        Assert.False(listed.TryGetProperty("vpnConfig", out _));

        var detail = await Get("/v1/profiles/" + id);
        Assert.True(detail.GetProperty("hasVpn").GetBoolean());
        Assert.False(detail.TryGetProperty("vpnConfig", out _));

        var cleared = await Send(HttpMethod.Delete, "/v1/profiles/" + id + "/vpn", new { });
        Assert.False(cleared.GetProperty("vpnEnabled").GetBoolean());
        Assert.False(cleared.GetProperty("hasVpn").GetBoolean());
    }

    [Fact]
    public async Task Socks5_probe_reads_udp_associate_reply_without_overreading()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var hello = new byte[3];
            await stream.ReadExactlyAsync(hello);
            await stream.WriteAsync(new byte[] { 0x05, 0x00 });
            var request = new byte[10];
            await stream.ReadExactlyAsync(request);
            await stream.WriteAsync(new byte[] { 0x05, 0x00, 0x00, 0x01, 127, 0, 0, 1, 0x1F, 0x90 });
            await Task.Delay(1000);
        });

        var proxy = new ProxySettings { Type = "socks5", Host = "127.0.0.1", Port = port, Enabled = true };
        var association = await Socks5Probe.AssociateAsync(proxy, CancellationToken.None);
        using (association)
        {
            Assert.Equal("127.0.0.1", association.Endpoint.Host);
            Assert.Equal(8080, association.Endpoint.Port);
        }

        await server;
    }

    [Fact]
    public void Proxy_tester_passes_credentials_out_of_band()
    {
        var proxy = new ProxySettings
        {
            Type = "socks5",
            Host = "203.0.113.9",
            Port = 1080,
            Username = "user",
            Password = "secret"
        };

        var web = ProxyTester.BuildProxy(proxy);
        Assert.Equal("socks5", web.Address!.Scheme);
        Assert.DoesNotContain("@", web.Address.Authority);
        Assert.Equal(1080, web.Address.Port);

        var credential = Assert.IsType<NetworkCredential>(web.Credentials);
        Assert.Equal("user", credential.UserName);
        Assert.Equal("secret", credential.Password);
    }

    [Fact]
    public void Proxy_tester_parses_ipwho_json_offline()
    {
        var ok = ProxyTester.ParseIpWho("""
            {"ip":"1.2.3.4","success":true,"country":"Netherlands","country_code":"NL","flag":{"img":"a.png","emoji":"🇳🇱"}}
            """);
        Assert.True(ok.Alive);
        Assert.Equal("1.2.3.4", ok.EgressIp);
        Assert.Equal("NL", ok.CountryCode);
        Assert.Equal("Netherlands", ok.Country);
        Assert.False(string.IsNullOrEmpty(ok.Flag));

        var failure = ProxyTester.ParseIpWho("""
            {"success":false,"message":"Invalid ip"}
            """);
        Assert.False(failure.Alive);
        Assert.Contains("Invalid ip", failure.Error);

        var broken = ProxyTester.ParseIpWho("not json at all");
        Assert.False(broken.Alive);
        Assert.NotNull(broken.Error);
    }

    [Fact]
    public async Task Launch_without_hwid_fails_closed()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-nohwid-" + Guid.NewGuid().ToString("N"));
        var store = new ProfileStore(dir);
        var guest = store.Add(ProfileTypes.Guest, "Leak");
        var snapshot = store.Find(guest.Id)!;
        snapshot.Hwid = null;
        store.SaveProfile(snapshot);
        var info = new FakeInfo { Info = new GameServerInfo { AuthMode = "Disabled", EngineVersion = "294.0.0" } };
        var runner = new FakeRunner();
        var sessions = new SessionManager(store, new FakeAuth(), info, runner, new FakeWindows());
        try
        {
            var ex = await Assert.ThrowsAsync<ApiException>(() =>
                sessions.StartAsync(guest.Id, "ss14://alpha.example", CancellationToken.None));
            Assert.Equal(409, ex.Status);
            Assert.Equal("hwid_missing", ex.Code);
            Assert.Empty(runner.Plans);
            Assert.Contains("HWID", sessions.Progress(guest.Id).Error);
        }
        finally
        {
            sessions.Dispose();
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task Launch_with_invalid_hwid_fails_closed()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-badhwid-" + Guid.NewGuid().ToString("N"));
        var store = new ProfileStore(dir);
        var guest = store.Add(ProfileTypes.Guest, "Broken");
        var model = (StoreModel)typeof(ProfileStore)
            .GetField("_model", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(store)!;
        model.Profiles.Single(p => p.Id == guest.Id).Hwid = "zz";
        var info = new FakeInfo { Info = new GameServerInfo { AuthMode = "Disabled", EngineVersion = "294.0.0" } };
        var runner = new FakeRunner();
        var sessions = new SessionManager(store, new FakeAuth(), info, runner, new FakeWindows());
        try
        {
            var ex = await Assert.ThrowsAsync<ApiException>(() =>
                sessions.StartAsync(guest.Id, "ss14://alpha.example", CancellationToken.None));
            Assert.Equal(409, ex.Status);
            Assert.Equal("hwid_invalid", ex.Code);
            Assert.Empty(runner.Plans);
        }
        finally
        {
            sessions.Dispose();
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    // Каталог читов во временной папке: сборка плана не должна читать реальный %LOCALAPPDATA%.
    private static CheatCatalog TempCheatCatalog()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-plan-" + Guid.NewGuid().ToString("N"));
        return new CheatCatalog(Path.Combine(dir, "cheats"), Path.Combine(dir, "patcher.json"));
    }

    [Fact]
    public void Launch_plan_always_sets_hwid_and_allow_hwid_env()
    {
        var hwid = Hwid.Generate();
        var profile = new Profile
        {
            Id = Guid.NewGuid(),
            Type = ProfileTypes.Guest,
            Username = "Spoof",
            Hwid = hwid
        };
        var info = new GameServerInfo { AuthMode = "Optional" };
        var plan = LaunchPlan.Build(profile, info, "ss14://alpha.example", DateTimeOffset.UtcNow, TempCheatCatalog());
        Assert.Equal(hwid, plan.Environment["WIZARD_HWID"]);
        Assert.Equal("1", plan.Environment["ROBUST_AUTH_ALLOW_HWID"]);
    }

    [Fact]
    public void Launch_plan_sets_allow_hwid_even_with_auth_disabled()
    {
        var hwid = Hwid.Generate();
        var profile = new Profile
        {
            Id = Guid.NewGuid(),
            Type = ProfileTypes.Guest,
            Username = "Spoof",
            Hwid = hwid
        };
        var plan = LaunchPlan.Build(profile, new GameServerInfo { AuthMode = "Disabled" }, "ss14://alpha.example", DateTimeOffset.UtcNow, TempCheatCatalog());
        Assert.Equal(hwid, plan.Environment["WIZARD_HWID"]);
        Assert.Equal("1", plan.Environment["ROBUST_AUTH_ALLOW_HWID"]);
        Assert.False(plan.Environment.ContainsKey("ROBUST_AUTH_TOKEN"));
    }

    [Fact]
    public void Launch_plan_patcher_off_sets_patch_env()
    {
        // Выключенный патч — это и HWID, и читы: профилю без патча HWID не нужен вовсе.
        var profile = new Profile
        {
            Id = Guid.NewGuid(),
            Type = ProfileTypes.Guest,
            Username = "Plain",
            Patcher = false
        };
        var plan = LaunchPlan.Build(profile, new GameServerInfo { AuthMode = "Disabled" },
            "ss14://alpha.example", DateTimeOffset.UtcNow, TempCheatCatalog());
        Assert.Equal("0", plan.Environment["WIZARD_PATCH"]);
        Assert.False(plan.Environment.ContainsKey("WIZARD_HWID"));
        Assert.False(plan.Environment.ContainsKey("ROBUST_AUTH_ALLOW_HWID"));
    }

    [Fact]
    public void Launch_plan_patcher_on_sets_patch_env()
    {
        var profile = new Profile
        {
            Id = Guid.NewGuid(),
            Type = ProfileTypes.Guest,
            Username = "Spoof",
            Hwid = Hwid.Generate()
        };
        var plan = LaunchPlan.Build(profile, new GameServerInfo { AuthMode = "Disabled" },
            "ss14://alpha.example", DateTimeOffset.UtcNow, TempCheatCatalog());
        Assert.Equal("1", plan.Environment["WIZARD_PATCH"]);
    }

    [Fact]
    public void Launch_plan_carries_the_window_id_through_the_connect_rewrite()
    {
        var profile = new Profile
        {
            Id = Guid.NewGuid(),
            Type = ProfileTypes.Guest,
            Username = "Window",
            Hwid = Hwid.Generate()
        };
        var plan = LaunchPlan.Build(profile, new GameServerInfo { AuthMode = "Disabled" },
            "ss14://alpha.example", DateTimeOffset.UtcNow, TempCheatCatalog());

        Assert.Equal(plan.WindowId.ToString("N"), plan.Environment["WIZARD_WINDOW_ID"]);
        // Родитель и профиль остаются на месте — окно только добавляется.
        Assert.Equal(profile.Id.ToString("N"), plan.Environment["WIZARD_PROFILE_ID"]);

        var relayed = plan.WithConnectAddress("udp://127.0.0.1:12345");
        Assert.Equal(plan.WindowId, relayed.WindowId);
    }

    [Fact]
    public void Loader_skips_hwid_patch_when_profile_disabled()
    {
        // Без патча даже сборка без нужных типов не мешает старту: HwidPatch.Apply не зовётся.
        var log = new List<string>();
        WithHwidEnv(null, () => WithPatchEnv("0", () =>
        {
            var code = LoaderHost.PatchStage(typeof(CheatCatalog).Assembly, _ => null, log.Add,
                Path.Combine(_dir, "loader.log"), Guid.NewGuid());
            Assert.Null(code.Exit);
            Assert.Null(code.Patch);
        }));
        Assert.Contains(log, line => line.Contains("WIZARD_PATCH=0"));
    }

    [Fact]
    public void Loader_fails_closed_when_patch_is_on_but_incomplete()
    {
        var log = new List<string>();
        var windowId = Guid.NewGuid();
        try
        {
            WithHwidEnv(Hwid.Generate(), () => WithPatchEnv("1", () =>
            {
                var code = LoaderHost.PatchStage(typeof(CheatCatalog).Assembly, _ => null, log.Add,
                    Path.Combine(_dir, "loader.log"), windowId);
                Assert.Equal(LoaderHost.PatchFailureExitCode, code.Exit);
                Assert.NotNull(code.Patch);

                // Неполный патч доезжает до маркера: 0 из 4, а не «ok».
                var marker = PatchStatus.Read(windowId);
                Assert.NotNull(marker);
                Assert.Equal($"0/{HwidPatch.RequiredSites.Length}", marker!.Hooks);
                Assert.Equal("changed", marker.Integrity);
                Assert.Equal("HWID не пропатчен", marker.Reason);
            }));
        }
        finally
        {
            File.Delete(PatchStatus.Path(windowId));
        }
    }

    private static HwidPatch.HwidPatchResult FullPatch() =>
        new("00", HwidPatch.RequiredSites
            .Select(site => new HwidPatch.HwidPatchSite(site.TypeName, site.Method, true, null))
            .ToList());

    private static void WithPatchEnv(string? value, Action body)
    {
        var previous = Environment.GetEnvironmentVariable("WIZARD_PATCH");
        Environment.SetEnvironmentVariable("WIZARD_PATCH", value);
        try { body(); }
        finally { Environment.SetEnvironmentVariable("WIZARD_PATCH", previous); }
    }

    [Fact]
    public async Task Patch_failure_exit_code_is_detected()
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 5")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        })!;

        var ex = await Assert.ThrowsAsync<ApiException>(() =>
            RealSessionRunner.EnsurePatchAppliedAsync(process, TimeSpan.FromSeconds(5), CancellationToken.None));
        Assert.Equal(500, ex.Status);
        Assert.Equal("hwid_patch_failed", ex.Code);
        Assert.Contains("patcher.log", ex.Message);
    }

    [Fact]
    public async Task Running_child_passes_the_patch_gate()
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 30 > nul")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        })!;
        try
        {
            await RealSessionRunner.EnsurePatchAppliedAsync(process, TimeSpan.FromMilliseconds(400), CancellationToken.None);
            Assert.False(process.HasExited);
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
    }

    [Fact]
    public void Patch_failure_exit_code_is_five()
    {
        Assert.Equal(5, LoaderHost.PatchFailureExitCode);
        Assert.NotEqual(3, LoaderHost.PatchFailureExitCode);
    }

    [Fact]
    public void Launch_plan_sets_proxy_env_and_hides_it_when_disabled()
    {
        var now = DateTimeOffset.UtcNow;
        var profile = new Profile
        {
            Id = Guid.NewGuid(),
            Type = ProfileTypes.Guest,
            Username = "Via",
            Hwid = Hwid.Generate(),
            Proxy = new ProxySettings { Type = "socks5", Host = "10.0.0.1", Port = 1080, Username = "user", Password = "pass", Enabled = true }
        };
        var info = new GameServerInfo { AuthMode = "Disabled" };
        var plan = LaunchPlan.Build(profile, info, "ss14://alpha.example", now, TempCheatCatalog());
        Assert.Equal("socks5://user:pass@10.0.0.1:1080", plan.Environment["HTTP_PROXY"]);
        Assert.Equal("socks5://user:pass@10.0.0.1:1080", plan.Environment["HTTPS_PROXY"]);
        Assert.Equal("socks5://user:pass@10.0.0.1:1080", plan.Environment["ALL_PROXY"]);
        Assert.Equal("127.0.0.1,localhost", plan.Environment["NO_PROXY"]);

        profile.Proxy.Enabled = false;
        var plain = LaunchPlan.Build(profile, info, "ss14://alpha.example", now, TempCheatCatalog());
        Assert.False(plain.Environment.ContainsKey("HTTP_PROXY"));
        Assert.False(plain.Environment.ContainsKey("NO_PROXY"));
    }

    [Fact]
    public void Udp_framing_builds_and_parses_ipv4()
    {
        var packet = UdpRelay.BuildPacket(IPAddress.Parse("203.0.113.5"), 27015, new byte[] { 0xAB, 0xCD });
        // 4 байта заголовка + 4 адрес + 2 порт + 2 payload
        Assert.Equal(12, packet.Length);
        Assert.Equal(new byte[] { 0, 0, 0, 1 }, packet[..4]);
        Assert.Equal(new byte[] { 203, 0, 113, 5 }, packet[4..8]);
        Assert.Equal(27015, (packet[8] << 8) | packet[9]);
        Assert.Equal(new byte[] { 0xAB, 0xCD }, packet[10..]);

        var ok = UdpRelay.TryParsePacket(packet, out var source, out var port, out var payload);
        Assert.True(ok);
        Assert.Equal(IPAddress.Parse("203.0.113.5"), source);
        Assert.Equal(27015, port);
        Assert.Equal(new byte[] { 0xAB, 0xCD }, payload.ToArray());
    }

    [Fact]
    public void Udp_framing_builds_and_parses_ipv6()
    {
        var packet = UdpRelay.BuildPacket(IPAddress.IPv6Loopback, 4242, new byte[] { 9 });
        Assert.Equal(23, packet.Length);
        Assert.Equal(new byte[] { 0, 0, 0, 4 }, packet[..4]);

        var ok = UdpRelay.TryParsePacket(packet, out var source, out var port, out var payload);
        Assert.True(ok);
        Assert.Equal(IPAddress.IPv6Loopback, source);
        Assert.Equal(4242, port);
        Assert.Equal(new byte[] { 9 }, payload.ToArray());
    }

    [Fact]
    public void Udp_framing_rejects_frag_and_trimmed_header()
    {
        var packet = UdpRelay.BuildPacket(IPAddress.Parse("10.0.0.1"), 5555, new byte[] { 7 });

        packet[2] = 1; // FRAG != 0 — фрагментацию не поддерживаем
        Assert.False(UdpRelay.TryParsePacket(packet, out _, out _, out _));

        packet[1] = 1; // сломан RSV
        Assert.False(UdpRelay.TryParsePacket(packet, out _, out _, out _));

        packet[1] = 0;
        packet[2] = 0;
        Assert.False(UdpRelay.TryParsePacket(packet[..3], out _, out _, out _));      // короче заголовка
        Assert.False(UdpRelay.TryParsePacket(packet[..9], out _, out _, out _));     // адрес/порт обрезаны
        Assert.True(UdpRelay.TryParsePacket(packet[..10], out _, out _, out _));     // пустой payload — валидно
        Assert.False(UdpRelay.TryParsePacket([0, 0, 0, 9, 1, 2, 3, 4, 0, 0], out _, out _, out _)); // неизвестный ATYP
    }

    [Fact]
    public void Udp_framing_builds_and_parses_domain()
    {
        var packet = UdpRelay.BuildPacket("example.com", 25001, new byte[] { 0x11, 0x22 });
        Assert.Equal(20, packet.Length); // заголовок с ATYP 3 длиннее на байт длины
        Assert.Equal(0x03, packet[3]); // ATYP domain
        Assert.Equal(11, packet[4]);
        Assert.Equal("example.com", Encoding.ASCII.GetString(packet[5..16]));
        Assert.Equal(25001, (packet[16] << 8) | packet[17]);
        Assert.Equal(new byte[] { 0x11, 0x22 }, packet[18..]);

        var ok = UdpRelay.TryParsePacket(packet, out var source, out var host, out var port, out var payload);
        Assert.True(ok);
        Assert.Null(source);
        Assert.Equal("example.com", host);
        Assert.Equal(25001, port);
        Assert.Equal(new byte[] { 0x11, 0x22 }, payload.ToArray());

        // IP-only перегрузка домен не выражает: это не ложный «битый пакет»
        Assert.False(UdpRelay.TryParsePacket(packet, out _, out _, out _));

        Assert.Throws<ArgumentException>(() => UdpRelay.BuildPacket(new string('a', 256), 1, new byte[] { 1 }));
    }

    [Fact]
    public void WithConnectAddress_replaces_a_single_argument()
    {
        var plan = new LaunchPlan
        {
            WindowId = Guid.NewGuid(),
            ConnectAddress = "udp://alpha.example:1212",
            Arguments = ["--username", "Via", "--connect-address", "udp://alpha.example:1212", "--ss14-address", "ss14://alpha.example"],
            Environment = new Dictionary<string, string>(StringComparer.Ordinal)
        };

        var swapped = plan.WithConnectAddress("udp://127.0.0.1:5000");

        Assert.Equal("udp://127.0.0.1:5000", swapped.ConnectAddress);
        Assert.Equal(
            new[] { "--username", "Via", "--connect-address", "udp://127.0.0.1:5000", "--ss14-address", "ss14://alpha.example" },
            swapped.Arguments);
        Assert.Equal(1, swapped.Arguments.Count(argument => argument == "udp://127.0.0.1:5000"));
        // Флагов тут три: --username, --connect-address, --ss14-address.
        Assert.Equal(3, swapped.Arguments.Count(argument => argument.StartsWith("--")));

        // Оригинальный план не изменился.
        Assert.Equal("udp://alpha.example:1212", plan.ConnectAddress);
        Assert.DoesNotContain("udp://127.0.0.1:5000", plan.Arguments);
    }

    public void Dispose()
    {
        _http.Dispose();
        _host.Dispose();
        foreach (var process in _runner.Processes)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (Exception)
            {
                // The test process may already have exited.
            }
        }

        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // A profile file can still be closing.
        }
    }

    private async Task<JsonElement> Get(string path) => (await SendRaw(HttpMethod.Get, path, null)).Body;

    private async Task<JsonElement> Post(string path, object body)
    {
        var response = await SendRaw(HttpMethod.Post, path, body);
        Assert.True(response.Status is HttpStatusCode.OK or HttpStatusCode.NoContent, response.Body.GetRawText());
        return response.Body;
    }

    private async Task<JsonElement> Send(HttpMethod method, string path, object body)
    {
        var response = await SendRaw(method, path, body);
        Assert.Equal(HttpStatusCode.OK, response.Status);
        return response.Body;
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> SendRaw(HttpMethod method, string path, object? body)
    {
        var request = new HttpRequestMessage(method, path);
        if (body != null)
        {
            // Как fetch() в лаунчере: длина известна заранее, без chunked.
            var json = JsonSerializer.Serialize(body);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }
        using var response = await _http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "null" : text);
        return (response.StatusCode, doc.RootElement.Clone());
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(HttpClient client, Action<HttpRequestMessage> configure)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/v1/profiles");
        configure(request);
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "null" : text);
        return (response.StatusCode, doc.RootElement.Clone());
    }

    private sealed class UnseekableStream : Stream
    {
        private readonly Stream _inner;
        public UnseekableStream(Stream inner) => _inner = inner;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private string PlaceCheat(string id)
    {
        var folder = Path.Combine(_dir, "cheats");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, id + ".dll");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "HelloPlugin.dll"), path, overwrite: true);
        return path;
    }

    private void PinCheat(string id) =>
        _host.Store.Cheats.Save(_host.Store.Cheats.Pin(_host.Store.Cheats.Load(), id));

    private async Task<string> CheatState(string id)
    {
        var body = await Get("/v1/patcher/dlls");
        return body.GetProperty("entries").EnumerateArray()
            .Single(e => e.GetProperty("id").GetString() == id)
            .GetProperty("state").GetString()!;
    }

    [Fact]
    public async Task Dlls_reports_changed_state()
    {
        // Пустой v2-файл: файла нет в пинах, но пин больше не гейт — состояние «ok».
        _host.Store.Cheats.Save(new CheatSettings(null, [], true, new Dictionary<string, string>()));
        var path = PlaceCheat("alpha");
        Assert.Equal("ok", await CheatState("alpha"));

        PinCheat("alpha");
        Assert.Equal("ok", await CheatState("alpha"));

        File.AppendAllText(path, "tampered");

        Assert.Equal("changed", await CheatState("alpha"));
    }

    [Fact]
    public async Task Pin_updates_state_to_ok()
    {
        var path = PlaceCheat("alpha");
        PinCheat("alpha");
        File.AppendAllText(path, "tampered");
        Assert.Equal("changed", await CheatState("alpha"));

        await Send(HttpMethod.Post, "/v1/patcher/pin", new { id = "alpha" });

        Assert.Equal("ok", await CheatState("alpha"));
    }

    [Fact]
    public async Task Dlls_reports_broken_folder_instead_of_500()
    {
        // Папка читов подменена файлом: Directory.CreateDirectory падает IOException.
        var folder = _host.Store.Cheats.Folder;
        Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
        File.WriteAllText(folder, "not a folder");

        var body = await Get("/v1/patcher/dlls");

        Assert.Empty(body.GetProperty("entries").EnumerateArray());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("broken").GetString()));
    }

    [Fact]
    public async Task Pin_unknown_id_returns_404()
    {
        var unknown = await SendRaw(HttpMethod.Post, "/v1/patcher/pin", new { id = "ghost" });
        Assert.Equal(HttpStatusCode.NotFound, unknown.Status);
        Assert.Equal("not_found", unknown.Body.GetProperty("error").GetString());

        // Не строка — тот же 404, а не 500.
        var numeric = await SendRaw(HttpMethod.Post, "/v1/patcher/pin", new { id = 5 });
        Assert.Equal(HttpStatusCode.NotFound, numeric.Status);
    }

    [Fact]
    public async Task Pin_without_body_returns_400()
    {
        var response = await SendRaw(HttpMethod.Post, "/v1/patcher/pin", null);
        Assert.Equal(HttpStatusCode.BadRequest, response.Status);
        Assert.Equal("bad_request", response.Body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Master_wrong_type_returns_400()
    {
        var response = await SendRaw(HttpMethod.Post, "/v1/patcher/master", new { enabled = "true" });
        Assert.Equal(HttpStatusCode.BadRequest, response.Status);
        Assert.Equal("bad_request", response.Body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Pin_returns_hash_of_the_file_it_pinned()
    {
        var path = PlaceCheat("alpha");

        var response = await Send(HttpMethod.Post, "/v1/patcher/pin", new { id = "alpha" });

        Assert.Equal("alpha", response.GetProperty("id").GetString());
        Assert.Equal(CheatCatalog.HashOf(path), response.GetProperty("sha256").GetString());
        Assert.True(response.GetProperty("saved").GetBoolean());
    }

    [Fact]
    public async Task Master_round_trip()
    {
        await Send(HttpMethod.Post, "/v1/patcher/master", new { enabled = false });
        Assert.False((await Get("/v1/patcher/master")).GetProperty("master").GetBoolean());

        await Send(HttpMethod.Post, "/v1/patcher/master", new { enabled = true });
        Assert.True((await Get("/v1/patcher/master")).GetProperty("master").GetBoolean());
    }

    [Fact]
    public async Task Session_reports_patch_summary()
    {
        var guest = await Post("/v1/profiles", new { type = "guest", username = "Status" });
        var id = guest.GetProperty("id").GetGuid();
        var windowId = Guid.Empty;
        try
        {
            await Post("/v1/sessions", new { profileId = id, address = "ss14://alpha.example" });
            windowId = (await Get("/v1/sessions")).EnumerateArray().Single().GetProperty("windowId").GetGuid();

            // Маркер пишет загрузчик (Production-путь WriteMarker), а не сам тест.
            LoaderHost.WriteMarker(windowId, FullPatch(), false, new CheatLoadResult([], 2, 0, null, "ok"));

            var sessions = await Get("/v1/sessions");
            var patch = sessions.EnumerateArray().Single().GetProperty("patch");

            Assert.Equal("4/4", patch.GetProperty("hooks").GetString());
            Assert.Equal(2, patch.GetProperty("cheats").GetInt32());
            Assert.Equal("ok", patch.GetProperty("integrity").GetString());
        }
        finally
        {
            await SendRaw(HttpMethod.Delete, "/v1/sessions/" + windowId, null);
            File.Delete(PatchStatus.Path(windowId));
        }
    }

    [Fact]
    public async Task Session_reads_a_marker_left_by_an_older_loader()
    {
        // Старый загрузчик писал маркер на профиль: окно без своего файла обязано его видеть.
        var guest = await Post("/v1/profiles", new { type = "guest", username = "Legacy" });
        var id = guest.GetProperty("id").GetGuid();
        var windowId = Guid.Empty;
        try
        {
            await Post("/v1/sessions", new { profileId = id, address = "ss14://alpha.example" });
            windowId = (await Get("/v1/sessions")).EnumerateArray().Single().GetProperty("windowId").GetGuid();
            PatchStatus.Write(id, 3, 4, 0, "changed", 1, "пропущено 1: нет файла (1)");

            var patch = (await Get("/v1/sessions")).EnumerateArray().Single().GetProperty("patch");

            Assert.Equal("3/4", patch.GetProperty("hooks").GetString());
            Assert.Equal("changed", patch.GetProperty("integrity").GetString());
        }
        finally
        {
            await SendRaw(HttpMethod.Delete, "/v1/sessions/" + windowId, null);
            File.Delete(PatchStatus.Path(id));
        }
    }

    [Fact]
    public async Task Two_windows_on_one_profile_keep_their_own_marker()
    {
        // Один профиль, два сервера: окна разрешены, и маркер второго не должен переписать первый.
        var guest = await Post("/v1/profiles", new { type = "guest", username = "Twin" });
        var id = guest.GetProperty("id").GetGuid();
        try
        {
            await Post("/v1/sessions", new { profileId = id, address = "ss14://alpha.example" });
            await Post("/v1/sessions", new { profileId = id, address = "ss14://beta.example" });

            var rows = (await Get("/v1/sessions")).EnumerateArray().ToList();
            Assert.Equal(2, rows.Count);
            var windows = rows.Select(row => row.GetProperty("windowId").GetGuid()).ToList();
            Assert.Equal(2, windows.Distinct().Count());

            // Каждое окно пишет своё: числа не должны перемешаться.
            LoaderHost.WriteMarker(windows[0], FullPatch(), false, new CheatLoadResult([], 2, 0, null, "ok"));
            LoaderHost.WriteMarker(windows[1], FullPatch(), false,
                new CheatLoadResult([], 1, 1, "пропущено 1: нет файла (1)", "changed"));

            var after = (await Get("/v1/sessions")).EnumerateArray()
                .ToDictionary(row => row.GetProperty("windowId").GetGuid(), row => row.GetProperty("patch"));

            Assert.Equal(2, after[windows[0]].GetProperty("cheats").GetInt32());
            Assert.Equal("ok", after[windows[0]].GetProperty("integrity").GetString());
            Assert.Equal(1, after[windows[1]].GetProperty("cheats").GetInt32());
            Assert.Equal("changed", after[windows[1]].GetProperty("integrity").GetString());

            foreach (var window in windows)
            {
                await SendRaw(HttpMethod.Delete, "/v1/sessions/" + window, null);
                File.Delete(PatchStatus.Path(window));
            }
        }
        finally
        {
            foreach (var row in (await Get("/v1/sessions")).EnumerateArray())
                File.Delete(PatchStatus.Path(row.GetProperty("windowId").GetGuid()));
        }
    }

    [Fact]
    public async Task Session_with_patch_off_reports_off_not_unknown()
    {
        // Выключенный профилем патч — это не unknown и не 0/0: строку красим нейтрально.
        var guest = await Post("/v1/profiles", new { type = "guest", username = "Off" });
        var id = guest.GetProperty("id").GetGuid();
        await Send(HttpMethod.Patch, "/v1/profiles/" + id, new { patcher = false });
        var windowId = Guid.Empty;
        try
        {
            await Post("/v1/sessions", new { profileId = id, address = "ss14://alpha.example" });
            windowId = (await Get("/v1/sessions")).EnumerateArray().Single().GetProperty("windowId").GetGuid();
            LoaderHost.WriteMarker(windowId, null, true, null);

            var patch = (await Get("/v1/sessions")).EnumerateArray().Single().GetProperty("patch");

            Assert.Equal("off", patch.GetProperty("hooks").GetString());
            Assert.Equal("skipped", patch.GetProperty("integrity").GetString());
            Assert.Equal(0, patch.GetProperty("cheats").GetInt32());
        }
        finally
        {
            await SendRaw(HttpMethod.Delete, "/v1/sessions/" + windowId, null);
            File.Delete(PatchStatus.Path(windowId));
        }
    }

    [Fact]
    public async Task Session_without_marker_reports_unknown()
    {
        var guest = await Post("/v1/profiles", new { type = "guest", username = "NoMark" });
        var id = guest.GetProperty("id").GetGuid();
        var windowId = Guid.Empty;
        try
        {
            await Post("/v1/sessions", new { profileId = id, address = "ss14://alpha.example" });
            windowId = (await Get("/v1/sessions")).EnumerateArray().Single().GetProperty("windowId").GetGuid();

            var sessions = await Get("/v1/sessions");
            var patch = sessions.EnumerateArray().Single().GetProperty("patch");

            Assert.Equal("unknown", patch.GetProperty("integrity").GetString());
            Assert.Equal("unknown", patch.GetProperty("hooks").GetString());
        }
        finally
        {
            await SendRaw(HttpMethod.Delete, "/v1/sessions/" + windowId, null);
            File.Delete(PatchStatus.Path(windowId));
        }
    }

    [Fact]
    public async Task Preflight_scope_survives_caller_after_return()
    {
        var tunnel = new TrackingTunnel();
        var fake = new FakePreflight
        {
            Result = new PreflightResult
            {
                Status = new ProxyStatus { Alive = true, EgressIp = "203.0.113.9" },
                Tunnel = tunnel,
                LocalProxy = new ProxySettings { Type = "socks5", Host = "127.0.0.1", Port = 1080, Enabled = true }
            }
        };
        var profile = new Profile { EgressType = EgressTypes.Wireguard, VpnConfig = "wireguard://x" };

        var result = await fake.CheckAsync(profile, CancellationToken.None);

        // Preflight вышел, а туннель жив: его гасит тот, кому он передан.
        Assert.NotNull(result);
        Assert.False(tunnel.Disposed);
        Assert.Equal(1080, result!.LocalProxy!.Port);

        await result.DisposeAsync();
        Assert.True(tunnel.Disposed);
    }

    [Fact]
    public async Task Preflight_scope_is_disposed_on_failure()
    {
        // Запуск падает после preflight: туннель не должен остаться жить.
        var tunnel = new TrackingTunnel();
        var fake = new FakePreflight
        {
            Result = new PreflightResult
            {
                Status = new ProxyStatus { Alive = true, EgressIp = "203.0.113.9" },
                Tunnel = tunnel
            }
        };
        var profile = await Post("/v1/profiles", new { type = "guest", username = "Tunnel" });
        var id = profile.GetProperty("id").GetGuid();
        var preflight = new SessionManager(_host.Store, _auth, _info, new ThrowingRunner(), _windows, preflight: fake);

        await Assert.ThrowsAnyAsync<Exception>(() =>
            preflight.StartAsync(id, "ss14://alpha.example", CancellationToken.None));

        Assert.True(tunnel.Disposed);
        preflight.Dispose();
    }

    private sealed class ThrowingRunner : ISessionRunner
    {
        public Task<Process> StartAsync(Profile profile, GameServerInfo info, LaunchPlan plan, string address,
            Action<string> progress, CancellationToken cancellationToken, PreflightResult? preflight = null) =>
            throw new ApiException(500, "client_start_failed", "нет процесса");
    }

    [Fact]
    public async Task Launch_refreshes_the_token_even_when_it_is_not_near_expiry()
    {
        // Токен может быть отозван сервером (вход в другом лаунчере), а ExpireTime этого не знает.
        var runner = new FakeRunner();
        var sessions = new SessionManager(_host.Store, _auth, _info, runner, _windows);
        var profile = _host.Store.Add("wizard", "Refresh");
        _host.Store.SetToken(profile.Id, "stale-token");
        _auth.RefreshResult = new AuthLogin("fresh-token", "", Guid.Empty, DateTimeOffset.UtcNow.AddDays(30));

        await sessions.StartAsync(profile.Id, "ss14://alpha.example", CancellationToken.None);

        Assert.Equal(1, _auth.RefreshCalls);
        Assert.Equal("fresh-token", runner.Plans[0].Environment["ROBUST_AUTH_TOKEN"]);
        Assert.Equal("fresh-token", _host.Store.Find(profile.Id)!.Token);
        sessions.Dispose();
    }

    [Fact]
    public async Task Launch_clears_a_revoked_token_instead_of_passing_it_to_the_game()
    {
        var runner = new FakeRunner();
        var sessions = new SessionManager(_host.Store, _auth, _info, runner, _windows);
        var profile = _host.Store.Add("wizard", "Revoked");
        _host.Store.SetToken(profile.Id, "revoked-token");
        _auth.RefreshResult = null;

        var ex = await Assert.ThrowsAsync<ApiException>(() =>
            sessions.StartAsync(profile.Id, "ss14://alpha.example", CancellationToken.None));

        Assert.Equal(409, ex.Status);
        Assert.Equal("incompatible", ex.Code);
        Assert.Null(_host.Store.Find(profile.Id)!.Token);
        sessions.Dispose();
    }

    [Fact]
    public async Task Info_uses_profile_egress()
    {
        // Прокси-профиль: /info обязан уйти через тот же socks5, что игра, а не напрямую.
        var fake = new FakePreflight
        {
            Result = new PreflightResult
            {
                Status = new ProxyStatus { Alive = true, EgressIp = "203.0.113.9" },
                LocalProxy = new ProxySettings { Type = "socks5", Host = "127.0.0.1", Port = 1080, Enabled = true }
            }
        };
        var sessions = new SessionManager(_host.Store, _auth, _info, new FakeRunner(), _windows, preflight: fake);
        var profile = _host.Store.Add("guest", "Egress");
        _host.Store.SetEgress(profile.Id, EgressTypes.Socks5,
            new ProxySettings { Type = "socks5", Host = "10.0.0.1", Port = 1080, Enabled = true }, null);

        await sessions.StartAsync(profile.Id, "ss14://alpha.example", CancellationToken.None);

        Assert.NotNull(_info.LastClient);
        var proxy = Assert.IsAssignableFrom<WebProxy>(
            SessionManager.EgressProxy(fake.Result, profile));
        Assert.Contains("127.0.0.1:1080", proxy.Address!.ToString());
        sessions.Dispose();
    }

    [Fact]
    public async Task Content_download_uses_profile_egress()
    {
        // План несёт тот же клиент: движок и контент качаются через выход, а не напрямую.
        var fake = new FakePreflight
        {
            Result = new PreflightResult
            {
                Status = new ProxyStatus { Alive = true, EgressIp = "203.0.113.9" },
                LocalProxy = new ProxySettings { Type = "socks5", Host = "127.0.0.1", Port = 1081, Enabled = true }
            }
        };
        var runner = new FakeRunner();
        var sessions = new SessionManager(_host.Store, _auth, _info, runner, _windows, preflight: fake);
        var profile = _host.Store.Add("guest", "Egress2");
        _host.Store.SetEgress(profile.Id, EgressTypes.Socks5,
            new ProxySettings { Type = "socks5", Host = "10.0.0.1", Port = 1080, Enabled = true }, null);

        await sessions.StartAsync(profile.Id, "ss14://alpha.example", CancellationToken.None);

        var plan = Assert.Single(runner.Plans);
        Assert.NotNull(plan.EgressClient);
        Assert.Same(_info.LastClient, plan.EgressClient);
        sessions.Dispose();
    }

    [Fact]
    public async Task Egress_patch_during_launch_survives_token_refresh()
    {
        var auth = new FakeAuth { RefreshDelayMs = 400 };
        var info = new FakeInfo();
        var runner = new FakeRunner();
        var sessions = new SessionManager(_host.Store, auth, info, runner, _windows);
        var profile = _host.Store.Add(ProfileTypes.Wizard, "Race");
        _host.Store.SetToken(profile.Id, "old-token-value");
        _host.Store.SetEgress(profile.Id, EgressTypes.Socks5,
            new ProxySettings { Type = "socks5", Host = "10.0.0.1", Port = 1080, Enabled = true }, null);

        auth.OnRefresh = () =>
        {
            _host.Store.SetEgress(profile.Id, EgressTypes.Socks5,
                new ProxySettings { Type = "socks5", Host = "10.0.0.9", Port = 1080, Enabled = true }, null);
        };

        await sessions.StartAsync(profile.Id, "ss14://alpha.example", CancellationToken.None);

        var saved = _host.Store.Find(profile.Id)!;
        Assert.Equal("10.0.0.9", saved.Proxy!.Host);
        Assert.Equal("refreshed-token", saved.Token);
        Assert.Equal(1, auth.RefreshCalls);
        sessions.Dispose();
    }

    [Fact]
    public async Task Stop_during_launch_keeps_gate()
    {
        var info = new FakeInfo { DelayMs = 400 };
        var runner = new FakeRunner();
        var sessions = new SessionManager(_host.Store, _auth, info, runner, _windows);
        var profile = _host.Store.Add(ProfileTypes.Guest, "StopRace");

        var start = sessions.StartAsync(profile.Id, "ss14://alpha.example", CancellationToken.None);
        await Task.Delay(80);
        sessions.StopProfile(profile.Id);
        var second = sessions.StartAsync(profile.Id, "ss14://alpha.example", CancellationToken.None);

        await start;
        var busy = await Assert.ThrowsAsync<ApiException>(() => second);
        Assert.Equal("profile_busy", busy.Code);
        Assert.Single(runner.Plans);
        sessions.Dispose();
    }

    [Fact]
    public async Task Info_times_out_after_info_timeout()
    {
        var info = new ServerInfoSource(new HttpClient(new HangHandler()) { Timeout = Timeout.InfiniteTimeSpan });
        var started = DateTimeOffset.UtcNow;
        var seconds = (int)ServerInfoSource.InfoTimeout.TotalSeconds;

        var ex = await Assert.ThrowsAsync<ApiException>(() =>
            info.GetInfoAsync("ss14://alpha.example", CancellationToken.None));

        Assert.Equal(502, ex.Status);
        Assert.Contains($"{seconds} секунд", ex.Message);
        Assert.InRange((DateTimeOffset.UtcNow - started).TotalSeconds, seconds - 1, seconds + 8);
    }

    [Fact]
    public void Transfer_progress_always_shows_speed_and_remaining()
    {
        var line = ContentCache.FormatTransferProgress(
            "клиент", filesDone: 576, filesTotal: 1626, done: 128 * 1024 * 1024, total: null, bytesPerSec: 2.4 * 1024 * 1024);
        Assert.Contains("576/1626", line);
        Assert.Contains("МБ/с", line);
        Assert.Contains("осталось ~", line);

        var zip = ContentCache.FormatTransferProgress(
            "движок", filesDone: null, filesTotal: null, done: 50 * 1024 * 1024, total: 200L * 1024 * 1024, bytesPerSec: 10 * 1024 * 1024);
        Assert.Contains("50.00 МБ/200.00 МБ", zip);
        Assert.Contains("осталось 150.00 МБ", zip);
        Assert.Equal("1.5 КБ", ContentCache.FormatBytes(1536));
    }

    [Fact]
    public async Task Info_network_failure_is_502_not_internal()
    {
        // Отказ соединения раньше уходил 500 «Внутренняя ошибка лаунчера».
        var info = new ServerInfoSource(new HttpClient(new ThrowHandler()));

        var ex = await Assert.ThrowsAsync<ApiException>(() =>
            info.GetInfoAsync("ss14://alpha.example", CancellationToken.None));

        Assert.Equal(502, ex.Status);
        Assert.Equal("server_unreachable", ex.Code);
    }

    [Fact]
    public void Info_refused_message_is_russian_offline_hint()
    {
        var shaped = new HttpRequestException("Connection refused (203.0.113.5:1212)");
        var line = ServerInfoSource.DescribeInfoNetworkFailure(shaped);
        Assert.Contains("порт закрыт", line);
        Assert.DoesNotContain("An error occurred while sending", line);
    }

    [Fact]
    public void Info_generic_send_failure_is_russian_offline_hint()
    {
        // Windows wrapper without «refused» in the outer text — common for closed :1212.
        var wrapped = new HttpRequestException(
            "An error occurred while sending the request.",
            new System.Net.Sockets.SocketException(10061));
        var line = ServerInfoSource.DescribeInfoNetworkFailure(wrapped);
        Assert.Contains("порт закрыт", line);
        Assert.DoesNotContain("An error occurred while sending", line);
    }

    [Fact]
    public async Task Info_non_json_response_is_502_not_internal()
    {
        var info = new ServerInfoSource(new HttpClient(new HtmlHandler()));

        var ex = await Assert.ThrowsAsync<ApiException>(() =>
            info.GetInfoAsync("ss14://alpha.example", CancellationToken.None));

        Assert.Equal(502, ex.Status);
        Assert.Equal("server_unreachable", ex.Code);
    }

    private sealed class HangHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException();
        }
    }

    [Fact]
    public void Egress_proxy_follows_a_http_proxy_without_preflight()
    {
        // skip-check или preflight без результата: лаунчер всё равно обязан идти выходом профиля.
        var profile = new Profile
        {
            Proxy = new ProxySettings { Type = "http", Host = "10.0.0.5", Port = 3128, Enabled = true }
        };

        var proxy = Assert.IsAssignableFrom<WebProxy>(SessionManager.EgressProxy(null, profile));

        Assert.Contains("10.0.0.5:3128", proxy.Address!.ToString());
        Assert.StartsWith("http://", proxy.Address!.ToString());
    }

    [Fact]
    public void Egress_proxy_is_null_without_any_exit()
    {
        Assert.Null(SessionManager.EgressProxy(null, new Profile()));
        Assert.Null(SessionManager.EgressProxy(null, new Profile
        {
            Proxy = new ProxySettings { Type = "http", Host = "10.0.0.5", Port = 3128, Enabled = false }
        }));
    }

    [Fact]
    public void Preflight_tunnel_is_handed_over_only_once()
    {
        var tunnel = new TrackingTunnel();
        var result = new PreflightResult { Status = new ProxyStatus(), Tunnel = tunnel };

        Assert.Same(tunnel, result.Take());
        Assert.Null(result.Take());
        Assert.True(result.Taken);
    }

    [Fact]
    public void Launch_plan_env_carries_proxy_credentials_and_no_proxy()
    {
        var profile = new Profile
        {
            Id = Guid.NewGuid(),
            Type = ProfileTypes.Guest,
            Username = "Cred",
            Hwid = Hwid.Generate(),
            Proxy = new ProxySettings
            {
                Type = "socks5", Host = "127.0.0.1", Port = 1080, Username = "wiz-abc", Password = "secret", Enabled = true
            }
        };

        var plan = LaunchPlan.Build(profile, new GameServerInfo { AuthMode = "Disabled" }, "ss14://alpha.example",
            DateTimeOffset.UtcNow, new CheatCatalog(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), "p.json"));

        Assert.Contains("wiz-abc:secret@127.0.0.1:1080", plan.Environment["ALL_PROXY"]);
        Assert.Equal("127.0.0.1,localhost", plan.Environment["NO_PROXY"]);
    }

    [Fact]
    public async Task Server_check_uses_profile_egress()
    {
        // Проверка сервера из UI тоже не должна светить домашний IP, когда выбран профиль.
        var tunnel = new TrackingTunnel();
        var fake = new FakePreflight
        {
            Result = new PreflightResult
            {
                Status = new ProxyStatus { Alive = true, EgressIp = "203.0.113.9" },
                LocalProxy = new ProxySettings { Type = "socks5", Host = "127.0.0.1", Port = 1099, Enabled = true },
                Tunnel = tunnel
            }
        };
        var sessions = new SessionManager(_host.Store, _auth, _info, new FakeRunner(), _windows, preflight: fake);
        _host.Browser.Sessions = sessions;
        var profile = await Post("/v1/profiles", new { type = "guest", username = "Check" });
        var id = profile.GetProperty("id").GetGuid();

        var result = await Get("/v1/servers/info?address=ss14://alpha.example&profileId=" + id);

        Assert.Equal("Optional", result.GetProperty("authMode").GetString());
        Assert.NotNull(_info.LastClient);
        Assert.True(tunnel.Disposed); // разовая проверка гасит поднятый туннель за собой
        sessions.Dispose();
    }

    [Fact]
    public async Task Info_cancellation_is_not_reported_as_unreachable()
    {
        // Отмена пользователем — не «сервер не ответил»: наружу должен уйти OperationCanceledException.
        var info = new ServerInfoSource(new HttpClient(new HangHandler()) { Timeout = Timeout.InfiniteTimeSpan });
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            info.GetInfoAsync("ss14://alpha.example", cts.Token));
    }

    [Fact]
    public async Task Content_download_goes_through_the_given_client()
    {
        // Контент обязан качаться переданным клиентом (выходом), а не своим собственным.
        var dir = Path.Combine(Path.GetTempPath(), "wizard-content-" + Guid.NewGuid().ToString("N"));
        var zip = TinyZip(("Resources/a.txt", "zip-bytes"));
        var handler = new BytesHandler(zip);
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://cdn.example/") };
        var cache = new ContentCache(client, dir);
        var info = new GameServerInfo { DownloadUrl = "https://cdn.example/client.zip" };

        var path = await cache.PrepareContentAsync(info, new Uri("ss14://alpha.example"), _ => { }, CancellationToken.None);

        Assert.NotNull(path);
        Assert.True(File.Exists(path));
        using (var archive = System.IO.Compression.ZipFile.OpenRead(path!))
            Assert.Equal("zip-bytes", ReadEntry(archive, "Resources/a.txt"));
        Assert.Equal(1, handler.Calls);
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    private static byte[] TinyZip(params (string Path, string Text)[] files)
    {
        using var stream = new MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, text) in files)
            {
                using var writer = new StreamWriter(archive.CreateEntry(path).Open());
                writer.Write(text);
            }
        }

        return stream.ToArray();
    }

    private sealed class BytesHandler : HttpMessageHandler
    {
        private readonly byte[] _body;
        public int Calls { get; private set; }

        public BytesHandler(byte[] body) => _body = body;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(_body)
            });
        }
    }

    [Fact]
    public async Task Content_uses_the_manifest_when_the_server_advertises_it()
    {
        // Приватный CDN отдаёт архив по 401, а манифест — нет: манифест должен идти первым.
        var dir = Path.Combine(Path.GetTempPath(), "wizard-content-" + Guid.NewGuid().ToString("N"));
        var (manifest, hash, blobs) = BuildManifest(("Resources/a.txt", "hello"u8.ToArray()), ("Resources/b.txt", "world"u8.ToArray()));
        var handler = new ManifestHandler(manifest, hash, blobs, compressed: false);
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://cdn.example/") };
        var cache = new ContentCache(client, dir);
        var info = new GameServerInfo
        {
            DownloadUrl = "https://cdn.example/client.zip",
            ManifestUrl = "https://cdn.example/manifest",
            ManifestDownloadUrl = "https://cdn.example/download",
            ManifestHash = hash
        };

        var path = await cache.PrepareContentAsync(info, new Uri("ss14://alpha.example"), _ => { }, CancellationToken.None);

        Assert.NotNull(path);
        Assert.Equal(0, handler.ZipCalls);
        using (var archive = System.IO.Compression.ZipFile.OpenRead(path!))
        {
            Assert.Equal(2, archive.Entries.Count);
            Assert.Equal("hello", ReadEntry(archive, "Resources/a.txt"));
            Assert.Equal("world", ReadEntry(archive, "Resources/b.txt"));
        }

        // Повторный запуск берёт готовый архив и не ходит в сеть.
        var posts = handler.PostCalls;
        var again = await cache.PrepareContentAsync(info, new Uri("ss14://alpha.example"), _ => { }, CancellationToken.None);
        Assert.Equal(path, again);
        Assert.Equal(posts, handler.PostCalls);
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task Content_manifest_handles_precompressed_blobs()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-content-" + Guid.NewGuid().ToString("N"));
        var (manifest, hash, blobs) = BuildManifest(("Resources/a.txt", "compressed hello"u8.ToArray()));
        var handler = new ManifestHandler(manifest, hash, blobs, compressed: true);
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://cdn.example/") };
        var cache = new ContentCache(client, dir);
        var info = new GameServerInfo
        {
            ManifestUrl = "https://cdn.example/manifest",
            ManifestDownloadUrl = "https://cdn.example/download",
            ManifestHash = hash
        };

        var path = await cache.PrepareContentAsync(info, new Uri("ss14://alpha.example"), _ => { }, CancellationToken.None);

        using var archive = System.IO.Compression.ZipFile.OpenRead(path!);
        Assert.Equal("compressed hello", ReadEntry(archive, "Resources/a.txt"));
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task Content_manifest_retries_a_flaky_manifest_get()
    {
        // CDN рвёт TLS на первом запросе: манифест должен скачаться со второй попытки.
        var dir = Path.Combine(Path.GetTempPath(), "wizard-content-" + Guid.NewGuid().ToString("N"));
        var (manifest, hash, blobs) = BuildManifest(("Resources/a.txt", "hello"u8.ToArray()));
        var handler = new ManifestHandler(manifest, hash, blobs, compressed: false) { FailManifestGets = 1 };
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://cdn.example/") };
        var cache = new ContentCache(client, dir);
        var info = new GameServerInfo
        {
            ManifestUrl = "https://cdn.example/manifest",
            ManifestDownloadUrl = "https://cdn.example/download",
            ManifestHash = hash
        };

        var path = await cache.PrepareContentAsync(info, new Uri("ss14://alpha.example"), _ => { }, CancellationToken.None);

        using var archive = System.IO.Compression.ZipFile.OpenRead(path!);
        Assert.Equal("hello", ReadEntry(archive, "Resources/a.txt"));
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task Content_manifest_resumes_after_a_broken_stream()
    {
        // Обрыв на середине: повтор должен добрать только недостающие файлы, а не всё заново.
        var dir = Path.Combine(Path.GetTempPath(), "wizard-content-" + Guid.NewGuid().ToString("N"));
        var files = Enumerable.Range(0, 40)
            .Select(i => ($"Resources/f{i:00}.txt", System.Text.Encoding.UTF8.GetBytes("x" + i)))
            .ToArray();
        var (manifest, hash, blobs) = BuildManifest(files);
        var handler = new ManifestHandler(manifest, hash, blobs, compressed: false) { TruncateFirstPostAfter = 10 };
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://cdn.example/") };
        var cache = new ContentCache(client, dir);
        var info = new GameServerInfo
        {
            ManifestUrl = "https://cdn.example/manifest",
            ManifestDownloadUrl = "https://cdn.example/download",
            ManifestHash = hash
        };

        var path = await cache.PrepareContentAsync(info, new Uri("ss14://alpha.example"), _ => { }, CancellationToken.None);

        Assert.True(handler.PostCalls >= 4, $"posts={handler.PostCalls}");
        using var archive = System.IO.Compression.ZipFile.OpenRead(path!);
        foreach (var (name, data) in files)
            Assert.Equal(System.Text.Encoding.UTF8.GetString(data), ReadEntry(archive, name));
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task Content_with_egress_does_not_use_direct_http()
    {
        // Profile exit is set: never race onto the shared direct client, even if direct is faster.
        var dir = Path.Combine(Path.GetTempPath(), "wizard-content-" + Guid.NewGuid().ToString("N"));
        var (manifest, hash, blobs) = BuildManifest(("Resources/a.txt", "hello"u8.ToArray()));
        var direct = new ManifestHandler(manifest, hash, blobs, compressed: false);
        var viaExit = new ManifestHandler(manifest, hash, blobs, compressed: false) { DelayManifestMs = 200 };
        using var directClient = new HttpClient(direct) { BaseAddress = new Uri("https://cdn.example/") };
        using var exitClient = new HttpClient(viaExit) { BaseAddress = new Uri("https://cdn.example/") };
        var cache = new ContentCache(directClient, dir);
        var info = new GameServerInfo
        {
            ManifestUrl = "https://cdn.example/manifest",
            ManifestDownloadUrl = "https://cdn.example/download",
            ManifestHash = hash
        };

        var path = await cache.PrepareContentAsync(info, new Uri("ss14://alpha.example"), _ => { }, CancellationToken.None, exitClient);

        Assert.Equal(0, direct.PostCalls);
        Assert.True(viaExit.PostCalls > 0);
        using var archive = System.IO.Compression.ZipFile.OpenRead(path!);
        Assert.Equal("hello", ReadEntry(archive, "Resources/a.txt"));
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task Content_falls_back_to_the_zip_when_the_manifest_fails()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-content-" + Guid.NewGuid().ToString("N"));
        var (manifest, hash, blobs) = BuildManifest(("Resources/a.txt", "hello"u8.ToArray()));
        var handler = new ManifestHandler(manifest, hash, blobs, compressed: false) { ManifestStatus = HttpStatusCode.InternalServerError };
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://cdn.example/") };
        var cache = new ContentCache(client, dir);
        var info = new GameServerInfo
        {
            DownloadUrl = "https://cdn.example/client.zip",
            ManifestUrl = "https://cdn.example/manifest",
            ManifestDownloadUrl = "https://cdn.example/download",
            ManifestHash = hash
        };

        var path = await cache.PrepareContentAsync(info, new Uri("ss14://alpha.example"), _ => { }, CancellationToken.None);

        using var archive = System.IO.Compression.ZipFile.OpenRead(path!);
        Assert.Equal("zip-bytes", ReadEntry(archive, "Resources/z.txt"));
        Assert.Equal(1, handler.ZipCalls);
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task Content_zip_network_failure_is_502_not_raw_http()
    {
        // HttpRequestException из DownloadAsync раньше всплывал как 500 «внутренняя ошибка».
        var dir = Path.Combine(Path.GetTempPath(), "wizard-content-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var client = new HttpClient(new ThrowHandler()) { BaseAddress = new Uri("https://cdn.example/") };
            var cache = new ContentCache(client, dir);
            var info = new GameServerInfo { DownloadUrl = "https://cdn.example/client.zip", Hash = new string('A', 64) };

            var ex = await Assert.ThrowsAsync<ApiException>(() =>
                cache.PrepareContentAsync(info, new Uri("ss14://alpha.example"), _ => { }, CancellationToken.None));

            Assert.Equal(502, ex.Status);
            Assert.Equal("download_failed", ex.Code);
            Assert.Contains("прокси/сеть", ex.Message);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }

    private static (byte[] Manifest, string Hash, byte[][] Blobs) BuildManifest(params (string Path, byte[] Data)[] files)
    {
        var lines = new List<string> { "Robust Content Manifest 1" };
        var blobs = new List<byte[]>();
        foreach (var (path, data) in files.OrderBy(f => f.Path, StringComparer.Ordinal))
        {
            lines.Add($"{Convert.ToHexString(NSec.Cryptography.HashAlgorithm.Blake2b_256.Hash(data))} {path}");
            blobs.Add(data);
        }

        var manifest = System.Text.Encoding.UTF8.GetBytes(string.Join("\n", lines) + "\n");
        return (manifest, Convert.ToHexString(NSec.Cryptography.HashAlgorithm.Blake2b_256.Hash(manifest)), blobs.ToArray());
    }

    private static string ReadEntry(System.IO.Compression.ZipArchive archive, string name)
    {
        using var reader = new StreamReader(archive.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }

    private sealed class ManifestHandler : HttpMessageHandler
    {
        private readonly byte[] _manifest;
        private readonly string _manifestHash;
        private readonly byte[][] _blobs;
        private readonly bool _compressed;

        public ManifestHandler(byte[] manifest, string hash, byte[][] blobs, bool compressed)
        {
            _manifest = manifest;
            _manifestHash = hash;
            _blobs = blobs;
            _compressed = compressed;
        }

        public HttpStatusCode ManifestStatus { get; init; } = HttpStatusCode.OK;
        public int FailManifestGets { get; init; }
        public int DelayManifestMs { get; init; }
        public int TruncateFirstPostAfter { get; init; } = -1;
        public int LastPostIndexCount { get; private set; }
        public int PostCalls { get; private set; }
        public int ZipCalls { get; private set; }
        private int _getCalls;
        private bool _truncated;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/client.zip", StringComparison.Ordinal))
            {
                ZipCalls++;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(TinyZip(("Resources/z.txt", "zip-bytes")))
                };
            }

            if (request.Method == HttpMethod.Options)
            {
                var options = new HttpResponseMessage(HttpStatusCode.NoContent);
                options.Headers.Add("X-Robust-Download-Min-Protocol", "1");
                options.Headers.Add("X-Robust-Download-Max-Protocol", "1");
                return options;
            }

            if (request.Method == HttpMethod.Get)
            {
                if (DelayManifestMs > 0)
                    await Task.Delay(DelayManifestMs, cancellationToken);
                if (Interlocked.Increment(ref _getCalls) <= FailManifestGets)
                    throw new HttpRequestException("flaky");
                return new HttpResponseMessage(ManifestStatus)
                {
                    Content = new ByteArrayContent(_manifest)
                };
            }

            PostCalls++;
            Assert.Equal(_manifestHash,
                Convert.ToHexString(NSec.Cryptography.HashAlgorithm.Blake2b_256.Hash(_manifest)));
            var body = await request.Content!.ReadAsByteArrayAsync(cancellationToken);
            var indexes = new List<int>();
            for (var i = 0; i < body.Length; i += 4)
                indexes.Add(BitConverter.ToInt32(body, i));
            LastPostIndexCount = indexes.Count;

            var stream = new MemoryStream();
            stream.Write(BitConverter.GetBytes(_compressed ? 1 : 0));
            var limit = indexes.Count;
            if (!_truncated && TruncateFirstPostAfter >= 0 && indexes.Count > TruncateFirstPostAfter)
            {
                _truncated = true;
                limit = TruncateFirstPostAfter;
            }
            for (var i = 0; i < limit; i++)
            {
                var data = _blobs[indexes[i]];
                var stored = _compressed ? ZstdCompress(data) : data;
                stream.Write(BitConverter.GetBytes(data.Length));
                if (_compressed)
                    stream.Write(BitConverter.GetBytes(stored.Length));
                stream.Write(stored);
            }

            stream.Position = 0;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) };
        }
    }

    private static unsafe byte[] ZstdCompress(byte[] data)
    {
        var bound = (int)SharpZstd.Interop.Zstd.ZSTD_compressBound((nuint)data.Length);
        var output = new byte[bound];
        fixed (byte* dst = output)
        fixed (byte* src = data)
        {
            var written = SharpZstd.Interop.Zstd.ZSTD_compress(dst, (nuint)bound, src, (nuint)data.Length, 3);
            return output[..(int)written];
        }
    }

    private sealed class ThrowHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("boom");
    }

    private sealed class HtmlHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html>not json</html>")
            });
    }

    private sealed class TimeoutHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new TaskCanceledException();
        }
    }

    private sealed class FakeAuth : IAuthClient
    {
        public string? LastAuthUrl { get; private set; }
        public AuthLogin? RefreshResult { get; set; } = new("refreshed-token", "", Guid.Empty, DateTimeOffset.UtcNow.AddDays(20));
        public int RefreshCalls { get; private set; }
        public int RefreshDelayMs { get; set; }
        public Action? OnRefresh { get; set; }

        public Task<AuthLogin> LoginAsync(string authUrl, string username, string password, string? tfaCode, CancellationToken cancellationToken)
        {
            LastAuthUrl = authUrl;
            return Task.FromResult(new AuthLogin(
                "secret-token-value",
                username,
                Guid.Parse("11111111-1111-1111-1111-111111111111"),
                DateTimeOffset.UtcNow.AddDays(20)));
        }

        public async Task<AuthLogin?> RefreshAsync(string authUrl, string token, CancellationToken cancellationToken, HttpClient? http = null)
        {
            RefreshCalls++;
            OnRefresh?.Invoke();
            if (RefreshDelayMs > 0)
                await Task.Delay(RefreshDelayMs, cancellationToken);
            return RefreshResult;
        }

        public Task LogoutAsync(string authUrl, string token, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FakeHubs : IHubSource
    {
        public Task<IReadOnlyList<ServerEntry>> GetServersAsync(string hubUrl, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ServerEntry>>(
            [
                new ServerEntry { Address = "ss14://alpha.example", Name = "Alpha", Players = 2 },
                new ServerEntry { Address = "ss14://shared.example/", Name = "Shared", Players = hubUrl.Contains("example.com") ? 9 : 4 }
            ]);
    }

    private sealed class FakeInfo : IServerInfoSource
    {
        public GameServerInfo Info { get; set; } = new()
        {
            AuthMode = "Optional",
            EngineVersion = "294.0.0",
            ConnectAddress = "udp://alpha.example:1212"
        };

        public HttpClient? LastClient { get; private set; }
        public int DelayMs { get; set; }

        public async Task<GameServerInfo> GetInfoAsync(string address, CancellationToken cancellationToken, HttpClient? http = null)
        {
            LastClient = http;
            if (DelayMs > 0)
                await Task.Delay(DelayMs, cancellationToken);
            return Info;
        }
    }

    [Fact]
    public async Task Egress_draft_tests_without_saving()
    {
        var created = await Post("/v1/profiles", new { type = "guest", username = "Draft" });
        var id = created.GetProperty("id").GetGuid();
        var before = await Get("/v1/profiles/" + id);

        var response = await SendRaw(HttpMethod.Post, "/v1/profiles/" + id + "/egress/test",
            new { type = "socks5", host = "127.0.0.1", port = 1 });
        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.False(response.Body.GetProperty("stored").GetBoolean());
        Assert.True(response.Body.TryGetProperty("signature", out var signature)
                    && signature.ValueKind == JsonValueKind.String
                    && signature.GetString()!.StartsWith("socks5|"), response.Body.GetRawText());

        var detail = await Get("/v1/profiles/" + id);
        Assert.Equal(before.GetProperty("updatedAt").GetString(), detail.GetProperty("updatedAt").GetString());
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("egressType").ValueKind);
        Assert.True(detail.TryGetProperty("proxy", out var proxy) && proxy.ValueKind == JsonValueKind.Null);
        Assert.True(detail.TryGetProperty("proxyCheck", out var check) && check.ValueKind == JsonValueKind.Null);
    }

    [Fact]
    public async Task Egress_draft_accepts_the_modal_envelope()
    {
        var created = await Post("/v1/profiles", new { type = "guest", username = "Envelope" });
        var id = created.GetProperty("id").GetGuid();

        // Точно то тело, что шлёт app.js: кнопка модалки оборачивает egress в поле.
        var response = await SendRaw(HttpMethod.Post, "/v1/profiles/" + id + "/egress/test",
            new { egress = new { type = "socks5", host = "127.0.0.1", port = 1 } });
        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.False(response.Body.GetProperty("stored").GetBoolean());
        Assert.StartsWith("socks5|", response.Body.GetProperty("signature").GetString()!);
    }

    [Fact]
    public async Task Egress_draft_rejects_unknown_type_and_type_mismatch()
    {
        var created = await Post("/v1/profiles", new { type = "guest", username = "BadDraft" });
        var id = created.GetProperty("id").GetGuid();

        var unknown = await SendRaw(HttpMethod.Post, "/v1/profiles/" + id + "/egress/test", new { type = "ftp" });
        Assert.Equal(HttpStatusCode.BadRequest, unknown.Status);

        var mismatch = await SendRaw(HttpMethod.Post, "/v1/profiles/" + id + "/egress/test",
            new { type = "trojan", config = "vless://11111111-2222-3333-4444-555555555555@example.com:443?security=tls" });
        Assert.Equal(HttpStatusCode.BadRequest, mismatch.Status);

        var noConfig = await SendRaw(HttpMethod.Post, "/v1/profiles/" + id + "/egress/test", new { type = "vless" });
        Assert.Equal(HttpStatusCode.BadRequest, noConfig.Status);

        // Кривой тип — это 400 от валидации, а не 500 от JsonElement.GetString().
        var numeric = await SendRaw(HttpMethod.Post, "/v1/profiles/" + id + "/egress/test", new { type = 5 });
        Assert.Equal(HttpStatusCode.BadRequest, numeric.Status);
        var numericEnvelope = await SendRaw(HttpMethod.Post, "/v1/profiles/" + id + "/egress/test", new { egress = 5 });
        Assert.Equal(HttpStatusCode.BadRequest, numericEnvelope.Status);
    }

    [Fact]
    public async Task Proxy_test_and_egress_persist_the_same_check()
    {
        var first = await Post("/v1/profiles", new { type = "guest", username = "PersistA" });
        var second = await Post("/v1/profiles", new { type = "guest", username = "PersistB" });
        var firstId = first.GetProperty("id").GetGuid();
        var secondId = second.GetProperty("id").GetGuid();

        var viaCard = await SendRaw(HttpMethod.Post, "/v1/profiles/" + firstId + "/proxy/test", new { });
        Assert.Equal(HttpStatusCode.OK, viaCard.Status);
        Assert.True(viaCard.Body.GetProperty("stored").GetBoolean());

        var viaEgress = await SendRaw(HttpMethod.Get, "/v1/profiles/" + secondId + "/egress", null);
        Assert.Equal(HttpStatusCode.OK, viaEgress.Status);
        Assert.True(viaEgress.Body.GetProperty("stored").GetBoolean());

        foreach (var id in new[] { firstId, secondId })
        {
            var detail = await Get("/v1/profiles/" + id);
            Assert.False(detail.GetProperty("proxyCheck").ValueKind == JsonValueKind.Null);
            Assert.False(string.IsNullOrWhiteSpace(detail.GetProperty("proxyCheck").GetProperty("signature").GetString()));
        }
    }

    [Fact]
    public async Task Dispose_while_the_gate_is_held_does_not_break_release()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-dispose-" + Guid.NewGuid().ToString("N"));
        var store = new ProfileStore(dir);
        var guest = store.Add(ProfileTypes.Guest, "Dispose");
        var info = new FakeInfo { Info = new GameServerInfo { AuthMode = "Disabled", EngineVersion = "294.0.0" } };
        var runner = new FakeRunner { Hold = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously) };
        var sessions = new SessionManager(store, new FakeAuth(), info, runner, new FakeWindows());
        try
        {
            var launch = sessions.StartAsync(guest.Id, "ss14://alpha.example", CancellationToken.None);
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (Volatile.Read(ref runner.Started) < 1 && DateTime.UtcNow < deadline)
                await Task.Delay(20);

            // Гейт удерживается запуском, а менеджер уже уничтожается.
            sessions.Dispose();
            runner.Hold!.TrySetResult(true);

            var session = await launch.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(guest.Id, session.ProfileId);
            // Dispose = StopAll: окно, завершившееся уже после остановки, гасится и не учитывается.
            Assert.Empty(sessions.List());
            try
            {
                using var live = Process.GetProcessById(session.ProcessId);
                Assert.True(live.HasExited);
            }
            catch (ArgumentException)
            {
                // Процесса уже нет.
            }
        }
        finally
        {
            sessions.Dispose();
            foreach (var process in runner.Processes)
            {
                try
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                }
                catch (Exception) { }
            }

            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task Deleting_the_profile_mid_launch_keeps_the_window_tracked()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-deleted-" + Guid.NewGuid().ToString("N"));
        var store = new ProfileStore(dir);
        var guest = store.Add(ProfileTypes.Guest, "Deleted");
        var info = new FakeInfo { Info = new GameServerInfo { AuthMode = "Disabled", EngineVersion = "294.0.0" } };
        var runner = new FakeRunner { Hold = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously) };
        var sessions = new SessionManager(store, new FakeAuth(), info, runner, new FakeWindows());
        try
        {
            var launch = sessions.StartAsync(guest.Id, "ss14://alpha.example", CancellationToken.None);
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (Volatile.Read(ref runner.Started) < 1 && DateTime.UtcNow < deadline)
                await Task.Delay(20);

            // Профиль удалён, пока клиент ещё стартует: SetWindowId упадёт с 404.
            store.Delete(guest.Id);
            runner.Hold!.TrySetResult(true);

            var session = await launch.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(guest.Id, session.ProfileId);
            Assert.Single(sessions.List());
        }
        finally
        {
            sessions.Dispose();
            foreach (var process in runner.Processes)
            {
                try
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                }
                catch (Exception) { }
            }

            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task Sweep_clears_progress_and_survives_one_failing_window()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-sweep2-" + Guid.NewGuid().ToString("N"));
        var store = new ProfileStore(dir);
        var first = store.Add(ProfileTypes.Guest, "SweepA");
        var second = store.Add(ProfileTypes.Guest, "SweepB");
        var info = new FakeInfo { Info = new GameServerInfo { AuthMode = "Disabled", EngineVersion = "294.0.0" } };
        var runner = new FakeRunner();
        var sessions = new SessionManager(store, new FakeAuth(), info, runner, new FakeWindows());
        try
        {
            await sessions.StartAsync(first.Id, "ss14://alpha.example", CancellationToken.None);
            var secondSession = await sessions.StartAsync(second.Id, "ss14://beta.example", CancellationToken.None);

            // У первого профиля ClearWindow упадёт: профиль удалён. Второй должен обработаться всё равно.
            store.Delete(first.Id);
            // Старый WindowId у второго: успешный ClearWindow вернёт туда id живой сессии.
            var stale = Guid.NewGuid();
            store.SetWindowId(second.Id, stale);
            foreach (var process in runner.Processes)
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }

            var deadline = DateTime.UtcNow.AddSeconds(8);
            while (sessions.List().Count > 0 && DateTime.UtcNow < deadline)
                await Task.Delay(50);
            await Task.Delay(300); // дать sweep дойти до второй сессии

            Assert.Empty(sessions.List());
            Assert.Equal(secondSession.WindowId, store.Find(second.Id)!.WindowId);
            Assert.Null(sessions.Progress(first.Id).Message);
            Assert.Null(sessions.Progress(second.Id).Message);
        }
        finally
        {
            sessions.Dispose();
            foreach (var process in runner.Processes)
            {
                try
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                }
                catch (Exception) { }
            }

            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task StopAll_waits_for_the_teardown_it_promises()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-stopwait-" + Guid.NewGuid().ToString("N"));
        var store = new ProfileStore(dir);
        var guest = store.Add(ProfileTypes.Guest, "Wait");
        var info = new FakeInfo { Info = new GameServerInfo { AuthMode = "Disabled", EngineVersion = "294.0.0" } };
        var runner = new FakeRunner { TeardownDelay = TimeSpan.FromMilliseconds(300) };
        var sessions = new SessionManager(store, new FakeAuth(), info, runner, new FakeWindows());
        try
        {
            await sessions.StartAsync(guest.Id, "ss14://alpha.example", CancellationToken.None);

            sessions.StopAll();

            var deadline = DateTime.UtcNow.AddSeconds(2);
            while (Volatile.Read(ref runner.TeardownsCompleted) < 1 && DateTime.UtcNow < deadline)
                await Task.Delay(20);
            Assert.Equal(1, Volatile.Read(ref runner.TeardownsCompleted));
        }
        finally
        {
            sessions.Dispose();
            foreach (var process in runner.Processes)
            {
                try
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                }
                catch (Exception) { }
            }

            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task StopAll_does_not_wait_on_the_caller_thread()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-stopui-" + Guid.NewGuid().ToString("N"));
        var store = new ProfileStore(dir);
        var guest = store.Add(ProfileTypes.Guest, "Ui");
        var info = new FakeInfo { Info = new GameServerInfo { AuthMode = "Disabled", EngineVersion = "294.0.0" } };
        var runner = new FakeRunner { TeardownDelay = TimeSpan.FromSeconds(3) };
        var sessions = new SessionManager(store, new FakeAuth(), info, runner, new FakeWindows());
        try
        {
            await sessions.StartAsync(guest.Id, "ss14://alpha.example", CancellationToken.None);
            var started = Stopwatch.StartNew();
            sessions.StopAll();
            started.Stop();
            Assert.True(started.Elapsed < TimeSpan.FromMilliseconds(500), $"StopAll blocked for {started.Elapsed}");
        }
        finally
        {
            sessions.Dispose();
            foreach (var process in runner.Processes)
            {
                try
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                }
                catch (Exception) { }
            }

            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task StopAll_uses_one_global_teardown_deadline()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-stopdeadline-" + Guid.NewGuid().ToString("N"));
        var store = new ProfileStore(dir);
        var first = store.Add(ProfileTypes.Guest, "DeadA");
        var second = store.Add(ProfileTypes.Guest, "DeadB");
        var info = new FakeInfo { Info = new GameServerInfo { AuthMode = "Disabled", EngineVersion = "294.0.0" } };
        var runner = new FakeRunner { TeardownDelay = TimeSpan.FromSeconds(5) };
        var sessions = new SessionManager(store, new FakeAuth(), info, runner, new FakeWindows());
        try
        {
            await sessions.StartAsync(first.Id, "ss14://alpha.example", CancellationToken.None);
            await sessions.StartAsync(second.Id, "ss14://beta.example", CancellationToken.None);

            var started = Stopwatch.StartNew();
            sessions.StopAll();
            started.Stop();

            // Два teardown по 5 с не должны сложиться в 10: бюджет общий, 2 с.
            Assert.True(started.Elapsed < TimeSpan.FromSeconds(4), $"StopAll занял {started.Elapsed}");
            Assert.Empty(sessions.List());
        }
        finally
        {
            sessions.Dispose();
            foreach (var process in runner.Processes)
            {
                try
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                }
                catch (Exception) { }
            }

            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task Launch_completing_during_StopAll_is_killed_and_untracked()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-stopinflight-" + Guid.NewGuid().ToString("N"));
        var store = new ProfileStore(dir);
        var guest = store.Add(ProfileTypes.Guest, "Inflight");
        var info = new FakeInfo { Info = new GameServerInfo { AuthMode = "Disabled", EngineVersion = "294.0.0" } };
        var runner = new FakeRunner { Hold = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously) };
        var sessions = new SessionManager(store, new FakeAuth(), info, runner, new FakeWindows());
        try
        {
            var launch = sessions.StartAsync(guest.Id, "ss14://alpha.example", CancellationToken.None);
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (Volatile.Read(ref runner.Started) < 1 && DateTime.UtcNow < deadline)
                await Task.Delay(20);

            sessions.StopAll();               // клиента ещё нет, но менеджер уже останавливается
            runner.Hold!.TrySetResult(true);

            var session = await launch.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Empty(sessions.List());
            Assert.Single(runner.Processes);
            try
            {
                using var live = Process.GetProcessById(session.ProcessId);
                Assert.True(live.HasExited);
            }
            catch (ArgumentException)
            {
                // Процесса уже нет.
            }
        }
        finally
        {
            sessions.Dispose();
            foreach (var process in runner.Processes)
            {
                try
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                }
                catch (Exception) { }
            }

            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void Cleanup_kills_a_live_sing_box_pid()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-pid-" + Guid.NewGuid().ToString("N"));
        var stale = Path.Combine(dir, "tunnels", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stale);
        var exe = Path.Combine(stale, "sing-box.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), exe);
        var process = Process.Start(new ProcessStartInfo(exe, "127.0.0.1 -n 30")
        {
            CreateNoWindow = true,
            UseShellExecute = false
        })!;
        try
        {
            Assert.Equal("sing-box", process.ProcessName, ignoreCase: true);
            File.WriteAllText(Path.Combine(stale, "sing-box.pid"), process.Id.ToString());
            File.WriteAllText(Path.Combine(stale, "sing-box-x.json"), "{}");

            SingBoxRunner.CleanStaleTunnelFiles(dir);

            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (!process.HasExited && DateTime.UtcNow < deadline)
                Thread.Sleep(20);
            Assert.True(process.HasExited);
            Assert.False(File.Exists(Path.Combine(stale, "sing-box-x.json")));
            Assert.False(File.Exists(Path.Combine(stale, "sing-box.pid")));
        }
        finally
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch (Exception) { }

            process.Dispose();
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void Cleanup_ignores_dead_and_foreign_pids()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-pid2-" + Guid.NewGuid().ToString("N"));
        var dead = Path.Combine(dir, "tunnels", "dead");
        var foreign = Path.Combine(dir, "tunnels", "foreign");
        Directory.CreateDirectory(dead);
        Directory.CreateDirectory(foreign);
        File.WriteAllText(Path.Combine(dead, "sing-box.pid"), "999999");
        File.WriteAllText(Path.Combine(dead, "a.json"), "{}");
        File.WriteAllText(Path.Combine(foreign, "sing-box.pid"), Environment.ProcessId.ToString());
        File.WriteAllText(Path.Combine(foreign, "b.json"), "{}");
        try
        {
            SingBoxRunner.CleanStaleTunnelFiles(dir);

            // Живой тестовый процесс — не sing-box, его трогать нельзя.
            Assert.False(Process.GetProcessById(Environment.ProcessId).HasExited);
            Assert.False(File.Exists(Path.Combine(dead, "a.json")));
            Assert.False(File.Exists(Path.Combine(foreign, "b.json")));
            Assert.False(File.Exists(Path.Combine(dead, "sing-box.pid")));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task StopAll_kills_clients_and_clears_sessions()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-stopall-" + Guid.NewGuid().ToString("N"));
        var store = new ProfileStore(dir);
        var first = store.Add(ProfileTypes.Guest, "StopA");
        var second = store.Add(ProfileTypes.Guest, "StopB");
        var info = new FakeInfo { Info = new GameServerInfo { AuthMode = "Disabled", EngineVersion = "294.0.0" } };
        var runner = new FakeRunner();
        var sessions = new SessionManager(store, new FakeAuth(), info, runner, new FakeWindows());
        try
        {
            await sessions.StartAsync(first.Id, "ss14://alpha.example", CancellationToken.None);
            await sessions.StartAsync(second.Id, "ss14://beta.example", CancellationToken.None);
            var pids = runner.Processes.Select(process => process.Id).ToList();

            sessions.StopAll();

            Assert.Empty(sessions.List());
            foreach (var pid in pids)
            {
                try
                {
                    using var live = Process.GetProcessById(pid);
                    Assert.True(live.HasExited);
                }
                catch (ArgumentException)
                {
                    // Процесса уже нет — тоже «убит».
                }
            }
            Assert.Null(sessions.Progress(first.Id).Message);
            Assert.Null(sessions.Progress(second.Id).Message);
        }
        finally
        {
            sessions.Dispose();
            foreach (var process in runner.Processes)
            {
                try
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                }
                catch (Exception) { }
            }

            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void Stale_tunnel_configs_are_removed()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-tunnels-" + Guid.NewGuid().ToString("N"));
        var stale = Path.Combine(dir, "tunnels", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stale);
        var config = Path.Combine(stale, "sing-box-abc.json");
        var other = Path.Combine(stale, "keep.txt");
        File.WriteAllText(config, "{}");
        File.WriteAllText(other, "x");
        try
        {
            SingBoxRunner.CleanStaleTunnelFiles(dir);
            Assert.False(File.Exists(config));
            Assert.True(File.Exists(other));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task Preflight_runs_once_under_the_profile_gate()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-preflight-" + Guid.NewGuid().ToString("N"));
        var store = new ProfileStore(dir);
        var guest = store.Add(ProfileTypes.Guest, "Gate");
        var info = new FakeInfo { Info = new GameServerInfo { AuthMode = "Disabled", EngineVersion = "294.0.0" } };
        var runner = new FakeRunner { Hold = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously) };
        var preflight = new FakePreflight();
        var sessions = new SessionManager(store, new FakeAuth(), info, runner, new FakeWindows(), preflight);
        try
        {
            var first = sessions.StartAsync(guest.Id, "ss14://alpha.example", CancellationToken.None);
            var second = sessions.StartAsync(guest.Id, "ss14://alpha.example", CancellationToken.None);
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (Volatile.Read(ref runner.Started) < 1 && DateTime.UtcNow < deadline)
                await Task.Delay(20);

            runner.Hold!.TrySetResult(true);
            await first.WaitAsync(TimeSpan.FromSeconds(10));
            var busy = await Assert.ThrowsAsync<ApiException>(() => second.WaitAsync(TimeSpan.FromSeconds(10)));

            Assert.Equal("profile_busy", busy.Code);
            Assert.Equal(1, preflight.Calls);
            Assert.Equal("203.0.113.9", store.Find(guest.Id)!.ProxyCheck!.EgressIp);
        }
        finally
        {
            foreach (var process in runner.Processes)
            {
                try
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                }
                catch (Exception) { }
            }

            sessions.Dispose();
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void Legacy_socks5_profile_with_an_http_proxy_fails_the_start_decision()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-legacy-egress-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ProfileStore(dir);
            var profile = store.Add(ProfileTypes.Guest, "Legacy");
            store.SetEgress(profile.Id, EgressTypes.Socks5,
                new ProxySettings { Type = "socks5", Host = "127.0.0.1", Port = 1080 }, null);

            // Так выглядит профиль, сохранённый до фикса: SetEgress/SetProxyOnly обходим.
            var legacy = store.Find(profile.Id)!;
            legacy.Proxy = new ProxySettings { Type = "http", Host = "127.0.0.1", Port = 8080, Enabled = true };
            store.SaveProfile(legacy);

            var error = Assert.Throws<ApiException>(() =>
                RealSessionRunner.EnsureUdpCapable(store.Find(profile.Id)!));
            Assert.Equal(409, error.Status);
            Assert.Equal("udp_required", error.Code);

            // Прямой профиль с http-прокси стартует напрямую, как и раньше.
            RealSessionRunner.EnsureUdpCapable(new Profile
            {
                EgressType = EgressTypes.Direct,
                Proxy = new ProxySettings { Type = "http", Enabled = true }
            });
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void Needs_tunnel_follows_egress_type_not_the_vpn_enabled_cache()
    {
        Assert.True(SessionTeardown.NeedsTunnel(new Profile { EgressType = EgressTypes.Vless, VpnEnabled = false }));
        Assert.False(SessionTeardown.NeedsTunnel(new Profile { EgressType = EgressTypes.Direct, VpnEnabled = true }));
        Assert.False(SessionTeardown.NeedsTunnel(new Profile { EgressType = EgressTypes.Socks5, VpnEnabled = true }));
    }

    [Fact]
    public void Unrecognised_connect_address_throws_for_a_profile_with_egress()
    {
        var tunnel = new Profile { EgressType = EgressTypes.Vless, VpnEnabled = false };
        Assert.True(SessionTeardown.HasEgress(tunnel));
        var tunnelError = Assert.Throws<ApiException>(() => RealSessionRunner.ResolveServer(tunnel, "wss://example.com:1212"));
        Assert.Equal(409, tunnelError.Status);
        Assert.Equal("egress_unsupported", tunnelError.Code);

        var proxy = new Profile
        {
            EgressType = EgressTypes.Socks5,
            Proxy = new ProxySettings { Type = "socks5", Enabled = true }
        };
        Assert.Throws<ApiException>(() => RealSessionRunner.ResolveServer(proxy, "wss://example.com:1212"));

        // Прямой профиль по-прежнему может стартовать без нормализуемого адреса.
        Assert.Null(RealSessionRunner.ResolveServer(new Profile(), "wss://example.com:1212"));
        Assert.False(SessionTeardown.HasEgress(new Profile()));
        Assert.Equal("example.com", RealSessionRunner.ResolveServer(tunnel, "udp://example.com:1212")!.Host);
    }

    [Fact]
    public void Preflight_requires_udp_associate_only_for_a_socks5_proxy()
    {
        // HTTP-прокси UDP не умеет: профиль запускался TCP-ом через env и без релея до preflight.
        Assert.True(EgressPreflight.UsesUdpRelay(new Profile
        {
            EgressType = EgressTypes.Socks5,
            Proxy = new ProxySettings { Type = "socks5" }
        }));
        Assert.False(EgressPreflight.UsesUdpRelay(new Profile
        {
            EgressType = EgressTypes.Socks5,
            Proxy = new ProxySettings { Type = "http" }
        }));
        Assert.False(EgressPreflight.UsesUdpRelay(new Profile { EgressType = EgressTypes.Direct }));
    }

    [Fact]
    public async Task Preflight_rejects_when_the_exit_returns_the_home_ip()
    {
        var calls = 0;
        var preflight = new EgressPreflight(Path.GetTempPath(), null, (_, _, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(new ProxyStatus { Alive = true, EgressIp = "203.0.113.7" });
        });
        var profile = new Profile
        {
            EgressType = EgressTypes.Socks5,
            Proxy = new ProxySettings { Type = "http", Host = "proxy.example", Port = 8080, Enabled = true }
        };

        var error = await Assert.ThrowsAsync<ApiException>(() => preflight.CheckAsync(profile, CancellationToken.None));
        Assert.Equal(502, error.Status);
        Assert.Equal("egress_same_ip", error.Code);
        Assert.Equal(3, calls); // два baseline (v4+v6) + проверка выхода
    }

    [Fact]
    public async Task Preflight_rejects_a_matching_ipv6_exit()
    {
        // Домашний IPv6 совпал с выходом: семья не должна спасать от утечки.
        var preflight = new EgressPreflight(Path.GetTempPath(), null, (proxy, ipv6, _) =>
        {
            if (proxy is not null)
                return Task.FromResult(new ProxyStatus { Alive = true, EgressIp = "2001:db8::7" });
            return Task.FromResult(ipv6
                ? new ProxyStatus { Alive = true, EgressIp = "2001:db8::7" }
                : new ProxyStatus { Alive = true, EgressIp = "198.51.100.1" });
        });
        var profile = new Profile
        {
            EgressType = EgressTypes.Socks5,
            Proxy = new ProxySettings { Type = "http", Host = "proxy.example", Port = 8080, Enabled = true }
        };

        var error = await Assert.ThrowsAsync<ApiException>(() => preflight.CheckAsync(profile, CancellationToken.None));
        Assert.Equal("egress_same_ip", error.Code);
    }

    [Fact]
    public async Task Preflight_accepts_a_different_ipv6_exit_when_only_v4_baseline_is_known()
    {
        var log = new List<string>();
        var preflight = new EgressPreflight(Path.GetTempPath(), log.Add, (proxy, ipv6, _) =>
        {
            if (proxy is not null)
                return Task.FromResult(new ProxyStatus { Alive = true, EgressIp = "2001:db8::7" });
            return Task.FromResult(ipv6
                ? new ProxyStatus { Alive = false, Error = "нет v6" }
                : new ProxyStatus { Alive = true, EgressIp = "198.51.100.1" });
        });
        var profile = new Profile
        {
            EgressType = EgressTypes.Socks5,
            Proxy = new ProxySettings { Type = "http", Host = "proxy.example", Port = 8080, Enabled = true }
        };

        var status = await preflight.CheckAsync(profile, CancellationToken.None);
        Assert.Equal("2001:db8::7", status!.Status.EgressIp);
        Assert.Contains(log, line => line.Contains("сравнение пропущено"));
    }

    [Fact]
    public async Task Preflight_accepts_a_different_exit_ip()
    {
        var preflight = new EgressPreflight(Path.GetTempPath(), null, (proxy, ipv6, _) =>
        {
            if (proxy is not null)
                return Task.FromResult(new ProxyStatus { Alive = true, EgressIp = "203.0.113.7" });
            return Task.FromResult(ipv6
                ? new ProxyStatus { Alive = false, Error = "нет v6" }
                : new ProxyStatus { Alive = true, EgressIp = "198.51.100.1" });
        });
        var profile = new Profile
        {
            EgressType = EgressTypes.Socks5,
            Proxy = new ProxySettings { Type = "http", Host = "proxy.example", Port = 8080, Enabled = true }
        };

        var status = await preflight.CheckAsync(profile, CancellationToken.None);
        Assert.Equal("203.0.113.7", status!.Status.EgressIp);
        Assert.NotNull(status.Status.Signature);
    }

    [Fact]
    public async Task Preflight_retries_a_flaky_exit_before_giving_up()
    {
        var egressCalls = 0;
        var preflight = new EgressPreflight(Path.GetTempPath(), null, (proxy, ipv6, _) =>
        {
            if (proxy is null)
                return Task.FromResult(ipv6
                    ? new ProxyStatus { Alive = false }
                    : new ProxyStatus { Alive = true, EgressIp = "198.51.100.1" });

            var n = Interlocked.Increment(ref egressCalls);
            if (n < 3)
                return Task.FromResult(new ProxyStatus { Alive = false, Error = "timeout" });
            return Task.FromResult(new ProxyStatus { Alive = true, EgressIp = "203.0.113.9" });
        });
        var profile = new Profile
        {
            EgressType = EgressTypes.Socks5,
            Proxy = new ProxySettings { Type = "http", Host = "proxy.example", Port = 8080, Enabled = true }
        };

        var status = await preflight.CheckAsync(profile, CancellationToken.None);
        Assert.Equal("203.0.113.9", status!.Status.EgressIp);
        Assert.Equal(3, egressCalls);
    }

    [Fact]
    public async Task Preflight_logs_and_passes_when_the_direct_baseline_fails()
    {
        var log = new List<string>();
        var preflight = new EgressPreflight(Path.GetTempPath(), log.Add, (proxy, _, _) =>
            Task.FromResult(proxy is null
                ? new ProxyStatus { Alive = false, Error = "нет сети" }
                : new ProxyStatus { Alive = true, EgressIp = "203.0.113.7" }));
        var profile = new Profile
        {
            EgressType = EgressTypes.Socks5,
            Proxy = new ProxySettings { Type = "http", Host = "proxy.example", Port = 8080, Enabled = true }
        };

        var status = await preflight.CheckAsync(profile, CancellationToken.None);
        Assert.Equal("203.0.113.7", status!.Status.EgressIp);
        Assert.Contains(log, line => line.Contains("домашний IP не определён"));
    }

    [Fact]
    public async Task Preflight_baseline_uses_a_short_deadline()
    {
        var baselineTokens = new List<CancellationToken>();
        var outer = new CancellationTokenSource();
        var preflight = new EgressPreflight(Path.GetTempPath(), null, (proxy, _, ct) =>
        {
            if (proxy is null)
                baselineTokens.Add(ct);
            return Task.FromResult(proxy is null
                ? new ProxyStatus { Alive = false }
                : new ProxyStatus { Alive = true, EgressIp = "203.0.113.7" });
        });
        var profile = new Profile
        {
            EgressType = EgressTypes.Socks5,
            Proxy = new ProxySettings { Type = "http", Host = "proxy.example", Port = 8080, Enabled = true }
        };

        try
        {
            await preflight.CheckAsync(profile, outer.Token);
            Assert.Equal(2, baselineTokens.Count);
            Assert.True(EgressPreflight.BaselineTimeout <= TimeSpan.FromSeconds(4));
            Assert.All(baselineTokens, token =>
            {
                Assert.True(token.CanBeCanceled);
                Assert.NotEqual(outer.Token, token);
            });
        }
        finally
        {
            outer.Dispose();
        }
    }

    [Fact]
    public async Task Preflight_applies_the_baseline_to_tunnel_profiles_too()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-baseline-" + Guid.NewGuid().ToString("N"));
        var preflight = new EgressPreflight(dir, null, (_, _, _) =>
            Task.FromResult(new ProxyStatus { Alive = true, EgressIp = "203.0.113.7" }));
        var profile = new Profile
        {
            EgressType = EgressTypes.Vless,
            VpnEnabled = false, // кэш врёт: тип выхода важнее
            VpnConfig = "vless://11111111-2222-3333-4444-555555555555@example.com:443?security=none"
        };
        try
        {
            var error = await Assert.ThrowsAsync<ApiException>(() => preflight.CheckAsync(profile, CancellationToken.None));
            Assert.Equal("egress_same_ip", error.Code);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task Preflight_wraps_a_udp_associate_failure_as_unreachable()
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
                await stream.ReadExactlyAsync(new byte[3]);
                await stream.WriteAsync(new byte[] { 0x05, 0x00 });
                await stream.ReadExactlyAsync(new byte[10]);
                await stream.WriteAsync(new byte[] { 0x05, 0x07, 0x00, 0x01, 0, 0, 0, 0, 0, 0 });
                await Task.Delay(100);
            });

            var preflight = new EgressPreflight(Path.GetTempPath(), null, (proxy, ipv6, _) =>
            {
                if (proxy is not null)
                    return Task.FromResult(new ProxyStatus { Alive = true, EgressIp = "203.0.113.7" });
                return Task.FromResult(ipv6
                    ? new ProxyStatus { Alive = false }
                    : new ProxyStatus { Alive = true, EgressIp = "198.51.100.1" });
            });
            var profile = new Profile
            {
                EgressType = EgressTypes.Socks5,
                Proxy = new ProxySettings { Type = "socks5", Host = "127.0.0.1", Port = port, Enabled = true }
            };

            var error = await Assert.ThrowsAsync<ApiException>(() => preflight.CheckAsync(profile, CancellationToken.None));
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
    public async Task Preflight_skip_env_skips_the_probe()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wizard-skip-" + Guid.NewGuid().ToString("N"));
        var store = new ProfileStore(dir);
        var profile = store.Add(ProfileTypes.Guest, "Skip");
        store.SetEgress(profile.Id, EgressTypes.Socks5, new ProxySettings { Type = "socks5", Host = "127.0.0.1", Port = 1 }, null);
        var preflight = new EgressPreflight(dir, null);
        var old = Environment.GetEnvironmentVariable("WIZARD_EGRESS_SKIP_CHECK");
        try
        {
            Environment.SetEnvironmentVariable("WIZARD_EGRESS_SKIP_CHECK", "1");
            Environment.SetEnvironmentVariable("WIZARD_EGRESS_ALLOW_SKIP", "1");
            Assert.Null(await preflight.CheckAsync(store.Find(profile.Id)!, CancellationToken.None));
        }
        finally
        {
            Environment.SetEnvironmentVariable("WIZARD_EGRESS_ALLOW_SKIP", null);
            Environment.SetEnvironmentVariable("WIZARD_EGRESS_SKIP_CHECK", old);
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task Cancel_kills_the_client_tree_and_waits()
    {
        var process = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 30 > nul")
        {
            CreateNoWindow = true,
            UseShellExecute = false
        })!;
        try
        {
            await SessionTeardown.KillTreeAsync(process, null);
            Assert.True(process.HasExited);
        }
        finally
        {
            try { process.Dispose(); }
            catch (Exception) { }
        }
    }

    [Fact]
    public async Task Watchdog_closes_the_window_when_sing_box_dies()
    {
        var real = SingBoxRunner.Executable;
        Assert.NotNull(real);
        var dir = Path.Combine(Path.GetTempPath(), "wizard-watchdog-" + Guid.NewGuid().ToString("N"));
        SingBoxRunner.ExecutableOverride = real;
        var tunnel = await SingBoxRunner.StartAsync(Guid.NewGuid(), new JsonObject { ["type"] = "direct" },
            dir, _ => { }, CancellationToken.None);
        var client = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 30 > nul")
        {
            CreateNoWindow = true,
            UseShellExecute = false
        })!;
        var scope = new FakeScope();
        var progress = new List<string>();
        try
        {
            SessionTeardown.WatchTunnel(tunnel, scope, client, progress.Add, _ => { });
            using (var child = Process.GetProcessById(tunnel.ProcessId))
                child.Kill(entireProcessTree: true);

            var deadline = DateTime.UtcNow.AddSeconds(10);
            while ((!client.HasExited || !scope.Disposed) && DateTime.UtcNow < deadline)
                await Task.Delay(50);

            Assert.True(client.HasExited);
            Assert.True(scope.Disposed);
            Assert.Contains(progress, line => line.Contains("закрываю окно"));
        }
        finally
        {
            SingBoxRunner.ExecutableOverride = null;
            try
            {
                if (!client.HasExited) client.Kill(entireProcessTree: true);
            }
            catch (Exception) { }

            client.Dispose();
            await tunnel.DisposeAsync();
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task Watchdog_armed_before_the_patch_closes_the_window_inside_the_patch_window()
    {
        // StartAsync подписывает сторож до EnsurePatchAppliedAsync; проверяем саму последовательность.
        var real = SingBoxRunner.Executable;
        Assert.NotNull(real);
        var dir = Path.Combine(Path.GetTempPath(), "wizard-watchdog-early-" + Guid.NewGuid().ToString("N"));
        SingBoxRunner.ExecutableOverride = real;
        var tunnel = await SingBoxRunner.StartAsync(Guid.NewGuid(), new JsonObject { ["type"] = "direct" },
            dir, _ => { }, CancellationToken.None);
        var client = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 30 > nul")
        {
            CreateNoWindow = true,
            UseShellExecute = false
        })!;
        var scope = new FakeScope();
        var progress = new List<string>();
        try
        {
            // Как в StartAsync: подписка сразу после старта, патч ещё не начат.
            SessionTeardown.WatchTunnel(tunnel, scope, client, progress.Add, _ => { });
            var started = DateTime.UtcNow;
            var patch = RealSessionRunner.EnsurePatchAppliedAsync(client, TimeSpan.FromSeconds(5), CancellationToken.None);

            using (var child = Process.GetProcessById(tunnel.ProcessId))
                child.Kill(entireProcessTree: true);

            await patch.WaitAsync(TimeSpan.FromSeconds(10));
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while ((!client.HasExited || !scope.Disposed) && DateTime.UtcNow < deadline)
                await Task.Delay(50);

            Assert.True(client.HasExited);
            Assert.True(scope.Disposed);
            Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5), "окно пережило патч-окно");
            Assert.Contains(progress, line => line.Contains("закрываю окно"));
        }
        finally
        {
            SingBoxRunner.ExecutableOverride = null;
            try
            {
                if (!client.HasExited) client.Kill(entireProcessTree: true);
            }
            catch (Exception) { }

            client.Dispose();
            await tunnel.DisposeAsync();
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task Relay_watchdog_closes_the_window_when_the_control_channel_dies()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var remoteUdp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var client = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 30 > nul")
        {
            CreateNoWindow = true,
            UseShellExecute = false
        })!;
        var scope = new FakeScope();
        var progress = new List<string>();
        try
        {
            var tcp = new TcpClient();
            var accept = listener.AcceptTcpClientAsync();
            await tcp.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            var accepted = await accept;

            var association = new Socks5Association(
                new Socks5UdpEndpoint("127.0.0.1", ((IPEndPoint)remoteUdp.Client.LocalEndPoint!).Port, "127.0.0.1"), tcp);
            var relay = await UdpRelay.StartAsync(association, "127.0.0.1", 1212, null, CancellationToken.None);
            try
            {
                SessionTeardown.WatchRelay(relay, scope, client, progress.Add, _ => { });
                accepted.Close();

                var deadline = DateTime.UtcNow.AddSeconds(10);
                while ((!client.HasExited || !scope.Disposed) && DateTime.UtcNow < deadline)
                    await Task.Delay(50);

                Assert.True(client.HasExited);
                Assert.True(scope.Disposed);
                Assert.Contains(progress, line => line.Contains("закрываю окно"));
            }
            finally
            {
                await relay.DisposeAsync();
            }
        }
        finally
        {
            listener.Stop();
            try
            {
                if (!client.HasExited) client.Kill(entireProcessTree: true);
            }
            catch (Exception) { }

            client.Dispose();
        }
    }

    [Fact]
    public async Task Watchdog_fires_for_a_tunnel_that_died_before_the_subscription()
    {
        var real = SingBoxRunner.Executable;
        Assert.NotNull(real);
        var dir = Path.Combine(Path.GetTempPath(), "wizard-watchdog-late-" + Guid.NewGuid().ToString("N"));
        SingBoxRunner.ExecutableOverride = real;
        var tunnel = await SingBoxRunner.StartAsync(Guid.NewGuid(), new JsonObject { ["type"] = "direct" },
            dir, _ => { }, CancellationToken.None);
        var client = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 30 > nul")
        {
            CreateNoWindow = true,
            UseShellExecute = false
        })!;
        var scope = new FakeScope();
        var progress = new List<string>();
        try
        {
            using (var child = Process.GetProcessById(tunnel.ProcessId))
                child.Kill(entireProcessTree: true);
            var died = DateTime.UtcNow.AddSeconds(10);
            while (!tunnel.HasExited && DateTime.UtcNow < died)
                await Task.Delay(20);
            Assert.True(tunnel.HasExited, "sing-box не умер");

            // Патч HWID идёт до подписки: к этому моменту событие UnexpectedExit уже отгремело.
            SessionTeardown.WatchTunnel(tunnel, scope, client, progress.Add, _ => { });

            var deadline = DateTime.UtcNow.AddSeconds(10);
            while ((!client.HasExited || !scope.Disposed) && DateTime.UtcNow < deadline)
                await Task.Delay(50);

            Assert.True(client.HasExited);
            Assert.True(scope.Disposed);
            Assert.Contains(progress, line => line.Contains("закрываю окно"));
        }
        finally
        {
            SingBoxRunner.ExecutableOverride = null;
            try
            {
                if (!client.HasExited) client.Kill(entireProcessTree: true);
            }
            catch (Exception) { }

            client.Dispose();
            await tunnel.DisposeAsync();
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void Missing_egress_is_rejected_for_an_egress_profile()
    {
        var ex = Assert.Throws<ApiException>(() =>
            SessionTeardown.RejectMissingEgress(new Profile { EgressType = "vless", VpnEnabled = true }));
        Assert.Equal(502, ex.Status);
        Assert.Equal("egress_unreachable", ex.Code);

        SessionTeardown.RejectMissingEgress(new Profile());
    }

    [Fact]
    public void Split_exit_is_rejected_for_tunnel_plus_proxy()
    {
        var ex = Assert.Throws<ApiException>(() =>
            SessionTeardown.EnsureNoSplitExit(new Profile
            {
                EgressType = "vless",
                VpnEnabled = true,
                Proxy = new ProxySettings { Type = "socks5", Host = "127.0.0.1", Port = 1080, Enabled = true }
            }));
        Assert.Equal(409, ex.Status);
        Assert.Equal("split_exit", ex.Code);

        SessionTeardown.EnsureNoSplitExit(new Profile { EgressType = "vless", VpnEnabled = true });
    }

    private sealed class FakeScope : IAsyncDisposable
    {
        public bool Disposed;

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakePreflight : IEgressPreflight
    {
        public int Calls;
        public PreflightResult? Result;

        public Task<PreflightResult?> CheckAsync(Profile profile, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult<PreflightResult?>(Result ?? new PreflightResult
            {
                Status = new ProxyStatus { Alive = true, EgressIp = "203.0.113.9" }
            });
        }
    }

    private sealed class TrackingTunnel : IAsyncDisposable
    {
        public bool Disposed;

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeRunner : ISessionRunner, IEgressTeardownProvider
    {
        public List<LaunchPlan> Plans { get; } = [];
        public List<Process> Processes { get; } = [];
        public TaskCompletionSource<bool>? Hold { get; set; }
        public TimeSpan TeardownDelay { get; set; }
        public int TeardownsCompleted;
        public int Started;
        private readonly Dictionary<int, Task> _teardowns = [];

        public Task? TeardownFor(int processId)
        {
            lock (_teardowns)
                return _teardowns.TryGetValue(processId, out var task) ? task : null;
        }

        public async Task<Process> StartAsync(Profile profile, GameServerInfo info, LaunchPlan plan, string address, Action<string> progress, CancellationToken cancellationToken, PreflightResult? preflight = null)
        {
            Interlocked.Increment(ref Started);
            if (Hold != null)
                await Hold.Task;
            Plans.Add(plan);
            var process = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 30 > nul")
            {
                CreateNoWindow = true,
                UseShellExecute = false
            }) ?? throw new InvalidOperationException("cmd did not start");
            Processes.Add(process);
            var teardown = Task.Delay(TeardownDelay)
                .ContinueWith(_ => Interlocked.Increment(ref TeardownsCompleted), TaskScheduler.Default);
            lock (_teardowns)
                _teardowns[process.Id] = teardown;
            return process;
        }
    }

    private sealed class FakeWindows : IWindowController
    {
        public string? LastMode { get; private set; }
        public int LastCount { get; private set; }

        public void Apply(string mode, IReadOnlyList<SessionRecord> sessions, Guid? focusWindowId)
        {
            LastMode = mode;
            LastCount = sessions.Count;
        }

        public bool Focus(int processId) => true;
    }
}
