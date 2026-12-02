// layer: backend | responsibility: window tiling layout plus the Win32 P/Invoke window controller
using System.Runtime.InteropServices;

namespace Wizard.Launcher;

public readonly record struct PixelRect(int X, int Y, int Width, int Height);

public static class WindowLayout
{
    public static IReadOnlyList<PixelRect> Tile(PixelRect area, int count, string mode)
    {
        count = Math.Clamp(count, 0, 4);
        if (count == 0)
            return [];
        if (mode == "fullscreen" || count == 1)
            return [area];

        var midX = area.X + area.Width / 2;
        var midY = area.Y + area.Height / 2;
        var leftWidth = area.Width / 2;
        var rightWidth = area.Width - leftWidth;
        var topHeight = area.Height / 2;
        var bottomHeight = area.Height - topHeight;
        if (count == 2)
        {
            return
            [
                new PixelRect(area.X, area.Y, leftWidth, area.Height),
                new PixelRect(midX, area.Y, rightWidth, area.Height)
            ];
        }

        if (count == 3)
        {
            return
            [
                new PixelRect(area.X, area.Y, leftWidth, area.Height),
                new PixelRect(midX, area.Y, rightWidth, topHeight),
                new PixelRect(midX, midY, rightWidth, bottomHeight)
            ];
        }

        return
        [
            new PixelRect(area.X, area.Y, leftWidth, topHeight),
            new PixelRect(midX, area.Y, rightWidth, topHeight),
            new PixelRect(area.X, midY, leftWidth, bottomHeight),
            new PixelRect(midX, midY, rightWidth, bottomHeight)
        ];
    }
}

public interface IWindowController
{
    void Apply(string mode, IReadOnlyList<SessionRecord> sessions, Guid? focusWindowId);
    bool Focus(int processId);
}

public sealed class Win32WindowController : IWindowController
{
    public void Apply(string mode, IReadOnlyList<SessionRecord> sessions, Guid? focusWindowId)
    {
        if (mode is not ("fullscreen" or "tile4"))
            throw new ApiException(400, "bad_request", "Режим окна: fullscreen или tile4.");

        var area = WorkArea();
        var rects = WindowLayout.Tile(area, Math.Min(sessions.Count, 4), mode);
        for (var i = 0; i < rects.Count && i < sessions.Count; i++)
        {
            var hwnd = NativeWindow.FindMainWindow(sessions[i].ProcessId);
            if (hwnd == IntPtr.Zero)
                continue;
            var rect = rects[i];
            NativeWindow.Move(hwnd, rect.X, rect.Y, rect.Width, rect.Height);
        }

        if (focusWindowId is { } id)
        {
            var session = sessions.FirstOrDefault(s => s.WindowId == id);
            if (session != null)
                Focus(session.ProcessId);
        }
    }

    public bool Focus(int processId)
    {
        var hwnd = NativeWindow.FindMainWindow(processId);
        if (hwnd == IntPtr.Zero)
            return false;
        NativeWindow.Focus(hwnd);
        return true;
    }

    private static PixelRect WorkArea()
    {
        var rect = new NativeWindow.Rect();
        if (!NativeWindow.SystemParametersInfo(0x0030, 0, ref rect, 0))
            return new PixelRect(0, 0, 1280, 720);
        return new PixelRect(rect.Left, rect.Top, Math.Max(1, rect.Right - rect.Left), Math.Max(1, rect.Bottom - rect.Top));
    }
}

internal static class NativeWindow
{
    public static IntPtr FindMainWindow(int processId)
    {
        IntPtr found = IntPtr.Zero;
        var best = 0;
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid != (uint)processId || !IsWindowVisible(hwnd))
                return true;
            if (GetWindow(hwnd, 4) != IntPtr.Zero)
                return true;
            if (!GetWindowRect(hwnd, out var rect))
                return true;
            var area = Math.Max(0, rect.Right - rect.Left) * Math.Max(0, rect.Bottom - rect.Top);
            if (area > best)
            {
                best = area;
                found = hwnd;
            }

            return true;
        }, IntPtr.Zero);
        return found;
    }

    public static void Move(IntPtr hwnd, int x, int y, int width, int height)
    {
        ShowWindow(hwnd, 9);
        SetWindowPos(hwnd, new IntPtr(0), x, y, width, height, 0x0040);
    }

    public static void Focus(IntPtr hwnd)
    {
        var foreground = GetForegroundWindow();
        var foregroundThread = GetWindowThreadProcessId(foreground, out _);
        var targetThread = GetWindowThreadProcessId(hwnd, out _);
        var current = GetCurrentThreadId();
        AttachThreadInput(current, foregroundThread, true);
        AttachThreadInput(current, targetThread, true);
        ShowWindow(hwnd, 9);
        SetForegroundWindow(hwnd);
        AttachThreadInput(current, foregroundThread, false);
        AttachThreadInput(current, targetThread, false);
    }

    public static void SetTitle(IntPtr hwnd, string title) =>
        SetWindowText(hwnd, title ?? "");

    public static void Minimize(IntPtr hwnd) =>
        ShowWindow(hwnd, 6); // SW_MINIMIZE

    /// <summary>Wait briefly for the game HWND, then apply title and optional minimize.</summary>
    public static async Task DecorateAsync(int processId, string title, bool minimizeAfterConnect, CancellationToken ct)
    {
        for (var i = 0; i < 40; i++)
        {
            ct.ThrowIfCancellationRequested();
            var hwnd = FindMainWindow(processId);
            if (hwnd != IntPtr.Zero)
            {
                if (!string.IsNullOrWhiteSpace(title))
                    SetTitle(hwnd, title);
                if (minimizeAfterConnect)
                    Minimize(hwnd);
                return;
            }

            await Task.Delay(250, ct);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect lpRect);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SystemParametersInfo(int uiAction, int uiParam, ref Rect pvParam, int fWinIni);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetWindowText(IntPtr hWnd, string lpString);
}
