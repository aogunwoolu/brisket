using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Brisket;

/// <summary>Monochrome colours for light and dark mode, plus the dot-grid canvas brush.</summary>
public static class Palette
{
    public static bool IsDark()
    {
#if DEBUG
        // Development aid: CHOWDER_PREVIEW_THEME=light|dark overrides the system setting in Debug builds.
        var preview = System.Environment.GetEnvironmentVariable("CHOWDER_PREVIEW_THEME");
        if (preview is "light") return false;
        if (preview is "dark") return true;
#endif
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
    }

    public static void Apply(ResourceDictionary resources)
    {
        var dark = IsDark();
        // Keep the built-in Windows 11 controls (drop-downs, menus) on the same light/dark mode as the palette.
        Application.Current.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
        Set(resources, "Paper",   dark ? "#121212" : "#F4F4F4");
        Set(resources, "Surface", dark ? "#1A1A1A" : "#FFFFFF");
        Set(resources, "Line",    dark ? "#2C2C2C" : "#E2E2E2");
        Set(resources, "Ink",     dark ? "#F2F2F2" : "#111111");
        Set(resources, "Ink2",    dark ? "#A6A6A6" : "#5E5E5E");
        Set(resources, "Ink3",    dark ? "#6E6E6E" : "#8C8C8C");
        resources["DotCanvas"] = DotGrid(dark ? "#0D0D0D" : "#FAFAFA", dark ? "#2E2E2E" : "#D3D3D3");
        resources["CanvasFade"] = Fade(dark ? "#000000" : "#FAFAFA");
        resources["ShelfFade"] = ShelfFade(dark ? "#000000" : "#FAFAFA");
    }

    private static void Set(ResourceDictionary r, string key, string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        r[key] = brush;
    }

    /// <summary>A tiled brush: one dot per 18 px cell. Tiling is done by the compositor, so it's free to draw.</summary>
    private static Brush DotGrid(string background, string dot)
    {
        const double cell = 18;
        var bg = (Color)ColorConverter.ConvertFromString(background);
        var fg = (Color)ColorConverter.ConvertFromString(dot);

        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(new SolidColorBrush(bg), null, new RectangleGeometry(new Rect(0, 0, cell, cell))));
        group.Children.Add(new GeometryDrawing(new SolidColorBrush(fg), null, new EllipseGeometry(new Point(cell / 2, cell / 2), 1.1, 1.1)));

        var brush = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, cell, cell),
            ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, cell, cell),
            ViewboxUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.None,
        };
        RenderOptions.SetCachingHint(brush, CachingHint.Cache);
        brush.Freeze();
        return brush;
    }

    /// <summary>A soft vignette laid over the dot grid so the dots fade out toward the edges.</summary>
    private static Brush Fade(string edge)
    {
        var c = (Color)ColorConverter.ConvertFromString(edge);
        var brush = new RadialGradientBrush
        {
            Center = new Point(0.5, 0.5), GradientOrigin = new Point(0.5, 0.5), RadiusX = 0.62, RadiusY = 0.62,
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 0.42));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(150, c.R, c.G, c.B), 0.78));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(255, c.R, c.G, c.B), 1.0));
        brush.Freeze();
        return brush;
    }

    /// <summary>The shelf is a wide, short strip, so it gets a gentler fade that mostly darkens the far ends.</summary>
    private static Brush ShelfFade(string edge)
    {
        var c = (Color)ColorConverter.ConvertFromString(edge);
        var brush = new RadialGradientBrush
        {
            Center = new Point(0.5, 0.45), GradientOrigin = new Point(0.5, 0.45), RadiusX = 0.62, RadiusY = 1.1,
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 0.55));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(120, c.R, c.G, c.B), 0.85));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(235, c.R, c.G, c.B), 1.0));
        brush.Freeze();
        return brush;
    }}
