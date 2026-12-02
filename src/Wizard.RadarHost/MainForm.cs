// layer: ops | responsibility: login UI — profiles, auth, egress, start/stop radar
using Wizard.Launcher;

namespace Wizard.RadarHost;

public sealed class MainForm : Form
{
    private readonly RadarHostApp _app;
    private readonly ListBox _profiles = new() { Dock = DockStyle.Fill };
    private readonly TextBox _user = new() { PlaceholderText = "username" };
    private readonly TextBox _pass = new() { PlaceholderText = "password", UseSystemPasswordChar = true };
    private readonly TextBox _tfa = new() { PlaceholderText = "2FA (optional)" };
    private readonly ComboBox _egress = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _vpnOrProxy = new() { PlaceholderText = "VPN URI / socks5://user:pass@host:port" };
    private readonly TextBox _webhook = new();
    private readonly TextBox _logBox = new()
    {
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Vertical,
        Dock = DockStyle.Fill,
        Font = new Font(FontFamily.GenericMonospace, 9f)
    };
    private readonly Label _status = new() { AutoSize = true, Text = "idle" };
    private readonly Button _btnStart = new() { Text = "Start radar", Width = 120 };
    private readonly Button _btnStop = new() { Text = "Stop", Width = 80 };

    public MainForm(RadarHostApp app)
    {
        _app = app;
        Text = "Wizard RadarHost — MiniStation";
        Width = 920;
        Height = 640;
        StartPosition = FormStartPosition.CenterScreen;

        _egress.Items.AddRange(new object[] { "direct", "socks5", "vpn" });
        _egress.SelectedIndex = 0;
        _webhook.Text = app.Config.DiscordWebhookUrl ?? "";

        var left = new Panel { Dock = DockStyle.Left, Width = 360, Padding = new Padding(8) };
        var right = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };

        var loginPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 220,
            ColumnCount = 1,
            RowCount = 8
        };
        loginPanel.Controls.Add(new Label { Text = "Profiles", AutoSize = true });
        var profileHost = new Panel { Dock = DockStyle.Fill, Height = 100 };
        _profiles.Dock = DockStyle.Fill;
        profileHost.Controls.Add(_profiles);
        loginPanel.Controls.Add(profileHost);
        loginPanel.Controls.Add(_user);
        loginPanel.Controls.Add(_pass);
        loginPanel.Controls.Add(_tfa);
        loginPanel.Controls.Add(_egress);
        loginPanel.Controls.Add(_vpnOrProxy);

        var btnRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 36, WrapContents = false };
        var btnAdd = new Button { Text = "Add+Login", Width = 100 };
        var btnRefresh = new Button { Text = "Refresh", Width = 80 };
        btnRow.Controls.Add(btnAdd);
        btnRow.Controls.Add(btnRefresh);
        btnRow.Controls.Add(_btnStart);
        btnRow.Controls.Add(_btnStop);

        var discRow = new TableLayoutPanel { Dock = DockStyle.Top, Height = 56, ColumnCount = 1 };
        discRow.Controls.Add(new Label { Text = "Discord webhook", AutoSize = true });
        discRow.Controls.Add(_webhook);

        left.Controls.Add(discRow);
        left.Controls.Add(btnRow);
        left.Controls.Add(_status);
        left.Controls.Add(loginPanel);

        right.Controls.Add(_logBox);

        Controls.Add(right);
        Controls.Add(left);

        btnAdd.Click += async (_, _) => await LoginAsync();
        btnRefresh.Click += (_, _) => RefreshProfiles();
        _btnStart.Click += async (_, _) => await StartRadarAsync();
        _btnStop.Click += async (_, _) => await _app.Orchestrator.StopAsync();
        _profiles.SelectedIndexChanged += (_, _) => SyncSelected();

        RefreshProfiles();
        AppendLog("UI ready · server " + (_app.Config.Servers.FirstOrDefault()?.Address ?? "?"));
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

    private Guid? SelectedProfileId()
    {
        if (_profiles.SelectedItem is not string line)
            return null;
        var i = line.LastIndexOf('{');
        var j = line.LastIndexOf('}');
        if (i < 0 || j <= i)
            return null;
        return Guid.TryParse(line[(i + 1)..j], out var id) ? id : null;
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

            var profile = _app.Store.Profiles.FirstOrDefault(p =>
                              string.Equals(p.Username, username, StringComparison.OrdinalIgnoreCase)
                              && p.Type == ProfileTypes.Wizard)
                          ?? _app.Store.Add(ProfileTypes.Wizard, username, KnownUrls.WizardsAuth);

            ApplyEgress(profile.Id);

            _status.Text = "logging in…";
            var login = await _app.Auth.LoginAsync(
                profile.AuthUrl ?? KnownUrls.WizardsAuth,
                username,
                password,
                string.IsNullOrWhiteSpace(_tfa.Text) ? null : _tfa.Text.Trim(),
                CancellationToken.None);
            _app.Store.SetAuthSession(profile.Id, login.Token, login.ExpireTime);
            _app.Store.UpdateUsername(profile.Id, login.Username);
            if (login.UserId != Guid.Empty)
            {
                var p = _app.Store.Find(profile.Id)!;
                p.UserId = login.UserId;
                _app.Store.SaveProfile(p);
            }

            _pass.Clear();
            RefreshProfiles();
            _status.Text = "login ok · " + login.Username;
            AppendLog("login ok " + login.Username);
        }
        catch (Exception ex)
        {
            _status.Text = "login failed";
            AppendLog("login: " + ex.Message);
            MessageBox.Show(ex.Message, "Login failed");
        }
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

        // VPN share links — detect scheme as egress type.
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

    private async Task StartRadarAsync()
    {
        var id = SelectedProfileId();
        if (id is null)
        {
            MessageBox.Show("Select a logged-in profile.");
            return;
        }

        _app.Config.DiscordWebhookUrl = _webhook.Text.Trim();
        try { _app.Config.Save(); } catch { /* ignore */ }

        try
        {
            ApplyEgress(id.Value);
            _status.Text = "starting radar…";
            await _app.Orchestrator.StartAsync(id.Value, CancellationToken.None);
            _status.Text = "radar running";
            AppendLog("radar started");
        }
        catch (Exception ex)
        {
            _status.Text = "start failed";
            AppendLog("start: " + ex.Message);
            MessageBox.Show(ex.Message, "Start failed");
        }
    }

    public void AppendLog(string line)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => AppendLog(line));
            return;
        }

        _logBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {line}{Environment.NewLine}");
    }
}
