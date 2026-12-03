using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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

    /// <summary>
    /// Bottom centre of the screen, or wherever it was dragged to. It is anchored by the middle of its
    /// bottom edge, so it grows upwards as cards arrive, and it is always kept on screen.
    /// </summary>
    private void Place()
    {
        var settings = _app.Settings;
        var work = SystemParameters.WorkArea;
        var x = settings.StackX ?? work.Left + work.Width / 2;
        var bottom = settings.StackBottom ?? work.Bottom - 20;

        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        Left = Math.Clamp(x - ActualWidth / 2, screen.Left, Math.Max(screen.Left, screen.Right - ActualWidth));
        Top = Math.Clamp(bottom - ActualHeight, screen.Top, Math.Max(screen.Top, screen.Bottom - ActualHeight));
    }

    private void Header_MouseDown(object sender, MouseButtonEventArgs e)
    {
        var settings = _app.Settings;
        if (e.ClickCount == 2)
        {
            settings.StackX = settings.StackBottom = null;
        }
        else
        {
            DragMove();
            settings.StackX = Left + ActualWidth / 2;
            settings.StackBottom = Top + ActualHeight;
        }
        settings.Save();
        Place();
    }

    private void Fold_Click(object sender, RoutedEventArgs e)
    {
        _app.Settings.StackCollapsed = !_app.Settings.StackCollapsed;
        _app.Settings.Save();
        Refresh();
    }

    private void Refresh()
    {
        var stack = _app.Stack;
        if (!stack.Active) { Close(); return; }

        var keys = Shortcuts.Display(_app.Settings.StackShortcut);
        var upcoming = stack.Upcoming;
        var collapsed = _app.Settings.StackCollapsed && upcoming.Count > 1;
        var shown = collapsed ? 1 : Math.Min(upcoming.Count, Shown);

        Counter.Text = stack.Count == 0 ? ""
            : stack.Pasted == 0 ? Plural(stack.Count)
            : $"{stack.Pasted} of {stack.Count} pasted";

        Fold.Content = _app.Settings.StackCollapsed ? "Expand" : "Collapse";
        Fold.Visibility = upcoming.Count > 1 ? Visibility.Visible : Visibility.Collapsed;

        Deck.Children.Clear();
        if (stack.Count == 0)
            Deck.Children.Add(EmptyCard("Empty. Copy the things you want, in order."));
        else if (upcoming.Count == 0)
            Deck.Children.Add(EmptyCard("All pasted."));
        else
        {
            for (var i = 0; i < shown; i++)
            {
                var card = i == 0 ? FrontCard(upcoming[0]) : BackCard(upcoming[i], i);
                if (!collapsed && upcoming.Count > 1) card.Cursor = Cursors.SizeNS;
                if (_dragging && i == _dragFrom) card.SetResourceReference(Border.BorderBrushProperty, "Ink");
                Deck.Children.Add(card);
            }
        }
        Deck.ToolTip = !collapsed && upcoming.Count > 1 ? "Drag a card to change the order" : null;

        var hidden = upcoming.Count - shown;
        More.Text = hidden > 0 ? $"and {Plural(hidden)} more underneath" : "";
        More.Visibility = hidden > 0 ? Visibility.Visible : Visibility.Collapsed;

        Hint.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        Hint.Text = stack.Count == 0
            ? $"Then paste them one at a time with Ctrl+V. {keys} or Stop ends it."
            : $"Ctrl+V pastes the top card. Drag cards to reorder. {keys} or Stop ends it.";

        if (IsLoaded) Dispatcher.BeginInvoke(Place);
    }

    // Reordering. The deck holds the mouse while a card is dragged, so rebuilding the cards
    // as the order changes doesn't drop the drag.

    private int _dragFrom = -1;
    private Point _dragStart;
    private bool _dragging;

    private void Deck_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_app.Settings.StackCollapsed || _app.Stack.Upcoming.Count < 2) return;
        var index = CardIndexAt(e.OriginalSource as DependencyObject);
        if (index < 0) return;
        _dragFrom = index;
        _dragStart = e.GetPosition(Deck);
        Deck.CaptureMouse();
        e.Handled = true;
    }

    private void Deck_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragFrom < 0 || !Deck.IsMouseCaptured) return;
        var y = e.GetPosition(Deck).Y;
        if (!_dragging)
        {
            if (Math.Abs(y - _dragStart.Y) < 4) return;
            _dragging = true;
            Refresh();
        }
        var to = DropIndex(y);
        if (to == _dragFrom) return;
        var from = _dragFrom;
        _dragFrom = to;
        _app.Stack.Move(from, to);
    }

    private void Deck_MouseUp(object sender, MouseButtonEventArgs e) => Deck.ReleaseMouseCapture();

    private void Deck_LostCapture(object sender, MouseEventArgs e)
    {
        var was = _dragging;
        _dragFrom = -1;
        _dragging = false;
        if (was) Refresh();
    }

    /// <summary>Which card (0 is the front one) an element belongs to, or -1.</summary>
    private int CardIndexAt(DependencyObject? element)
    {
        while (element is not null && VisualTreeHelper.GetParent(element) != Deck)
            element = VisualTreeHelper.GetParent(element);
        return element is UIElement card ? Deck.Children.IndexOf(card) : -1;
    }

    /// <summary>
    /// Where the dragged card belongs for a pointer at <paramref name="y"/>: the number of other cards whose
    /// middle is above it. Dragging below the pile sends it to the very bottom, past the hidden ones.
    /// </summary>
    private int DropIndex(double y)
    {
        var count = _app.Stack.Upcoming.Count;
        if (y > Deck.ActualHeight + 8) return count - 1;
        var index = 0;
        for (var i = 0; i < Deck.Children.Count; i++)
        {
            if (i == _dragFrom || Deck.Children[i] is not FrameworkElement card) continue;
            var top = card.TranslatePoint(new Point(0, 0), Deck).Y;
            if (top + card.ActualHeight / 2 < y) index++;
        }
        return Math.Min(index, count - 1);
    }

    /// <summary>The next paste: full width, in front, with a picture or two lines of text.</summary>
    private Border FrontCard(ClipItem item)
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
    private Border BackCard(ClipItem item, int depth)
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
