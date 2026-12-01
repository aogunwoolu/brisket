using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Brisket;

public partial class SettingsWindow : Window
{
    private readonly App _app = App.Current;
    private bool _loading = true;
    private bool _confirmClear;

    public SettingsWindow()
    {
        InitializeComponent();
        var s = _app.Settings;

        RecordSwitch.IsChecked = s.Recording;
        StartupSwitch.IsChecked = s.StartWithWindows;
        KeepBox.SelectedItem = KeepBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => int.Parse((string)i.Tag) == s.KeepDays) ?? KeepBox.Items[2];
        ShortcutBox.ItemsSource = Shortcuts.Options;
        ShortcutBox.SelectedItem = s.Shortcut;
        ShowShortcutState();

        ExcludedList.ItemsSource = s.ExcludedApps.ToList();
        AddAppBox.ItemsSource = Process.GetProcesses()
            .Where(p => p.MainWindowHandle != IntPtr.Zero)
            .Select(p => p.ProcessName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n)
            .ToList();

        PinboardWhere.Text = _app.Pinboards.InOneDrive ? "Synced with OneDrive" : "Stored on this PC";
        PinboardPath.Text = _app.Pinboards.Folder;
        VersionText.Text = $"Brisket {typeof(App).Assembly.GetName().Version?.ToString(3)}";
        RefreshSummary();
        _loading = false;
    }

    private void RefreshSummary()
    {
        var size = new DirectoryInfo(ClipStore.Folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        Summary.Text = $"{_app.Store.Count():N0} items in history, using {size / 1024.0 / 1024.0:N1} MB on this PC.";
    }

    private void ShowShortcutState() =>
        ShortcutHint.Text = _app.HotkeyFailed
            ? $"{_app.Settings.Shortcut} is taken by another app. Pick a different one."
            : "Opens the shelf from anywhere.";

    private void RecordSwitch_Click(object sender, RoutedEventArgs e) => _app.SetRecording(RecordSwitch.IsChecked == true);

    private void StartupSwitch_Click(object sender, RoutedEventArgs e)
    {
        _app.Settings.StartWithWindows = StartupSwitch.IsChecked == true;
        _app.SaveSettings();
    }

    private void KeepBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || KeepBox.SelectedItem is not ComboBoxItem item) return;
        _app.Settings.KeepDays = int.Parse((string)item.Tag);
        _app.SaveSettings();
        RefreshSummary();
    }

    private void ShortcutBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ShortcutBox.SelectedItem is not string shortcut) return;
        _app.Settings.Shortcut = shortcut;
        _app.SaveSettings();
        _app.RegisterShortcut();
        ShowShortcutState();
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

    private void OpenPinFolder_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo(_app.Pinboards.Folder) { UseShellExecute = true });
}
