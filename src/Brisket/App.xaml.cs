using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Brisket;

public partial class App : Application
{
    private const string InstanceMutexName = @"Local\Brisket.SingleInstance";
    private const string ShowEventName = @"Local\Brisket.Show";
    private const int HotkeyId = 1;

    private Mutex? _instanceMutex;
    private EventWaitHandle? _showEvent;
    private Forms.NotifyIcon? _tray;
    private ShelfWindow? _shelf;
    private SettingsWindow? _settingsWindow;
    private TrayFlyout? _flyout;
    private DateTime _flyoutClosedAt;
    private DispatcherTimer? _trimTimer;

    public Settings Settings { get; private set; } = new();
    public ClipStore Store { get; private set; } = null!;
    public PinboardStore Pinboards { get; private set; } = null!;
    public ClipboardWatcher Watcher { get; private set; } = null!;
    public bool IsQuitting { get; private set; }
    public bool HotkeyFailed { get; private set; }

    public static new App Current => (App)Application.Current;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _instanceMutex = new Mutex(true, InstanceMutexName, out var first);
        if (!first)
        {
            try { EventWaitHandle.OpenExisting(ShowEventName).Set(); } catch { }
            Shutdown();
            return;
        }
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        new Thread(() => { while (_showEvent.WaitOne()) Dispatcher.BeginInvoke(OpenShelf); }) { IsBackground = true }.Start();

        Settings = Settings.Load();
        Store = new ClipStore();
        Pinboards = new PinboardStore();
        Watcher = new ClipboardWatcher(Settings, Store);
        Watcher.HotkeyPressed += ToggleShelf;
        StartupEntry.Set(Settings.StartWithWindows);
        RegisterShortcut();

        Palette.Apply(Resources);
        CreateTray();
        SystemEvents.UserPreferenceChanged += (_, _) => Dispatcher.BeginInvoke(() => { Palette.Apply(Resources); UpdateTray(); });

        // Clear out old history now and once a day.
        Prune();
        var daily = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromHours(6) };
        daily.Tick += (_, _) => Prune();
        daily.Start();

        // The shelf window is built once, up front, so the shortcut opens it instantly.
        _shelf = new ShelfWindow();

        if (!e.Args.Contains("--background")) OpenShelf();
        else ScheduleTrim();
    }

    // Shortcut

    public bool RegisterShortcut()
    {
        Native.UnregisterHotKey(Watcher.Handle, HotkeyId);
        var (mods, key) = Shortcuts.Parse(Settings.Shortcut);
        HotkeyFailed = !Native.RegisterHotKey(Watcher.Handle, HotkeyId, mods | Native.MOD_NOREPEAT, key);
        if (HotkeyFailed)
            _tray?.ShowBalloonTip(6000, "Shortcut in use", $"Another app is using {Settings.Shortcut}. Pick a different one in Brisket's settings.", Forms.ToolTipIcon.None);
        return !HotkeyFailed;
    }

    // Shelf

    public void ToggleShelf() => _shelf?.Toggle();

    public void OpenShelf()
    {
        _flyout?.Close();
        _shelf?.Open();
    }

    public void OpenSettings()
    {
        _flyout?.Close();
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow();
            _settingsWindow.Closed += (_, _) => { _settingsWindow = null; ScheduleTrim(); };
        }
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    public void SetRecording(bool on)
    {
        Settings.Recording = on;
        Settings.Save();
        UpdateTray();
        SettingsChanged?.Invoke();
    }

    public event Action? SettingsChanged;

    public void SaveSettings()
    {
        Settings.Save();
        StartupEntry.Set(Settings.StartWithWindows);
        Prune();
        UpdateTray();
        SettingsChanged?.Invoke();
    }

    private void Prune()
    {
        if (Settings.KeepDays > 0) Store.Prune(DateTime.Now.AddDays(-Settings.KeepDays));
    }

    // Tray

    private void CreateTray()
    {
        _tray = new Forms.NotifyIcon { Visible = true };
        _tray.MouseUp += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left) OpenShelf();
            else if (args.Button == Forms.MouseButtons.Right) ToggleFlyout(Forms.Cursor.Position);
        };
        UpdateTray();
    }

    private void UpdateTray()
    {
        if (_tray is null) return;
        var icon = IconStore.Tray(Settings.Recording);
        if (!ReferenceEquals(_tray.Icon, icon)) _tray.Icon = icon;
        var text = Settings.Recording ? $"Brisket: {Settings.Shortcut} opens the shelf" : "Brisket: recording paused";
        if (_tray.Text != text) _tray.Text = text;
    }

    private void ToggleFlyout(System.Drawing.Point at)
    {
        if (_flyout is not null) { _flyout.Close(); return; }
        if ((DateTime.UtcNow - _flyoutClosedAt).TotalMilliseconds < 300) return;
        _flyout = new TrayFlyout(at);
        _flyout.Closed += (_, _) => { _flyout = null; _flyoutClosedAt = DateTime.UtcNow; ScheduleTrim(); };
        _flyout.Show();
    }

    // Quitting and memory

    public void Quit()
    {
        IsQuitting = true;
        _flyout?.Close();
        _settingsWindow?.Close();
        _shelf?.Close();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (Watcher is not null)
        {
            Native.UnregisterHotKey(Watcher.Handle, HotkeyId);
            Watcher.Dispose();
        }
        Store?.Dispose();
        if (_tray is not null) { _tray.Visible = false; _tray.Dispose(); }
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }

    /// <summary>Once windows have been hidden for a while, hand unused memory back to Windows.</summary>
    public void ScheduleTrim()
    {
        _trimTimer ??= new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(20) };
        _trimTimer.Stop();
        _trimTimer.Tick -= TrimTick;
        _trimTimer.Tick += TrimTick;
        _trimTimer.Start();
    }

    private void TrimTick(object? sender, EventArgs e)
    {
        _trimTimer!.Stop();
        if (_shelf?.IsVisible == true || _settingsWindow is not null || _flyout is not null) return;
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        Native.SetProcessWorkingSetSize(self.Handle, -1, -1);
    }
}
