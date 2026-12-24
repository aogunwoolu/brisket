using System;
using System.IO;
using System.Linq;
#if STORE
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.Storage;
#endif

namespace Brisket;

/// <summary>
/// What's different in the Microsoft Store build (dotnet publish -p:StoreBuild=true, packaged by
/// packaging/store/make-msix.ps1). The Store keeps that copy up to date, so it never asks GitHub, and Windows
/// starts it at sign-in through the startup task in its package manifest, because a packaged app's writes to
/// the Run key go to a private copy of the registry that Windows never reads.
/// </summary>
public static class StorePackage
{
#if STORE
    public static readonly bool IsStoreBuild = true;
#else
    public static readonly bool IsStoreBuild = false;
#endif

    private const string StartupTaskId = "BrisketStartup";

    /// <summary>True when the app was started at sign-in rather than opened by someone.</summary>
    public static bool StartedAtSignIn(string[] args)
    {
        if (args.Contains("--background")) return true;
#if STORE
        try { return AppInstance.GetActivatedEventArgs()?.Kind == ActivationKind.StartupTask; } catch { }
#endif
        return false;
    }

#if STORE
    /// <summary>Turns the package's startup task on or off. One the user turned off in Settings stays off.</summary>
    public static async void SetStartupTask(bool enabled)
    {
        try
        {
            var task = await StartupTask.GetAsync(StartupTaskId);
            if (enabled && task.State == StartupTaskState.Disabled) await task.RequestEnableAsync();
            else if (!enabled && task.State == StartupTaskState.Enabled) task.Disable();
        }
        catch
        {
            // Not running from the package (a Store build started from the build folder): nothing to change.
        }
    }
#endif

    /// <summary>
    /// Where the app keeps its files. The Store build uses the package's own data folder
    /// (%LocalAppData%\Packages\...\LocalState): real files other apps can open, with no special permission, that
    /// Windows removes when the app is uninstalled. Otherwise it's <paramref name="unpackaged"/>.
    /// </summary>
    public static string DataFolder(string unpackaged)
    {
#if STORE
        try { return ApplicationData.Current.LocalFolder.Path; } catch { } // not running from the package
#endif
        return unpackaged;
    }

    /// <summary>The package's own temporary folder in the Store build, otherwise one in %Temp%.</summary>
    public static string TempFolder
    {
        get
        {
#if STORE
            try { return ApplicationData.Current.TemporaryFolder.Path; } catch { } // not running from the package
#endif
            return Path.Combine(Path.GetTempPath(), "Brisket");
        }
    }

    /// <summary>The package's execution alias for an exe, a path that stays the same across Store updates.</summary>
    public static string Alias(string exeName) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", exeName);
}
