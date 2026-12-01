using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WinImaging = Windows.Graphics.Imaging;
using WinOcr = Windows.Media.Ocr;
using WinStorage = Windows.Storage;

namespace Brisket;

/// <summary>
/// Reads the text in copied images with Windows' built-in OCR. Runs on your PC, one image at a time,
/// in the background; each image is only ever read once.
/// </summary>
public static class Ocr
{
    private static readonly SemaphoreSlim OneAtATime = new(1, 1);
    private static WinOcr.OcrEngine? _engine;
    private static bool _unavailable;

    public static bool Available => !_unavailable && Engine() is not null;

    private static WinOcr.OcrEngine? Engine()
    {
        if (_engine is not null || _unavailable) return _engine;
        try { _engine = WinOcr.OcrEngine.TryCreateFromUserProfileLanguages(); }
        catch { _engine = null; }
        _unavailable = _engine is null;
        return _engine;
    }

    /// <summary>Recognises the text in an image file. Returns "" if there's none or OCR isn't available.</summary>
    public static async Task<string> ReadAsync(string path)
    {
        await OneAtATime.WaitAsync();
        try
        {
            if (Engine() is not { } engine) return "";
            var file = await WinStorage.StorageFile.GetFileFromPathAsync(path);
            using var stream = await file.OpenAsync(WinStorage.FileAccessMode.Read);
            var decoder = await WinImaging.BitmapDecoder.CreateAsync(stream);

            // Very large screenshots are scaled down to what the OCR engine accepts.
            var max = WinOcr.OcrEngine.MaxImageDimension;
            var scale = Math.Min(1.0, Math.Min((double)max / decoder.PixelWidth, (double)max / decoder.PixelHeight));
            var transform = new WinImaging.BitmapTransform
            {
                ScaledWidth = (uint)Math.Max(1, decoder.PixelWidth * scale),
                ScaledHeight = (uint)Math.Max(1, decoder.PixelHeight * scale),
            };
            using var bitmap = await decoder.GetSoftwareBitmapAsync(
                WinImaging.BitmapPixelFormat.Bgra8, WinImaging.BitmapAlphaMode.Premultiplied, transform,
                WinImaging.ExifOrientationMode.IgnoreExifOrientation, WinImaging.ColorManagementMode.DoNotColorManage);

            var result = await engine.RecognizeAsync(bitmap);
            return string.Join("\n", result.Lines.Select(l => l.Text)).Trim();
        }
        catch
        {
            return "";
        }
        finally
        {
            OneAtATime.Release();
        }
    }
}
