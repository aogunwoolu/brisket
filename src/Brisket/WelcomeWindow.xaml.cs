using System;
using System.Diagnostics;
using System.IO;
using System.Windows;

namespace Brisket;

/// <summary>The Store build's first run: says what's recorded and where it goes, and records nothing until you agree.</summary>
public partial class WelcomeWindow : Window
{
    private readonly App _app = App.Current;

    public WelcomeWindow()
    {
        InitializeComponent();
        Intro.Text = $"Brisket saves everything you copy to a shelf of cards. Press {Shortcuts.Display(_app.Settings.Shortcut)} in any app to find something and paste it.";
        if (PinboardStore.OneDriveFolder() is null) SyncRow.Visibility = Visibility.Collapsed;
    }

    private void Start_Click(object sender, RoutedEventArgs e) => Finish(record: true);
    private void NotNow_Click(object sender, RoutedEventArgs e) => Finish(record: false);

    private void Finish(bool record)
    {
        var s = _app.Settings;
        if (SyncSwitch.IsChecked == true)
        {
            // If OneDrive can't be written to, pinboards stay on this PC and the switch in settings stays off.
            try { _app.Pinboards.SetSync(true); s.SyncPinboards = true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        s.StartWithWindows = StartupSwitch.IsChecked == true;
        s.WelcomeDone = true;
        _app.SaveSettings();
        _app.SetRecording(record);
        Close();
        _app.OpenShelf();
    }

    private void Privacy_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("https://buffet-apps.vercel.app/privacy.html") { UseShellExecute = true });
}