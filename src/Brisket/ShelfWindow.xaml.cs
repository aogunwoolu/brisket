using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Brisket;

/// <summary>Chooses the card body template for each kind of item.</summary>
public sealed class CardBodySelector : DataTemplateSelector
{
    public override DataTemplate? SelectTemplate(object item, DependencyObject container)
    {
        if (item is not ClipItem clip || container is not FrameworkElement fe) return null;
        var key = clip.Kind switch
        {
            ClipKind.Image => "ImageBody",
            ClipKind.Link => "LinkBody",
            ClipKind.Code => "CodeBody",
            ClipKind.File => "FileBody",
            ClipKind.Color => "ColorBody",
            _ => "TextBody",
        };
        return fe.FindResource(key) as DataTemplate;
    }
}

/// <summary>A tab in the header: History, or one pinboard.</summary>
public sealed class BoardTab
{
    public Pinboard? Board { get; init; }
    public string Name => Board?.Name ?? "History";
    public Brush? Dot => Board?.ColorBrush;
    public Visibility DotVisibility => Board is null ? Visibility.Collapsed : Visibility.Visible;
}

public partial class ShelfWindow : Window
{
    private readonly App _app = App.Current;
    private readonly DispatcherTimer _searchDelay;
    private const double ShelfHeight = 352;
    private IntPtr _target;          // the window to paste back into
    private IntPtr _targetFocus;     // the control inside it that had focus (usually a text box)
    private bool _busy;              // dragging or editing: don't hide on focus loss
    private Point _dragStart;
    private string _newBoardColor = PinboardStore.Colors[1];

    public ShelfWindow()
    {
        InitializeComponent();
        SizeChanged += (_, _) =>
        {
            var narrow = ActualWidth < 1150; // a small or heavily scaled screen
            SearchArea.Width = narrow ? 170 : 240;
            FilterText.MaxWidth = narrow ? 120 : 280;
        };
        _searchDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(70) };
        _searchDelay.Tick += (_, _) => { _searchDelay.Stop(); Reload(); };

        foreach (var color in PinboardStore.Colors)
        {
            var swatch = new RadioButton
            {
                GroupName = "BoardColor", Tag = color, Margin = new Thickness(0, 0, 6, 0), Cursor = Cursors.Hand,
                IsChecked = color == _newBoardColor, Focusable = false,
                Template = SwatchTemplate(),
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)),
            };
            swatch.Checked += (_, _) => _newBoardColor = color;
            ColorChoices.Children.Add(swatch);
        }

        _app.Store.Changed += () => { if (IsVisible && !_busy) Reload(); };
        _app.Pinboards.Changed += () => { if (IsVisible) RefreshBoards(keepSelection: true); };
    }

    // Showing and hiding

    public void Toggle()
    {
        if (IsVisible) Close2(); else Open();
    }

    public void Open()
    {
        // Remember where the user was typing, so the paste can go straight back there.
        var foreground = Native.GetForegroundWindow();
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).EnsureHandle();
        if (foreground != hwnd)
        {
            _target = foreground;
            _targetFocus = Native.FocusedControl(foreground);
        }

        // Open along the bottom of whichever screen that window is on.
        Native.DockToBottom(hwnd, _target, ShelfHeight);

        Search.Text = "";
        RefreshBoards(keepSelection: false);
        RefreshAppFilter();
        Reload();

        Show();
        Activate();
        Search.Focus();
        Cards.ScrollIntoView(Cards.Items.Count > 0 ? Cards.Items[0] : null);

        // A short slide up; it's the only animation and runs once per opening.
        Slide.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(24, 0, TimeSpan.FromMilliseconds(110)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    public void Close2()
    {
        _busy = false;
        FilterPopup.IsOpen = false;
        Hide();
        _app.ScheduleTrim();
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        if (!_busy && IsVisible && !NewBoardPopup.IsOpen && !Cards.ContextMenu.IsOpen) Close2();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_app.IsQuitting) { e.Cancel = true; Close2(); }
        base.OnClosing(e);
    }

    // Loading cards

    private BoardTab? CurrentTab => Boards.SelectedItem as BoardTab;

    private void RefreshBoards(bool keepSelection)
    {
        var selectedId = (CurrentTab?.Board?.Id);
        var tabs = new List<BoardTab> { new() };
        tabs.AddRange(_app.Pinboards.Boards.Select(b => new BoardTab { Board = b }));
        Boards.ItemsSource = tabs;
        Boards.SelectedItem = keepSelection ? tabs.FirstOrDefault(t => t.Board?.Id == selectedId) ?? tabs[0] : tabs[0];
    }

    private void RefreshAppFilter()
    {
        var items = new List<ComboBoxItem> { new() { Content = "All apps", Tag = null } };
        items.AddRange(_app.Store.Apps().Select(a => new ComboBoxItem { Content = a.Name, Tag = a.Path }));
        AppFilter.ItemsSource = items;
        AppFilter.SelectedIndex = 0;
    }

    private ClipKind? KindFilter =>
        KindChips.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag is string { Length: > 0 } tag
            ? Enum.Parse<ClipKind>(tag) : null;

    /// <summary>The filter button says what's on ("Phone, last 7 days"), so cards never go missing without a reason.</summary>
    private void ShowFilter()
    {
        var on = new[] { AppFilter, DeviceFilter, DateFilter }
            .Where(f => f.SelectedIndex > 0)
            .Select(f => (string)((ComboBoxItem)f.SelectedItem).Content).ToList();
        if (on.Count > 1 && DateFilter.SelectedIndex > 0) on[^1] = char.ToLowerInvariant(on[^1][0]) + on[^1][1..];
        var text = string.Join(", ", on);
        FilterText.Text = on.Count > 0 ? text : "Filter";
        FilterText.FontWeight = on.Count > 0 ? FontWeights.SemiBold : FontWeights.Normal;
        FilterClear.Visibility = on.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        FilterBox.SetResourceReference(Border.BorderBrushProperty, on.Count > 0 ? "Ink" : "Line");
        System.Windows.Automation.AutomationProperties.SetName(FilterButton, on.Count > 0 ? $"Filter: {text}" : "Filter");
    }

    private void FilterButton_Click(object sender, RoutedEventArgs e) => FilterPopup.IsOpen = !FilterPopup.IsOpen;

    private void FilterClear_Click(object sender, RoutedEventArgs e)
    {
        FilterPopup.IsOpen = false;
        AppFilter.SelectedIndex = DateFilter.SelectedIndex = DeviceFilter.SelectedIndex = 0;
    }

    private void Reload()
    {
        ShowFilter();
        var search = Search.Text;
        SearchHint.Visibility = search.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var app = (AppFilter.SelectedItem as ComboBoxItem)?.Tag as string;
        var days = int.Parse((string?)(DateFilter.SelectedItem as ComboBoxItem)?.Tag ?? "0");
        DateTime? since = days == 0 ? null : days == 1 ? DateTime.Today : DateTime.Now.AddDays(-days);
        var device = (DeviceFilter.SelectedItem as ComboBoxItem)?.Tag is string { Length: > 0 } d ? d : null;

        List<ClipItem> items;
        if (CurrentTab?.Board is { } board)
        {
            items = board.Items.Where(i =>
                    (search.Length == 0 || i.Text.Contains(search, StringComparison.OrdinalIgnoreCase) || (i.Ocr?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false))
                    && (KindFilter is not { } k || i.Kind == k)
                    && (app is null || string.Equals(i.AppPath, app, StringComparison.OrdinalIgnoreCase))
                    && (device is null || i.Device == device)
                    && (since is null || i.Used >= since))
                .ToList();
        }
        else
        {
            items = _app.Store.Query(new ClipQuery(search, KindFilter, app, since, device));
        }

        for (var i = 0; i < items.Count; i++) items[i].QuickIndex = i < 9 ? i + 1 : 0;
        Cards.ItemsSource = items;
        if (items.Count > 0) Cards.SelectedIndex = 0;

        Empty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Text = search.Length > 0 ? $"Nothing matches \"{search}\"."
                   : KindFilter is not null || app is not null || device is not null || since is not null ? "Nothing here matches the filter."
                   : CurrentTab?.Board is not null ? "This pinboard is empty. Right-click a card and choose Add to pinboard."
                   : _app.Settings.Recording ? "Nothing copied yet. Copy something and it will show up here."
                   : "Recording is paused. Turn it back on from the tray menu.";

        var count = CurrentTab?.Board is null ? _app.Store.Count() : items.Count;
        Status.Text = (CurrentTab?.Board is null ? $"{count:N0} in history" : $"{count:N0} pinned")
                      + (_app.Settings.Recording ? "" : "   Recording paused");
    }

    private void Boards_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Boards.SelectedItem is { } board) Boards.ScrollIntoView(board);
        if (IsLoaded) Reload();
    }
    private void Kind_Checked(object sender, RoutedEventArgs e) { if (IsLoaded) Reload(); }
    private void Filter_Changed(object sender, SelectionChangedEventArgs e) { if (IsLoaded && IsVisible) Reload(); }
    private void Search_TextChanged(object sender, TextChangedEventArgs e) { _searchDelay.Stop(); _searchDelay.Start(); }

    // Keyboard

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;


        switch (key)
        {
            case Key.Escape:
                if (FilterPopup.IsOpen) FilterPopup.IsOpen = false;
                else if (Search.Text.Length > 0) Search.Text = ""; else Close2();
                e.Handled = true;
                break;
            case Key.Left or Key.Right:
                Move(key == Key.Right ? 1 : -1, shift);
                e.Handled = true;
                break;
            case Key.Home or Key.End when Search.Text.Length == 0:
                Cards.SelectedIndex = key == Key.Home ? 0 : Cards.Items.Count - 1;
                Cards.ScrollIntoView(Cards.SelectedItem);
                e.Handled = true;
                break;
            case Key.Enter:
                _ = PasteSelected(plain: shift);
                e.Handled = true;
                break;
            case Key.Tab:
                if (Boards.Items.Count > 1)
                    Boards.SelectedIndex = (Boards.SelectedIndex + (shift ? Boards.Items.Count - 1 : 1)) % Boards.Items.Count;
                e.Handled = true;
                break;
            case Key.F2:
                StartEdit();
                e.Handled = true;
                break;
            case Key.Delete when Search.Text.Length == 0 || ctrl:
                DeleteSelected();
                e.Handled = true;
                break;
            case Key.C when ctrl && Search.SelectionLength == 0:
                Paster.Copy(Selected(), plain: shift, _app.Watcher);
                Close2();
                e.Handled = true;
                break;
            case Key.A when ctrl:
                Cards.SelectAll();
                e.Handled = true;
                break;
            case >= Key.D1 and <= Key.D9 when ctrl:
            case >= Key.NumPad1 and <= Key.NumPad9 when ctrl:
                var n = key >= Key.NumPad1 ? key - Key.NumPad1 : key - Key.D1;
                if (n < Cards.Items.Count) _ = Paste(new[] { (ClipItem)Cards.Items[n] }, plain: shift);
                e.Handled = true;
                break;
        }
        base.OnPreviewKeyDown(e);
    }

    private void Move(int step, bool extend)
    {
        if (Cards.Items.Count == 0) return;
        var index = Math.Clamp(Cards.SelectedIndex + step, 0, Cards.Items.Count - 1);
        var item = Cards.Items[index];
        if (extend) { if (!Cards.SelectedItems.Contains(item)) Cards.SelectedItems.Add(item); }
        else Cards.SelectedItem = item;
        Cards.ScrollIntoView(item);
    }

    private List<ClipItem> Selected()
    {
        // Keep the order they appear on the shelf, not the order they were clicked.
        var all = Cards.Items.Cast<ClipItem>().ToList();
        return Cards.SelectedItems.Cast<ClipItem>().OrderBy(all.IndexOf).ToList();
    }

    // Pasting

    private System.Threading.Tasks.Task PasteSelected(bool plain) => Paste(Selected(), plain);

    private async System.Threading.Tasks.Task Paste(IReadOnlyList<ClipItem> items, bool plain)
    {
        if (items.Count == 0) return;
        if (!Paster.Copy(items, plain, _app.Watcher)) { Status.Text = "Couldn't copy that. Another app may be using the clipboard. Try again."; return; }

        // Hand focus back while the shelf is still in front (Windows only allows the foreground app to do
        // this), then hide, wait until the other app really has focus, and press Ctrl+V there.
        Native.RestoreFocus(_target, _targetFocus);
        Close2();
        await Paster.PasteWhenReady(_target);
        foreach (var item in items.Where(i => i.Id > 0)) _app.Store.Touch(item.Id);
    }

    private void Cards_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemUnder(e.OriginalSource) is not null) _ = PasteSelected(plain: Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
    }

    // Scrolling: the mouse wheel anywhere over the shelf moves the cards sideways. Tilt wheels and
    // two-finger touchpad swipes arrive as a separate horizontal-wheel message, handled in WndProc.

    private ScrollViewer? _scroller;

    private void Cards_PreviewMouseWheel(object sender, MouseWheelEventArgs e) { }

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        // Leave drop-downs alone; everything else scrolls the cards. An open list lives in its own popup,
        // outside the ComboBox's visual tree, so check for an open drop-down as well as the source.
        var dropDownOpen = FilterPopup.IsOpen || AppFilter.IsDropDownOpen || DateFilter.IsDropDownOpen || DeviceFilter.IsDropDownOpen;
        if (!dropDownOpen && !(e.OriginalSource is DependencyObject d && IsInside<ComboBox>(d)))
        {
            ScrollCards(-e.Delta);
            e.Handled = true;
        }
        base.OnPreviewMouseWheel(e);
    }

    private void ScrollCards(double delta)
    {
        _scroller ??= FindScroller(Cards);
        Trace($"wheel {delta}, scroller {(_scroller is null ? "missing" : $"offset {_scroller.HorizontalOffset:N0} of {_scroller.ScrollableWidth:N0}")}");
        if (_scroller is null) return;
        _scroller.ScrollToHorizontalOffset(Math.Clamp(_scroller.HorizontalOffset + delta * 1.2, 0, _scroller.ScrollableWidth));
    }

    /// <summary>The scroll viewer inside the card list that can actually scroll sideways.</summary>
    private static ScrollViewer? FindScroller(DependencyObject root)
    {
        ScrollViewer? first = null;
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            if (node is ScrollViewer sv)
            {
                if (sv.ScrollableWidth > 0) return sv;
                first ??= sv;
            }
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) queue.Enqueue(VisualTreeHelper.GetChild(node, i));
        }
        return first;
    }

    private static bool IsInside<T>(DependencyObject d) where T : DependencyObject
    {
        for (var node = d; node is not null; node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
            if (node is T) return true;
        return false;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var src = System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        src?.AddHook(WndProc);
        Trace($"source initialised, hook added: {src is not null}, hwnd {src?.Handle}");
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_MOUSEHWHEEL = 0x020E;
        if (msg is 0x020A or 0x020E) Trace($"message {msg:X}");
        if (msg == WM_MOUSEHWHEEL)
        {
            var delta = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
            ScrollCards(delta);
            handled = true;
        }
        return IntPtr.Zero;
    }

    /// <summary>Writes to %APPDATA%\Brisket\trace.log when BRISKET_TRACE=1 is set; otherwise does nothing.</summary>
    private static void Trace(string text)
    {
        if (Environment.GetEnvironmentVariable("BRISKET_TRACE") != "1") return;
        try { System.IO.File.AppendAllText(System.IO.Path.Combine(Settings.Folder, "trace.log"), $"{DateTime.Now:HH:mm:ss.fff} {text}\n"); } catch { }
    }

    // Drag cards out into other apps

    private void Cards_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) => _dragStart = e.GetPosition(this);

    private void Cards_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _busy) return;
        var delta = e.GetPosition(this) - _dragStart;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        if (ItemUnder(e.OriginalSource) is not { } item) return;

        var items = Cards.SelectedItems.Contains(item) ? Selected() : new List<ClipItem> { item };
        _busy = true;
        try
        {
            DragDrop.DoDragDrop(Cards, Paster.Build(items, plain: false), DragDropEffects.Copy);
        }
        finally
        {
            _busy = false;
        }
        if (!IsActive) Close2();
    }

    // Right-click menu

    private void Cards_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (ItemUnder(e.OriginalSource) is not { } item) { e.Handled = true; return; }
        if (!Cards.SelectedItems.Contains(item)) Cards.SelectedItem = item;
        var items = Selected();
        var single = items.Count == 1 ? items[0] : null;

        CardMenu.Items.Clear();
        AddMenu(items.Count > 1 ? $"Paste {items.Count} items" : "Paste", "Enter", () => _ = Paste(items, false));
        AddMenu("Paste as plain text", "Shift+Enter", () => _ = Paste(items, true));
        AddMenu("Copy", "Ctrl+C", () => { Paster.Copy(items, false, _app.Watcher); Close2(); });
        if (items.Count > 1)
            AddMenu("Paste one by one", "", () =>
            {
                // Load them into a paste stack, go back to the app, and let each Ctrl+V take the next.
                _app.StartStack(items);
                Native.RestoreFocus(_target, _targetFocus);
                Close2();
            });
        if (single is { IsTextual: true }) AddMenu("Edit text", "F2", StartEdit);
        if (single is { Kind: ClipKind.Image, ImagePath: { } } && Toastie.IsInstalled) AddMenu("Edit", "F2", StartEdit);
        if (single is { Kind: ClipKind.Image, Ocr.Length: > 0 })
            AddMenu("Copy text from image", "", () =>
            {
                Paster.Copy(new[] { new ClipItem { Kind = ClipKind.Text, Text = single.Ocr! } }, plain: true, _app.Watcher);
                Close2();
            });

        CardMenu.Items.Add(new Separator());
        var pinTo = new MenuItem { Header = "Add to pinboard" };
        foreach (var board in _app.Pinboards.Boards)
        {
            var b = board;
            var mi = new MenuItem { Header = b.Name, Icon = new Ellipse { Width = 8, Height = 8, Fill = b.ColorBrush } };
            mi.Click += (_, _) => { foreach (var it in items) _app.Pinboards.Add(b, it); };
            pinTo.Items.Add(mi);
        }
        if (pinTo.Items.Count > 0) pinTo.Items.Add(new Separator());
        var newBoard = new MenuItem { Header = "New pinboard" };
        newBoard.Click += (_, _) => Dispatcher.BeginInvoke(() => NewBoard_Click(this, new RoutedEventArgs()));
        pinTo.Items.Add(newBoard);
        CardMenu.Items.Add(pinTo);

        if (CurrentTab?.Board is { } current)
        {
            AddMenu($"Remove from {current.Name}", "", () => { foreach (var it in items) _app.Pinboards.Remove(current, it); Reload(); });
            CardMenu.Items.Add(new Separator());
            AddMenu($"Delete pinboard {current.Name}", "", () => { _app.Pinboards.Delete(current); RefreshBoards(false); Reload(); });
        }
        else
        {
            CardMenu.Items.Add(new Separator());
            AddMenu(items.Count > 1 ? $"Delete {items.Count} items" : "Delete", "Del", DeleteSelected);
        }
    }

    private void AddMenu(string header, string gesture, Action action)
    {
        var mi = new MenuItem { Header = header, InputGestureText = gesture };
        mi.Click += (_, _) => action();
        CardMenu.Items.Add(mi);
    }

    private void DeleteSelected()
    {
        var items = Selected();
        if (items.Count == 0) return;
        var index = Cards.SelectedIndex;
        if (CurrentTab?.Board is { } board) foreach (var it in items) _app.Pinboards.Remove(board, it);
        else foreach (var it in items) _app.Store.Delete(it.Id);
        Reload();
        if (Cards.Items.Count > 0) Cards.SelectedIndex = Math.Min(index, Cards.Items.Count - 1);
    }

    // Editing

    /// <summary>
    /// Opens the editor for a card: Brisket's own for text, Toastie's for pictures (when Toastie is installed).
    /// Saving in Toastie copies the result, so it comes back as a new card.
    /// </summary>
    private void StartEdit()
    {
        if (Selected() is [{ Kind: ClipKind.Image, ImagePath: { } image }])
        {
            if (System.IO.File.Exists(image) && Toastie.Edit(Vault.Export(image))) Close2();
            return;
        }
        if (Selected() is not [{ IsTextual: true } item]) return;
        var editor = new EditorWindow(item, _target, _targetFocus);
        editor.Show();
        editor.Activate();
        Close2();
    }

    // New pinboard

    private void NewBoard_Click(object sender, RoutedEventArgs e)
    {
        NewBoardName.Text = "";
        NewBoardPopup.IsOpen = true;
        NewBoardName.Focus();
    }

    private void NewBoardName_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { CreateBoard_Click(sender, e); e.Handled = true; }
    }

    private void CreateBoard_Click(object sender, RoutedEventArgs e)
    {
        var name = NewBoardName.Text.Trim();
        if (name.Length == 0) return;
        var board = _app.Pinboards.Create(name, _newBoardColor);
        foreach (var it in Selected().Where(i => CurrentTab?.Board is null)) _app.Pinboards.Add(board, it);
        NewBoardPopup.IsOpen = false;
        RefreshBoards(keepSelection: true);
        Search.Focus();
    }

    // Helpers

    private ClipItem? ItemUnder(object source)
    {
        var d = source as DependencyObject;
        while (d is not null and not ListBoxItem) d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return (d as ListBoxItem)?.DataContext as ClipItem;
    }

    private static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T t) return t;
            if (FindChild<T>(child) is { } found) return found;
        }
        return null;
    }

    private static ControlTemplate SwatchTemplate()
    {
        var t = new ControlTemplate(typeof(RadioButton));
        var outer = new FrameworkElementFactory(typeof(Border));
        outer.Name = "Ring";
        outer.SetValue(Border.WidthProperty, 22.0);
        outer.SetValue(Border.HeightProperty, 22.0);
        outer.SetValue(Border.CornerRadiusProperty, new CornerRadius(11));
        outer.SetValue(Border.BorderThicknessProperty, new Thickness(2));
        outer.SetValue(Border.BorderBrushProperty, Brushes.Transparent);
        var dot = new FrameworkElementFactory(typeof(Ellipse));
        dot.SetValue(Ellipse.MarginProperty, new Thickness(2));
        dot.SetBinding(Shape.FillProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        outer.AppendChild(dot);
        t.VisualTree = outer;
        var checkedTrigger = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
        checkedTrigger.Setters.Add(new Setter(Border.BorderBrushProperty, new DynamicResourceExtension("Ink"), "Ring"));
        t.Triggers.Add(checkedTrigger);
        return t;
    }
}
