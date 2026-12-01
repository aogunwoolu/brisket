using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Media;

namespace Brisket;

/// <summary>Decides what kind of thing a piece of copied text is.</summary>
public static class Classifier
{
    private static readonly string[] CodeApps =
    {
        "code", "cursor", "devenv", "rider64", "idea64", "pycharm64", "webstorm64", "clion64", "goland64",
        "sublime_text", "notepad++", "zed", "windowsterminal", "warp", "wezterm-gui", "alacritty",
    };

    private static readonly Regex CodeHints = new(
        @"(^\s*(import|from|using|package|#include|def|class|function|fn|func|const|let|var|public|private|return|if|for|while|SELECT|INSERT|UPDATE)\b)|[{};]\s*$|=>|::|\)\s*\{",
        RegexOptions.Multiline | RegexOptions.Compiled);

    public static ClipKind ForText(string text, string? appPath)
    {
        var t = text.Trim();
        if (t.Length == 0) return ClipKind.Text;

        if (ColorParser.TryParse(t) is not null) return ClipKind.Color;

        if (!t.Any(char.IsWhiteSpace)
            && Uri.TryCreate(t, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https" or "mailto" or "ftp")
            return ClipKind.Link;

        var lines = t.Split('\n');
        var hits = CodeHints.Matches(t).Count;
        var fromCodeApp = appPath is not null &&
                          CodeApps.Contains(System.IO.Path.GetFileNameWithoutExtension(appPath).ToLowerInvariant());
        var indented = lines.Count(l => l.StartsWith("    ") || l.StartsWith('\t'));

        if (hits >= 2 || (lines.Length >= 2 && hits >= 1 && (indented > 0 || fromCodeApp)) || (fromCodeApp && lines.Length >= 3))
            return ClipKind.Code;

        return ClipKind.Text;
    }
}

/// <summary>Reads #rgb, #rrggbb, #rrggbbaa, rgb(), rgba() and hsl() colours.</summary>
public static class ColorParser
{
    private static readonly Regex Hex = new(@"^#([0-9a-fA-F]{3}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})$", RegexOptions.Compiled);
    private static readonly Regex Rgb = new(@"^rgba?\(\s*(\d{1,3})\s*,\s*(\d{1,3})\s*,\s*(\d{1,3})\s*(,\s*([\d.]+)\s*)?\)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex Hsl = new(@"^hsla?\(\s*([\d.]+)\s*,\s*([\d.]+)%\s*,\s*([\d.]+)%\s*(,\s*([\d.]+)\s*)?\)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static Color? TryParse(string s)
    {
        if (s.Length > 40) return null;
        var m = Hex.Match(s);
        if (m.Success)
        {
            var h = m.Groups[1].Value;
            if (h.Length == 3) h = string.Concat(h.Select(c => $"{c}{c}"));
            var a = h.Length == 8 ? byte.Parse(h[6..8], NumberStyles.HexNumber) : (byte)255;
            return Color.FromArgb(a, byte.Parse(h[0..2], NumberStyles.HexNumber), byte.Parse(h[2..4], NumberStyles.HexNumber), byte.Parse(h[4..6], NumberStyles.HexNumber));
        }

        m = Rgb.Match(s);
        if (m.Success)
        {
            int r = int.Parse(m.Groups[1].Value), g = int.Parse(m.Groups[2].Value), b = int.Parse(m.Groups[3].Value);
            if (r > 255 || g > 255 || b > 255) return null;
            var a = m.Groups[5].Success ? (byte)Math.Clamp(double.Parse(m.Groups[5].Value, CultureInfo.InvariantCulture) * 255, 0, 255) : (byte)255;
            return Color.FromArgb(a, (byte)r, (byte)g, (byte)b);
        }

        m = Hsl.Match(s);
        if (m.Success)
        {
            var h = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) % 360 / 360;
            var sat = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) / 100;
            var l = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) / 100;
            var q = l < 0.5 ? l * (1 + sat) : l + sat - l * sat;
            var p = 2 * l - q;
            byte Channel(double t)
            {
                if (t < 0) t += 1; if (t > 1) t -= 1;
                var v = t < 1 / 6.0 ? p + (q - p) * 6 * t : t < 0.5 ? q : t < 2 / 3.0 ? p + (q - p) * (2 / 3.0 - t) * 6 : p;
                return (byte)Math.Round(v * 255);
            }
            return Color.FromRgb(Channel(h + 1 / 3.0), Channel(h), Channel(h - 1 / 3.0));
        }
        return null;
    }
}
