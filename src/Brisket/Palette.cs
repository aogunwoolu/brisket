using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Brisket;

/// <summary>Monochrome colours for light and dark mode.</summary>
public static class Palette
{
    public static bool IsDark()
    {
#if DEBUG
        // Development aid: CHOWDER_PREVIEW_THEME=light|dark overrides the system setting in Debug builds.
        var preview = System.Environment.GetEnvironmentVariable("CHOWDER_PREVIEW_THEME");
        if (preview is "light") return false;
        if (preview is "dark") return true;
#endif
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
    }

    public static void Apply(ResourceDictionary resources)
    {
        var dark = IsDark();
        // Keep the built-in Windows 11 controls (drop-downs, menus) on the same light/dark mode as the palette.
        Application.Current.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
        if (SystemParameters.HighContrast)
        {
            // The person picked these colours to be able to see. Text and borders are never the "disabled" grey.
            foreach (var key in new[] { "Paper", "Surface", "Hover" }) resources[key] = SystemColors.WindowBrush;
            foreach (var key in new[] { "Ink", "Ink2", "Ink3", "Line" }) resources[key] = SystemColors.WindowTextBrush;
            return;
        }
        Set(resources, "Paper",   dark ? "#121212" : "#F4F4F4");
        Set(resources, "Surface", dark ? "#1A1A1A" : "#FFFFFF");
        Set(resources, "Line",    dark ? "#2C2C2C" : "#E2E2E2");
        resources["Hover"] = resources["Line"];
        Set(resources, "Ink",     dark ? "#F2F2F2" : "#111111");
        Set(resources, "Ink2",    dark ? "#A6A6A6" : "#5E5E5E");
        Set(resources, "Ink3",    dark ? "#8E8E8E" : "#6E6E6E");
    }

    private static void Set(ResourceDictionary r, string key, string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        r[key] = brush;
    }
}
