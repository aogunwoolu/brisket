using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Brisket;

/// <summary>Finds Toastie, the screenshot app from the same family, and opens pictures in its editor.</summary>
public static class Toastie
{
    /// <summary>Toastie.exe if it's installed, otherwise null. Looked up each time, so installing or removing it shows straight away.</summary>
    public static string? Path()
    {
        // The Microsoft Store copy is started through its alias: its own path changes with every update.
        var alias = StorePackage.Alias("Toastie.exe");

        // A copy that's running knows exactly where it lives.
        foreach (var p in Process.GetProcessesByName("Toastie"))
        {
            try
            {
                if (p.MainModule?.FileName is { } running && File.Exists(running))
                    return running.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) && File.Exists(alias) ? alias : running;
            }
            catch { }
            finally { p.Dispose(); }
        }

        // Its start-with-Windows entry: "C:\...\Toastie.exe" --background
        try
        {
            using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            if (run?.GetValue("Toastie") is string command)
            {
                var exe = command.StartsWith('"') ? command[1..Math.Max(1, command.IndexOf('"', 1))] : command.Split(' ')[0];
                if (File.Exists(exe)) return exe;
            }
        }
        catch { }

        // Where Buffet installs it.
        var installed = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Toastie", "Toastie.exe");
        if (File.Exists(installed)) return installed;
        return File.Exists(alias) ? alias : null;
    }

    public static bool IsInstalled => Path() is not null;

    /// <summary>Opens a picture in Toastie's editor. Returns false if Toastie couldn't be started.</summary>
    public static bool Edit(string imagePath)
    {
        if (Path() is not { } exe || !File.Exists(imagePath)) return false;
        try
        {
            AllowSetForegroundWindow(-1); // so the editor can come to the front
            Process.Start(new ProcessStartInfo(exe) { ArgumentList = { "--edit", imagePath }, UseShellExecute = false });
            return true;
        }
        catch
        {
            return false;
        }
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
