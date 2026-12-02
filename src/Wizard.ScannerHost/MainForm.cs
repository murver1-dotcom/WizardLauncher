// layer: ops | responsibility: ScannerHost UI — accounts, proxies, DLL pick, start/stop
using Wizard.Launcher;

namespace Wizard.ScannerHost;

public sealed class MainForm : Form
{
    private readonly ScannerHostApp _app;
    private readonly ListBox _profiles = new() { Dock = DockStyle.Fill };
    private readonly TextBox _user = new() { PlaceholderText = "username" };
    private readonly TextBox _pass = new() { PlaceholderText = "password", UseSystemPasswordChar = true };
    private readonly TextBox _tfa = new() { PlaceholderText = "2FA (optional)" };
    private readonly ComboBox _egress = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _proxyPick = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280 };
    private readonly TextBox _vpnOrProxy = new() { PlaceholderText = "socks5://user:pass@host:port or vpn uri" };
    private readonly ComboBox _dllPick = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280 };
    private readonly TextBox _logBox = new()
    {
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Vertical,
        Dock = DockStyle.Fill,
        Font = new Font(FontFamily.GenericMonospace, 9f)
    };
    private readonly Label _status = new() { AutoSize = true, Text = "idle" };
    private readonly Label _logPath = new() { AutoSize = true };
    private List<CheatEntry> _cheats = [];

    public MainForm(ScannerHostApp app)
    {
        _app = app;
        Text = "Wizard ScannerHost";
        Width = 980;
        Height = 680;
        StartPosition = FormStartPosition.CenterScreen;

        _egress.Items.AddRange(["direct", "socks5", "vpn"]);
        _egress.SelectedIndex = 0;
        _logPath.Text = "log: " + app.UnifiedLog.Path;

        var left = new Panel { Dock = DockStyle.Left, Width = 400, Padding = new Padding(8) };
        var right = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };

        var stack = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1 };
        stack.Controls.Add(new Label { Text = "Profiles", AutoSize = true });
        var profileHost = new Panel { Height = 120, Dock = DockStyle.Top };
        _profiles.Dock = DockStyle.Fill;
        profileHost.Controls.Add(_profiles);
        stack.Controls.Add(profileHost);
        stack.Controls.Add(_user);
        stack.Controls.Add(_pass);
        stack.Controls.Add(_tfa);
        stack.Controls.Add(new Label { Text = "Egress", AutoSize = true });
        stack.Controls.Add(_egress);
        stack.Controls.Add(new Label { Text = "Proxy list (config/proxies.txt)", AutoSize = true });
        stack.Controls.Add(_proxyPick);
        stack.Controls.Add(_vpnOrProxy);
        stack.Controls.Add(new Label { Text = "Scan DLL", AutoSize = true });
        stack.Controls.Add(_dllPick);
        stack.Controls.Add(_logPath);
        stack.Controls.Add(_status);

        var btnRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 72, WrapContents = true };
        var btnAdd = new Button { Text = "Add+Login", Width = 100 };
        var btnImport = new Button { Text = "Import accounts.txt", Width = 140 };
        var btnRefresh = new Button { Text = "Refresh", Width = 80 };
        var btnStart = new Button { Text = "Start scan", Width = 110 };
        var btnStop = new Button { Text = "Stop", Width = 80 };
        var btnOpenLog = new Button { Text = "Open log", Width = 90 };
        btnRow.Controls.AddRange([btnAdd, btnImport, btnRefresh, btnStart, btnStop, btnOpenLog]);

        left.Controls.Add(btnRow);
        left.Controls.Add(stack);
        right.Controls.Add(_logBox);
        Controls.Add(right);
        Controls.Add(left);

        btnAdd.Click += async (_, _) => await LoginAsync();
        btnImport.Click += async (_, _) => await ImportAccountsAsync();
        btnRefresh.Click += (_, _) => { RefreshProfiles(); RefreshProxies(); RefreshDlls(); };
        btnStart.Click += async (_, _) => await StartScanAsync();
        btnStop.Click += async (_, _) => await _app.Orchestrator.StopAsync();
        btnOpenLog.Click += (_, _) =>
        {
            try { System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{_app.UnifiedLog.Path}\""); }
            catch (Exception ex) { AppendLog("open log: " + ex.Message); }
        };
        _proxyPick.SelectedIndexChanged += (_, _) =>
        {
            if (_proxyPick.SelectedItem is string s && s != "(none)")
                _vpnOrProxy.Text = s;
        };
        _dllPick.SelectedIndexChanged += (_, _) => ApplyDllSelection();
        _profiles.SelectedIndexChanged += (_, _) => SyncSelected();

        RefreshProfiles();
        RefreshProxies();
        RefreshDlls();
        AppendLog("UI ready · server " + (_app.Config.Servers.FirstOrDefault()?.Address ?? "?"));
    }

    public void AppendLog(string msg)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => AppendLog(msg));
            return;
        }

        _logBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {msg}{Environment.NewLine}");
    }

    private void RefreshProfiles()
    {
        _profiles.Items.Clear();
        foreach (var p in _app.Store.Profiles.OrderBy(p => p.Username))
        {
            var token = p.TokenValid(DateTimeOffset.UtcNow) ? "ok" : "no-token";
            _profiles.Items.Add($"{p.Username} [{p.Type}] egress={p.EgressType} auth={token} {{{p.Id:N}}}");
        }
    }

    private void RefreshProxies()
    {
        _proxyPick.Items.Clear();
        _proxyPick.Items.Add("(none)");
        foreach (var line in _app.LoadProxyLines())
            _proxyPick.Items.Add(line);
        _proxyPick.SelectedIndex = 0;
    }

    private void RefreshDlls()
    {
        _dllPick.Items.Clear();
        _cheats = _app.ListCheats().ToList();
        foreach (var e in _cheats)
            _dllPick.Items.Add($"{e.Name} ({e.Id}) · {e.FileName}");
        var preferIdx = _cheats.FindIndex(e =>
            string.Equals(e.Id, _app.Config.ScanCheatId, StringComparison.OrdinalIgnoreCase)
            || e.Id.Contains("scan", StringComparison.OrdinalIgnoreCase));
        if (preferIdx >= 0)
            _dllPick.SelectedIndex = preferIdx;
        else if (_dllPick.Items.Count > 0)
            _dllPick.SelectedIndex = 0;
        ApplyDllSelection();
    }

    private void ApplyDllSelection()
    {
        var i = _dllPick.SelectedIndex;
        if (i < 0 || i >= _cheats.Count)
            return;
        _app.Orchestrator.SelectedCheatId = _cheats[i].Id;
    }

    private Guid? SelectedProfileId()
    {
        if (_profiles.SelectedItem is not string line)
            return null;
        var a = line.LastIndexOf('{');
        var b = line.LastIndexOf('}');
        if (a < 0 || b <= a)
            return null;
        return Guid.TryParse(line[(a + 1)..b], out var id) ? id : null;
    }

    private void SyncSelected()
    {
        var id = SelectedProfileId();
        if (id is null)
            return;
        var p = _app.Store.Find(id.Value);
        if (p is null)
            return;
        _user.Text = p.Username;
        var idx = _egress.Items.IndexOf(p.EgressType ?? "direct");
        _egress.SelectedIndex = idx >= 0 ? idx : 0;
        _vpnOrProxy.Text = p.VpnConfig ?? (p.Proxy is null
            ? ""
            : $"socks5://{p.Proxy.Username}:{p.Proxy.Password}@{p.Proxy.Host}:{p.Proxy.Port}");
    }

    private async Task LoginAsync()
    {
        try
        {
            var username = _user.Text.Trim();
            var password = _pass.Text;
            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
            {
                MessageBox.Show("Username and password required.");
                return;
            }

            await LoginOneAsync(username, password, string.IsNullOrWhiteSpace(_tfa.Text) ? null : _tfa.Text.Trim());
            _pass.Clear();
            RefreshProfiles();
        }
        catch (Exception ex)
        {
            _status.Text = "login failed";
            AppendLog("login: " + ex.Message);
            MessageBox.Show(ex.Message, "Login failed");
        }
    }

    private async Task ImportAccountsAsync()
    {
        var path = _app.ResolveConfigSideFile(_app.Config.AccountsFile ?? "accounts.txt");
        if (!File.Exists(path))
        {
            MessageBox.Show("No accounts file at:\n" + path + "\n\nUse config/accounts.example.txt → accounts.txt (user pass per line).");
            return;
        }

        var ok = 0;
        var fail = 0;
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            var hash = line.IndexOf('#');
            if (hash >= 0)
                line = line[..hash].Trim();
            var parts = line.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                AppendLog("import skip (need user pass): " + raw);
                fail++;
                continue;
            }

            try
            {
                await LoginOneAsync(parts[0], parts[1], null);
                ok++;
            }
            catch (Exception ex)
            {
                fail++;
                AppendLog("import fail " + parts[0] + ": " + ex.Message);
            }
        }

        RefreshProfiles();
        _status.Text = $"import done · ok={ok} fail={fail}";
        AppendLog(_status.Text);
    }

    private async Task LoginOneAsync(string username, string password, string? tfa)
    {
        var profile = _app.Store.Profiles.FirstOrDefault(p =>
                          string.Equals(p.Username, username, StringComparison.OrdinalIgnoreCase)
                          && p.Type == ProfileTypes.Wizard)
                      ?? _app.Store.Add(ProfileTypes.Wizard, username, KnownUrls.WizardsAuth);

        ApplyEgress(profile.Id);
        _status.Text = "logging in… " + username;
        var login = await _app.Auth.LoginAsync(
            profile.AuthUrl ?? KnownUrls.WizardsAuth,
            username,
            password,
            tfa,
            CancellationToken.None);
        _app.Store.SetAuthSession(profile.Id, login.Token, login.ExpireTime);
        _app.Store.UpdateUsername(profile.Id, login.Username);
        if (login.UserId != Guid.Empty)
        {
            var p = _app.Store.Find(profile.Id)!;
            p.UserId = login.UserId;
            _app.Store.SaveProfile(p);
        }

        _status.Text = "login ok · " + login.Username;
        AppendLog("login ok " + login.Username);
    }

    private void ApplyEgress(Guid profileId)
    {
        var kind = _egress.SelectedItem?.ToString() ?? "direct";
        var raw = _vpnOrProxy.Text.Trim();
        if (kind == "direct" || string.IsNullOrWhiteSpace(raw))
        {
            _app.Store.SetEgress(profileId, EgressTypes.Direct, null, null);
            return;
        }

        if (kind == "socks5" || raw.StartsWith("socks5://", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryParseSocks(raw, out var proxy))
                throw new InvalidOperationException("Bad socks5 URL.");
            _app.Store.SetEgress(profileId, EgressTypes.Socks5, proxy, null);
            return;
        }

        var type = EgressTypes.Direct;
        if (Uri.TryCreate(raw, UriKind.Absolute, out var uri))
        {
            type = uri.Scheme.ToLowerInvariant() switch
            {
                "vless" => EgressTypes.Vless,
                "vmess" => EgressTypes.Vmess,
                "trojan" => EgressTypes.Trojan,
                "ss" => EgressTypes.Shadowsocks,
                "hysteria2" or "hy2" => EgressTypes.Hysteria2,
                "wireguard" => EgressTypes.Wireguard,
                _ => EgressTypes.Vless
            };
        }

        _app.Store.SetEgress(profileId, type, null, raw);
    }

    private static bool TryParseSocks(string raw, out ProxySettings proxy)
    {
        proxy = new ProxySettings();
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri))
            return false;
        proxy.Host = uri.Host;
        proxy.Port = uri.Port > 0 ? uri.Port : 1080;
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            var parts = uri.UserInfo.Split(':', 2);
            proxy.Username = Uri.UnescapeDataString(parts[0]);
            if (parts.Length > 1)
                proxy.Password = Uri.UnescapeDataString(parts[1]);
        }

        return !string.IsNullOrWhiteSpace(proxy.Host);
    }

    private async Task StartScanAsync()
    {
        var id = SelectedProfileId();
        if (id is null)
        {
            MessageBox.Show("Select a logged-in profile.");
            return;
        }

        try
        {
            ApplyDllSelection();
            ApplyEgress(id.Value);
            _status.Text = "starting scan…";
            await _app.Orchestrator.StartAsync(id.Value, CancellationToken.None);
            _status.Text = "scan running";
            AppendLog("scan started · cheat=" + _app.Orchestrator.SelectedCheatId);
        }
        catch (Exception ex)
        {
            _status.Text = "start failed";
            AppendLog("start: " + ex.Message);
            MessageBox.Show(ex.Message, "Start failed");
        }
    }
}
