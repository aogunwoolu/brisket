using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Brisket;

internal static class Native
{
    public const int WM_CLIPBOARDUPDATE = 0x031D;
    public const int WM_HOTKEY = 0x0312;

    public const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_WIN = 0x8, MOD_NOREPEAT = 0x4000;

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll")]
    public static extern IntPtr GetClipboardOwner();

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);

    [DllImport("user32.dll")]
    public static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

    /// <summary>Full path of the program that owns a window, or null.</summary>
    public static string? ProcessPathOfWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0) return null;
        var handle = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            var size = sb.Capacity;
            return QueryFullProcessImageName(handle, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    // Keyboard input for pasting into the previous window

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public KEYBDINPUT ki;
        private readonly long _padding; // INPUT is a union; keep it the size of the largest member
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, INPUT[] inputs, int size);

    private const ushort VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_V = 0x56, VK_LWIN = 0x5B;
    private const uint KEYEVENTF_KEYUP = 0x2;

    /// <summary>Marks keystrokes Brisket sends itself, so the paste stack can tell them apart from yours.</summary>
    public static readonly IntPtr OwnKeystroke = new(0x4252534B);

    /// <summary>Releases any held modifiers, then presses Ctrl+V.</summary>
    public static void SendCtrlV()
    {
        var keys = new (ushort vk, bool up)[]
        {
            (VK_SHIFT, true), (VK_MENU, true), (VK_LWIN, true),
            (VK_CONTROL, false), (VK_V, false), (VK_V, true), (VK_CONTROL, true),
        };
        var inputs = new INPUT[keys.Length];
        for (var i = 0; i < keys.Length; i++)
            inputs[i] = new INPUT { type = 1, ki = new KEYBDINPUT { wVk = keys[i].vk, dwFlags = keys[i].up ? KEYEVENTF_KEYUP : 0, dwExtraInfo = OwnKeystroke } };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    [DllImport("kernel32.dll")]
    public static extern bool SetProcessWorkingSetSize(IntPtr process, nint min, nint max);

    // Remembering and restoring which control had keyboard focus

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct GUITHREADINFO
    {
        public int cbSize;
        public uint flags;
        public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
        public RECT rcCaret;
    }

    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GUITHREADINFO info);

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint attach, uint attachTo, bool doAttach);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern IntPtr SetFocus(IntPtr hwnd);

    /// <summary>The control inside a window that currently has keyboard focus (a text box, say).</summary>
    public static IntPtr FocusedControl(IntPtr window)
    {
        if (window == IntPtr.Zero) return IntPtr.Zero;
        var thread = GetWindowThreadProcessId(window, out _);
        var info = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
        return GetGUIThreadInfo(thread, ref info) ? info.hwndFocus : IntPtr.Zero;
    }

    /// <summary>
    /// Brings a window back to the front and puts focus back on the control that had it.
    /// Must be called while this app is still in the foreground, or Windows refuses.
    /// </summary>
    public static void RestoreFocus(IntPtr window, IntPtr control)
    {
        if (window == IntPtr.Zero) return;
        SetForegroundWindow(window);
        if (control == IntPtr.Zero) return;
        var theirs = GetWindowThreadProcessId(window, out _);
        var ours = GetCurrentThreadId();
        if (theirs == ours) { SetFocus(control); return; }
        if (!AttachThreadInput(ours, theirs, true)) return;
        try { SetFocus(control); }
        finally { AttachThreadInput(ours, theirs, false); }
    }

    // Finding the screen to show the shelf on

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor, rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT pt);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    /// <summary>
    /// Moves a window to span the bottom of the work area on the screen holding <paramref name="near"/>
    /// (or the mouse, if that's not set). Height is in device-independent units and is scaled for that screen.
    /// </summary>
    public static void DockToBottom(IntPtr hwnd, IntPtr near, double heightDip)
    {
        const uint MONITOR_DEFAULTTONEAREST = 2;
        IntPtr monitor;
        if (near != IntPtr.Zero) monitor = MonitorFromWindow(near, MONITOR_DEFAULTTONEAREST);
        else { GetCursorPos(out var pt); monitor = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST); }

        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref info)) return;
        var scale = GetDpiForMonitor(monitor, 0, out _, out var dpiY) == 0 ? dpiY / 96.0 : 1.0;
        var height = (int)Math.Round(heightDip * scale);
        var work = info.rcWork;
        const uint SWP_NOACTIVATE = 0x0010;
        SetWindowPos(hwnd, new IntPtr(-1) /* topmost */, work.Left, work.Bottom - height, work.Right - work.Left, height, SWP_NOACTIVATE);
    }
}
