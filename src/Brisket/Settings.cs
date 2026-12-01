using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace Brisket;

public sealed class Settings
{
    public bool Recording { get; set; } = true;

    /// <summary>How long to keep history, in days. 0 keeps it forever.</summary>
    public int KeepDays { get; set; } = 30;

    public string Shortcut { get; set; } = "Ctrl+Shift+V";
    public bool StartWithWindows { get; set; } = true;

    /// <summary>Program file names (without .exe) whose copies are never recorded.</summary>
    public List<string> ExcludedApps { get; set; } = new()
    {
        "1Password", "Bitwarden", "KeePass", "KeePassXC", "LastPass", "Dashlane", "NordPass", "Keeper", "Enpass", "ProtonPass",
    };

    private static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Brisket");
    private static string FilePath => Path.Combine(Folder, "settings.json");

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
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}

public static class Shortcuts
{
    public static readonly string[] Options = { "Ctrl+Shift+V", "Ctrl+Alt+V", "Ctrl+Shift+Space", "Alt+V" };

    public static (uint Modifiers, uint Key) Parse(string s) => s switch
    {
        "Ctrl+Alt+V" => (Native.MOD_CONTROL | Native.MOD_ALT, 0x56),
        "Ctrl+Shift+Space" => (Native.MOD_CONTROL | Native.MOD_SHIFT, 0x20),
        "Alt+V" => (Native.MOD_ALT, 0x56),
        _ => (Native.MOD_CONTROL | Native.MOD_SHIFT, 0x56),
    };
}

public static class StartupEntry
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (key is null) return;
        if (enabled && Environment.ProcessPath is { } exe)
            key.SetValue("Brisket", $"\"{exe}\" --background");
        else
            key.DeleteValue("Brisket", throwOnMissingValue: false);
    }
}
