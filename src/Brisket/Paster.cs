using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;

namespace Brisket;

/// <summary>Puts items on the clipboard and pastes them into the window that was in front before the shelf opened.</summary>
public static class Paster
{
    public static DataObject Build(IReadOnlyList<ClipItem> items, bool plain)
    {
        var data = new DataObject();

        if (items.Count == 1)
        {
            var item = items[0];
            switch (item.Kind)
            {
                case ClipKind.Image when item.ImagePath is { } path && File.Exists(path):
                    var png = Vault.Read(path);
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = new MemoryStream(png);
                    bmp.EndInit();
                    bmp.Freeze();
                    data.SetImage(bmp);
                    data.SetData("PNG", new MemoryStream(png));
                    var files = new StringCollection { Vault.Export(path) };
                    data.SetFileDropList(files);
                    return data;

                case ClipKind.File:
                    var list = new StringCollection();
                    list.AddRange(item.Files.Where(File.Exists).Concat(item.Files.Where(Directory.Exists)).Distinct().ToArray());
                    if (list.Count > 0) data.SetFileDropList(list);
                    data.SetText(item.Text);
                    return data;
            }

            if (item.Kind == ClipKind.Image) throw new FileNotFoundException("The picture for this card is missing.");
            data.SetText(item.Text, TextDataFormat.UnicodeText);
            if (!plain)
            {
                if (!string.IsNullOrEmpty(item.Rtf)) data.SetData(DataFormats.Rtf, item.Rtf);
                if (!string.IsNullOrEmpty(item.Html)) data.SetData(DataFormats.Html, item.Html);
            }
            return data;
        }

        // Several cards: all files become one file list; otherwise their text is joined line by line.
        if (items.All(i => i.Kind == ClipKind.File))
        {
            var list = new StringCollection();
            list.AddRange(items.SelectMany(i => i.Files).Distinct().ToArray());
            data.SetFileDropList(list);
            data.SetText(string.Join("\n", list.Cast<string>()));
            return data;
        }
        data.SetText(string.Join(Environment.NewLine, items.Where(i => i.Kind != ClipKind.Image).Select(i => i.Text)));
        return data;
    }

    /// <summary>Places items on the clipboard without pasting.</summary>
    /// <returns>False if nothing reached the clipboard, so the caller doesn't paste whatever was there before.</returns>
    public static bool Copy(IReadOnlyList<ClipItem> items, bool plain, ClipboardWatcher watcher)
    {
        DataObject data;
        try { data = Build(items, plain); }
        catch (Exception ex) { App.Log(ex); return false; } // its picture is gone or can't be read
        var done = false;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(data, true);
                done = true;
                break;
            }
            catch (COMException)
            {
                System.Threading.Thread.Sleep(40);
            }
        }
        if (done) watcher.IgnoreCurrent();
        return done;
    }

    /// <summary>Waits (briefly) until the target window is in front, then presses Ctrl+V.</summary>
    public static async Task PasteWhenReady(IntPtr target)
    {
        for (var waited = 0; waited < 500 && target != IntPtr.Zero && Native.GetForegroundWindow() != target; waited += 20)
            await Task.Delay(20);
        await Task.Delay(30); // give the focused control a moment to settle
        Native.SendCtrlV();
    }
}
