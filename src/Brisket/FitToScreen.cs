using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Brisket;

/// <summary>
/// Keeps ordinary windows inside the screen they open on. A Full HD laptop at 200% scaling has only about 960 by 490
/// to work with, less than some windows' usual or even smallest size.
/// </summary>
public static class FitToScreen
{
    public static void Start() => EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) => Fit((Window)s)));

    private static void Fit(Window w)
    {
        if (w.WindowStyle == WindowStyle.None || w.ResizeMode == ResizeMode.NoResize) return;
        var dpi = VisualTreeHelper.GetDpi(w);
        var area = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(w).Handle).WorkingArea;
        var work = new Rect(area.Left / dpi.DpiScaleX, area.Top / dpi.DpiScaleY, area.Width / dpi.DpiScaleX, area.Height / dpi.DpiScaleY);
#if DEBUG
        // Development aid: BUFFET_WORK=960,490 pretends the screen has that much room.
        if (Environment.GetEnvironmentVariable("BUFFET_WORK")?.Split(',') is [var x, var y]) work = new Rect(work.Left, work.Top, double.Parse(x), double.Parse(y));
#endif
        w.MinWidth = Math.Min(w.MinWidth, work.Width);
        w.MinHeight = Math.Min(w.MinHeight, work.Height);
        if (w.WindowState != WindowState.Normal || (w.ActualWidth <= work.Width && w.ActualHeight <= work.Height)) return;
        w.Width = Math.Min(w.ActualWidth, work.Width);
        w.Height = Math.Min(w.ActualHeight, work.Height);
        w.Left = work.Left + (work.Width - w.Width) / 2;
        w.Top = work.Top + (work.Height - w.Height) / 2;
    }
}