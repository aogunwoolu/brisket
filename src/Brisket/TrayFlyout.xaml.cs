using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Brisket;

/// <summary>The menu that opens from a right-click on the tray icon. Created on demand, closed when it loses focus.</summary>
public partial class TrayFlyout : Window
{
    private readonly App _app = App.Current;
    private readonly System.Drawing.Point _anchor;

    public TrayFlyout(System.Drawing.Point anchor)
    {
        _anchor = anchor;
        InitializeComponent();
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -10000; Top = -10000;

        RecordSwitch.IsChecked = _app.Settings.Recording;
        ShortcutNote.Text = Shortcuts.Display(_app.Settings.Shortcut);
        StackLabel.Text = _app.Stack.Active ? "Stop the paste stack" : "Start a paste stack";
        StackNote.Text = Shortcuts.Display(_app.Settings.StackShortcut);
        var boards = _app.Pinboards.Boards.Count;
        Summary.Text = $"{_app.Store.Count():N0} in history, {boards} pinboard{(boards == 1 ? "" : "s")}";
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var round = 2; // Windows 11 rounded corners
        DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 33, ref round, sizeof(int));
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        var dpi = VisualTreeHelper.GetDpi(this);
        var work = SystemParameters.WorkArea;
        Left = Math.Max(work.Left + 12, Math.Min(_anchor.X / dpi.DpiScaleX - ActualWidth / 2, work.Right - ActualWidth - 12));
        Top = Math.Max(work.Top + 12, Math.Min(_anchor.Y / dpi.DpiScaleY - ActualHeight - 12, work.Bottom - ActualHeight - 12));
        Activate();
    }

    private void RecordSwitch_Click(object sender, RoutedEventArgs e) => _app.SetRecording(RecordSwitch.IsChecked == true);
    private void Open_Click(object sender, RoutedEventArgs e) => _app.OpenShelf();
    private void Settings_Click(object sender, RoutedEventArgs e) => _app.OpenSettings();
    private void Stack_Click(object sender, RoutedEventArgs e) { Close(); _app.ToggleStack(); }
    private void Quit_Click(object sender, RoutedEventArgs e) { Close(); _app.Quit(); }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        if (IsVisible) Close();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
        base.OnKeyDown(e);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
