using System;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Brisket;

/// <summary>
/// Listens for clipboard changes (Windows tells us; nothing is polled) and records each new copy.
/// Copies marked private by password managers, copies from excluded apps, and Brisket's own pastes are skipped.
/// </summary>
public sealed class ClipboardWatcher : IDisposable
{
    private readonly HwndSource _window;
    private readonly Settings _settings;
    private readonly ClipStore _store;
    private readonly DispatcherTimer _settle;
    private uint _ignoreSequence;
    private int _retries;

    public event Action<ClipItem>? Captured;
    public event Action<int>? HotkeyPressed;

    public ClipboardWatcher(Settings settings, ClipStore store)
    {
        _settings = settings;
        _store = store;
        _window = new HwndSource(new HwndSourceParameters("BrisketClipboard") { Width = 0, Height = 0, WindowStyle = 0 });
        _window.AddHook(WndProc);
        Native.AddClipboardFormatListener(_window.Handle);

        // Give the copying app a moment to finish writing all its formats before reading.
        _settle = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(80) };
        _settle.Tick += (_, _) => { _settle.Stop(); Capture(); };
    }

    public IntPtr Handle => _window.Handle;

    /// <summary>Call right after Brisket itself writes to the clipboard so that write isn't recorded again.</summary>
    public void IgnoreCurrent() => _ignoreSequence = Native.GetClipboardSequenceNumber();

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_CLIPBOARDUPDATE)
        {
            _retries = 0;
            _settle.Stop();
            _settle.Start();
        }
        else if (msg == Native.WM_HOTKEY)
        {
            HotkeyPressed?.Invoke(wParam.ToInt32());
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void Capture()
    {
        if (!_settings.Recording) return;
        if (Native.GetClipboardSequenceNumber() == _ignoreSequence) return;

        var owner = Native.GetClipboardOwner();
        var appPath = Native.ProcessPathOfWindow(owner) ?? Native.ProcessPathOfWindow(Native.GetForegroundWindow());
        var exe = appPath is null ? "" : Path.GetFileNameWithoutExtension(appPath);
        if (_settings.ExcludedApps.Any(x => string.Equals(x, exe, StringComparison.OrdinalIgnoreCase))) return;
        if (appPath is not null && string.Equals(appPath, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return;

        IDataObject? data = null;
        for (var attempt = 0; attempt < 5 && data is null; attempt++)
        {
            try { data = Clipboard.GetDataObject(); }
            catch (COMException) { System.Threading.Thread.Sleep(40); } // another app has the clipboard open
        }
        if (data is null)
        {
            // Still held by another app. Look again shortly instead of losing the copy.
            if (_retries++ < 10) _settle.Start();
            return;
        }
        try { if (IsPrivate(data)) return; }
        catch { return; } // if it can't be checked, don't keep it

        var item = new ClipItem
        {
            AppPath = appPath,
            AppName = AppIcons.IsPhone(appPath) ? "Phone" : AppIcons.NameOf(appPath),
            Device = AppIcons.IsPhone(appPath) ? "Phone" : "This PC",
            Created = DateTime.Now,
            Used = DateTime.Now,
        };

        try
        {
            // Screenshot apps (Toastie included) put the picture on the clipboard and the saved file next to it,
            // so chat apps can take either. Keep the picture: that's what was copied.
            if (IsPictureWithItsFile(data) && ReadImage(data) is { } picture)
            {
                SaveImage(item, picture);
            }
            else if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
            {
                item.Kind = ClipKind.File;
                item.Files = files;
                item.Text = string.Join("\n", files);
                item.Hash = Hash("file", item.Text);
            }
            else if (data.GetDataPresent(DataFormats.UnicodeText) && data.GetData(DataFormats.UnicodeText) is string { Length: > 0 } text)
            {
                if (text.Length > 2_000_000) text = text[..2_000_000];
                item.Text = text;
                item.Kind = Classifier.ForText(text, appPath);
                if (item.Kind == ClipKind.Text)
                {
                    item.Rtf = TryString(data, DataFormats.Rtf);
                    item.Html = TryString(data, DataFormats.Html);
                }
                item.Hash = Hash("text", text);
                item.Secret = Classifier.IsSecret(text);
            }
            else if (ReadImage(data) is { } image)
            {
                SaveImage(item, image);
            }
            else
            {
                return; // nothing we know how to show
            }
        }
        catch
        {
            return; // a misbehaving clipboard format shouldn't take the app down
        }

        try
        {
            var stored = _store.Add(item);
            Captured?.Invoke(stored);
        }
        catch (Exception ex) { App.Log(ex); } // a full disk or locked database: this copy isn't kept, the rest carry on
    }

    /// <summary>Password managers and other apps mark sensitive copies with these formats.</summary>
    private static bool IsPrivate(IDataObject data)
    {
        if (data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing")) return true;
        if (data.GetDataPresent("Clipboard Viewer Ignore")) return true;
        foreach (var format in new[] { "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
        {
            if (data.GetDataPresent(format) && data.GetData(format) is MemoryStream ms && ms.Length >= 4)
            {
                var buf = new byte[4];
                ms.Read(buf, 0, 4);
                if (BitConverter.ToInt32(buf, 0) == 0) return true;
            }
        }
        return false;
    }

    /// <summary>True when the clipboard holds image data and, at most, the one file it came from.</summary>
    private static bool IsPictureWithItsFile(IDataObject data)
    {
        if (!data.GetDataPresent("PNG") && !data.GetDataPresent(DataFormats.Bitmap)) return false;
        if (!data.GetDataPresent(DataFormats.FileDrop)) return true;
        return data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } files
               && Path.GetExtension(files[0]).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp" or ".tif" or ".tiff";
    }

    private static BitmapSource? ReadImage(IDataObject data)
    {
        // Prefer PNG (keeps transparency); fall back to the standard bitmap.
        if (data.GetDataPresent("PNG") && data.GetData("PNG") is MemoryStream png)
        {
            try
            {
                var frame = BitmapFrame.Create(png, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                frame.Freeze();
                return frame;
            }
            catch { }
        }
        if (data.GetDataPresent(DataFormats.Bitmap))
        {
            try
            {
                var src = Clipboard.GetImage();
                src?.Freeze();
                return src;
            }
            catch { }
        }
        return null;
    }

    private static void SaveImage(ClipItem item, BitmapSource image)
    {
        var name = Guid.NewGuid().ToString("N");
        var full = Path.Combine(ClipStore.ImageFolder, name + ".png");
        var thumb = Path.Combine(ClipStore.ImageFolder, name + ".t.png");

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var picture = new MemoryStream();
        encoder.Save(picture);
        Vault.Write(full, picture.ToArray());

        // A small copy for the card, so the shelf never decodes full-size screenshots.
        var scale = Math.Min(1.0, Math.Min(480.0 / image.PixelWidth, 300.0 / image.PixelHeight));
        var small = new TransformedBitmap(image, new ScaleTransform(scale, scale));
        var thumbEncoder = new PngBitmapEncoder();
        thumbEncoder.Frames.Add(BitmapFrame.Create(small));
        using var smallPicture = new MemoryStream();
        thumbEncoder.Save(smallPicture);
        Vault.Write(thumb, smallPicture.ToArray());

        item.Kind = ClipKind.Image;
        item.ImagePath = full;
        item.ThumbPath = thumb;
        item.ImageWidth = image.PixelWidth;
        item.ImageHeight = image.PixelHeight;
        item.Hash = Hash("image", Convert.ToHexString(SHA1.HashData(picture.ToArray())));
    }

    private static string? TryString(IDataObject data, string format)
    {
        try { return data.GetDataPresent(format) ? data.GetData(format) as string : null; }
        catch { return null; }
    }

    internal static string Hash(string kind, string content) =>
        kind + ":" + Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(content)));

    public void Dispose()
    {
        Native.RemoveClipboardFormatListener(_window.Handle);
        _window.Dispose();
    }
}
