using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Avalonia.Utilities;
using PDFDesk.Core.Models;

namespace PDFDesk.Desktop.Controls;

/// <summary>
/// Native rich-text inline editor powered by a single Avalonia <see cref="TextLayout"/>.
/// Because the exact same <see cref="TextLayout"/> renders per-span Bold/Italic/Underline/Color/Alignment
/// AND performs pointer hit-testing, caret positioning, and selection rectangle geometry,
/// the visual text and caret/selection are always 100% pixel-aligned (zero mismatch).
/// </summary>
public sealed class RichTextEditor : Control
{
    private const double PadX = 3.0;
    private const double PadY = 2.0;

    public static readonly StyledProperty<string> TextProperty =
        AvaloniaProperty.Register<RichTextEditor, string>(
            nameof(Text),
            defaultValue: string.Empty,
            defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<IReadOnlyList<TextRunSpan>?> SpansProperty =
        AvaloniaProperty.Register<RichTextEditor, IReadOnlyList<TextRunSpan>?>(nameof(Spans));

    public static readonly StyledProperty<int> SelectionStartProperty =
        AvaloniaProperty.Register<RichTextEditor, int>(
            nameof(SelectionStart),
            defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<int> SelectionEndProperty =
        AvaloniaProperty.Register<RichTextEditor, int>(
            nameof(SelectionEnd),
            defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<FontFamily> FontFamilyProperty =
        AvaloniaProperty.Register<RichTextEditor, FontFamily>(nameof(FontFamily), FontFamily.Default);

    public static readonly StyledProperty<double> FontSizeProperty =
        AvaloniaProperty.Register<RichTextEditor, double>(nameof(FontSize), 12.0);

    public static readonly StyledProperty<IBrush> ForegroundProperty =
        AvaloniaProperty.Register<RichTextEditor, IBrush>(nameof(Foreground), Brushes.Black);

    public static readonly StyledProperty<TextAlignment> TextAlignmentProperty =
        AvaloniaProperty.Register<RichTextEditor, TextAlignment>(nameof(TextAlignment), TextAlignment.Left);

    private TextLayout? _layout;
    private double _lastLayoutWidth = -1;
    private bool _isSelectingWithPointer;
    private bool _caretVisible = true;
    private readonly DispatcherTimer _caretTimer;

    public string Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public IReadOnlyList<TextRunSpan>? Spans
    {
        get => GetValue(SpansProperty);
        set => SetValue(SpansProperty, value);
    }

    public int SelectionStart
    {
        get => GetValue(SelectionStartProperty);
        set => SetValue(SelectionStartProperty, value);
    }

    public int SelectionEnd
    {
        get => GetValue(SelectionEndProperty);
        set => SetValue(SelectionEndProperty, value);
    }

    public FontFamily FontFamily
    {
        get => GetValue(FontFamilyProperty);
        set => SetValue(FontFamilyProperty, value);
    }

    public double FontSize
    {
        get => GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    public IBrush Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public TextAlignment TextAlignment
    {
        get => GetValue(TextAlignmentProperty);
        set => SetValue(TextAlignmentProperty, value);
    }

    public RichTextEditor()
    {
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Ibeam);
        ClipToBounds = false;

        _caretTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(530) };
        _caretTimer.Tick += (_, _) =>
        {
            _caretVisible = !_caretVisible;
            InvalidateVisual();
        };
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == TextProperty ||
            change.Property == SpansProperty ||
            change.Property == FontFamilyProperty ||
            change.Property == FontSizeProperty ||
            change.Property == ForegroundProperty ||
            change.Property == TextAlignmentProperty)
        {
            InvalidateLayout();
            InvalidateMeasure();
            InvalidateVisual();
        }
        else if (change.Property == SelectionStartProperty ||
                 change.Property == SelectionEndProperty)
        {
            ResetCaretBlink();
            InvalidateVisual();
        }
    }

    protected override void OnGotFocus(GotFocusEventArgs e)
    {
        base.OnGotFocus(e);
        _caretVisible = true;
        _caretTimer.Start();
        InvalidateVisual();
    }

    protected override void OnLostFocus(Avalonia.Interactivity.RoutedEventArgs e)
    {
        base.OnLostFocus(e);
        _caretTimer.Stop();
        _caretVisible = false;
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _caretTimer.Stop();
        InvalidateLayout();
    }

    /// <summary>
    /// Moves the caret to the character closest to the given local point (used when clicking a text box to start editing).
    /// </summary>
    public void PlaceCaretAtPoint(Point localPoint)
    {
        EnsureLayout(Math.Max(20, Bounds.Width - PadX * 2));
        if (_layout is null) return;
        var pos = HitTestLocalPoint(localPoint);
        SetCaret(pos);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var maxW = double.IsInfinity(availableSize.Width) || availableSize.Width <= 0
            ? 400.0
            : availableSize.Width;

        var contentW = Math.Max(16.0, maxW - PadX * 2);
        EnsureLayout(contentW);

        var h = _layout is not null
            ? Math.Max(FontSize * 1.35, _layout.Height) + PadY * 2
            : FontSize * 1.35 + PadY * 2;

        return new Size(maxW, h);
    }

    public override void Render(DrawingContext context)
    {
        var w = Math.Max(16.0, Bounds.Width);
        var h = Math.Max(FontSize * 1.35 + PadY * 2, Bounds.Height);

        // White opaque page-mask background + crisp Acrobat-style blue focus border
        var borderPen = new Pen(new SolidColorBrush(Color.Parse("#1473E6")), IsFocused ? 1.4 : 1.0);
        context.DrawRectangle(Brushes.White, borderPen, new Rect(0, 0, w, h));

        var contentW = Math.Max(16.0, w - PadX * 2);
        EnsureLayout(contentW);
        if (_layout is null)
        {
            return;
        }

        var textLen = (Text ?? string.Empty).Length;
        var selStart = Math.Clamp(SelectionStart, 0, textLen);
        var selEnd = Math.Clamp(SelectionEnd, 0, textLen);

        // 1. Draw selection highlight rects directly from the SAME TextLayout
        if (selStart != selEnd)
        {
            var min = Math.Min(selStart, selEnd);
            var len = Math.Abs(selEnd - selStart);
            var selBrush = new SolidColorBrush(Color.FromArgb(95, 20, 115, 230));
            foreach (var r in _layout.HitTestTextRange(min, len))
            {
                context.FillRectangle(selBrush, new Rect(r.X + PadX, r.Y + PadY, Math.Max(2, r.Width), r.Height));
            }
        }

        // 2. Draw the exact rich-styled text (Bold, Italic, Underline, Color, Alignment)
        _layout.Draw(context, new Point(PadX, PadY));

        // 3. Draw crisp caret at the exact TextLayout caret position
        if (IsFocused && _caretVisible)
        {
            var caretRect = _layout.HitTestTextPosition(selEnd);
            var cx = caretRect.X + PadX;
            var cyTop = caretRect.Y + PadY;
            var cyBot = cyTop + Math.Max(FontSize * 1.15, caretRect.Height);
            var caretPen = new Pen(new SolidColorBrush(Color.Parse("#111827")), 1.4);
            context.DrawLine(caretPen, new Point(cx, cyTop), new Point(cx, cyBot));
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        Focus();
        var pt = e.GetPosition(this);
        var pos = HitTestLocalPoint(pt);

        if (e.ClickCount >= 3)
        {
            // Triple-click: select all text in this block
            SelectionStart = 0;
            SelectionEnd = (Text ?? string.Empty).Length;
        }
        else if (e.ClickCount == 2)
        {
            // Double-click: select the word under the cursor
            SelectWordAt(pos);
        }
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            SelectionEnd = pos;
        }
        else
        {
            SetCaret(pos);
            _isSelectingWithPointer = true;
            e.Pointer.Capture(this);
        }

        ResetCaretBlink();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_isSelectingWithPointer)
        {
            return;
        }

        var pt = e.GetPosition(this);
        var pos = HitTestLocalPoint(pt);
        SelectionEnd = pos;
        ResetCaretBlink();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_isSelectingWithPointer)
        {
            _isSelectingWithPointer = false;
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (string.IsNullOrEmpty(e.Text))
        {
            return;
        }

        // Ignore control characters (e.g. Ctrl+B/C/V/Z)
        if (e.Text.Length == 1 && char.IsControl(e.Text[0]) && e.Text[0] != '\t')
        {
            return;
        }

        ReplaceSelection(e.Text);
        e.Handled = true;
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        var text = Text ?? string.Empty;
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        // Let Ctrl+B/I/U/Z/Y and Escape bubble up to MainWindow handlers
        if (e.Key == Key.Escape || (ctrl && e.Key is Key.B or Key.I or Key.U or Key.Z or Key.Y))
        {
            return;
        }

        if (ctrl)
        {
            switch (e.Key)
            {
                case Key.A:
                    SelectionStart = 0;
                    SelectionEnd = text.Length;
                    e.Handled = true;
                    return;

                case Key.C:
                    await CopySelectionToClipboardAsync();
                    e.Handled = true;
                    return;

                case Key.X:
                    await CopySelectionToClipboardAsync();
                    if (SelectionStart != SelectionEnd)
                    {
                        ReplaceSelection(string.Empty);
                    }
                    e.Handled = true;
                    return;

                case Key.V:
                    await PasteFromClipboardAsync();
                    e.Handled = true;
                    return;
            }
        }

        switch (e.Key)
        {
            case Key.Enter:
                ReplaceSelection("\n");
                e.Handled = true;
                break;

            case Key.Back:
                HandleBackspace(ctrl);
                e.Handled = true;
                break;

            case Key.Delete:
                HandleDelete(ctrl);
                e.Handled = true;
                break;

            case Key.Left:
                MoveCaretHorizontal(-1, ctrl, shift);
                e.Handled = true;
                break;

            case Key.Right:
                MoveCaretHorizontal(1, ctrl, shift);
                e.Handled = true;
                break;

            case Key.Up:
                MoveCaretVertical(-1, shift);
                e.Handled = true;
                break;

            case Key.Down:
                MoveCaretVertical(1, shift);
                e.Handled = true;
                break;

            case Key.Home:
                MoveCaretToLineEdge(start: true, ctrl, shift);
                e.Handled = true;
                break;

            case Key.End:
                MoveCaretToLineEdge(start: false, ctrl, shift);
                e.Handled = true;
                break;
        }
    }

    private void ReplaceSelection(string insert)
    {
        var text = Text ?? string.Empty;
        var min = Math.Clamp(Math.Min(SelectionStart, SelectionEnd), 0, text.Length);
        var max = Math.Clamp(Math.Max(SelectionStart, SelectionEnd), 0, text.Length);

        var updated = text[..min] + insert + text[max..];
        var newCaret = min + insert.Length;

        Text = updated;
        SetCaret(newCaret);
        ResetCaretBlink();
    }

    private void HandleBackspace(bool ctrl)
    {
        var text = Text ?? string.Empty;
        if (SelectionStart != SelectionEnd)
        {
            ReplaceSelection(string.Empty);
            return;
        }

        var pos = Math.Clamp(SelectionEnd, 0, text.Length);
        if (pos <= 0) return;

        var removeFrom = ctrl ? FindPreviousWordBoundary(text, pos) : pos - 1;
        Text = text[..removeFrom] + text[pos..];
        SetCaret(removeFrom);
        ResetCaretBlink();
    }

    private void HandleDelete(bool ctrl)
    {
        var text = Text ?? string.Empty;
        if (SelectionStart != SelectionEnd)
        {
            ReplaceSelection(string.Empty);
            return;
        }

        var pos = Math.Clamp(SelectionEnd, 0, text.Length);
        if (pos >= text.Length) return;

        var removeTo = ctrl ? FindNextWordBoundary(text, pos) : pos + 1;
        Text = text[..pos] + text[removeTo..];
        SetCaret(pos);
        ResetCaretBlink();
    }

    private void MoveCaretHorizontal(int dir, bool ctrl, bool shift)
    {
        var text = Text ?? string.Empty;
        if (!shift && SelectionStart != SelectionEnd)
        {
            var edge = dir < 0 ? Math.Min(SelectionStart, SelectionEnd) : Math.Max(SelectionStart, SelectionEnd);
            SetCaret(edge);
            return;
        }

        var current = Math.Clamp(SelectionEnd, 0, text.Length);
        var next = ctrl
            ? (dir < 0 ? FindPreviousWordBoundary(text, current) : FindNextWordBoundary(text, current))
            : Math.Clamp(current + dir, 0, text.Length);

        if (shift)
        {
            SelectionEnd = next;
        }
        else
        {
            SetCaret(next);
        }
    }

    private void MoveCaretVertical(int dir, bool shift)
    {
        var text = Text ?? string.Empty;
        EnsureLayout(Math.Max(16.0, Bounds.Width - PadX * 2));
        if (_layout is null) return;

        var caretRect = _layout.HitTestTextPosition(Math.Clamp(SelectionEnd, 0, text.Length));
        var stepY = Math.Max(FontSize * 1.1, caretRect.Height);
        var targetY = caretRect.Y + caretRect.Height * 0.5 + dir * stepY;
        var hit = _layout.HitTestPoint(new Point(caretRect.X, Math.Max(0, targetY)));
        var next = Math.Clamp(hit.TextPosition, 0, text.Length);

        if (shift)
        {
            SelectionEnd = next;
        }
        else
        {
            SetCaret(next);
        }
    }

    private void MoveCaretToLineEdge(bool start, bool ctrl, bool shift)
    {
        var text = Text ?? string.Empty;
        int target;
        if (ctrl)
        {
            target = start ? 0 : text.Length;
        }
        else
        {
            EnsureLayout(Math.Max(16.0, Bounds.Width - PadX * 2));
            if (_layout is not null)
            {
                var caretRect = _layout.HitTestTextPosition(Math.Clamp(SelectionEnd, 0, text.Length));
                var x = start ? 0.0 : Math.Max(16.0, Bounds.Width);
                var hit = _layout.HitTestPoint(new Point(x, caretRect.Y + caretRect.Height * 0.5));
                target = Math.Clamp(hit.TextPosition, 0, text.Length);
            }
            else
            {
                target = start ? 0 : text.Length;
            }
        }

        if (shift)
        {
            SelectionEnd = target;
        }
        else
        {
            SetCaret(target);
        }
    }

    private void SelectWordAt(int pos)
    {
        var text = Text ?? string.Empty;
        if (text.Length == 0) return;

        var idx = Math.Clamp(pos, 0, text.Length - 1);
        var start = idx;
        while (start > 0 && IsWordChar(text[start - 1])) start--;
        var end = idx;
        while (end < text.Length && IsWordChar(text[end])) end++;

        SelectionStart = start;
        SelectionEnd = end;
    }

    private async Task CopySelectionToClipboardAsync()
    {
        var text = Text ?? string.Empty;
        var min = Math.Clamp(Math.Min(SelectionStart, SelectionEnd), 0, text.Length);
        var max = Math.Clamp(Math.Max(SelectionStart, SelectionEnd), 0, text.Length);
        if (max <= min) return;

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
        {
            await clipboard.SetTextAsync(text[min..max]);
        }
    }

    private async Task PasteFromClipboardAsync()
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return;

        var pasted = await clipboard.GetTextAsync();
        if (!string.IsNullOrEmpty(pasted))
        {
            ReplaceSelection(pasted.Replace("\r\n", "\n"));
        }
    }

    private void SetCaret(int pos)
    {
        var clamped = Math.Clamp(pos, 0, (Text ?? string.Empty).Length);
        SelectionStart = clamped;
        SelectionEnd = clamped;
    }

    private void ResetCaretBlink()
    {
        _caretVisible = true;
        if (IsFocused)
        {
            _caretTimer.Stop();
            _caretTimer.Start();
        }
    }

    private int HitTestLocalPoint(Point pt)
    {
        EnsureLayout(Math.Max(16.0, Bounds.Width - PadX * 2));
        if (_layout is null) return 0;

        var hit = _layout.HitTestPoint(new Point(Math.Max(0, pt.X - PadX), Math.Max(0, pt.Y - PadY)));
        var pos = hit.IsTrailing ? hit.TextPosition + 1 : hit.TextPosition;
        return Math.Clamp(pos, 0, (Text ?? string.Empty).Length);
    }

    private void EnsureLayout(double contentWidth)
    {
        if (_layout is not null && Math.Abs(_lastLayoutWidth - contentWidth) < 0.5)
        {
            return;
        }

        InvalidateLayout();
        _lastLayoutWidth = contentWidth;

        var text = Text ?? string.Empty;
        var baseTypeface = new Typeface(FontFamily, FontStyle.Normal, FontWeight.Normal);
        var overrides = BuildStyleOverrides(text);

        _layout = new TextLayout(
            text: text,
            typeface: baseTypeface,
            fontSize: FontSize,
            foreground: Foreground,
            textAlignment: TextAlignment,
            textWrapping: TextWrapping.Wrap,
            maxWidth: contentWidth,
            textStyleOverrides: overrides);
    }

    private IReadOnlyList<ValueSpan<TextRunProperties>>? BuildStyleOverrides(string text)
    {
        var spans = Spans;
        if (spans is null || spans.Count == 0 || string.IsNullOrEmpty(text))
        {
            return null;
        }

        var result = new List<ValueSpan<TextRunProperties>>(spans.Count);
        var offset = 0;

        foreach (var span in spans)
        {
            if (string.IsNullOrEmpty(span.Text) || offset >= text.Length)
            {
                continue;
            }

            var len = Math.Min(span.Text.Length, text.Length - offset);
            if (len <= 0) break;

            var typeface = new Typeface(
                FontFamily,
                span.IsItalic ? FontStyle.Italic : FontStyle.Normal,
                span.IsBold ? FontWeight.Bold : FontWeight.Normal);

            var brush = span.Color is { } c
                ? new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B))
                : Foreground;

            var decorations = span.IsUnderline ? Avalonia.Media.TextDecorations.Underline : null;

            var props = new GenericTextRunProperties(
                typeface: typeface,
                fontRenderingEmSize: FontSize,
                textDecorations: decorations,
                foregroundBrush: brush);

            result.Add(new ValueSpan<TextRunProperties>(offset, len, props));
            offset += len;
        }

        return result.Count > 0 ? result : null;
    }

    private void InvalidateLayout()
    {
        _layout?.Dispose();
        _layout = null;
        _lastLayoutWidth = -1;
    }

    private static bool IsWordChar(char ch) => char.IsLetterOrDigit(ch) || ch == '_' || ch == '\'';

    private static int FindPreviousWordBoundary(string text, int pos)
    {
        var i = Math.Clamp(pos - 1, 0, text.Length);
        while (i > 0 && char.IsWhiteSpace(text[i - 1])) i--;
        while (i > 0 && !char.IsWhiteSpace(text[i - 1])) i--;
        return i;
    }

    private static int FindNextWordBoundary(string text, int pos)
    {
        var i = Math.Clamp(pos, 0, text.Length);
        while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
        while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
        return i;
    }
}
