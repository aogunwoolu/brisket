using System.Collections.Generic;
using System.Drawing;
using Microsoft.Win32;

namespace Brisket;

/// <summary>Loads the tray icons, picking the variant that is readable on the current taskbar colour.</summary>
public static class IconStore
{
    private static readonly Dictionary<string, Icon> Cache = new();

    public static Icon Tray(bool recording)
    {
        var glyph = TaskbarIsLight() ? "black" : "white";
        return Load($"tray-{glyph}-{(recording ? "on" : "off")}.ico");
    }

    private static Icon Load(string file)
    {
        if (Cache.TryGetValue(file, out var cached)) return cached;
        using var stream = typeof(IconStore).Assembly.GetManifestResourceStream($"Brisket.Assets.{file}")!;
        var icon = new Icon(stream, System.Windows.Forms.SystemInformation.SmallIconSize);
        Cache[file] = icon;
        return icon;
    }

    private static bool TaskbarIsLight()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("SystemUsesLightTheme") is int v && v == 1;
    }
}
