using System;
using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Brisket;

/// <summary>
/// A window for editing a text card, with tools for case, lines, conversions and find and replace.
/// Tools act on the selection, or on all the text when nothing is selected. Everything can be undone.
/// </summary>
public partial class EditorWindow : Window
{
    private readonly App _app = App.Current;
    private readonly ClipItem _item;
    private readonly IntPtr _target, _targetFocus;
    private readonly string _original;
    private readonly DispatcherTimer _statusClear;
    private bool _closingConfirmed;

    public EditorWindow(ClipItem item, IntPtr target, IntPtr targetFocus)
    {
        _item = item;
        _target = target;
        _targetFocus = targetFocus;
        _original = item.Text;
        InitializeComponent();

        Origin.Text = $"From {item.AppName}, {item.TimeLabel.ToLowerInvariant()}";
        Editor.Text = item.Text;
        MonoToggle.IsChecked = item.Kind is ClipKind.Code or ClipKind.Color;
        Mono_Changed(this, new RoutedEventArgs());

        _statusClear = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _statusClear.Tick += (_, _) => { _statusClear.Stop(); Status.Text = ""; };

        Loaded += (_, _) => { Editor.Focus(); Editor.CaretIndex = 0; UpdateCounts(); };
    }

    private bool Dirty => Editor.Text != _original;

    private void Say(string text)
    {
        Status.Text = text;
        _statusClear.Stop();
        _statusClear.Start();
    }

    // Tools

    /// <summary>Applies a tool to the selection (or everything) in a way Ctrl+Z can undo.</summary>
    private void Apply(Func<string, string> tool)
    {
        var whole = Editor.SelectionLength == 0;
        var input = whole ? Editor.Text : Editor.SelectedText;
        string output;
        try { output = tool(input); }
        catch (InvalidOperationException ex) { Say(ex.Message); return; }
        if (output == input) { Say("Nothing to change."); return; }

        if (whole) Editor.SelectAll();
        var start = Editor.SelectionStart;
        Editor.SelectedText = output;
        Editor.Select(start, output.Length);
        Editor.Focus();
    }

    private void Menu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        void Add(string label, Func<string, string> tool)
        {
            var mi = new MenuItem { Header = label.Replace("_", "__") }; // a single underscore would be read as a keyboard accelerator
            mi.Click += (_, _) => Apply(tool);
            menu.Items.Add(mi);
        }

        switch ((string)button.Tag)
        {
            case "Case":
                Add("UPPER CASE", TextTools.Upper);
                Add("lower case", TextTools.Lower);
                Add("Title Case", TextTools.Title);
                Add("Sentence case", TextTools.Sentence);
                menu.Items.Add(new Separator());
                Add("camelCase", TextTools.Camel);
                Add("snake_case", TextTools.Snake);
                Add("kebab-case", TextTools.Kebab);
                break;
            case "Lines":
                Add("Trim each line", TextTools.TrimLines);
                Add("Remove empty lines", TextTools.RemoveEmptyLines);
                Add("Join into one line", TextTools.JoinLines);
                menu.Items.Add(new Separator());
                Add("Sort A to Z", TextTools.SortAscending);
                Add("Sort Z to A", TextTools.SortDescending);
                Add("Remove duplicate lines", TextTools.Unique);
                Add("Reverse order", TextTools.ReverseLines);
                menu.Items.Add(new Separator());
                Add("Collapse repeated spaces", TextTools.CollapseSpaces);
                Add("Tabs to spaces", TextTools.TabsToSpaces);
                break;
            case "Convert":
                Add("Format JSON", TextTools.JsonFormat);
                Add("Minify JSON", TextTools.JsonMinify);
                menu.Items.Add(new Separator());
                Add("URL encode", TextTools.UrlEncode);
                Add("URL decode", TextTools.UrlDecode);
                Add("Base64 encode", TextTools.Base64Encode);
                Add("Base64 decode", TextTools.Base64Decode);
                menu.Items.Add(new Separator());
                Add("Escape HTML", TextTools.HtmlEscape);
                Add("Unescape HTML", TextTools.HtmlUnescape);
                Add("Escape as a string", TextTools.Escape);
                Add("Unescape a string", TextTools.Unescape);
                break;
        }
        menu.IsOpen = true;
    }

    private void Undo_Click(object sender, RoutedEventArgs e) { Editor.Undo(); Editor.Focus(); }
    private void Redo_Click(object sender, RoutedEventArgs e) { Editor.Redo(); Editor.Focus(); }

    private void Mono_Changed(object sender, RoutedEventArgs e)
    {
        if (Editor is null) return;
        Editor.FontFamily = MonoToggle.IsChecked == true
            ? new FontFamily("Cascadia Mono, Consolas, Courier New")
            : new FontFamily("Segoe UI Variable Text, Segoe UI");
        Editor.FontSize = MonoToggle.IsChecked == true ? 13 : 14;
    }

    private void Wrap_Changed(object sender, RoutedEventArgs e)
    {
        if (Editor is not null) Editor.TextWrapping = WrapToggle.IsChecked == true ? TextWrapping.Wrap : TextWrapping.NoWrap;
    }

    private void Editor_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateCounts();
        if (FindBar.Visibility == Visibility.Visible) CountMatches();
    }

    private void Editor_SelectionChanged(object sender, RoutedEventArgs e) => UpdateCounts();

    private void UpdateCounts()
    {
        if (Counts is null) return;
        Counts.Text = TextTools.Stats(Editor.Text) +
                      (Editor.SelectionLength > 0 ? $"   Selected: {Editor.SelectionLength:N0} characters" : "") +
                      (Dirty ? "   Edited" : "");
    }

    // Find and replace

    private void FindToggle_Click(object sender, RoutedEventArgs e) => ShowFind(FindBar.Visibility != Visibility.Visible);

    private void ShowFind(bool show)
    {
        FindBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show)
        {
            if (Editor.SelectionLength is > 0 and < 200 && !Editor.SelectedText.Contains('\n')) FindBox.Text = Editor.SelectedText;
            FindBox.Focus();
            FindBox.SelectAll();
            CountMatches();
        }
        else Editor.Focus();
    }

    private Regex? Pattern()
    {
        if (FindBox.Text.Length == 0) return null;
        var options = CaseToggle.IsChecked == true ? RegexOptions.None : RegexOptions.IgnoreCase;
        try { return new Regex(RegexToggle.IsChecked == true ? FindBox.Text : Regex.Escape(FindBox.Text), options | RegexOptions.Multiline); }
        catch (ArgumentException) { MatchCount.Text = "That pattern isn't valid."; return null; }
    }

    private void CountMatches()
    {
        if (Pattern() is not { } p) { if (FindBox.Text.Length == 0) MatchCount.Text = ""; return; }
        var n = p.Matches(Editor.Text).Count;
        MatchCount.Text = n == 0 ? "No matches" : n == 1 ? "1 match" : $"{n:N0} matches";
    }

    private void Find_TextChanged(object sender, TextChangedEventArgs e) => CountMatches();
    private void Find_Options(object sender, RoutedEventArgs e) => CountMatches();

    private void FindNext_Click(object sender, RoutedEventArgs e) => FindNext();

    private bool FindNext()
    {
        if (Pattern() is not { } p) return false;
        var from = Editor.SelectionStart + Editor.SelectionLength;
        var m = p.Match(Editor.Text, Math.Min(from, Editor.Text.Length));
        if (!m.Success) m = p.Match(Editor.Text); // wrap around to the top
        if (!m.Success || m.Length == 0) { Say("No more matches."); return false; }
        Editor.Select(m.Index, m.Length);
        Editor.Focus();
        Editor.ScrollToLine(Editor.GetLineIndexFromCharacterIndex(m.Index));
        return true;
    }

    private void Replace_Click(object sender, RoutedEventArgs e)
    {
        if (Pattern() is not { } p) return;
        var selected = Editor.SelectedText;
        var m = p.Match(selected);
        if (Editor.SelectionLength > 0 && m.Success && m.Index == 0 && m.Length == selected.Length)
            Editor.SelectedText = m.Result(RegexToggle.IsChecked == true ? ReplaceBox.Text : ReplaceBox.Text.Replace("$", "$$"));
        FindNext();
    }

    private void ReplaceAll_Click(object sender, RoutedEventArgs e)
    {
        if (Pattern() is not { } p) return;
        var count = p.Matches(Editor.Text).Count;
        if (count == 0) { Say("No matches to replace."); return; }
        var replacement = RegexToggle.IsChecked == true ? ReplaceBox.Text : ReplaceBox.Text.Replace("$", "$$");
        var result = p.Replace(Editor.Text, replacement);
        Editor.SelectAll();
        Editor.SelectedText = result;
        Editor.CaretIndex = 0;
        Say(count == 1 ? "Replaced 1 match." : $"Replaced {count:N0} matches.");
    }

    // Saving

    private void Save()
    {
        var text = Editor.Text;
        _item.Text = text;
        _item.Rtf = _item.Html = null;
        _item.Kind = Classifier.ForText(text, _item.AppPath);
        if (_item.Id > 0) _app.Store.UpdateText(_item.Id, text, _item.Kind);
        else _app.Pinboards.Save();
    }

    private ClipItem SaveAsNew()
    {
        var text = Editor.Text;
        var copy = new ClipItem
        {
            Kind = Classifier.ForText(text, _item.AppPath),
            Text = text,
            AppName = _item.AppName,
            AppPath = _item.AppPath,
            Device = _item.Device,
            Created = DateTime.Now,
            Used = DateTime.Now,
            Hash = "text:" + Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(text))),
        };
        return _app.Store.Add(copy);
    }

    private void Save_Click(object sender, RoutedEventArgs e) => SaveAndClose();

    private void SaveAndClose()
    {
        if (Dirty) Save();
        _closingConfirmed = true;
        Close();
    }

    private void SaveNew_Click(object sender, RoutedEventArgs e)
    {
        SaveAsNew();
        _closingConfirmed = true;
        Close();
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        Paster.Copy(new[] { new ClipItem { Kind = ClipKind.Text, Text = Editor.Text } }, plain: true, _app.Watcher);
        Say("Copied.");
    }

    private async void SavePaste_Click(object sender, RoutedEventArgs e) => await SaveAndPaste();

    private async System.Threading.Tasks.Task SaveAndPaste()
    {
        if (Dirty) Save();
        Paster.Copy(new[] { _item }, plain: false, _app.Watcher);
        if (_item.Id > 0) _app.Store.Touch(_item.Id);

        // Give focus back to where the user was typing while this window is still in front, then paste.
        Native.RestoreFocus(_target, _targetFocus);
        _closingConfirmed = true;
        Close();
        await Paster.PasteWhenReady(_target);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    // Closing with unsaved changes

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_closingConfirmed && !_app.IsQuitting && Dirty)
        {
            e.Cancel = true;
            ConfirmBar.Visibility = Visibility.Visible;
            return;
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _app.ScheduleTrim();
        base.OnClosed(e);
    }

    private void Discard_Click(object sender, RoutedEventArgs e) { _closingConfirmed = true; Close(); }
    private void KeepEditing_Click(object sender, RoutedEventArgs e) { ConfirmBar.Visibility = Visibility.Collapsed; Editor.Focus(); }

    // Keyboard

    protected override async void OnPreviewKeyDown(KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (ctrl && key == Key.S && shift) { e.Handled = true; SaveNew_Click(this, e); return; }
        if (ctrl && key == Key.S) { e.Handled = true; SaveAndClose(); return; }
        if (ctrl && key == Key.Enter) { e.Handled = true; await SaveAndPaste(); return; }
        if (ctrl && key is Key.F or Key.H) { e.Handled = true; ShowFind(true); return; }
        if (key == Key.F3 || (key == Key.Enter && FindBox.IsKeyboardFocused)) { e.Handled = true; FindNext(); return; }
        if (key == Key.Escape)
        {
            e.Handled = true;
            if (ConfirmBar.Visibility == Visibility.Visible) KeepEditing_Click(this, e);
            else if (FindBar.Visibility == Visibility.Visible && (FindBox.IsKeyboardFocusWithin || ReplaceBox.IsKeyboardFocusWithin)) ShowFind(false);
            else Close();
            return;
        }
        base.OnPreviewKeyDown(e);
    }
}
