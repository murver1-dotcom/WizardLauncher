// layer: test | responsibility: plugin scan, load and plugin API behaviour
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Wizard.Launcher;
using Wizard.PluginApi;

namespace Wizard.Launcher.Tests;

public sealed class PluginTests : IDisposable
{
    private readonly string _dir;

    public PluginTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "wizard-plugins-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    private static void WriteManifest(string root, string id, string entry, string entryType)
    {
        var dir = Path.Combine(root, id);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "plugin.json"), JsonSerializer.Serialize(new
        {
            id,
            name = id.ToUpperInvariant(),
            version = "1.0.0",
            description = "test",
            entry,
            entryType
        }));
    }

    [Fact]
    public void Discover_empty_root_returns_empty()
    {
        Assert.Empty(PluginLoader.Discover(_dir));
    }

    [Fact]
    public void Discover_reads_manifest_fields()
    {
        WriteManifest(_dir, "wiz-test", "Test.dll", "Test.Main");
        var found = PluginLoader.Discover(_dir);
        Assert.Single(found);
        Assert.Equal("wiz-test", found[0].Id);
        Assert.Equal("WIZ-TEST", found[0].Name);
        Assert.Equal("1.0.0", found[0].Version);
        Assert.Equal("Test.dll", found[0].DllName);
    }

    [Fact]
    public void Discover_skips_broken_manifest()
    {
        var dir = Path.Combine(_dir, "broken");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "plugin.json"), "{ not json");
        Assert.Empty(PluginLoader.Discover(_dir));
    }

    [Fact]
    public void Discover_ignores_directory_without_manifest()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "nojson"));
        Assert.Empty(PluginLoader.Discover(_dir));
    }

    [Fact]
    public void LoadEnabled_unknown_id_logs_and_returns_no_mounts()
    {
        var log = new List<string>();
        var mounts = PluginLoader.LoadEnabled(_dir, ["ghost"], Guid.NewGuid(), "ada", typeof(PluginTests).Assembly, log.Add);
        Assert.Empty(mounts);
        Assert.Contains(log, line => line.Contains("ghost") && line.Contains("нет plugin.json"));
    }

    [Fact]
    public void LoadEnabled_missing_dll_logs_and_continues()
    {
        WriteManifest(_dir, "no-dll", "Absent.dll", "Absent.Main");
        var log = new List<string>();
        var mounts = PluginLoader.LoadEnabled(_dir, ["no-dll"], Guid.NewGuid(), "ada", typeof(PluginTests).Assembly, log.Add);
        Assert.Empty(mounts);
        Assert.Contains(log, line => line.Contains("no-dll") && line.Contains("нет файла"));
    }

    [Fact]
    public void LoadEnabled_bad_entry_type_logs_error_and_does_not_throw()
    {
        WriteManifest(_dir, "bad-type", "BadType.dll", "NoSuchNs.NoSuchType");
        var dir = Path.Combine(_dir, "bad-type");
        // MZ without IL → CheatLoader BadImageFormat fail-open (не "plugin … error").
        File.WriteAllBytes(Path.Combine(dir, "BadType.dll"), [0x4D, 0x5A]);
        var log = new List<string>();
        var mounts = PluginLoader.LoadEnabled(_dir, ["bad-type"], Guid.NewGuid(), "ada", typeof(PluginTests).Assembly, log.Add);
        Assert.Empty(mounts);
        Assert.Contains(log, line =>
            line.Contains("BadType.dll", StringComparison.OrdinalIgnoreCase)
            && (line.Contains("не .NET DLL", StringComparison.Ordinal)
                || line.Contains("error", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task Api_plugins_endpoint_and_profile_field()
    {
        var host = LauncherHost.Start(new LauncherOptions
        {
            DataDirectory = _dir,
            Port = 0,
            Auth = new EmptyAuth(),
            Hubs = new EmptyHubs(),
            ServerInfo = new EmptyInfo(),
            Runner = new EmptyRunner(),
            Windows = new EmptyWindows()
        });
        using var http = new HttpClient { BaseAddress = new Uri(host.BaseUrl) };
        http.DefaultRequestHeaders.Add(ApiAuth.Header, host.ApiToken);

        // Пустая папка -> пустой список.
        var empty = await http.GetFromJsonAsync<JsonElement>("/v1/plugins");
        Assert.Equal(0, empty.GetArrayLength());

        // Манифест появляется -> список отдаёт его.
        // Сервер ищет плагины в <DataDirectory>\plugins, а не в корне данных.
        var plugins = Path.Combine(_dir, "plugins");
        Directory.CreateDirectory(plugins);
        WriteManifest(plugins, "wiz-test", "Test.dll", "Test.Main");
        var found = await http.GetFromJsonAsync<JsonElement>("/v1/plugins");
        Assert.Equal(1, found.GetArrayLength());
        Assert.Equal("wiz-test", found[0].GetProperty("id").GetString());

        // Профиль: PATCH plugins -> Detail отражает, Public тоже.
        var profile = await (await http.PostAsync("/v1/profiles", new StringContent(
            JsonSerializer.Serialize(new { type = "guest", username = "Ada" }), System.Text.Encoding.UTF8, "application/json")))
            .Content.ReadAsStringAsync();
        var id = JsonSerializer.Deserialize<JsonElement>(profile).GetProperty("id").GetGuid();

        var patched = await (await http.PatchAsync("/v1/profiles/" + id, new StringContent(
            JsonSerializer.Serialize(new { plugins = new[] { "wiz-test" } }), System.Text.Encoding.UTF8, "application/json")))
            .Content.ReadAsStringAsync();
        var patchedDoc = JsonSerializer.Deserialize<JsonElement>(patched);
        Assert.Equal("wiz-test", patchedDoc.GetProperty("plugins")[0].GetString());

        var detail = JsonSerializer.Deserialize<JsonElement>(
            await http.GetStringAsync("/v1/profiles/" + id));
        Assert.Equal("wiz-test", detail.GetProperty("plugins")[0].GetString());
        host.Dispose();
    }

    // PATCH с несколькими полями применяет все; неверный тип patcher — 400, а не тихое игнорирование.
    [Fact]
    public async Task Patch_applies_several_fields_and_rejects_wrong_typed_patcher()
    {
        var host = LauncherHost.Start(new LauncherOptions
        {
            DataDirectory = _dir,
            Port = 0,
            Auth = new EmptyAuth(),
            Hubs = new EmptyHubs(),
            ServerInfo = new EmptyInfo(),
            Runner = new EmptyRunner(),
            Windows = new EmptyWindows()
        });
        using var http = new HttpClient { BaseAddress = new Uri(host.BaseUrl) };
        http.DefaultRequestHeaders.Add(ApiAuth.Header, host.ApiToken);

        var created = await (await http.PostAsync("/v1/profiles", new StringContent(
            JsonSerializer.Serialize(new { type = "guest", username = "Ada" }), System.Text.Encoding.UTF8, "application/json")))
            .Content.ReadAsStringAsync();
        var id = JsonSerializer.Deserialize<JsonElement>(created).GetProperty("id").GetGuid();

        // Читы проверяются по папке рядом со стором: id должен существовать.
        var cheats = Path.Combine(_dir, "cheats");
        Directory.CreateDirectory(cheats);
        File.Copy(typeof(IWizardPlugin).Assembly.Location, Path.Combine(cheats, "alpha.dll"), overwrite: true);

        var patched = JsonSerializer.Deserialize<JsonElement>(await (await http.PatchAsync("/v1/profiles/" + id,
                new StringContent(
                    JsonSerializer.Serialize(new { username = "Neo", patcher = false, cheats = new[] { "alpha" } }),
                    System.Text.Encoding.UTF8, "application/json")))
            .Content.ReadAsStringAsync());

        Assert.Equal("Neo", patched.GetProperty("username").GetString());
        Assert.False(patched.GetProperty("patcher").GetBoolean());
        Assert.Equal("alpha", patched.GetProperty("cheats")[0].GetString());

        var bad = await http.PatchAsync("/v1/profiles/" + id, new StringContent(
            JsonSerializer.Serialize(new { patcher = "true" }), System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        host.Dispose();
    }

    [Fact]
    public async Task Patch_allow_third_party_round_trips()
    {
        var host = LauncherHost.Start(new LauncherOptions
        {
            DataDirectory = _dir,
            Port = 0,
            Auth = new EmptyAuth(),
            Hubs = new EmptyHubs(),
            ServerInfo = new EmptyInfo(),
            Runner = new EmptyRunner(),
            Windows = new EmptyWindows()
        });
        using var http = new HttpClient { BaseAddress = new Uri(host.BaseUrl) };
        http.DefaultRequestHeaders.Add(ApiAuth.Header, host.ApiToken);

        var created = await (await http.PostAsync("/v1/profiles", new StringContent(
            JsonSerializer.Serialize(new { type = "guest", username = "Ada" }), System.Text.Encoding.UTF8, "application/json")))
            .Content.ReadAsStringAsync();
        var id = JsonSerializer.Deserialize<JsonElement>(created).GetProperty("id").GetGuid();

        var patched = JsonSerializer.Deserialize<JsonElement>(await (await http.PatchAsync(
            "/v1/profiles/" + id,
            new StringContent(JsonSerializer.Serialize(new { allowThirdParty = true }),
                System.Text.Encoding.UTF8, "application/json")))
            .Content.ReadAsStringAsync());
        Assert.True(patched.GetProperty("allowThirdParty").GetBoolean());

        var detail = JsonSerializer.Deserialize<JsonElement>(await http.GetStringAsync("/v1/profiles/" + id));
        Assert.True(detail.GetProperty("allowThirdParty").GetBoolean());
        host.Dispose();
    }

    [Fact]
    public async Task Add_folder_writes_manifest_and_lists_package()
    {
        var host = LauncherHost.Start(new LauncherOptions
        {
            DataDirectory = _dir,
            Port = 0,
            Auth = new EmptyAuth(),
            Hubs = new EmptyHubs(),
            ServerInfo = new EmptyInfo(),
            Runner = new EmptyRunner(),
            Windows = new EmptyWindows()
        });
        using var http = new HttpClient { BaseAddress = new Uri(host.BaseUrl) };
        http.DefaultRequestHeaders.Add(ApiAuth.Header, host.ApiToken);

        var folder = Path.Combine(_dir, "cheats", "foreign");
        Directory.CreateDirectory(folder);
        var entry = Path.Combine(folder, "Entry.dll");
        File.Copy(typeof(IWizardPlugin).Assembly.Location, entry, overwrite: true);

        var ok = await http.PostAsync("/v1/patcher/add-folder", new StringContent(
            JsonSerializer.Serialize(new { path = folder }), System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.True(File.Exists(Path.Combine(folder, "cheat.json")));

        var dlls = JsonSerializer.Deserialize<JsonElement>(await http.GetStringAsync("/v1/patcher/dlls"));
        Assert.Contains(dlls.GetProperty("entries").EnumerateArray(),
            e => e.GetProperty("id").GetString() == "foreign");

        var outside = Path.Combine(_dir, "outside");
        Directory.CreateDirectory(outside);
        var bad = await http.PostAsync("/v1/patcher/add-folder", new StringContent(
            JsonSerializer.Serialize(new { path = outside }), System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        host.Dispose();
    }

    // cheats: неизвестный id, id с ';' и перебор по количеству — 400.
    [Fact]
    public async Task Patch_cheats_rejects_unknown_semicolon_and_overflow()
    {
        var host = LauncherHost.Start(new LauncherOptions
        {
            DataDirectory = _dir,
            Port = 0,
            Auth = new EmptyAuth(),
            Hubs = new EmptyHubs(),
            ServerInfo = new EmptyInfo(),
            Runner = new EmptyRunner(),
            Windows = new EmptyWindows()
        });
        using var http = new HttpClient { BaseAddress = new Uri(host.BaseUrl) };
        http.DefaultRequestHeaders.Add(ApiAuth.Header, host.ApiToken);

        var created = await (await http.PostAsync("/v1/profiles", new StringContent(
            JsonSerializer.Serialize(new { type = "guest", username = "Ada" }), System.Text.Encoding.UTF8, "application/json")))
            .Content.ReadAsStringAsync();
        var id = JsonSerializer.Deserialize<JsonElement>(created).GetProperty("id").GetGuid();

        var cheats = Path.Combine(_dir, "cheats");
        Directory.CreateDirectory(cheats);
        File.Copy(typeof(IWizardPlugin).Assembly.Location, Path.Combine(cheats, "alpha.dll"), overwrite: true);

        Task<HttpResponseMessage> Patch(object body) => http.PatchAsync("/v1/profiles/" + id,
            new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json"));

        // Мёртвый id не отказ: PATCH молча выкидывает его из выбора (KnownCheatIds).
        var dead = JsonSerializer.Deserialize<JsonElement>(await (await Patch(new { cheats = new[] { "ghost" } }))
            .Content.ReadAsStringAsync());
        Assert.Empty(dead.GetProperty("cheats").EnumerateArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await Patch(new { cheats = new[] { "a;b" } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Patch(new
        {
            cheats = Enumerable.Range(0, 33).Select(i => "id" + i).ToArray()
        })).StatusCode);

        host.Dispose();
    }

    private sealed class EmptyAuth : IAuthClient    {
        public Task<AuthLogin> LoginAsync(string authUrl, string username, string password, string? tfaCode, CancellationToken ct)
            => throw new NotImplementedException();
        public Task<AuthLogin?> RefreshAsync(string authUrl, string token, CancellationToken ct, HttpClient? http = null)
            => throw new NotImplementedException();
        public Task LogoutAsync(string authUrl, string token, CancellationToken ct)
            => throw new NotImplementedException();
    }

    private sealed class EmptyHubs : IHubSource
    {
        public Task<IReadOnlyList<ServerEntry>> GetServersAsync(string hubUrl, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ServerEntry>>([]);
    }

    private sealed class EmptyInfo : IServerInfoSource
    {
        public Task<GameServerInfo> GetInfoAsync(string address, CancellationToken ct, HttpClient? http = null) =>
            throw new NotImplementedException();
    }

    private sealed class EmptyRunner : ISessionRunner
    {
        public Task<Process> StartAsync(Profile profile, GameServerInfo info, LaunchPlan plan, string address,
            Action<string> progress, CancellationToken ct, PreflightResult? preflight = null) => throw new NotImplementedException();
    }

    private sealed class EmptyWindows : IWindowController
    {
        public void Apply(string mode, IReadOnlyList<SessionRecord> sessions, Guid? focusWindowId) { }
        public bool Focus(int processId) => false;
    }
}
