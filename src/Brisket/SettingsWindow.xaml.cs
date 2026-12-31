using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Brisket;

public partial class SettingsWindow : Window
{
    private readonly App _app = App.Current;
    private bool _loading = true;
    private bool _confirmClear;
    private Button? _recording; // the shortcut button waiting for a key press

    public SettingsWindow()
    {
        InitializeComponent();
        var s = _app.Settings;

        RecordSwitch.IsChecked = s.Recording;
        StartupSwitch.IsChecked = s.StartWithWindows;
        McpSwitch.IsChecked = s.AllowMcp;
        KeepBox.SelectedItem = KeepBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => int.Parse((string)i.Tag) == s.KeepDays) ?? KeepBox.Items[2];
        SecretsBox.SelectedItem = SecretsBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => int.Parse((string)i.Tag) == s.ForgetSecretsAfter) ?? SecretsBox.Items[1];
        StackOrderBox.SelectedIndex = s.StackReverse ? 1 : 0;
        ShowShortcuts();

        ExcludedList.ItemsSource = s.ExcludedApps.ToList();
        AddAppBox.ItemsSource = Process.GetProcesses()
            .Where(p => p.MainWindowHandle != IntPtr.Zero)
            .Select(p => p.ProcessName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n)
            .ToList();

        SyncSwitch.IsChecked = _app.Pinboards.InOneDrive;
        SyncSwitch.IsEnabled = PinboardStore.OneDriveFolder() is not null;
        ShowPinboards();
        ShowPhone();
        VersionText.Text = $"Brisket {typeof(App).Assembly.GetName().Version?.ToString(3)}";
        RefreshSummary();
        _loading = false;
    }

    private void RefreshSummary()
    {
        var size = new DirectoryInfo(ClipStore.Folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        Summary.Text = $"{_app.Store.Count():N0} items in history, using {size / 1024.0 / 1024.0:N1} MB on this PC.";
    }

    // Shortcuts

    private void ShowShortcuts()
    {
        ShortcutButton.Content = Shortcuts.Display(_app.Settings.Shortcut);
        StackShortcutButton.Content = Shortcuts.Display(_app.Settings.StackShortcut);
        ShortcutHint.Text = _app.HotkeyFailed
            ? $"{Shortcuts.Display(_app.Settings.Shortcut)} is taken by another app. Click it to record a different one."
            : "Click the shortcut, then press the keys you want.";
        StackShortcutHint.Text = _app.StackHotkeyFailed
            ? $"{Shortcuts.Display(_app.Settings.StackShortcut)} is taken by another app. Click it to record a different one."
            : "Copy several things, then each Ctrl+V pastes the next one.";
    }

    private void Record_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        if (_recording == button) { StopRecording(); return; }
        StopRecording();
        _recording = button;
        _app.SuspendShortcuts(); // so pressing the current shortcut doesn't open the shelf
        button.Content = "Press keys";
        Hint(button).Text = "Press the new shortcut, with Ctrl, Alt, Shift or Win. Esc cancels.";
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (_recording is null) { base.OnPreviewKeyDown(e); return; }
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape) { StopRecording(); return; }

        var shortcut = Shortcuts.FromKeyPress(Keyboard.Modifiers, key);
        if (shortcut is null) return; // still holding modifiers, or a key that can't be a shortcut on its own

        var isShelf = (string)_recording.Tag == "1";
        var other = isShelf ? _app.Settings.StackShortcut : _app.Settings.Shortcut;
        if (shortcut == other)
        {
            Hint(_recording).Text = $"{Shortcuts.Display(shortcut)} is already Brisket's other shortcut. Try another.";
            return;
        }

        var id = isShelf ? App.HotkeyId : App.StackHotkeyId;
        if (!_app.TryRegister(id, shortcut))
        {
            Hint(_recording).Text = $"{Shortcuts.Display(shortcut)} is taken by another app or by Windows. Try another.";
            return;
        }

        if (isShelf) _app.Settings.Shortcut = shortcut; else _app.Settings.StackShortcut = shortcut;
        _app.SaveSettings();
        _recording = null;
        _app.RegisterShortcuts();
        ShowShortcuts();
    }

    private void StopRecording()
    {
        if (_recording is null) return;
        _recording = null;
        _app.RegisterShortcuts();
        ShowShortcuts();
    }

    private TextBlock Hint(Button button) => button == ShortcutButton ? ShortcutHint : StackShortcutHint;

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        StopRecording(); // never leave the shortcuts switched off
    }

    protected override void OnClosed(EventArgs e)
    {
        StopRecording();
        base.OnClosed(e);
    }

    // Everything else

    private void RecordSwitch_Click(object sender, RoutedEventArgs e) => _app.SetRecording(RecordSwitch.IsChecked == true);

    private void StartupSwitch_Click(object sender, RoutedEventArgs e)
    {
        _app.Settings.StartWithWindows = StartupSwitch.IsChecked == true;
        _app.SaveSettings();
    }

    private void McpSwitch_Click(object sender, RoutedEventArgs e)
    {
        _app.Settings.AllowMcp = McpSwitch.IsChecked == true;
        _app.SaveSettings();
    }

    private void StackOrder_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        _app.Settings.StackReverse = StackOrderBox.SelectedIndex == 1;
        _app.SaveSettings();
    }

    private void SecretsBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || SecretsBox.SelectedItem is not ComboBoxItem item) return;
        _app.Settings.ForgetSecretsAfter = int.Parse((string)item.Tag);
        _app.SaveSettings();
    }

    private void KeepBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || KeepBox.SelectedItem is not ComboBoxItem item) return;
        _app.Settings.KeepDays = int.Parse((string)item.Tag);
        _app.SaveSettings();
        RefreshSummary();
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (!_confirmClear)
        {
            _confirmClear = true;
            ClearButton.Content = "Clear everything";
            ClearHint.Text = "Click again to delete the whole history. This can't be undone.";
            return;
        }
        _app.Store.Clear();
        _confirmClear = false;
        ClearButton.Content = "Clear";
        ClearHint.Text = "History cleared.";
        RefreshSummary();
    }

    private void AddExcluded_Click(object sender, RoutedEventArgs e)
    {
        var name = Path.GetFileNameWithoutExtension(AddAppBox.Text.Trim());
        if (name.Length == 0 || _app.Settings.ExcludedApps.Contains(name, StringComparer.OrdinalIgnoreCase)) return;
        _app.Settings.ExcludedApps.Add(name);
        _app.SaveSettings();
        ExcludedList.ItemsSource = _app.Settings.ExcludedApps.ToList();
        AddAppBox.Text = "";
    }

    private void RemoveExcluded_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not string name) return;
        _app.Settings.ExcludedApps.RemoveAll(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
        _app.SaveSettings();
        ExcludedList.ItemsSource = _app.Settings.ExcludedApps.ToList();
    }

    private void ShowPinboards()
    {
        PinboardWhere.Text = _app.Pinboards.InOneDrive ? "Synced with OneDrive" : "Stored on this PC";
        PinboardPath.Text = _app.Pinboards.LastSyncedIn is { } synced
            ? $"{_app.Pinboards.Folder}. Last change from another PC at {synced:HH:mm}."
            : _app.Pinboards.Folder;
    }

    private void SyncSwitch_Click(object sender, RoutedEventArgs e)
    {
        var sync = SyncSwitch.IsChecked == true;
        try { _app.Pinboards.SetSync(sync); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SyncSwitch.IsChecked = !sync;
            SyncHint.Text = $"Couldn't move your pinboards. {ex.Message}";
            return;
        }
        _app.Settings.SyncPinboards = sync;
        _app.SaveSettings();
        ShowPinboards();
    }

    private void OpenPinFolder_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo(_app.Pinboards.Folder) { UseShellExecute = true });

    // Phone

    private void ShowPhone()
    {
        var running = Process.GetProcessesByName("PhoneExperienceHost").Length > 0;
        var installed = running || Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", "Microsoft.YourPhone_8wekyb3d8bbwe"));
        PhoneStatus.Text = running ? "Phone Link is running" : installed ? "Phone Link isn't running" : "Phone Link isn't installed";

        var fromPhone = _app.Store.Query(new ClipQuery(Device: "Phone", Limit: 1000));
        PhoneReceived.Text = fromPhone.Count == 0
            ? "Nothing from your phone yet."
            : $"{fromPhone.Count:N0} item{(fromPhone.Count == 1 ? "" : "s")} from your phone, the latest {fromPhone[0].TimeLabel.ToLowerInvariant()}.";
    }

    private void OpenPhoneLink_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", @"shell:AppsFolder\Microsoft.YourPhone_8wekyb3d8bbwe!App") { UseShellExecute = true }); }
        catch { Process.Start(new ProcessStartInfo("ms-windows-store://pdp/?ProductId=9NMPJ99VJBWV") { UseShellExecute = true }); }
    }

    private void OpenMobileSettings_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("ms-settings:mobile-devices") { UseShellExecute = true });

    // MCP setup

    // The Store copy's own path changes with every update, so assistants are given its alias instead.
    private static string Exe => StorePackage.IsStoreBuild ? StorePackage.Alias("Brisket.exe") : Environment.ProcessPath ?? "Brisket.exe";

    private void CopyClaudeCode_Click(object sender, RoutedEventArgs e) =>
        CopyCommand($"claude mcp add --scope user brisket -- \"{Exe}\" --mcp", "Claude Code command copied. Run it in a terminal.");

    private void CopyCodex_Click(object sender, RoutedEventArgs e) =>
        CopyCommand($"codex mcp add brisket -- \"{Exe}\" --mcp", "Codex command copied. Run it in a terminal.");

    private void CopyJson_Click(object sender, RoutedEventArgs e)
    {
        var json = JsonSerializer.Serialize(new { mcpServers = new { brisket = new { command = Exe, args = new[] { "--mcp" } } } },
            new JsonSerializerOptions { WriteIndented = true });
        CopyCommand(json, "Copied. Paste it into your Cursor or Claude Desktop MCP settings.");
    }

    private void CopyCommand(string text, string done)
    {
        Paster.Copy(new[] { new ClipItem { Kind = ClipKind.Code, Text = text } }, plain: true, _app.Watcher);
        McpHint.Text = done;
    }
}
