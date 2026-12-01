using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Brisket;

/// <summary>Names and icons of the apps things were copied from. Each icon is extracted once and cached.</summary>
public static class AppIcons
{
    private static readonly Dictionary<string, ImageSource?> Icons = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase);

    public static ImageSource? Get(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (Icons.TryGetValue(path, out var cached)) return cached;

        ImageSource? image = null;
        try
        {
            if (File.Exists(path))
            {
                using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
                if (icon is not null)
                {
                    var src = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(32, 32));
                    src.Freeze();
                    image = src;
                }
            }
        }
        catch
        {
            // Some system processes can't be read; the card just shows no icon.
        }
        Icons[path] = image;
        return image;
    }

    /// <summary>A friendly name such as "Google Chrome" rather than "chrome.exe".</summary>
    public static string NameOf(string? path)
    {
        if (string.IsNullOrEmpty(path)) return "Unknown app";
        if (Names.TryGetValue(path, out var cached)) return cached;

        var name = Path.GetFileNameWithoutExtension(path);
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            var described = !string.IsNullOrWhiteSpace(info.FileDescription) ? info.FileDescription : info.ProductName;
            if (!string.IsNullOrWhiteSpace(described) && described.Length <= 40) name = described.Trim();
        }
        catch
        {
            // Fall back to the file name.
        }
        Names[path] = name;
        return name;
    }

    public static bool IsPhone(string? path) =>
        path is not null && Path.GetFileNameWithoutExtension(path).ToLowerInvariant() is "phoneexperiencehost" or "crossdeviceservice" or "crossdeviceresume" or "yourphone";
}
