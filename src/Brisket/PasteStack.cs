using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Brisket;

/// <summary>
/// Collects copies in order, then hands them out one per Ctrl+V. While a stack is active, a low-level
/// keyboard hook watches for Ctrl+V and swaps the next item onto the clipboard just before the paste lands.
/// The hook only exists while the stack does.
/// </summary>
public sealed class PasteStack
{
    private readonly App _app;
    private readonly List<ClipItem> _items = new();
    private int _next;
    private IntPtr _hook;
    private HookProc? _proc; // kept in a field so the garbage collector can't free it while Windows holds it

    public bool Active { get; private set; }
    public int Count => _items.Count;
    public int Pasted => _next;
    public ClipItem? NextItem => _next < _items.Count ? Ordered()[_next] : null;
    /// <summary>What is still to be pasted, next first.</summary>
    public IReadOnlyList<ClipItem> Upcoming => Ordered().Skip(_next).ToList();
    public event Action? Changed;

    public PasteStack(App app) => _app = app;

    /// <summary>Starts a stack, optionally pre-filled (from cards picked on the shelf).</summary>
    public void Start(IEnumerable<ClipItem>? preset = null)
    {
        _items.Clear();
        if (preset is not null) _items.AddRange(preset);
        _next = 0;
        Active = true;
        InstallHook();
        Changed?.Invoke();
    }

    public void Stop()
    {
        if (!Active) return;
        Active = false;
        RemoveHook();
        _items.Clear();
        _next = 0;
        Changed?.Invoke();
    }

    public void Toggle()
    {
        if (Active) Stop(); else Start();
    }

    /// <summary>Called for every new copy while the stack is active.</summary>
    public void Add(ClipItem item)
    {
        if (!Active) return;
        _items.Add(item);
        Changed?.Invoke();
    }

    /// <summary>Moves an item that hasn't been pasted yet. Both positions count from the next paste (0).</summary>
    public void Move(int from, int to)
    {
        var ordered = Ordered().ToList();
        from += _next;
        to = Math.Clamp(to + _next, _next, ordered.Count - 1);
        if (from < _next || from >= ordered.Count || from == to) return;
        var item = ordered[from];
        ordered.RemoveAt(from);
        ordered.Insert(to, item);
        // Store it back in copy order, so later copies still land where the order setting puts them.
        if (_app.Settings.StackReverse) ordered.Reverse();
        _items.Clear();
        _items.AddRange(ordered);
        Changed?.Invoke();
    }

    private List<ClipItem> Ordered() => _app.Settings.StackReverse ? Enumerable.Reverse(_items).ToList() : _items;

    // Ctrl+V detection

    private void InstallHook()
    {
        if (_hook != IntPtr.Zero) return;
        _proc = OnKey;
        using var module = Process.GetCurrentProcess().MainModule;
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(module?.ModuleName), 0);
    }

    private void RemoveHook()
    {
        if (_hook == IntPtr.Zero) return;
        UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
        _proc = null;
    }

    private IntPtr OnKey(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && (wParam == WM_KEYDOWN || wParam == WM_SYSKEYDOWN))
        {
            var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            var ours = info.dwExtraInfo == Native.OwnKeystroke; // Brisket's own Ctrl+V from the shelf
            var ctrl = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;
            // Ctrl+Shift+V or Ctrl+Alt+V can be the shortcut that opens the shelf; that mustn't use up a card.
            var opensShelf = info.vkCode == VK_V && IsShelfShortcut();
            if (!ours && ctrl && info.vkCode == VK_V && !opensShelf && NextItem is { } item)
            {
                // Put the next item on the clipboard now; the paste that follows reads it.
                if (!Paster.Copy(new[] { item }, plain: false, _app.Watcher)) return CallNextHookEx(_hook, code, wParam, lParam);
                _next++;
                Changed?.Invoke();
                if (_next >= _items.Count)
                {
                    // Let this last paste finish, then end the stack.
                    var done = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                    done.Tick += (_, _) => { done.Stop(); Stop(); };
                    done.Start();
                }
            }
        }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    private bool IsShelfShortcut()
    {
        if (!Shortcuts.TryParse(_app.Settings.Shortcut, out var mods, out var key) || key != VK_V) return false;
        bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;
        uint now = 0;
        if (Down(VK_CONTROL)) now |= Native.MOD_CONTROL;
        if (Down(0x10)) now |= Native.MOD_SHIFT;
        if (Down(0x12)) now |= Native.MOD_ALT;
        if (Down(0x5B) || Down(0x5C)) now |= Native.MOD_WIN;
        return now == mods;
    }

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode, scanCode, flags, time;
        public IntPtr dwExtraInfo;
    }

    private const int WH_KEYBOARD_LL = 13;
    private static readonly IntPtr WM_KEYDOWN = 0x0100, WM_SYSKEYDOWN = 0x0104;
    private const uint VK_V = 0x56;
    private const int VK_CONTROL = 0x11;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint threadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
}
