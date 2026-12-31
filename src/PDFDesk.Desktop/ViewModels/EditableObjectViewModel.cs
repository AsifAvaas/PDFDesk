using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using PDFDesk.Core.Models;
using PDFDesk.Core.Services;

namespace PDFDesk.Desktop.ViewModels;

public sealed record EditableObjectSnapshot(
    string Text,
    IReadOnlyList<TextRunSpan> Spans,
    string FontFamily,
    double FontSize,
    PdfColor TextColor,
    bool IsBold,
    bool IsItalic,
    bool IsUnderline,
    PdfTextAlignment Alignment,
    double DeltaX,
    double DeltaY,
    double ScaleX,
    double ScaleY,
    double RotationDegrees,
    bool IsDeleted,
    bool IsModified);

/// <summary>
/// Interactive Acrobat Pro–style wrapper around an existing PDF text block or image.
/// Preserves per-word Bold, Italic, Underline, and Color via <see cref="Spans"/>, supports
/// per-word formatting on selected text, fixed-width MS-Word–style line reflow, and full Undo/Redo.
/// </summary>
public sealed partial class EditableObjectViewModel : ViewModelBase
{
    private readonly Action _onChanged;
    private readonly string _originalText;
    private readonly EditableObjectSnapshot _initialSnapshot;
    private double _currentZoom = 1.0;
    private bool _suppressChangeNotification;
    private string _previousText;

    public IReadOnlyList<int> ObjectIndices { get; }
    public PdfPageObjectType ObjectType { get; }
    public Rect2D OriginalPdfBounds { get; }
    public double LineHeightPoints { get; }
    public bool MaskOriginalBackground { get; }

    public bool IsTextObject => ObjectType == PdfPageObjectType.Text;
    public string TypeLabel => ObjectType == PdfPageObjectType.Text ? "Text Block" : ObjectType.ToString();

    [ObservableProperty] private double _x;
    [ObservableProperty] private double _y;
    [ObservableProperty] private double _width;
    [ObservableProperty] private double _height;

    [ObservableProperty] private double _originalCanvasX;
    [ObservableProperty] private double _originalCanvasY;
    [ObservableProperty] private double _originalCanvasWidth;
    [ObservableProperty] private double _originalCanvasHeight;

    [ObservableProperty] private string _text;
    [ObservableProperty] private IReadOnlyList<TextRunSpan> _spans;
    [ObservableProperty] private int _selectionStart;
    [ObservableProperty] private int _selectionEnd;

    [ObservableProperty] private string _fontFamily = "Helvetica";
    [ObservableProperty] private double _fontSize;
    [ObservableProperty] private PdfColor _textColor = PdfColor.Black;
    [ObservableProperty] private bool _isBold;
    [ObservableProperty] private bool _isItalic;
    [ObservableProperty] private bool _isUnderline;
    [ObservableProperty] private PdfTextAlignment _alignment = PdfTextAlignment.Left;

    private int _lastNonEmptySelStart;
    private int _lastNonEmptySelEnd;

    [ObservableProperty] private double _deltaX;
    [ObservableProperty] private double _deltaY;
    [ObservableProperty] private double _scaleX = 1.0;
    [ObservableProperty] private double _scaleY = 1.0;
    [ObservableProperty] private double _rotationDegrees;
    [ObservableProperty] private bool _isDeleted;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isEditingText;
    [ObservableProperty] private bool _isModified;

    // Fixed width matching the original PDF block (+8px cushion) so typing in the middle wraps to next line like MS Word
    public double FixedBoxWidth => Width + 8;
    // Render static rich-text preview after editing (while editing, RichTextEditor renders live rich text directly!)
    public bool ShowRichTextLayer => IsTextObject && IsModified && !IsEditingText && !IsDeleted;
    public bool ShowOriginalMask => IsTextObject && (IsModified || IsEditingText || IsDeleted);
    public TextAlignment DisplayTextAlignment => Alignment switch
    {
        PdfTextAlignment.Center => TextAlignment.Center,
        PdfTextAlignment.Right => TextAlignment.Right,
        PdfTextAlignment.Justify => TextAlignment.Justify,
        _ => TextAlignment.Left
    };
    public bool IsAlignLeft => Alignment == PdfTextAlignment.Left;
    public bool IsAlignCenter => Alignment == PdfTextAlignment.Center;
    public bool IsAlignRight => Alignment == PdfTextAlignment.Right;
    public bool IsAlignJustify => Alignment == PdfTextAlignment.Justify;
    public double DisplayFontSize => Math.Clamp(FontSize * CoordinateMapper.GetScaleFactor(_currentZoom), 9, 96);
    public FontWeight DisplayFontWeight => IsBold ? FontWeight.Bold : FontWeight.Normal;
    public FontStyle DisplayFontStyle => IsItalic ? FontStyle.Italic : FontStyle.Normal;
    public IBrush DisplayTextBrush => new SolidColorBrush(Color.FromRgb(TextColor.R, TextColor.G, TextColor.B));
    public FontFamily DisplayFontFamily => FontFamily switch
    {
        "Times" or "Times New Roman" => new FontFamily("Times New Roman, Georgia, serif"),
        "Courier" or "Courier New" => new FontFamily("Consolas, Courier New, monospace"),
        "Helvetica" => new FontFamily("Arial, Segoe UI, sans-serif"),
        var custom => new FontFamily($"{custom}, Arial, Segoe UI, sans-serif")
    };
    public string BoundsSummary => $"{Math.Round(OriginalPdfBounds.Width * ScaleX)} × {Math.Round(OriginalPdfBounds.Height * ScaleY)} pt";
    public bool IsBlackTextColor => TextColor == PdfColor.Black;
    public bool IsRedTextColor => TextColor == PdfColor.Red;
    public bool IsBlueTextColor => TextColor == PdfColor.Blue;
    public bool IsGreenTextColor => TextColor == PdfColor.Green;
    public bool IsOrangeTextColor => TextColor == PdfColor.Orange;
    public bool IsPurpleTextColor => TextColor == PdfColor.Purple;

    public EditableObjectViewModel(
        IReadOnlyList<int> objectIndices,
        PdfPageObjectType objectType,
        Rect2D originalPdfBounds,
        Rect2D canvasRect,
        double zoom,
        string text,
        double fontSize,
        bool maskOriginalBackground,
        Action onChanged,
        string fontFamily = "Helvetica",
        bool isBold = false,
        bool isItalic = false,
        bool isUnderline = false,
        PdfColor? textColor = null,
        double lineHeightPoints = 0,
        IReadOnlyList<TextRunSpan>? spans = null)
    {
        ObjectIndices = objectIndices;
        ObjectType = objectType;
        OriginalPdfBounds = originalPdfBounds;
        MaskOriginalBackground = maskOriginalBackground;
        LineHeightPoints = lineHeightPoints > 0 ? lineHeightPoints : fontSize * 1.25;
        _onChanged = onChanged;
        _currentZoom = zoom;
        _originalText = text;
        _previousText = text;
        _text = text;
        _fontSize = fontSize;
        _fontFamily = string.IsNullOrWhiteSpace(fontFamily) ? "Helvetica" : fontFamily;
        _isBold = isBold;
        _isItalic = isItalic;
        _isUnderline = isUnderline;
        _textColor = textColor ?? PdfColor.Black;
        _spans = spans is { Count: > 0 }
            ? spans.ToList()
            : [new TextRunSpan(text, isBold, isItalic, isUnderline, _textColor)];
        _x = canvasRect.X;
        _y = canvasRect.Y;
        _width = Math.Max(24, canvasRect.Width);
        _height = Math.Max(18, canvasRect.Height);
        _originalCanvasX = canvasRect.X;
        _originalCanvasY = canvasRect.Y;
        _originalCanvasWidth = Math.Max(24, canvasRect.Width);
        _originalCanvasHeight = Math.Max(18, canvasRect.Height);
        _initialSnapshot = CaptureSnapshot();
    }

    public EditableObjectSnapshot InitialSnapshot => _initialSnapshot;

    public EditableObjectSnapshot CaptureSnapshot() => new(
        Text, Spans.ToList(), FontFamily, FontSize, TextColor, IsBold, IsItalic, IsUnderline, Alignment,
        DeltaX, DeltaY, ScaleX, ScaleY, RotationDegrees, IsDeleted, IsModified);

    public void RestoreSnapshot(EditableObjectSnapshot s)
    {
        _suppressChangeNotification = true;
        try
        {
            _previousText = s.Text;
            Text = s.Text;
            Spans = s.Spans.ToList();
            FontFamily = s.FontFamily;
            FontSize = s.FontSize;
            TextColor = s.TextColor;
            IsBold = s.IsBold;
            IsItalic = s.IsItalic;
            IsUnderline = s.IsUnderline;
            Alignment = s.Alignment;
            DeltaX = s.DeltaX;
            DeltaY = s.DeltaY;
            ScaleX = s.ScaleX;
            ScaleY = s.ScaleY;
            RotationDegrees = s.RotationDegrees;
            IsDeleted = s.IsDeleted;
            IsModified = s.IsModified;
        }
        finally
        {
            _suppressChangeNotification = false;
        }
    }

    partial void OnSelectionStartChanged(int value)
    {
        if (value != SelectionEnd)
        {
            _lastNonEmptySelStart = value;
            _lastNonEmptySelEnd = SelectionEnd;
        }
    }

    partial void OnSelectionEndChanged(int value)
    {
        if (value != SelectionStart)
        {
            _lastNonEmptySelStart = SelectionStart;
            _lastNonEmptySelEnd = value;
        }
    }

    partial void OnAlignmentChanged(PdfTextAlignment value)
    {
        OnPropertyChanged(nameof(DisplayTextAlignment));
        OnPropertyChanged(nameof(IsAlignLeft));
        OnPropertyChanged(nameof(IsAlignCenter));
        OnPropertyChanged(nameof(IsAlignRight));
        OnPropertyChanged(nameof(IsAlignJustify));
        if (_suppressChangeNotification) return;
        IsModified = true;
        _onChanged();
    }

    partial void OnWidthChanged(double value) => OnPropertyChanged(nameof(FixedBoxWidth));

    partial void OnTextChanged(string value)
    {
        if (_suppressChangeNotification)
        {
            _previousText = value;
            return;
        }

        // Preserve per-word Bold/Italic/Underline/Color spans across character insertions & deletions!
        Spans = SyncSpansWithTextEdit(_previousText, value, Spans, TextColor);
        _previousText = value;

        if (value != _originalText)
        {
            IsModified = true;
            _onChanged();
        }
    }

    partial void OnFontFamilyChanged(string value)
    {
        OnPropertyChanged(nameof(DisplayFontFamily));
        if (_suppressChangeNotification) return;
        IsModified = true;
        _onChanged();
    }

    partial void OnFontSizeChanged(double value)
    {
        OnPropertyChanged(nameof(DisplayFontSize));
        if (_suppressChangeNotification) return;
        IsModified = true;
        _onChanged();
    }

    partial void OnTextColorChanged(PdfColor value)
    {
        OnPropertyChanged(nameof(DisplayTextBrush));
        OnPropertyChanged(nameof(IsBlackTextColor));
        OnPropertyChanged(nameof(IsRedTextColor));
        OnPropertyChanged(nameof(IsBlueTextColor));
        OnPropertyChanged(nameof(IsGreenTextColor));
        OnPropertyChanged(nameof(IsOrangeTextColor));
        OnPropertyChanged(nameof(IsPurpleTextColor));
        if (_suppressChangeNotification) return;
        IsModified = true;
        _onChanged();
    }

    partial void OnIsBoldChanged(bool value)
    {
        OnPropertyChanged(nameof(DisplayFontWeight));
        if (_suppressChangeNotification) return;
        IsModified = true;
        _onChanged();
    }

    partial void OnIsItalicChanged(bool value)
    {
        OnPropertyChanged(nameof(DisplayFontStyle));
        if (_suppressChangeNotification) return;
        IsModified = true;
        _onChanged();
    }

    partial void OnIsUnderlineChanged(bool value)
    {
        if (_suppressChangeNotification) return;
        IsModified = true;
        _onChanged();
    }

    partial void OnIsModifiedChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowRichTextLayer));
        OnPropertyChanged(nameof(ShowOriginalMask));
    }

    partial void OnIsEditingTextChanged(bool value)
    {
        if (!value)
        {
            _lastNonEmptySelStart = 0;
            _lastNonEmptySelEnd = 0;
        }
        OnPropertyChanged(nameof(ShowRichTextLayer));
        OnPropertyChanged(nameof(ShowOriginalMask));
    }

    partial void OnIsDeletedChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowRichTextLayer));
        OnPropertyChanged(nameof(ShowOriginalMask));
    }

    partial void OnScaleXChanged(double value) => OnPropertyChanged(nameof(BoundsSummary));
    partial void OnScaleYChanged(double value) => OnPropertyChanged(nameof(BoundsSummary));

    // ── Per-Word Selection Styling (Bold / Italic / Underline / Color) ────────

    public bool HasActiveTextSelection => Math.Abs(SelectionEnd - SelectionStart) > 0;

    public void ToggleBoldOnSelection()
    {
        var (start, end) = GetTargetSelectionRange();
        var charStyles = ExpandCharStyles(Text, Spans, TextColor);
        if (charStyles.Count == 0) return;

        var allBold = Enumerable.Range(start, end - start).All(i => charStyles[i].IsBold);
        var newBold = !allBold;

        for (var i = start; i < end; i++)
        {
            charStyles[i] = charStyles[i] with { IsBold = newBold };
        }

        Spans = CompactCharStyles(Text, charStyles);
        if (start == 0 && end == Text.Length)
        {
            IsBold = newBold;
        }
        IsModified = true;
        _onChanged();
    }

    public void ToggleItalicOnSelection()
    {
        var (start, end) = GetTargetSelectionRange();
        var charStyles = ExpandCharStyles(Text, Spans, TextColor);
        if (charStyles.Count == 0) return;

        var allItalic = Enumerable.Range(start, end - start).All(i => charStyles[i].IsItalic);
        var newItalic = !allItalic;

        for (var i = start; i < end; i++)
        {
            charStyles[i] = charStyles[i] with { IsItalic = newItalic };
        }

        Spans = CompactCharStyles(Text, charStyles);
        if (start == 0 && end == Text.Length)
        {
            IsItalic = newItalic;
        }
        IsModified = true;
        _onChanged();
    }

    public void ToggleUnderlineOnSelection()
    {
        var (start, end) = GetTargetSelectionRange();
        var charStyles = ExpandCharStyles(Text, Spans, TextColor);
        if (charStyles.Count == 0) return;

        var allUnderline = Enumerable.Range(start, end - start).All(i => charStyles[i].IsUnderline);
        var newUnderline = !allUnderline;

        for (var i = start; i < end; i++)
        {
            charStyles[i] = charStyles[i] with { IsUnderline = newUnderline };
        }

        Spans = CompactCharStyles(Text, charStyles);
        if (start == 0 && end == Text.Length)
        {
            IsUnderline = newUnderline;
        }
        IsModified = true;
        _onChanged();
    }

    public void SetColorOnSelection(PdfColor color)
    {
        var (start, end) = GetTargetSelectionRange();
        var charStyles = ExpandCharStyles(Text, Spans, TextColor);
        if (charStyles.Count == 0) return;

        for (var i = start; i < end; i++)
        {
            charStyles[i] = charStyles[i] with { Color = color };
        }

        Spans = CompactCharStyles(Text, charStyles);
        if (start == 0 && end == Text.Length)
        {
            TextColor = color;
        }
        IsModified = true;
        _onChanged();
    }

    private (int Start, int End) GetTargetSelectionRange()
    {
        var len = Text.Length;
        if (len == 0) return (0, 0);

        var a = Math.Clamp(SelectionStart, 0, len);
        var b = Math.Clamp(SelectionEnd, 0, len);
        var start = Math.Min(a, b);
        var end = Math.Max(a, b);

        if (end > start)
        {
            return (start, end);
        }

        // Fallback to last active non-empty selection while editing (guards against transient focus shifts)
        if (IsEditingText && _lastNonEmptySelStart != _lastNonEmptySelEnd)
        {
            var la = Math.Clamp(_lastNonEmptySelStart, 0, len);
            var lb = Math.Clamp(_lastNonEmptySelEnd, 0, len);
            var ls = Math.Min(la, lb);
            var le = Math.Max(la, lb);
            if (le > ls)
            {
                return (ls, le);
            }
        }

        return (0, len);
    }

    private readonly record struct CharStyle(bool IsBold, bool IsItalic, bool IsUnderline, PdfColor Color);

    private static List<CharStyle> ExpandCharStyles(string text, IReadOnlyList<TextRunSpan> spans, PdfColor fallbackColor)
    {
        var list = new List<CharStyle>(text.Length);
        foreach (var s in spans)
        {
            var style = new CharStyle(s.IsBold, s.IsItalic, s.IsUnderline, s.Color ?? fallbackColor);
            for (var i = 0; i < s.Text.Length && list.Count < text.Length; i++)
            {
                list.Add(style);
            }
        }

        var fillStyle = list.Count > 0 ? list[^1] : new CharStyle(false, false, false, fallbackColor);
        while (list.Count < text.Length)
        {
            list.Add(fillStyle);
        }

        return list;
    }

    private static List<TextRunSpan> CompactCharStyles(string text, List<CharStyle> styles)
    {
        var spans = new List<TextRunSpan>();
        if (text.Length == 0) return spans;

        var start = 0;
        var current = styles[0];
        for (var i = 1; i < text.Length; i++)
        {
            if (styles[i] != current)
            {
                spans.Add(new TextRunSpan(text[start..i], current.IsBold, current.IsItalic, current.IsUnderline, current.Color));
                start = i;
                current = styles[i];
            }
        }

        spans.Add(new TextRunSpan(text[start..], current.IsBold, current.IsItalic, current.IsUnderline, current.Color));
        return spans;
    }

    private static List<TextRunSpan> SyncSpansWithTextEdit(
        string oldText,
        string newText,
        IReadOnlyList<TextRunSpan> oldSpans,
        PdfColor fallbackColor)
    {
        if (string.IsNullOrEmpty(newText))
        {
            return [];
        }

        var oldStyles = ExpandCharStyles(oldText, oldSpans, fallbackColor);

        var prefix = 0;
        var minLen = Math.Min(oldText.Length, newText.Length);
        while (prefix < minLen && oldText[prefix] == newText[prefix])
        {
            prefix++;
        }

        var suffix = 0;
        while (suffix < (minLen - prefix) &&
               oldText[oldText.Length - 1 - suffix] == newText[newText.Length - 1 - suffix])
        {
            suffix++;
        }

        var insertedCount = newText.Length - prefix - suffix;
        var inheritStyle = prefix > 0 && prefix - 1 < oldStyles.Count
            ? oldStyles[prefix - 1]
            : (oldStyles.Count > 0 ? oldStyles[0] : new CharStyle(false, false, false, fallbackColor));

        var newStyles = new List<CharStyle>(newText.Length);
        for (var i = 0; i < prefix; i++)
        {
            newStyles.Add(oldStyles[i]);
        }

        for (var i = 0; i < insertedCount; i++)
        {
            newStyles.Add(inheritStyle);
        }

        var oldSuffixStart = oldText.Length - suffix;
        for (var i = 0; i < suffix; i++)
        {
            newStyles.Add(oldStyles[oldSuffixStart + i]);
        }

        return CompactCharStyles(newText, newStyles);
    }

    public void UpdateCanvasBounds(Rect2D movedCanvasRect, Rect2D originalCanvasRect, double zoom)
    {
        _currentZoom = zoom;
        X = movedCanvasRect.X;
        Y = movedCanvasRect.Y;
        Width = Math.Max(24, movedCanvasRect.Width);
        Height = Math.Max(18, movedCanvasRect.Height);
        OriginalCanvasX = originalCanvasRect.X;
        OriginalCanvasY = originalCanvasRect.Y;
        OriginalCanvasWidth = Math.Max(24, originalCanvasRect.Width);
        OriginalCanvasHeight = Math.Max(18, originalCanvasRect.Height);
        OnPropertyChanged(nameof(DisplayFontSize));
    }

    public void ApplyCanvasDragDelta(double dxCanvas, double dyCanvas, double zoom)
    {
        var scale = CoordinateMapper.GetScaleFactor(zoom);
        X += dxCanvas;
        Y += dyCanvas;
        DeltaX += dxCanvas / scale;
        DeltaY -= dyCanvas / scale;
        IsModified = true;
        _onChanged();
    }

    public void ApplyCanvasResizeDelta(double dwCanvas, double dhCanvas, double zoom)
    {
        var scale = CoordinateMapper.GetScaleFactor(zoom);
        var newWidth = Math.Max(28, Width + dwCanvas);
        var newHeight = Math.Max(18, Height + dhCanvas);

        Width = newWidth;
        Height = newHeight;

        var origCanvasW = Math.Max(1.0, OriginalPdfBounds.Width * scale);
        var origCanvasH = Math.Max(1.0, OriginalPdfBounds.Height * scale);
        ScaleX = Math.Clamp(newWidth / origCanvasW, 0.2, 6.0);
        ScaleY = Math.Clamp(newHeight / origCanvasH, 0.2, 6.0);

        IsModified = true;
        _onChanged();
    }

    public PageObjectEdit? ToPageObjectEdit()
    {
        if (!IsModified && !IsDeleted)
        {
            return null;
        }

        return new PageObjectEdit
        {
            ObjectIndices = ObjectIndices,
            ObjectType = ObjectType,
            OriginalPdfBounds = OriginalPdfBounds,
            IsDeleted = IsDeleted,
            DeltaX = DeltaX,
            DeltaY = DeltaY,
            ScaleX = ScaleX,
            ScaleY = ScaleY,
            RotationDegrees = RotationDegrees,
            ReplacementText = IsTextObject ? Text : null,
            RichSpans = IsTextObject ? Spans.ToList() : null,
            FontFamily = FontFamily,
            FontSize = FontSize,
            LineHeight = LineHeightPoints,
            TextColor = TextColor,
            IsBold = IsBold,
            IsItalic = IsItalic,
            IsUnderline = IsUnderline,
            Alignment = Alignment,
            MaskOriginalBackground = MaskOriginalBackground
        };
    }
}
