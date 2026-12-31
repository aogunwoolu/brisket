using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Text.Json.Serialization;

namespace Brisket;

public enum ClipKind { Text = 0, Link = 1, Image = 2, File = 3, Code = 4, Color = 5 }

/// <summary>One thing that was copied. Used for both history items and pinboard items.</summary>
public sealed class ClipItem
{
    [JsonIgnore] public long Id { get; set; }                 // history row id (0 for pinboard items)
    public string? PinId { get; set; }           // pinboard item id (null for history items)
    public ClipKind Kind { get; set; }
    public string Text { get; set; } = "";
    public string? Rtf { get; set; }
    public string? Html { get; set; }
    public string[] Files { get; set; } = Array.Empty<string>();
    public string? ImagePath { get; set; }
    [JsonIgnore] public string? ThumbPath { get; set; }
    public int ImageWidth { get; set; }
    public int ImageHeight { get; set; }
    public string AppName { get; set; } = "";
    public string? AppPath { get; set; }
    public string Device { get; set; } = "This PC";
    public DateTime Created { get; set; }
    public DateTime Used { get; set; }
    public string? Ocr { get; set; }
    public string Hash { get; set; } = "";
    /// <summary>Looks like a key, token or card number: masked on its card, never shown to AI assistants, and soon forgotten.</summary>
    public bool Secret { get; set; }

    // Set by the shelf: 1-9 for the first nine cards (Ctrl+number quick paste), otherwise 0.
    [JsonIgnore] public int QuickIndex { get; set; }

    [JsonIgnore] public bool IsTextual => Kind is ClipKind.Text or ClipKind.Link or ClipKind.Code or ClipKind.Color;
    [JsonIgnore] public bool HasFormatting => !string.IsNullOrEmpty(Rtf) || !string.IsNullOrEmpty(Html);

    // Display helpers used by the card templates

    [JsonIgnore] public string KindLabel => Kind switch
    {
        _ when Secret => "Secret",
        ClipKind.Text => HasFormatting ? "Rich text" : "Text",
        ClipKind.Link => "Link",
        ClipKind.Image => "Image",
        ClipKind.File => Files.Length == 1 ? "File" : $"{Files.Length} files",
        ClipKind.Code => "Code",
        ClipKind.Color => "Colour",
        _ => "",
    };

    [JsonIgnore] public string SizeLabel => Kind switch
    {
        ClipKind.Image => string.IsNullOrEmpty(Ocr) ? $"{ImageWidth} × {ImageHeight}" : $"{ImageWidth} × {ImageHeight}, has text",
        ClipKind.File => "",
        _ when Secret => PinId is null && Id > 0 ? SecretTimeLeft() : "hidden",
        _ => Text.Length == 1 ? "1 character" : $"{Text.Length:N0} characters",
    };

    /// <summary>"sk-l••••••••9fQ2": enough to recognise, not enough to use.</summary>
    public static string Mask(string text)
    {
        var t = text.Trim();
        if (t.StartsWith("-----BEGIN", StringComparison.Ordinal)) return "Private key\n••••••••••••";
        return t.Length < 12 ? "••••••••" : t[..4] + "••••••••" + t[^4..];
    }

    private string SecretTimeLeft()
    {
        var minutes = App.Current?.Settings.ForgetSecretsAfter ?? 0;
        if (minutes <= 0) return "hidden";
        var left = (int)Math.Ceiling((Used.AddMinutes(minutes) - DateTime.Now).TotalMinutes);
        return left <= 1 ? "forgotten in a minute" : $"forgotten in {left} min";
    }

    [JsonIgnore] public string QuickLabel => QuickIndex > 0 ? $"Ctrl {QuickIndex}" : "";

    [JsonIgnore] public string TimeLabel
    {
        get
        {
            var age = DateTime.Now - Used;
            if (age.TotalSeconds < 60) return "Just now";
            if (age.TotalMinutes < 60) return $"{(int)age.TotalMinutes} min ago";
            if (Used.Date == DateTime.Today) return Used.ToString("HH:mm");
            if (Used.Date == DateTime.Today.AddDays(-1)) return "Yesterday";
            if (age.TotalDays < 7) return Used.ToString("dddd");
            return Used.ToString("d MMM yyyy");
        }
    }

    [JsonIgnore] public string Preview => Secret ? Mask(Text) : Text.Length > 1200 ? Text[..1200] : Text;

    [JsonIgnore] public string LinkHost => Uri.TryCreate(Text.Trim(), UriKind.Absolute, out var u) ? u.Host.Replace("www.", "") : Text;

    [JsonIgnore] public string FileNames => string.Join("\n", Files.Select(Path.GetFileName));

    [JsonIgnore] public string FileFolder => Files.Length > 0 ? Path.GetDirectoryName(Files[0]) ?? "" : "";

    [JsonIgnore] public Brush? Swatch => Kind == ClipKind.Color ? ColorParser.TryParse(Text.Trim()) is { } c ? Frozen(new SolidColorBrush(c)) : null : null;

    private ImageSource? _thumb;
    [JsonIgnore] public ImageSource? Thumb => _thumb ??= LoadThumb();

    [JsonIgnore] public ImageSource? AppIcon => AppIcons.Get(AppPath);

    private ImageSource? LoadThumb()
    {
        var path = ThumbPath ?? ImagePath;
        if (path is null || !File.Exists(path)) return null;
        try
        {
            using var data = new MemoryStream(Vault.Read(path));
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelHeight = 200;
            bmp.StreamSource = data;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static Brush Frozen(Brush b) { b.Freeze(); return b; }
}

public sealed class Pinboard
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Color { get; set; } = "#7A7A7A";
    public List<ClipItem> Items { get; set; } = new();

    [JsonIgnore] public Brush ColorBrush
    {
        get
        {
            var b = new SolidColorBrush((System.Windows.Media.Color)ColorConverter.ConvertFromString(Color));
            b.Freeze();
            return b;
        }
    }
}
