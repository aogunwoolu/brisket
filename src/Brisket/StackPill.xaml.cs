using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Brisket;

/// <summary>
/// The paste stack at the bottom of the screen while it is active: the next paste as a card in front,
/// the items after it peeking out underneath, each a little narrower, like a pile seen from the front.
/// It never takes focus.
/// </summary>
public partial class StackPill : Window
{
    private const int Shown = 5;   // cards drawn; the rest are counted under the pile
    private const int Inset = 9;   // each card behind is this much narrower on both sides
    private const int Tuck = 6;    // and tucks this far under the one in front

    private readonly App _app = App.Current;

    public StackPill()
    {
        InitializeComponent();
        _app.Stack.Changed += Refresh;
        Refresh();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        // Don't take focus when shown or clicked, and stay out of Alt+Tab.
        SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
        var round = 2;
        DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        Place();
    }

    private void Place()
    {
        var work = SystemParameters.WorkArea;
        Left = work.Left + (work.Width - ActualWidth) / 2;
        Top = work.Bottom - ActualHeight - 20;
    }

    private void Refresh()
    {
        var stack = _app.Stack;
        if (!stack.Active) { Close(); return; }

        var keys = Shortcuts.Display(_app.Settings.StackShortcut);
        var upcoming = stack.Upcoming;

        Counter.Text = stack.Count == 0 ? ""
            : stack.Pasted == 0 ? Plural(stack.Count)
            : $"{stack.Pasted} of {stack.Count} pasted";

        Deck.Children.Clear();
        if (stack.Count == 0)
            Deck.Children.Add(EmptyCard("Empty. Copy the things you want, in order."));
        else if (upcoming.Count == 0)
            Deck.Children.Add(EmptyCard("All pasted."));
        else
        {
            for (var i = 0; i < Math.Min(upcoming.Count, Shown); i++)
                Deck.Children.Add(i == 0 ? FrontCard(upcoming[0]) : BackCard(upcoming[i], i));
        }

        var hidden = upcoming.Count - Shown;
        More.Text = hidden > 0 ? $"and {Plural(hidden)} more underneath" : "";
        More.Visibility = hidden > 0 ? Visibility.Visible : Visibility.Collapsed;

        Hint.Text = stack.Count == 0
            ? $"Then paste them one at a time with Ctrl+V. {keys} or Stop ends it."
            : $"Ctrl+V pastes the top card. {keys} or Stop ends it.";

        if (IsLoaded) Dispatcher.BeginInvoke(Place);
    }

    /// <summary>The next paste: full width, in front, with a picture or two lines of text.</summary>
    private UIElement FrontCard(ClipItem item)
    {
        var card = Card(new CornerRadius(6), new Thickness(12, 9, 12, 10));
        Panel.SetZIndex(card, Shown);
        card.SetResourceReference(Border.BorderBrushProperty, "Ink3");

        var body = new DockPanel();
        if (item.Kind == ClipKind.Image && item.Thumb is { } thumb)
        {
            var picture = new Border
            {
                CornerRadius = new CornerRadius(3), ClipToBounds = true, Margin = new Thickness(0, 0, 10, 0),
                Child = new Image { Source = thumb, MaxHeight = 52, MaxWidth = 92, Stretch = Stretch.Uniform },
            };
            DockPanel.SetDock(picture, Dock.Left);
            body.Children.Add(picture);
        }
        else if (item.Swatch is { } swatch)
        {
            var dot = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Background = swatch, Margin = new Thickness(0, 2, 8, 0), VerticalAlignment = VerticalAlignment.Top };
            DockPanel.SetDock(dot, Dock.Left);
            body.Children.Add(dot);
        }

        var words = new StackPanel();
        var top = new DockPanel();
        var paste = Text("Ctrl+V", 11, "Ink3");
        DockPanel.SetDock(paste, Dock.Right);
        top.Children.Add(paste);
        top.Children.Add(Text($"Next · {item.KindLabel}", 11, "Ink2"));
        words.Children.Add(top);

        var preview = Text(Preview(item), 13, "Ink");
        preview.Margin = new Thickness(0, 3, 0, 0);
        preview.TextWrapping = TextWrapping.Wrap;
        preview.MaxHeight = 38; // two lines
        words.Children.Add(preview);

        body.Children.Add(words);
        card.Child = body;
        return card;
    }

    /// <summary>A card further down the pile: narrower, tucked under the one above, one line showing.</summary>
    private UIElement BackCard(ClipItem item, int depth)
    {
        var card = Card(new CornerRadius(0, 0, 6, 6), new Thickness(10, Tuck + 4, 10, 5));
        card.Margin = new Thickness(Inset * depth, -Tuck, Inset * depth, 0);
        Panel.SetZIndex(card, Shown - depth);

        var row = new DockPanel();
        var number = Text((depth + 1).ToString(), 11, "Ink3");
        number.Width = 18;
        DockPanel.SetDock(number, Dock.Left);
        row.Children.Add(number);
        var kind = Text(item.KindLabel, 11, "Ink3");
        kind.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(kind, Dock.Right);
        row.Children.Add(kind);
        row.Children.Add(Text(OneLine(item), 12, depth == 1 ? "Ink" : "Ink2"));
        card.Child = row;
        return card;
    }

    private UIElement EmptyCard(string message)
    {
        var grid = new Grid { MinHeight = 52 };
        var outline = new Rectangle { RadiusX = 6, RadiusY = 6, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 4, 3 } };
        outline.SetResourceReference(Shape.StrokeProperty, "Ink3");
        grid.Children.Add(outline);
        var text = Text(message, 12, "Ink2");
        text.HorizontalAlignment = HorizontalAlignment.Center;
        text.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(text);
        return grid;
    }

    private static Border Card(CornerRadius radius, Thickness padding)
    {
        var card = new Border { CornerRadius = radius, Padding = padding, BorderThickness = new Thickness(1) };
        card.SetResourceReference(Border.BackgroundProperty, "Surface");
        card.SetResourceReference(Border.BorderBrushProperty, "Line");
        return card;
    }

    private static TextBlock Text(string text, double size, string brush)
    {
        var block = new TextBlock { Text = text, FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis };
        block.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return block;
    }

    private static string Plural(int n) => n == 1 ? "1 item" : $"{n} items";

    private static string Preview(ClipItem item) => item.Kind switch
    {
        ClipKind.Image => $"{item.ImageWidth} × {item.ImageHeight}" + (item.AppName is { Length: > 0 } app ? $", from {app}" : ""),
        ClipKind.File => item.FileNames.Replace("\n", ", "),
        _ => item.Text.Length > 300 ? item.Text[..300].ReplaceLineEndings(" ").Trim() : item.Text.ReplaceLineEndings(" ").Trim(),
    };

    private static string OneLine(ClipItem item) => item.Kind switch
    {
        ClipKind.Image => $"{item.ImageWidth} × {item.ImageHeight}",
        ClipKind.File => item.FileNames.Replace("\n", ", "),
        _ => item.Text.ReplaceLineEndings(" ").Trim(),
    };

    private void Stop_Click(object sender, RoutedEventArgs e) => _app.Stack.Stop();

    protected override void OnClosed(EventArgs e)
    {
        _app.Stack.Changed -= Refresh;
        base.OnClosed(e);
    }

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80;

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
