// layer: frontend | responsibility: WinForms shell — WebView2 host, token injection, close and stop handling
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Wizard.Launcher.App;

internal sealed class MainForm : Form
{
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    private readonly string _apiToken;
    private readonly Action? _onClosing;
    private readonly NotifyIcon _tray;
    private int _closing;
    private Rectangle _windowedBounds;
    private bool _fullscreen;
    private bool _minimizeToTray;
    private bool _allowClose;

    public MainForm(string url, string apiToken, Action? onClosing = null)
    {
        _apiToken = apiToken;
        _onClosing = onClosing;
        Text = "Wizard Launcher";
        Width = 1280;
        Height = 800;
        MinimumSize = new Size(980, 640);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(5, 5, 5);
        KeyPreview = true;
        var appIcon = LoadAppIcon();
        Icon = appIcon;
        _tray = new NotifyIcon
        {
            Text = "Wizard Launcher",
            Visible = true,
            Icon = appIcon
        };
        _tray.DoubleClick += (_, _) => RestoreFromTray();
        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("Открыть", null, (_, _) => RestoreFromTray());
        trayMenu.Items.Add("Выход", null, (_, _) =>
        {
            _allowClose = true;
            Close();
        });
        _tray.ContextMenuStrip = trayMenu;
        Resize += (_, _) =>
        {
            if (_minimizeToTray && WindowState == FormWindowState.Minimized)
                HideToTray();
        };
        KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Escape || !_fullscreen) return;
            e.Handled = true;
            SetFullscreen(false);
            try { _web.CoreWebView2?.PostWebMessageAsJson("{\"fullscreen\":false}"); }
            catch (InvalidOperationException) { }
        };
        Controls.Add(_web);
        // Окна игры не должны пережить лаунчер: гасим сессии один раз, до выгрузки.
        FormClosing += (_, e) =>
        {
            if (_allowClose)
            {
                // Explicit exit from tray menu.
            }
            else if (_minimizeToTray)
            {
                // Yes = close for real, No = stay, Cancel = hide to tray.
                var answer = MessageBox.Show(
                    "Закрыть лаунчер? Открытые игровые окна тоже завершатся.\n\nДа — закрыть · Нет — остаться · Отмена — свернуть в трей.",
                    "Wizard",
                    MessageBoxButtons.YesNoCancel,
                    MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button3);
                if (answer == DialogResult.Cancel)
                {
                    e.Cancel = true;
                    HideToTray();
                    return;
                }
                if (answer != DialogResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
            }
            else
            {
                var answer = MessageBox.Show(
                    "Закрыть лаунчер? Открытые игровые окна тоже завершатся.",
                    "Wizard",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2);
                if (answer != DialogResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
            }

            _tray.Visible = false;
            if (Interlocked.Exchange(ref _closing, 1) != 0)
                return;
            try
            {
                _onClosing?.Invoke();
            }
            catch (Exception)
            {
                // Выход не должен зависать из-за уборки.
            }
        };
        Load += async (_, _) =>
        {
            UseDarkCaption();
            var folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WizardLauncher",
                "webview");
            try
            {
                var environment = await CoreWebView2Environment.CreateAsync(null, folder);
                await _web.EnsureCoreWebView2Async(environment);
                _web.CoreWebView2.Settings.AreDevToolsEnabled = true;
                _web.CoreWebView2.WebMessageReceived += OnWebMessage;
                _web.CoreWebView2.NewWindowRequested += (_, args) =>
                {
                    args.Handled = true;
                    if (!string.IsNullOrWhiteSpace(args.Uri))
                        OpenInBrowser(args.Uri);
                };
                // Токен инжектится в каждый документ, поэтому главный фрейм не должен уходить с нашего origin:
                // чужие навигации отменяем, а http(s) открываем в системном браузере без токена.
                var baseUri = new Uri(url);
                _web.CoreWebView2.NavigationStarting += (_, args) =>
                {
                    if (IsAllowedNavigation(args.Uri, baseUri))
                        return;
                    args.Cancel = true;
                    if (Uri.TryCreate(args.Uri, UriKind.Absolute, out var target)
                        && target.Scheme is "http" or "https")
                        OpenInBrowser(target.ToString());
                };
                // Скрипт выполняется до любых скриптов страницы на каждом документе.
                // С токеном API не попадает в исходник app.js и не отдаётся вместе со статикой.
                await _web.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(
                    $"window.__WIZARD_TOKEN={System.Text.Json.JsonSerializer.Serialize(_apiToken)};");
                _web.Source = new Uri(url + "/");
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "WebView2 не запустился: " + ex.Message
                    + "\n\nПоставь «WebView2 Runtime» с Microsoft и перезапусти лаунчер.",
                    "Wizard",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UseDarkCaption();
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        try
        {
            using var doc = JsonDocument.Parse(args.WebMessageAsJson);
            if (doc.RootElement.TryGetProperty("fullscreen", out var flag)
                && flag.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                var on = flag.GetBoolean();
                BeginInvoke(() => SetFullscreen(on));
            }

            if (doc.RootElement.TryGetProperty("minimizeToTray", out var tray)
                && tray.ValueKind is JsonValueKind.True or JsonValueKind.False)
                _minimizeToTray = tray.GetBoolean();
        }
        catch (JsonException)
        {
            // Ignore malformed host messages.
        }
    }

    private void HideToTray()
    {
        ShowInTaskbar = false;
        Hide();
        _tray.Visible = true;
        _tray.ShowBalloonTip(1500, "Wizard Launcher", "Лаунчер свёрнут в трей.", ToolTipIcon.Info);
    }

    private void RestoreFromTray()
    {
        _tray.Visible = true;
        ShowInTaskbar = true;
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private static Icon LoadAppIcon()
    {
        try
        {
            var beside = Path.Combine(AppContext.BaseDirectory, "Assets", "wizard.ico");
            if (File.Exists(beside))
                return new Icon(beside);
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exe))
            {
                var extracted = Icon.ExtractAssociatedIcon(exe);
                if (extracted != null)
                    return extracted;
            }
        }
        catch (Exception)
        {
            // Fall through to stock icon.
        }

        return SystemIcons.Application;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _tray.Dispose();
        base.Dispose(disposing);
    }

    private void SetFullscreen(bool on)
    {
        if (on == _fullscreen && (on || FormBorderStyle != FormBorderStyle.None))
            return;
        _fullscreen = on;
        if (on)
        {
            if (FormBorderStyle != FormBorderStyle.None)
                _windowedBounds = Bounds;
            FormBorderStyle = FormBorderStyle.None;
            WindowState = FormWindowState.Normal;
            Bounds = Screen.FromControl(this).Bounds;
        }
        else
        {
            FormBorderStyle = FormBorderStyle.Sizable;
            WindowState = FormWindowState.Normal;
            if (_windowedBounds.Width > 0 && _windowedBounds.Height > 0)
                Bounds = _windowedBounds;
            UseDarkCaption();
        }
    }

    private void UseDarkCaption()
    {
        if (!IsHandleCreated) return;
        var on = 1;
        DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int));
        var caption = ColorTranslator.ToWin32(Color.FromArgb(5, 5, 5));
        DwmSetWindowAttribute(Handle, 35, ref caption, sizeof(int));
        var text = ColorTranslator.ToWin32(Color.FromArgb(237, 237, 237));
        DwmSetWindowAttribute(Handle, 36, ref text, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private static void OpenInBrowser(string uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        }
        catch (Exception)
        {
            // Сбой открытия системного браузера не должен ронять окно лаунчера.
        }
    }

    // Разрешаем только http://{127.0.0.1|localhost}:{port} — тот же origin, куда инжектится токен.
    private static bool IsAllowedNavigation(string rawUri, Uri baseUri)
    {
        return Uri.TryCreate(rawUri, UriKind.Absolute, out var target)
               && target.Scheme == "http"
               && (target.Host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
                   || target.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
               && target.Port == baseUri.Port;
    }
}
