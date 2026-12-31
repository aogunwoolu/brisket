using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Input;
using Microsoft.Win32;

namespace Brisket;

public sealed class Settings
{
    // The Store build starts with these off and asks on first run (WelcomeWindow), as the Store's privacy rules want.
    public bool Recording { get; set; } = !StorePackage.IsStoreBuild;
    public bool WelcomeDone { get; set; }

    /// <summary>Keep pinboards in the OneDrive folder, if there is one, so they sync between PCs.</summary>
    public bool SyncPinboards { get; set; } = !StorePackage.IsStoreBuild;

    /// <summary>How long to keep history, in days. 0 keeps it forever.</summary>
    public int KeepDays { get; set; } = 30;

    /// <summary>Copied keys, tokens and card numbers are deleted after this many minutes. 0 treats them like anything else.</summary>
    public int ForgetSecretsAfter { get; set; } = 60;

    public string Shortcut { get; set; } = "Ctrl+Shift+V";
    public string StackShortcut { get; set; } = "Ctrl+Alt+C";

    /// <summary>Paste stack order: false pastes in the order things were copied, true pastes the last one first.</summary>
    public bool StackReverse { get; set; }

    /// <summary>Where the paste stack window was dragged to: the middle of its bottom edge. Null means bottom centre of the screen.</summary>
    public double? StackX { get; set; }
    public double? StackBottom { get; set; }

    /// <summary>Paste stack window shows only the next card.</summary>
    public bool StackCollapsed { get; set; }

    /// <summary>Whether AI assistants connected over MCP may read the history and pinboards.</summary>
    public bool AllowMcp { get; set; } = !StorePackage.IsStoreBuild;

    public bool StartWithWindows { get; set; } = !StorePackage.IsStoreBuild;

    /// <summary>Program file names (without .exe) whose copies are never recorded.</summary>
    public List<string> ExcludedApps { get; set; } = new()
    {
        "1Password", "Bitwarden", "KeePass", "KeePassXC", "LastPass", "Dashlane", "NordPass", "Keeper", "Enpass", "ProtonPass",
    };

    public static string Folder =>
#if DEBUG
        Environment.GetEnvironmentVariable("BRISKET_DATA") is { Length: > 0 } demo ? Path.Combine(demo, "roaming") :
#endif
        StorePackage.DataFolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Brisket"));
    private static string FilePath => Path.Combine(Folder, "settings.json");

    /// <summary>".Test" in a Debug build with its own data folder, so its names and startup entry never meet the real Brisket's.</summary>
    public static string TestSuffix =>
#if DEBUG
        Environment.GetEnvironmentVariable("BRISKET_DATA") is { Length: > 0 } ? ".Test" :
#endif
        "";

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch
        {
            // Fall back to defaults if the file is damaged.
        }
        return new Settings();
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        // Written whole, then swapped in, so a crash halfway can't lose the list of apps never to record.
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, FilePath, overwrite: true);
    }
}

/// <summary>
/// Keyboard shortcuts stored as text like "Ctrl+Shift+V". The last part is a WPF key name;
/// everything before it is a modifier.
/// </summary>
public static class Shortcuts
{
    public static bool TryParse(string text, out uint modifiers, out uint virtualKey)
    {
        modifiers = 0;
        virtualKey = 0;
        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;
        foreach (var mod in parts[..^1])
        {
            modifiers |= mod switch
            {
                "Ctrl" => Native.MOD_CONTROL,
                "Alt" => Native.MOD_ALT,
                "Shift" => Native.MOD_SHIFT,
                "Win" => Native.MOD_WIN,
                _ => 0u,
            };
        }
        if (!Enum.TryParse<Key>(parts[^1], out var key) || key == Key.None) return false;
        virtualKey = (uint)KeyInterop.VirtualKeyFromKey(key);
        return virtualKey != 0;
    }

    /// <summary>Turns a key press into a shortcut, or returns null if it isn't usable on its own.</summary>
    public static string? FromKeyPress(ModifierKeys modifiers, Key key)
    {
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
                or Key.LWin or Key.RWin or Key.System or Key.None or Key.Escape)
            return null;

        var isFunctionKey = key is >= Key.F1 and <= Key.F24;
        if (modifiers == ModifierKeys.None && !isFunctionKey) return null;
        if (modifiers == ModifierKeys.Shift && !isFunctionKey) return null; // Shift+letter would just type a capital

        var parts = new List<string>();
        if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(key.ToString());
        return string.Join("+", parts);
    }

    /// <summary>How a shortcut is shown to people: "Ctrl+Shift+1" rather than "Ctrl+Shift+D1".</summary>
    public static string Display(string text)
    {
        var parts = text.Split('+');
        parts[^1] = parts[^1] switch
        {
            var k when k.Length == 2 && k[0] == 'D' && char.IsDigit(k[1]) => k[1..],
            var k when k.StartsWith("NumPad") => "Num " + k[6..],
            "OemTilde" or "Oem3" => "`",
            "OemComma" => ",",
            "OemPeriod" => ".",
            "OemQuestion" or "Oem2" => "/",
            "OemMinus" => "-",
            "OemPlus" => "=",
            "OemSemicolon" or "Oem1" => ";",
            "OemQuotes" or "Oem7" => "'",
            "OemOpenBrackets" or "Oem4" => "[",
            "OemCloseBrackets" or "Oem6" => "]",
            "OemPipe" or "Oem5" => "\\",
            "Return" => "Enter",
            "Next" => "Page Down",
            "Prior" => "Page Up",
            var k => k,
        };
        return string.Join("+", parts);
    }
}

public static class StartupEntry
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static void Set(bool enabled)
    {
        if (Settings.TestSuffix != "") return; // a test copy must not take over the real one's place at sign-in
#if STORE
        StorePackage.SetStartupTask(enabled);
#else
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (key is null) return;
        if (enabled && Environment.ProcessPath is { } exe)
            key.SetValue("Brisket", $"\"{exe}\" --background");
        else
            key.DeleteValue("Brisket", throwOnMissingValue: false);
#endif
    }
}
