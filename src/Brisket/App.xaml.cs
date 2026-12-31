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
    // A test copy (BRISKET_DATA) uses its own names, so it can run beside the real one.
    private static readonly string Names = @"Local\Brisket" + Settings.TestSuffix;
    private static readonly string InstanceMutexName = Names + ".SingleInstance";
    private static readonly string ShowEventName = Names + ".Show";
    private static readonly string SettingsEventName = Names + ".Settings";
    private static readonly string QuitEventName = Names + ".Quit";
    public const int HotkeyId = 1;
    public const int StackHotkeyId = 2;

    private Mutex? _instanceMutex;
    private EventWaitHandle? _showEvent;
    private Forms.NotifyIcon? _tray;
    private ShelfWindow? _shelf;
    private SettingsWindow? _settingsWindow;
    private TrayFlyout? _flyout;
    private DateTime _flyoutClosedAt;
    private DispatcherTimer? _trimTimer;
    private KimchiLink? _kimchi;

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
        FitToScreen.Start();
        // One bad copy or a locked file shouldn't close Brisket: note it and carry on.
        DispatcherUnhandledException += (_, args) => { Log(args.Exception); args.Handled = true; };
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, args) => { Log(args.Exception); args.SetObserved(); };

        // "Brisket.exe --mcp" is started by AI assistants: no window, no tray, just the read-only MCP server.
        if (e.Args.Contains("--mcp"))
        {
            McpServer.Run();
            Shutdown();
            return;
        }

        _instanceMutex = new Mutex(true, InstanceMutexName, out var first);
        if (!first)
        {
            try { EventWaitHandle.OpenExisting(e.Args.Contains("--settings") ? SettingsEventName : ShowEventName).Set(); } catch { }
            Shutdown();
            return;
        }
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        new Thread(() => { while (_showEvent.WaitOne()) Dispatcher.BeginInvoke(OpenShelf); }) { IsBackground = true }.Start();
        var settingsEvent = new EventWaitHandle(false, EventResetMode.AutoReset, SettingsEventName);
        new Thread(() => { while (settingsEvent.WaitOne()) Dispatcher.BeginInvoke(OpenSettings); }) { IsBackground = true }.Start();
        // Buffet sets this to restart Brisket after an update, or before removing it.
        var quitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEventName);
        new Thread(() => { if (quitEvent.WaitOne()) Dispatcher.BeginInvoke(Quit); }) { IsBackground = true }.Start();

        Settings = Settings.Load();
        Store = new ClipStore();
        Pinboards = new PinboardStore(Settings.SyncPinboards);
        Watcher = new ClipboardWatcher(Settings, Store);
        Watcher.HotkeyPressed += id => { if (id == HotkeyId) ToggleShelf(); else if (id == StackHotkeyId) ToggleStack(); };
        Stack = new PasteStack(this);
        Stack.Changed += OnStackChanged;
        Watcher.Captured += item =>
        {
            Stack.Add(item);
            if (item.Kind == ClipKind.Image && item.Ocr is null) _ = ReadImageText(item);
        };
        StartupEntry.Set(Settings.StartWithWindows);
        RegisterShortcuts();

        Palette.Apply(Resources);
        CreateTray();
        SystemEvents.UserPreferenceChanged += (_, _) => Dispatcher.BeginInvoke(() => { Palette.Apply(Resources); UpdateTray(); });

        // Clear out old history now and once a day.
        Prune();
        var daily = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromHours(6) };
        daily.Tick += (_, _) => Prune();
        daily.Start();
        var secrets = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(1) };
        secrets.Tick += (_, _) => ForgetSecrets();
        secrets.Start();
        ForgetSecrets();
        Store.DeleteOrphanedImages();

        // The shelf window is built once, up front, so the shortcut opens it instantly.
        _shelf = new ShelfWindow();
        _kimchi = new KimchiLink(KimchiLink.Name + Settings.TestSuffix, request => Dispatcher.Invoke(() => KimchiLink.Answer(request, Pinboards)));

        // Read text from any images that haven't been through OCR yet (e.g. copied before this version).
        _ = BackfillOcr();

#if DEBUG
        // Development aid: BRISKET_PREVIEW_EDITOR=1 opens the editor on the newest text item.
        if (Environment.GetEnvironmentVariable("BRISKET_PREVIEW_EDITOR") == "1"
            && Store.Query(new ClipQuery(Limit: 20)).FirstOrDefault(i => i.IsTextual) is { } latest)
        {
            new EditorWindow(latest, IntPtr.Zero, IntPtr.Zero).Show();
            return;
        }
#endif

        if (StorePackage.IsStoreBuild && !Settings.WelcomeDone) new WelcomeWindow().Show();
        else if (e.Args.Contains("--settings")) OpenSettings();
        else if (!StorePackage.StartedAtSignIn(e.Args)) OpenShelf();
        else ScheduleTrim();
    }

    // Shortcuts

    public PasteStack Stack { get; private set; } = null!;
    public bool StackHotkeyFailed { get; private set; }

    public void RegisterShortcuts()
    {
        HotkeyFailed = !TryRegister(HotkeyId, Settings.Shortcut);
        StackHotkeyFailed = !TryRegister(StackHotkeyId, Settings.StackShortcut);
        if (HotkeyFailed)
            _tray?.ShowBalloonTip(6000, "Shortcut in use", $"Another app is using {Shortcuts.Display(Settings.Shortcut)}. Pick a different one in Brisket's settings.", Forms.ToolTipIcon.None);
    }

    /// <summary>Registers a global shortcut. Returns false if it's invalid or another app already has it.</summary>
    public bool TryRegister(int id, string shortcut)
    {
        Native.UnregisterHotKey(Watcher.Handle, id);
        return Shortcuts.TryParse(shortcut, out var mods, out var key)
               && Native.RegisterHotKey(Watcher.Handle, id, mods | Native.MOD_NOREPEAT, key);
    }

    /// <summary>Stops listening for both shortcuts, so they can be pressed while recording a new one.</summary>
    public void SuspendShortcuts()
    {
        Native.UnregisterHotKey(Watcher.Handle, HotkeyId);
        Native.UnregisterHotKey(Watcher.Handle, StackHotkeyId);
    }

    // Paste stack

    private StackPill? _pill;

    public void ToggleStack() => Stack.Toggle();

    public void StartStack(System.Collections.Generic.IEnumerable<ClipItem> items) => Stack.Start(items);

    private void OnStackChanged()
    {
        if (Stack.Active && _pill is null)
        {
            _pill = new StackPill();
            _pill.Closed += (_, _) => { _pill = null; ScheduleTrim(); };
            _pill.Show();
        }
        UpdateTray();
    }

    // OCR

    private async System.Threading.Tasks.Task ReadImageText(ClipItem item)
    {
        if (item.ImagePath is null) return;
        var text = await Ocr.ReadAsync(item.ImagePath);
        if (IsQuitting) return;
        Store.SetOcr(item.Id, text);
        item.Ocr = text;
    }

    private async System.Threading.Tasks.Task BackfillOcr()
    {
        await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(20)); // after start-up has settled
        if (!Ocr.Available) return;
        foreach (var item in Store.ImagesWithoutOcr(300))
            await ReadImageText(item);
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

    private void ForgetSecrets()
    {
        if (Settings.ForgetSecretsAfter > 0) Store.ForgetSecrets(DateTime.Now.AddMinutes(-Settings.ForgetSecretsAfter));
    }

    /// <summary>Errors go to brisket.log beside the settings. Never what was copied, only what went wrong.</summary>
    public static void Log(Exception ex)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Settings.Folder);
            var path = System.IO.Path.Combine(Settings.Folder, "brisket.log");
            if (System.IO.File.Exists(path) && new System.IO.FileInfo(path).Length > 512 * 1024) System.IO.File.Move(path, path + ".old", overwrite: true);
            System.IO.File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {ex}\n\n");
        }
        catch { }
    }

    private void Prune()
    {
        Vault.CleanExports(TimeSpan.FromDays(1));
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
        var text = Stack.Active ? "Brisket: paste stack active" : Settings.Recording ? $"Brisket: {Shortcuts.Display(Settings.Shortcut)} opens the shelf" : "Brisket: recording paused";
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
            Stack?.Stop();
            SuspendShortcuts();
            Watcher.Dispose();
        }
        _kimchi?.Dispose();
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
