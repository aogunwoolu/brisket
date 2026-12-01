using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Brisket;

/// <summary>A small note at the bottom of the screen while a paste stack is active. It never takes focus.</summary>
public partial class StackPill : Window
{
    private readonly App _app = App.Current;

    public StackPill()
    {
        InitializeComponent();
        _app.Stack.Changed += Refresh;
        Refresh();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        // Don't take focus when shown or clicked, and stay out of Alt+Tab.
        SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
        var round = 2;
        DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        Place();
    }

    private void Place()
    {
        var work = SystemParameters.WorkArea;
        Left = work.Left + (work.Width - ActualWidth) / 2;
        Top = work.Bottom - ActualHeight - 20;
    }

    private void Refresh()
    {
        var stack = _app.Stack;
        if (!stack.Active) { Close(); return; }

        var keys = Shortcuts.Display(_app.Settings.StackShortcut);
        if (stack.Count == 0)
        {
            Heading.Text = "Paste stack: copy the things you want, in order";
            Detail.Text = $"Then paste them one at a time with Ctrl+V. {keys} or Stop ends it.";
        }
        else
        {
            var next = stack.NextItem;
            Heading.Text = stack.Pasted == 0
                ? $"Paste stack: {Watcher_Plural(stack.Count)} ready"
                : $"Paste stack: {stack.Pasted} of {stack.Count} pasted";
            Detail.Text = next is null ? "All pasted." : "Next: " + OneLine(next);
        }
        if (IsLoaded) Dispatcher.BeginInvoke(Place);
    }

    private static string Watcher_Plural(int n) => n == 1 ? "1 item" : $"{n} items";

    private static string OneLine(ClipItem item) => item.Kind switch
    {
        ClipKind.Image => $"image, {item.ImageWidth} × {item.ImageHeight}",
        ClipKind.File => item.FileNames.Replace("\n", ", "),
        _ => item.Text.ReplaceLineEndings(" ").Trim(),
    };

    private void Stop_Click(object sender, RoutedEventArgs e) => _app.Stack.Stop();

    protected override void OnClosed(EventArgs e)
    {
        _app.Stack.Changed -= Refresh;
        base.OnClosed(e);
    }

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80;

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
