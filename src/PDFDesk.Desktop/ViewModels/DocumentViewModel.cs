using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFDesk.Core.Collections;
using PDFDesk.Core.Commands;
using PDFDesk.Core.Interfaces;
using PDFDesk.Core.Models;
using PDFDesk.Core.Services;
using PDFDesk.Desktop.Services;

namespace PDFDesk.Desktop.ViewModels;

/// <summary>
/// Summary item displayed in the left sidebar Comments / Annotations panel.
/// </summary>
public sealed record AnnotationListItem(
    PdfAnnotation Annotation,
    PdfPageViewModel Page,
    string HeaderText,
    string PreviewText);

/// <summary>
/// Represents a single open PDF document tab with independent zoom, view mode, virtualized page cache,
/// thumbnails, bookmarks, search, page organizer, annotations, content insertion, and full Undo/Redo.
/// </summary>
public sealed partial class DocumentViewModel : ViewModelBase, IDisposable
{
    private const double MinZoom = 0.25;
    private const double MaxZoom = 4.0;
    private const double ZoomStep = 0.25;
    private const double PageVerticalSpacing = 16.0;
    private const double ViewportPadding = 48.0;
    private const int VirtualizationBufferPages = 2;
    private const int MaxCachedPageBitmaps = 20;
    private const int ThumbnailWidthPixels = 136;

    private readonly IPdfRenderer _renderer;
    private readonly IPdfEditor _editor;
    private readonly IOcrEngine _ocrEngine;
    private readonly CoordinateMapper _coordinateMapper;
    private readonly TextBlockClusterer _textBlockClusterer;
    private readonly LruCache<Guid, WriteableBitmap> _bitmapCache;

    private CancellationTokenSource? _renderCts;
    private CancellationTokenSource? _searchCts;
    private int _renderGeneration;
    private double _lastScrollOffsetY;
    private double _lastViewportWidth = 900;
    private double _lastViewportHeight = 700;
    private bool _disposed;

    public CommandHistory History { get; } = new();
    public ObservableCollection<PdfPageViewModel> Pages { get; } = [];
    public ObservableCollection<PdfPageViewModel> DisplayedPages { get; } = [];
    public ObservableCollection<PdfBookmarkItem> Bookmarks { get; } = [];
    public ObservableCollection<AnnotationListItem> AllAnnotations { get; } = [];

    private IReadOnlyList<TextSearchMatch> _searchMatches = [];

    public event Action<double>? ScrollOffsetRequested;
    public event Action? AnnotationVisualsChanged;
    public event Action? InlineEditorFocusRequested;

    public string SelectedPdfText { get; private set; } = string.Empty;
    public PdfAnnotation? InlineEditingAnnotation { get; private set; }
    private PdfPageViewModel? _inlineEditingPage;
    private EditableObjectSnapshot? _editableTextBeforeEdit;

    [ObservableProperty] private string _filePath = string.Empty;
    [ObservableProperty] private string _fileName = "Untitled";
    [ObservableProperty] private int _pageCount;
    [ObservableProperty] private int _currentPage = 1;
    [ObservableProperty] private double _zoomLevel = 1.0;
    [ObservableProperty] private PdfViewMode _viewMode = PdfViewMode.Continuous;
    [ObservableProperty] private bool _invertPageColors;
    [ObservableProperty] private bool _hasUnsavedChanges;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string? _errorMessage;

    // Search
    [ObservableProperty] private bool _isSearchOpen;
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private bool _searchMatchCase;
    [ObservableProperty] private int _activeSearchMatchIndex = -1;
    [ObservableProperty] private string _searchStatusText = string.Empty;

    // Page Split
    [ObservableProperty] private string _splitRangeText = "1";

    // Phase 5: Annotation & Content Insertion state
    [ObservableProperty] private AnnotationTool _activeTool = AnnotationTool.Select;
    [ObservableProperty] private PdfColor _activeColor = PdfColor.Yellow;
    [ObservableProperty] private double _activeStrokeWidth = 2.5;
    [ObservableProperty] private double _activeOpacity = 1.0;
    [ObservableProperty] private double _activeFontSize = 14.0;
    [ObservableProperty] private bool _activeIsBold;
    [ObservableProperty] private bool _activeIsItalic;
    [ObservableProperty] private bool _activeIsUnderline;
    [ObservableProperty] private double _activeStickyNoteSize = 26.0;
    [ObservableProperty] private string _activeStampText = "APPROVED";

    [ObservableProperty] private PdfAnnotation? _selectedAnnotation;
    [ObservableProperty] private PdfPageViewModel? _selectedAnnotationPage;
    [ObservableProperty] private string _selectedAnnotationText = string.Empty;

    // Document-wide Headers, Footers, Page Numbers & Watermark
    [ObservableProperty] private string _headerText = string.Empty;
    [ObservableProperty] private string _footerText = string.Empty;
    [ObservableProperty] private bool _includePageNumbers;
    [ObservableProperty] private string _watermarkText = string.Empty;
    [ObservableProperty] private double _watermarkOpacity = 0.22;
    [ObservableProperty] private bool _flattenFormsOnSave;

    // Phase 7: Direct PDF Object Editing & OCR state
    [ObservableProperty] private bool _isEditContentMode;
    [ObservableProperty] private EditableObjectViewModel? _selectedEditableObject;
    [ObservableProperty] private bool _isOcrRunning;

    public bool HasSelectedEditableObject => SelectedEditableObject is not null;
    public bool IsOcrAvailable => _ocrEngine.IsAvailable;

    public string TabTitle => HasUnsavedChanges ? $"{FileName} *" : FileName;
    public string ZoomPercentageText => $"{Math.Round(ZoomLevel * 100)}%";
    public string PageCounterText => PageCount > 0 ? $"Page {CurrentPage} of {PageCount}" : "No pages";
    public bool IsContinuousMode => ViewMode == PdfViewMode.Continuous;
    public bool IsSinglePageMode => ViewMode == PdfViewMode.SinglePage;
    public bool IsTwoPageMode => ViewMode == PdfViewMode.TwoPageSpread;
    public bool HasBookmarks => Bookmarks.Count > 0;
    public bool HasAnnotations => AllAnnotations.Count > 0;
    public bool CanDeleteCurrentPage => Pages.Count > 1;
    public bool CanUndo => History.CanUndo;
    public bool CanRedo => History.CanRedo;
    public bool HasSelectedAnnotation => SelectedAnnotation is not null;
    public string ActiveToolLabel => $"Tool: {ActiveTool}";
    public bool IsSelectTool => ActiveTool == AnnotationTool.Select;
    public bool IsNoteTool => ActiveTool == AnnotationTool.StickyNote;
    public bool IsHighlightTool => ActiveTool == AnnotationTool.Highlight;
    public bool IsInkTool => ActiveTool == AnnotationTool.Ink;
    public bool IsTextBoxTool => ActiveTool == AnnotationTool.TextBox;
    public bool IsRectTool => ActiveTool == AnnotationTool.Rectangle;
    public bool IsStampTool => ActiveTool == AnnotationTool.Stamp;
    public bool IsRedactionTool => ActiveTool == AnnotationTool.Redaction;
    public bool IsEraserTool => ActiveTool == AnnotationTool.Eraser;
    public bool ShowToolOptionsBar => (ActiveTool != AnnotationTool.Select && ActiveTool != AnnotationTool.Eraser) || HasSelectedAnnotation;
    public bool ShowStrokeOptions => ActiveTool is AnnotationTool.Ink or AnnotationTool.Rectangle or AnnotationTool.Ellipse or AnnotationTool.Line or AnnotationTool.Arrow or AnnotationTool.Underline or AnnotationTool.Strikethrough;
    public bool ShowTextStyleOptions => ActiveTool == AnnotationTool.TextBox || SelectedAnnotation?.Type == AnnotationTool.TextBox;
    public bool ShowStickySizeOptions => ActiveTool == AnnotationTool.StickyNote || SelectedAnnotation?.Type == AnnotationTool.StickyNote;
    public bool ShowStampOptions => ActiveTool == AnnotationTool.Stamp || SelectedAnnotation?.Type == AnnotationTool.Stamp;
    public bool IsYellowColor => ActiveColor == PdfColor.Yellow;
    public bool IsRedColor => ActiveColor == PdfColor.Red;
    public bool IsBlueColor => ActiveColor == PdfColor.Blue;
    public bool IsGreenColor => ActiveColor == PdfColor.Green;
    public bool IsOrangeColor => ActiveColor == PdfColor.Orange;
    public bool IsPurpleColor => ActiveColor == PdfColor.Purple;
    public bool IsBlackColor => ActiveColor == PdfColor.Black;
    public string CurrentPageDimensionsText =>
        PageCount > 0 && CurrentPage >= 1 && CurrentPage <= Pages.Count
            ? $"{Math.Round(Pages[CurrentPage - 1].PageSize.WidthPoints)} × {Math.Round(Pages[CurrentPage - 1].PageSize.HeightPoints)} pt"
            : "—";

    public DocumentViewModel(
        IPdfRenderer renderer,
        IPdfEditor editor,
        IOcrEngine ocrEngine,
        CoordinateMapper coordinateMapper,
        TextBlockClusterer textBlockClusterer,
        bool invertPageColors = false)
    {
        _renderer = renderer;
        _editor = editor;
        _ocrEngine = ocrEngine;
        _coordinateMapper = coordinateMapper;
        _textBlockClusterer = textBlockClusterer;
        _invertPageColors = invertPageColors;
        _bitmapCache = new LruCache<Guid, WriteableBitmap>(MaxCachedPageBitmaps, OnBitmapEvicted);

        History.HistoryChanged += () =>
        {
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));
        };
    }

    partial void OnFileNameChanged(string value) => OnPropertyChanged(nameof(TabTitle));
    partial void OnHasUnsavedChangesChanged(bool value) => OnPropertyChanged(nameof(TabTitle));
    partial void OnZoomLevelChanged(double value) => OnPropertyChanged(nameof(ZoomPercentageText));
    partial void OnActiveToolChanged(AnnotationTool value)
    {
        OnPropertyChanged(nameof(ActiveToolLabel));
        OnPropertyChanged(nameof(IsSelectTool));
        OnPropertyChanged(nameof(IsNoteTool));
        OnPropertyChanged(nameof(IsHighlightTool));
        OnPropertyChanged(nameof(IsInkTool));
        OnPropertyChanged(nameof(IsTextBoxTool));
        OnPropertyChanged(nameof(IsRectTool));
        OnPropertyChanged(nameof(IsStampTool));
        OnPropertyChanged(nameof(IsRedactionTool));
        OnPropertyChanged(nameof(IsEraserTool));
        OnPropertyChanged(nameof(ShowToolOptionsBar));
        OnPropertyChanged(nameof(ShowStrokeOptions));
        OnPropertyChanged(nameof(ShowTextStyleOptions));
        OnPropertyChanged(nameof(ShowStickySizeOptions));
        OnPropertyChanged(nameof(ShowStampOptions));
    }

    partial void OnActiveColorChanged(PdfColor value)
    {
        OnPropertyChanged(nameof(IsYellowColor));
        OnPropertyChanged(nameof(IsRedColor));
        OnPropertyChanged(nameof(IsBlueColor));
        OnPropertyChanged(nameof(IsGreenColor));
        OnPropertyChanged(nameof(IsOrangeColor));
        OnPropertyChanged(nameof(IsPurpleColor));
        OnPropertyChanged(nameof(IsBlackColor));
    }

    partial void OnActiveIsBoldChanged(bool value)
    {
        if (SelectedAnnotation is { Type: AnnotationTool.TextBox } tb)
        {
            tb.IsBold = value;
            HasUnsavedChanges = true;
            SyncInlineEditorStyle();
            SelectedAnnotationPage?.NotifyAnnotationsVisualChanged();
        }
    }

    partial void OnActiveIsItalicChanged(bool value)
    {
        if (SelectedAnnotation is { Type: AnnotationTool.TextBox } tb)
        {
            tb.IsItalic = value;
            HasUnsavedChanges = true;
            SyncInlineEditorStyle();
            SelectedAnnotationPage?.NotifyAnnotationsVisualChanged();
        }
    }

    partial void OnActiveIsUnderlineChanged(bool value)
    {
        if (SelectedAnnotation is { Type: AnnotationTool.TextBox } tb)
        {
            tb.IsUnderline = value;
            HasUnsavedChanges = true;
            SyncInlineEditorStyle();
            SelectedAnnotationPage?.NotifyAnnotationsVisualChanged();
        }
    }

    // ── Text Selection (Ctrl+A / Ctrl+C / Text-Hugging Highlight) ─────────────

    public PdfTextSelection QueryTextSelection(PdfPageViewModel page, Point2D startPdf, Point2D endPdf)
    {
        if (page.IsBlankPage || page.SourcePageIndex is not { } srcIdx)
        {
            return new PdfTextSelection(page.PageIndex, string.Empty, []);
        }

        return _renderer.GetTextSelection(srcIdx, startPdf, endPdf);
    }

    public void UpdateTextSelection(PdfPageViewModel page, Point2D startPdf, Point2D endPdf)
    {
        ClearTextSelection(notify: false);
        var sel = QueryTextSelection(page, startPdf, endPdf);
        if (sel.PdfRects.Count > 0)
        {
            page.TextSelectionPdfRects.AddRange(sel.PdfRects);
            SelectedPdfText = sel.Text;
        }
        else
        {
            SelectedPdfText = string.Empty;
        }

        page.NotifyAnnotationsVisualChanged();
    }

    public async Task SelectAllTextOnCurrentPageAsync()
    {
        if (Pages.Count == 0)
        {
            return;
        }

        var page = Pages[Math.Clamp(CurrentPage - 1, 0, Pages.Count - 1)];
        if (page.IsBlankPage || page.SourcePageIndex is not { } srcIdx)
        {
            return;
        }

        var sel = await _renderer.GetAllPageTextAsync(srcIdx);
        ClearTextSelection(notify: false);
        if (sel.PdfRects.Count > 0)
        {
            page.TextSelectionPdfRects.AddRange(sel.PdfRects);
            SelectedPdfText = sel.Text;
            StatusMessage = $"Selected all text on page {page.PageNumber} ({sel.Text.Length} chars) — press Ctrl+C to copy.";
        }
        else
        {
            StatusMessage = $"No selectable text on page {page.PageNumber}.";
        }

        page.NotifyAnnotationsVisualChanged();
    }

    public void ClearTextSelection(bool notify = true)
    {
        SelectedPdfText = string.Empty;
        foreach (var p in Pages)
        {
            if (p.TextSelectionPdfRects.Count > 0)
            {
                p.TextSelectionPdfRects.Clear();
                if (notify)
                {
                    p.NotifyAnnotationsVisualChanged();
                }
            }
        }
    }

    // ── Inline Live Editors for TextBox & StickyNote ──────────────────────────

    public void BeginInlineEdit(PdfAnnotation annotation, PdfPageViewModel page)
    {
        EndInlineEdit();

        InlineEditingAnnotation = annotation;
        _inlineEditingPage = page;
        SelectAnnotation(annotation, page);

        var canvasRect = _coordinateMapper.PdfRectToCanvas(annotation.PdfBounds, page.PageSize, ZoomLevel);
        if (annotation.Type == AnnotationTool.TextBox)
        {
            page.InlineEditorX = Math.Max(0, canvasRect.X);
            page.InlineEditorY = Math.Max(0, canvasRect.Y);
            page.InlineEditorWidth = Math.Max(180, canvasRect.Width);
            page.InlineEditorHeight = Math.Max(34, canvasRect.Height);
            page.HasInlineTextBoxEditor = true;
            page.HasInlineStickyNoteEditor = false;
        }
        else if (annotation.Type == AnnotationTool.StickyNote)
        {
            page.InlineEditorX = Math.Clamp(canvasRect.Right + 8, 8, Math.Max(8, page.DisplayWidth - 236));
            page.InlineEditorY = Math.Clamp(canvasRect.Top, 8, Math.Max(8, page.DisplayHeight - 190));
            page.HasInlineStickyNoteEditor = true;
            page.HasInlineTextBoxEditor = false;
        }

        SyncInlineEditorStyle();
        page.NotifyAnnotationsVisualChanged();
        InlineEditorFocusRequested?.Invoke();
    }

    [RelayCommand]
    public void EndInlineEdit()
    {
        if (_inlineEditingPage is not null && InlineEditingAnnotation is not null)
        {
            var page = _inlineEditingPage;
            var annot = InlineEditingAnnotation;

            // Remove empty newly-created text boxes if user clicked outside without typing
            if (annot.Type == AnnotationTool.TextBox && string.IsNullOrWhiteSpace(annot.Text))
            {
                page.Annotations.Remove(annot);
                if (ReferenceEquals(SelectedAnnotation, annot))
                {
                    SelectAnnotation(null, null);
                }

                RebuildAnnotationList();
            }

            page.HasInlineTextBoxEditor = false;
            page.HasInlineStickyNoteEditor = false;
            page.NotifyAnnotationsVisualChanged();
        }

        InlineEditingAnnotation = null;
        _inlineEditingPage = null;
        AnnotationVisualsChanged?.Invoke();
    }

    public void ShowStickyHoverPreview(PdfPageViewModel page, PdfAnnotation note)
    {
        if (InlineEditingAnnotation?.Id == note.Id)
        {
            HideStickyHoverPreview(page);
            return;
        }

        var canvasRect = _coordinateMapper.PdfRectToCanvas(note.PdfBounds, page.PageSize, ZoomLevel);
        page.StickyHoverX = Math.Clamp(canvasRect.Right + 8, 8, Math.Max(8, page.DisplayWidth - 220));
        page.StickyHoverY = Math.Clamp(canvasRect.Top, 8, Math.Max(8, page.DisplayHeight - 90));
        page.StickyHoverText = string.IsNullOrWhiteSpace(note.Text)
            ? "Empty note — click to write"
            : note.Text;
        page.HasStickyHoverPreview = true;
    }

    public void HideStickyHoverPreview(PdfPageViewModel page)
    {
        if (page.HasStickyHoverPreview)
        {
            page.HasStickyHoverPreview = false;
        }
    }

    private void SyncInlineEditorStyle()
    {
        if (_inlineEditingPage is null || InlineEditingAnnotation is null)
        {
            return;
        }

        var a = InlineEditingAnnotation;
        var scale = CoordinateMapper.GetScaleFactor(ZoomLevel);
        _inlineEditingPage.InlineTextForeground = new SolidColorBrush(Color.FromRgb(a.Color.R, a.Color.G, a.Color.B));
        // Soft, eye-pleasing pastel tint for the sticky note card header/background
        var softR = (byte)Math.Min(255, (int)(a.Color.R * 0.22 + 255 * 0.78));
        var softG = (byte)Math.Min(255, (int)(a.Color.G * 0.22 + 255 * 0.78));
        var softB = (byte)Math.Min(255, (int)(a.Color.B * 0.22 + 255 * 0.78));
        _inlineEditingPage.InlineStickyBackground = new SolidColorBrush(Color.FromRgb(softR, softG, softB));
        _inlineEditingPage.InlineTextFontSize = Math.Clamp(a.FontSize * scale, 10, 72);
        _inlineEditingPage.InlineTextFontWeight = a.IsBold ? FontWeight.Bold : FontWeight.Normal;
        _inlineEditingPage.InlineTextFontStyle = a.IsItalic ? FontStyle.Italic : FontStyle.Normal;
        _inlineEditingPage.InlineTextDecorations = a.IsUnderline ? TextDecorations.Underline : null;
    }

    [RelayCommand]
    private void ToggleBold() => ActiveIsBold = !ActiveIsBold;

    [RelayCommand]
    private void ToggleItalic() => ActiveIsItalic = !ActiveIsItalic;

    [RelayCommand]
    private void ToggleUnderline() => ActiveIsUnderline = !ActiveIsUnderline;

    [RelayCommand]
    private void SetStrokeWidthPreset(string widthText)
    {
        if (double.TryParse(widthText, System.Globalization.CultureInfo.InvariantCulture, out var w))
        {
            ActiveStrokeWidth = w;
        }
    }

    [RelayCommand]
    private void SetFontSizePreset(string sizeText)
    {
        if (double.TryParse(sizeText, System.Globalization.CultureInfo.InvariantCulture, out var fs))
        {
            ActiveFontSize = fs;
        }
    }

    [RelayCommand]
    private void SetStickyNoteSize(string preset)
    {
        var size = preset.ToUpperInvariant() switch
        {
            "S" => 20.0,
            "L" => 38.0,
            _ => 28.0
        };

        ActiveStickyNoteSize = size;
        if (SelectedAnnotation is { Type: AnnotationTool.StickyNote } note)
        {
            note.PdfBounds = new Rect2D(note.PdfBounds.X, note.PdfBounds.Y, size, size);
            HasUnsavedChanges = true;
            SelectedAnnotationPage?.NotifyAnnotationsVisualChanged();
        }
    }

    partial void OnSelectedEditableObjectChanged(EditableObjectViewModel? value)
    {
        OnPropertyChanged(nameof(HasSelectedEditableObject));
        foreach (var page in Pages)
        {
            foreach (var obj in page.EditableObjects)
            {
                obj.IsSelected = ReferenceEquals(obj, value);
            }
        }
    }

    // ── Phase 7: Pro Editing (Direct Object Manipulation & OCR) ──────────────

    [RelayCommand]
    public async Task ToggleEditContentModeAsync()
    {
        IsEditContentMode = !IsEditContentMode;
        if (!IsEditContentMode)
        {
            SelectedEditableObject = null;
            StatusMessage = "Exited Edit Content mode.";
            return;
        }

        if (Pages.Count == 0)
        {
            return;
        }

        // Load current page first for instant feedback, then scan all remaining pages in the document!
        var currentIdx = Math.Clamp(CurrentPage - 1, 0, Pages.Count - 1);
        await EnsurePageObjectsLoadedAsync(Pages[currentIdx]);

        var totalObjects = Pages[currentIdx].EditableObjects.Count;
        for (var i = 0; i < Pages.Count; i++)
        {
            if (i == currentIdx || !IsEditContentMode)
            {
                continue;
            }

            StatusMessage = $"Scanning all pages for editable content ({i + 1} of {Pages.Count})...";
            await EnsurePageObjectsLoadedAsync(Pages[i]);
            totalObjects += Pages[i].EditableObjects.Count;
        }

        if (IsEditContentMode)
        {
            StatusMessage = $"Edit Content ready across all {Pages.Count} {(Pages.Count == 1 ? "page" : "pages")} ({totalObjects} objects). Click any text box to edit.";
        }
    }

    public void SelectEditableObject(EditableObjectViewModel? obj, bool startInlineTextEdit = false)
    {
        if (SelectedEditableObject is not null && !ReferenceEquals(SelectedEditableObject, obj))
        {
            CommitEditableObjectTextEdit(SelectedEditableObject);
            SelectedEditableObject.IsEditingText = false;
        }

        SelectedEditableObject = obj;
        if (obj is not null && startInlineTextEdit && obj.IsTextObject)
        {
            _editableTextBeforeEdit = obj.CaptureSnapshot();
            obj.IsEditingText = true;
            InlineEditorFocusRequested?.Invoke();
        }
    }

    [RelayCommand]
    public void EndEditableObjectTextEdit()
    {
        if (SelectedEditableObject is not null)
        {
            CommitEditableObjectTextEdit(SelectedEditableObject);
            SelectedEditableObject.IsEditingText = false;
        }
    }

    private void CommitEditableObjectTextEdit(EditableObjectViewModel obj)
    {
        if (_editableTextBeforeEdit is null)
        {
            return;
        }

        var before = _editableTextBeforeEdit;
        _editableTextBeforeEdit = null;
        var after = obj.CaptureSnapshot();

        if (!before.Equals(after))
        {
            RecordEditableObjectChangeWithUndo(obj, "Edit PDF text", before, after);
        }
    }

    public void RecordEditableObjectChangeWithUndo(
        EditableObjectViewModel obj,
        string description,
        EditableObjectSnapshot before,
        EditableObjectSnapshot after)
    {
        if (before.Equals(after))
        {
            return;
        }

        History.Execute(new DelegateCommandAction(
            description,
            execute: () =>
            {
                obj.RestoreSnapshot(after);
                UpdateEditableObjectCanvasBounds(obj);
                HasUnsavedChanges = true;
                StatusMessage = $"{description} (Ctrl+Z to undo)";
            },
            undo: () =>
            {
                obj.IsEditingText = false;
                obj.RestoreSnapshot(before);
                UpdateEditableObjectCanvasBounds(obj);
                StatusMessage = $"Undid: {description}";
            }));
    }

    [RelayCommand]
    private void RevertSelectedEditableObject()
    {
        if (SelectedEditableObject is not { } obj)
        {
            return;
        }

        obj.IsEditingText = false;
        var before = obj.CaptureSnapshot();
        var original = obj.InitialSnapshot;
        RecordEditableObjectChangeWithUndo(obj, $"Revert {obj.TypeLabel}", before, original);
    }

    [RelayCommand]
    private void SetSelectedObjectFontFamily(string family)
    {
        if (SelectedEditableObject is { IsTextObject: true } obj && !string.IsNullOrWhiteSpace(family))
        {
            obj.FontFamily = family;
        }
    }

    [RelayCommand]
    private void IncreaseSelectedObjectFontSize()
    {
        if (SelectedEditableObject is { IsTextObject: true } obj)
        {
            obj.FontSize = Math.Min(72, Math.Round(obj.FontSize + 2, 1));
        }
    }

    [RelayCommand]
    private void DecreaseSelectedObjectFontSize()
    {
        if (SelectedEditableObject is { IsTextObject: true } obj)
        {
            obj.FontSize = Math.Max(6, Math.Round(obj.FontSize - 2, 1));
        }
    }

    [RelayCommand]
    private void ToggleSelectedObjectBold()
    {
        if (SelectedEditableObject is { IsTextObject: true } obj)
        {
            var before = obj.CaptureSnapshot();
            obj.ToggleBoldOnSelection();
            RecordEditableObjectChangeWithUndo(obj, "Toggle Bold", before, obj.CaptureSnapshot());
        }
    }

    [RelayCommand]
    private void ToggleSelectedObjectItalic()
    {
        if (SelectedEditableObject is { IsTextObject: true } obj)
        {
            var before = obj.CaptureSnapshot();
            obj.ToggleItalicOnSelection();
            RecordEditableObjectChangeWithUndo(obj, "Toggle Italic", before, obj.CaptureSnapshot());
        }
    }

    [RelayCommand]
    private void ToggleSelectedObjectUnderline()
    {
        if (SelectedEditableObject is { IsTextObject: true } obj)
        {
            var before = obj.CaptureSnapshot();
            obj.ToggleUnderlineOnSelection();
            RecordEditableObjectChangeWithUndo(obj, "Toggle Underline", before, obj.CaptureSnapshot());
        }
    }

    [RelayCommand]
    private void SetSelectedObjectColor(string colorName)
    {
        if (SelectedEditableObject is not { IsTextObject: true } obj)
        {
            return;
        }

        var color = colorName.ToLowerInvariant() switch
        {
            "red" => PdfColor.Red,
            "blue" => PdfColor.Blue,
            "green" => PdfColor.Green,
            "orange" => PdfColor.Orange,
            "purple" => PdfColor.Purple,
            _ => PdfColor.Black
        };

        var before = obj.CaptureSnapshot();
        obj.SetColorOnSelection(color);
        RecordEditableObjectChangeWithUndo(obj, "Change Text Color", before, obj.CaptureSnapshot());
    }

    [RelayCommand]
    private void SetSelectedObjectAlignment(string alignName)
    {
        if (SelectedEditableObject is not { IsTextObject: true } obj ||
            !Enum.TryParse<PdfTextAlignment>(alignName, ignoreCase: true, out var align))
        {
            return;
        }

        var before = obj.CaptureSnapshot();
        obj.Alignment = align;
        RecordEditableObjectChangeWithUndo(obj, $"Align {align}", before, obj.CaptureSnapshot());
    }

    [RelayCommand]
    private void StartAddNewTextBox()
    {
        IsEditContentMode = false;
        SelectTool("TextBox");
        StatusMessage = "Click anywhere on the PDF page to add a new text box.";
    }

    [RelayCommand]
    public void NudgeSelectedObjectLeft()
    {
        if (SelectedEditableObject is { } obj)
        {
            obj.DeltaX -= 8;
            UpdateEditableObjectCanvasBounds(obj);
        }
    }

    [RelayCommand]
    public void NudgeSelectedObjectRight()
    {
        if (SelectedEditableObject is { } obj)
        {
            obj.DeltaX += 8;
            UpdateEditableObjectCanvasBounds(obj);
        }
    }

    [RelayCommand]
    public void NudgeSelectedObjectUp()
    {
        if (SelectedEditableObject is { } obj)
        {
            obj.DeltaY += 8; // PDF Y increases upward
            UpdateEditableObjectCanvasBounds(obj);
        }
    }

    [RelayCommand]
    public void NudgeSelectedObjectDown()
    {
        if (SelectedEditableObject is { } obj)
        {
            obj.DeltaY -= 8;
            UpdateEditableObjectCanvasBounds(obj);
        }
    }

    [RelayCommand]
    public void RotateSelectedObject90()
    {
        if (SelectedEditableObject is { } obj)
        {
            var before = obj.CaptureSnapshot();
            var after = before with { RotationDegrees = (before.RotationDegrees + 90) % 360, IsModified = true };
            RecordEditableObjectChangeWithUndo(obj, $"Rotate {obj.TypeLabel}", before, after);
        }
    }

    [RelayCommand]
    public void DeleteSelectedEditableObject()
    {
        if (SelectedEditableObject is not { } obj)
        {
            return;
        }

        obj.IsEditingText = false;
        var before = obj.CaptureSnapshot();
        var after = before with { IsDeleted = true, IsModified = true };
        RecordEditableObjectChangeWithUndo(obj, $"Delete {obj.TypeLabel}", before, after);
        SelectedEditableObject = null;
    }

    [RelayCommand]
    public async Task RunOcrOnCurrentPageAsync()
    {
        if (Pages.Count == 0)
        {
            return;
        }

        if (!_ocrEngine.IsAvailable)
        {
            ErrorMessage = "Tesseract OCR was not found on this machine. Install Tesseract OCR and restart PDFDesk.";
            return;
        }

        var page = Pages[Math.Clamp(CurrentPage - 1, 0, Pages.Count - 1)];
        if (page.IsBlankPage)
        {
            StatusMessage = "Blank page has no scanned content to OCR.";
            return;
        }

        ErrorMessage = null;
        IsOcrRunning = true;
        StatusMessage = $"Running Tesseract OCR on page {page.PageNumber}...";

        try
        {
            var rendered = await RenderSinglePageForExportAsync(page, dpi: 240.0);
            var ocrResult = await _ocrEngine.RecognizePageWithBoxesAsync(rendered, "eng");
            page.PendingOcrOverlay = ocrResult;
            HasUnsavedChanges = true;
            StatusMessage = $"OCR complete on page {page.PageNumber}: recognized {ocrResult.Words.Count} words. Save PDF to embed searchable text layer.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            StatusMessage = "OCR failed.";
        }
        finally
        {
            IsOcrRunning = false;
        }
    }

    [RelayCommand]
    public async Task RunOcrOnAllPagesAsync()
    {
        if (Pages.Count == 0)
        {
            return;
        }

        if (!_ocrEngine.IsAvailable)
        {
            ErrorMessage = "Tesseract OCR was not found on this machine. Install Tesseract OCR and restart PDFDesk.";
            return;
        }

        ErrorMessage = null;
        IsOcrRunning = true;
        var totalWords = 0;

        try
        {
            for (var i = 0; i < Pages.Count; i++)
            {
                var page = Pages[i];
                if (page.IsBlankPage)
                {
                    continue;
                }

                StatusMessage = $"Running OCR across all pages: Page {i + 1} of {Pages.Count}...";
                var rendered = await RenderSinglePageForExportAsync(page, dpi: 220.0);
                var ocrResult = await _ocrEngine.RecognizePageWithBoxesAsync(rendered, "eng");
                page.PendingOcrOverlay = ocrResult;
                totalWords += ocrResult.Words.Count;
            }

            HasUnsavedChanges = true;
            StatusMessage = $"OCR complete on all {Pages.Count} pages ({totalWords} words recognized). Save PDF to embed searchable text.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            StatusMessage = "All-pages OCR failed.";
        }
        finally
        {
            IsOcrRunning = false;
        }
    }

    [RelayCommand]
    public async Task EditScannedTextOnCurrentPageAsync()
    {
        if (Pages.Count == 0)
        {
            return;
        }

        if (!_ocrEngine.IsAvailable)
        {
            ErrorMessage = "Tesseract OCR was not found on this machine.";
            return;
        }

        var page = Pages[Math.Clamp(CurrentPage - 1, 0, Pages.Count - 1)];
        if (page.IsBlankPage)
        {
            return;
        }

        ErrorMessage = null;
        IsOcrRunning = true;
        StatusMessage = $"Scanning page {page.PageNumber} for editable text blocks...";

        try
        {
            var rendered = await RenderSinglePageForExportAsync(page, dpi: 240.0);
            var ocrResult = await _ocrEngine.RecognizePageWithBoxesAsync(rendered, "eng");
            page.PendingOcrOverlay = ocrResult;

            // Map OCR word boxes to synthetic PdfPageObjectInfo items and cluster into editable text blocks
            var scaleX = page.PageSize.WidthPoints / Math.Max(1, ocrResult.ImageWidth);
            var scaleY = page.PageSize.HeightPoints / Math.Max(1, ocrResult.ImageHeight);

            var syntheticRuns = ocrResult.Words.Select((w, idx) =>
            {
                var pdfX = w.PixelBounds.X * scaleX;
                var pdfW = w.PixelBounds.Width * scaleX;
                var pdfH = Math.Max(6.0, w.PixelBounds.Height * scaleY);
                var pdfY = page.PageSize.HeightPoints - ((w.PixelBounds.Y + w.PixelBounds.Height) * scaleY);
                return new PdfPageObjectInfo(idx, PdfPageObjectType.Text, new Rect2D(pdfX, pdfY, pdfW, pdfH), w.Text, pdfH * 0.9);
            }).ToList();

            var blocks = _textBlockClusterer.Cluster(syntheticRuns);
            page.EditableObjects.Clear();
            page.ObjectsLoaded = true;

            foreach (var block in blocks)
            {
                var canvasRect = _coordinateMapper.PdfRectToCanvas(block.PdfBounds, page.PageSize, ZoomLevel);
                page.EditableObjects.Add(new EditableObjectViewModel(
                    objectIndices: [], // Scanned image stays intact; mask background on save
                    objectType: PdfPageObjectType.Text,
                    originalPdfBounds: block.PdfBounds,
                    canvasRect: canvasRect,
                    zoom: ZoomLevel,
                    text: block.Text,
                    fontSize: block.FontSize,
                    maskOriginalBackground: true,
                    onChanged: () =>
                    {
                        HasUnsavedChanges = true;
                        StatusMessage = "Edited scanned text block (save to apply).";
                    }));
            }

            IsEditContentMode = true;
            HasUnsavedChanges = true;
            StatusMessage = $"Detected {blocks.Count} editable scanned text blocks on page {page.PageNumber}. Click any box to edit.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            StatusMessage = "Edit Scanned Text failed.";
        }
        finally
        {
            IsOcrRunning = false;
        }
    }

    private async Task EnsurePageObjectsLoadedAsync(PdfPageViewModel page)
    {
        if (page.ObjectsLoaded || page.IsBlankPage)
        {
            return;
        }

        var rawObjects = await _renderer.GetPageObjectsAsync(page.SourcePageIndex!.Value);
        var textBlocks = _textBlockClusterer.Cluster(rawObjects);

        // Only expose actual Images (excluding full-page background images) and Text Blocks.
        // Skip Path objects (page backgrounds, table borders, divider lines) so they never block clicking text!
        var pageArea = Math.Max(1.0, page.PageSize.WidthPoints * page.PageSize.HeightPoints);
        var imageObjects = rawObjects
            .Where(o =>
                o.ObjectType == PdfPageObjectType.Image &&
                o.PdfBounds.Width >= 16 &&
                o.PdfBounds.Height >= 16 &&
                (o.PdfBounds.Width * o.PdfBounds.Height) < pageArea * 0.85)
            .ToList();

        page.EditableObjects.Clear();
        page.ObjectsLoaded = true;

        // Add Images FIRST (lower z-order) so Text Blocks always sit on top and receive clicks cleanly
        foreach (var obj in imageObjects)
        {
            var canvasRect = _coordinateMapper.PdfRectToCanvas(obj.PdfBounds, page.PageSize, ZoomLevel);
            page.EditableObjects.Add(new EditableObjectViewModel(
                [obj.ObjectIndex],
                obj.ObjectType,
                obj.PdfBounds,
                canvasRect,
                ZoomLevel,
                string.Empty,
                12.0,
                maskOriginalBackground: false,
                onChanged: () =>
                {
                    HasUnsavedChanges = true;
                    StatusMessage = $"Edited Image on page {page.PageNumber} (save to apply).";
                }));
        }

        foreach (var block in textBlocks)
        {
            var canvasRect = _coordinateMapper.PdfRectToCanvas(block.PdfBounds, page.PageSize, ZoomLevel);
            page.EditableObjects.Add(new EditableObjectViewModel(
                block.ObjectIndices,
                PdfPageObjectType.Text,
                block.PdfBounds,
                canvasRect,
                ZoomLevel,
                block.Text,
                block.FontSize,
                maskOriginalBackground: false,
                onChanged: () =>
                {
                    HasUnsavedChanges = true;
                    StatusMessage = $"Edited text block on page {page.PageNumber} (save to apply).";
                },
                fontFamily: block.FontFamily,
                isBold: block.IsBold,
                isItalic: block.IsItalic,
                isUnderline: block.IsUnderline,
                textColor: block.TextColor,
                lineHeightPoints: block.LineHeight,
                spans: block.Spans));
        }
    }

    private void UpdateEditableObjectCanvasBounds(EditableObjectViewModel obj)
    {
        var page = Pages.FirstOrDefault(p => p.EditableObjects.Contains(obj));
        if (page is null)
        {
            return;
        }

        var movedPdf = new Rect2D(
            obj.OriginalPdfBounds.X + obj.DeltaX,
            obj.OriginalPdfBounds.Y + obj.DeltaY,
            obj.OriginalPdfBounds.Width * obj.ScaleX,
            obj.OriginalPdfBounds.Height * obj.ScaleY);
        obj.UpdateCanvasBounds(
            _coordinateMapper.PdfRectToCanvas(movedPdf, page.PageSize, ZoomLevel),
            _coordinateMapper.PdfRectToCanvas(obj.OriginalPdfBounds, page.PageSize, ZoomLevel),
            ZoomLevel);
    }

    partial void OnSelectedAnnotationChanged(PdfAnnotation? value)
    {
        OnPropertyChanged(nameof(HasSelectedAnnotation));
        OnPropertyChanged(nameof(ShowToolOptionsBar));
        OnPropertyChanged(nameof(ShowTextStyleOptions));
        OnPropertyChanged(nameof(ShowStickySizeOptions));
        OnPropertyChanged(nameof(ShowStampOptions));
        _selectedAnnotationText = value?.Text ?? string.Empty;
        OnPropertyChanged(nameof(SelectedAnnotationText));
        AnnotationVisualsChanged?.Invoke();
    }

    partial void OnSelectedAnnotationTextChanged(string value)
    {
        if (SelectedAnnotation is not null && SelectedAnnotation.Text != value)
        {
            SelectedAnnotation.Text = value;
            HasUnsavedChanges = true;
            SelectedAnnotationPage?.NotifyAnnotationsVisualChanged();
            RebuildAnnotationList();
        }
    }

    partial void OnActiveStrokeWidthChanged(double value)
    {
        if (SelectedAnnotation is not null)
        {
            SelectedAnnotation.StrokeWidth = value;
            HasUnsavedChanges = true;
            SelectedAnnotationPage?.NotifyAnnotationsVisualChanged();
        }
    }

    partial void OnActiveOpacityChanged(double value)
    {
        if (SelectedAnnotation is not null)
        {
            SelectedAnnotation.Opacity = value;
            HasUnsavedChanges = true;
            SelectedAnnotationPage?.NotifyAnnotationsVisualChanged();
        }
    }

    partial void OnActiveFontSizeChanged(double value)
    {
        if (SelectedAnnotation is not null)
        {
            SelectedAnnotation.FontSize = value;
            HasUnsavedChanges = true;
            SyncInlineEditorStyle();
            SelectedAnnotationPage?.NotifyAnnotationsVisualChanged();
        }
    }

    partial void OnHeaderTextChanged(string value) => MarkOverlayDirtyIfNotEmpty(value);
    partial void OnFooterTextChanged(string value) => MarkOverlayDirtyIfNotEmpty(value);
    partial void OnWatermarkTextChanged(string value) => MarkOverlayDirtyIfNotEmpty(value);
    partial void OnIncludePageNumbersChanged(bool value)
    {
        if (PageCount > 0)
        {
            HasUnsavedChanges = true;
        }
    }

    private void MarkOverlayDirtyIfNotEmpty(string value)
    {
        if (PageCount > 0 && !string.IsNullOrWhiteSpace(value))
        {
            HasUnsavedChanges = true;
        }
    }

    partial void OnCurrentPageChanged(int value)
    {
        OnPropertyChanged(nameof(PageCounterText));
        OnPropertyChanged(nameof(CurrentPageDimensionsText));

        for (var i = 0; i < Pages.Count; i++)
        {
            Pages[i].IsCurrentPage = (i + 1) == value;
        }
    }

    partial void OnPageCountChanged(int value)
    {
        OnPropertyChanged(nameof(PageCounterText));
        OnPropertyChanged(nameof(CurrentPageDimensionsText));
        OnPropertyChanged(nameof(CanDeleteCurrentPage));
    }

    partial void OnViewModeChanged(PdfViewMode value)
    {
        OnPropertyChanged(nameof(IsContinuousMode));
        OnPropertyChanged(nameof(IsSinglePageMode));
        OnPropertyChanged(nameof(IsTwoPageMode));
    }

    public async Task LoadAsync(string filePath)
    {
        ErrorMessage = null;
        IsLoading = true;
        StatusMessage = $"Opening {Path.GetFileName(filePath)}...";

        try
        {
            var info = await _renderer.OpenDocumentAsync(filePath);
            FilePath = info.FilePath;
            FileName = info.FileName;
            PageCount = info.PageCount;
            HasUnsavedChanges = false;
            SplitRangeText = info.PageCount > 1 ? $"1-{info.PageCount}" : "1";
            History.Clear();
            SelectAnnotation(null, null);

            ClearPagesAndCache();
            for (var i = 0; i < info.PageCount; i++)
            {
                var size = _renderer.GetPageSize(i);
                var canvasSize = _coordinateMapper.GetCanvasSize(size, ZoomLevel);
                var vm = new PdfPageViewModel(i, sourcePageIndex: i, size, canvasSize.Width, canvasSize.Height)
                {
                    IsCurrentPage = i == 0
                };
                Pages.Add(vm);
            }

            RebuildAnnotationList();
            CurrentPage = info.PageCount > 0 ? 1 : 0;
            RebuildDisplayedPages();
            StatusMessage = $"{FileName} ({PageCount} {(PageCount == 1 ? "page" : "pages")})";

            _ = LoadBookmarksAsync();
            await RenderVisibleRangeAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            StatusMessage = "Failed to load document.";
            throw;
        }
        finally
        {
            IsLoading = false;
        }
    }

    // ── Phase 5: Annotations, Content Insertion & Undo/Redo ───────────────────

    [RelayCommand]
    public void SelectTool(string toolName)
    {
        if (!Enum.TryParse<AnnotationTool>(toolName, ignoreCase: true, out var tool))
        {
            return;
        }

        ActiveTool = tool;
        ActiveColor = tool switch
        {
            AnnotationTool.Highlight or AnnotationTool.StickyNote => PdfColor.Yellow,
            AnnotationTool.Underline or AnnotationTool.Strikethrough or AnnotationTool.Stamp => PdfColor.Red,
            AnnotationTool.Ink or AnnotationTool.Rectangle or AnnotationTool.Ellipse or AnnotationTool.Line or AnnotationTool.Arrow => PdfColor.Blue,
            AnnotationTool.TextBox => PdfColor.Black,
            _ => ActiveColor
        };

        StatusMessage = tool switch
        {
            AnnotationTool.Select => "Select tool active — drag text to copy (Ctrl+C), or click an annotation.",
            AnnotationTool.Eraser => "Eraser active — click or drag over any drawing, highlight, note, or shape to erase it.",
            AnnotationTool.Redaction => "Redaction tool active — drag over sensitive content, then Save to permanently strip underlying data.",
            _ => $"{tool} tool active — click or drag on any page to annotate."
        };
    }

    [RelayCommand]
    public void SetColorPreset(string colorName)
    {
        var color = colorName.ToLowerInvariant() switch
        {
            "yellow" => PdfColor.Yellow,
            "red" => PdfColor.Red,
            "blue" => PdfColor.Blue,
            "green" => PdfColor.Green,
            "orange" => PdfColor.Orange,
            "purple" => PdfColor.Purple,
            _ => PdfColor.Black
        };

        ActiveColor = color;
        if (SelectedAnnotation is not null)
        {
            SelectedAnnotation.Color = color;
            HasUnsavedChanges = true;
            SyncInlineEditorStyle();
            SelectedAnnotationPage?.NotifyAnnotationsVisualChanged();
        }
    }

    [RelayCommand]
    public void SetStampPreset(string stampText)
    {
        if (string.IsNullOrWhiteSpace(stampText))
        {
            return;
        }

        ActiveStampText = stampText.ToUpperInvariant();
        ActiveColor = ActiveStampText switch
        {
            "APPROVED" => PdfColor.Green,
            "CONFIDENTIAL" or "REJECTED" => PdfColor.Red,
            "DRAFT" => PdfColor.Blue,
            "REVIEWED" => PdfColor.Purple,
            "FINAL" => PdfColor.Black,
            _ => ActiveColor
        };

        if (SelectedAnnotation is { Type: AnnotationTool.Stamp })
        {
            SelectedAnnotation.Text = ActiveStampText;
            SelectedAnnotation.Color = ActiveColor;
            SelectedAnnotationText = ActiveStampText;
            HasUnsavedChanges = true;
            SelectedAnnotationPage?.NotifyAnnotationsVisualChanged();
            RebuildAnnotationList();
        }

        StatusMessage = $"Stamp set to '{ActiveStampText}' — click anywhere on the PDF to stamp.";
    }

    public void SelectAnnotation(PdfAnnotation? annotation, PdfPageViewModel? page)
    {
        SelectedAnnotationPage = page;
        SelectedAnnotation = annotation;

        if (annotation is not null)
        {
            ActiveColor = annotation.Color;
            ActiveStrokeWidth = annotation.StrokeWidth;
            ActiveOpacity = annotation.Opacity;
            ActiveFontSize = annotation.FontSize;
            ActiveIsBold = annotation.IsBold;
            ActiveIsItalic = annotation.IsItalic;
            ActiveIsUnderline = annotation.IsUnderline;
        }
    }

    public void AddAnnotationWithUndo(PdfPageViewModel page, PdfAnnotation annotation)
    {
        History.Execute(new DelegateCommandAction(
            $"Add {annotation.Type}",
            execute: () =>
            {
                if (!page.Annotations.Contains(annotation))
                {
                    page.Annotations.Add(annotation);
                }

                HasUnsavedChanges = true;
                page.NotifyAnnotationsVisualChanged();
                RebuildAnnotationList();
                StatusMessage = $"Added {annotation.Type} on page {page.PageNumber}";
            },
            undo: () =>
            {
                page.Annotations.Remove(annotation);
                if (ReferenceEquals(SelectedAnnotation, annotation))
                {
                    SelectAnnotation(null, null);
                }

                HasUnsavedChanges = true;
                page.NotifyAnnotationsVisualChanged();
                RebuildAnnotationList();
                StatusMessage = $"Undid {annotation.Type}";
            }));
    }

    public void RecordAnnotationMoveWithUndo(
        PdfPageViewModel page,
        PdfAnnotation annotation,
        Rect2D oldBounds,
        List<Point2D> oldPoints,
        Rect2D newBounds,
        List<Point2D> newPoints)
    {
        History.Execute(new DelegateCommandAction(
            $"Move {annotation.Type}",
            execute: () =>
            {
                annotation.PdfBounds = newBounds;
                annotation.PdfPoints.Clear();
                annotation.PdfPoints.AddRange(newPoints);
                HasUnsavedChanges = true;
                page.NotifyAnnotationsVisualChanged();
            },
            undo: () =>
            {
                annotation.PdfBounds = oldBounds;
                annotation.PdfPoints.Clear();
                annotation.PdfPoints.AddRange(oldPoints);
                HasUnsavedChanges = true;
                page.NotifyAnnotationsVisualChanged();
            }));
    }

    [RelayCommand]
    public void DeleteSelectedAnnotation()
    {
        if (SelectedAnnotation is null || SelectedAnnotationPage is null)
        {
            return;
        }

        DeleteAnnotationWithUndo(SelectedAnnotationPage, SelectedAnnotation);
    }

    public void DeleteAnnotationWithUndo(PdfPageViewModel page, PdfAnnotation target)
    {
        if (!page.Annotations.Contains(target))
        {
            return;
        }

        if (ReferenceEquals(InlineEditingAnnotation, target))
        {
            page.HasInlineTextBoxEditor = false;
            page.HasInlineStickyNoteEditor = false;
            InlineEditingAnnotation = null;
            _inlineEditingPage = null;
        }

        History.Execute(new DelegateCommandAction(
            $"Delete {target.Type}",
            execute: () =>
            {
                page.Annotations.Remove(target);
                if (ReferenceEquals(SelectedAnnotation, target))
                {
                    SelectAnnotation(null, null);
                }

                page.HasStickyHoverPreview = false;
                HasUnsavedChanges = true;
                page.NotifyAnnotationsVisualChanged();
                RebuildAnnotationList();
                StatusMessage = $"Deleted {target.Type}";
            },
            undo: () =>
            {
                if (!page.Annotations.Contains(target))
                {
                    page.Annotations.Add(target);
                }

                HasUnsavedChanges = true;
                page.NotifyAnnotationsVisualChanged();
                RebuildAnnotationList();
            }));
    }

    public void InsertImageOnCurrentPage(string imagePath)
    {
        if (Pages.Count == 0)
        {
            return;
        }

        var page = Pages[Math.Clamp(CurrentPage - 1, 0, Pages.Count - 1)];
        var (pixels, pxW, pxH) = ImageLoaderService.LoadImageAsBgra(imagePath);

        const double targetWidthPt = 200.0;
        var aspect = pxH / Math.Max(1.0, (double)pxW);
        var targetHeightPt = targetWidthPt * aspect;
        var x = Math.Max(36, (page.PageSize.WidthPoints - targetWidthPt) / 2.0);
        var y = Math.Max(36, (page.PageSize.HeightPoints - targetHeightPt) / 2.0);

        var imgAnnot = new PdfAnnotation
        {
            Type = AnnotationTool.Image,
            PdfBounds = new Rect2D(x, y, targetWidthPt, targetHeightPt),
            Text = Path.GetFileName(imagePath),
            ImageBgraPixels = pixels,
            ImagePixelWidth = pxW,
            ImagePixelHeight = pxH
        };

        AddAnnotationWithUndo(page, imgAnnot);
        SelectAnnotation(imgAnnot, page);
        ActiveTool = AnnotationTool.Select;
    }

    public void PlaceSignatureOnCurrentPage(byte[] bgraPixels, int pxW, int pxH, string displayName)
    {
        if (Pages.Count == 0)
        {
            return;
        }

        var page = Pages[Math.Clamp(CurrentPage - 1, 0, Pages.Count - 1)];
        const double targetWidthPt = 170.0;
        var aspect = pxH / Math.Max(1.0, (double)pxW);
        var targetHeightPt = Math.Clamp(targetWidthPt * aspect, 36.0, 120.0);

        // Place right in the currently visible center of this page so the user sees it immediately!
        var pageTopOffset = ComputePageOffsetY(page.PageIndex);
        var visibleCenterYCanvas = Math.Clamp(
            (_lastScrollOffsetY - pageTopOffset) + (_lastViewportHeight * 0.42),
            40.0,
            Math.Max(40.0, page.DisplayHeight - 40.0));
        var centerPdf = _coordinateMapper.CanvasToPdf(
            new Point2D(page.DisplayWidth * 0.5, visibleCenterYCanvas),
            page.PageSize,
            ZoomLevel);

        var x = Math.Clamp(centerPdf.X - targetWidthPt / 2.0, 24, Math.Max(24, page.PageSize.WidthPoints - targetWidthPt - 24));
        var y = Math.Clamp(centerPdf.Y - targetHeightPt / 2.0, 24, Math.Max(24, page.PageSize.HeightPoints - targetHeightPt - 24));

        var sigAnnot = new PdfAnnotation
        {
            Type = AnnotationTool.Image,
            PdfBounds = new Rect2D(x, y, targetWidthPt, targetHeightPt),
            Text = $"Signature: {displayName}",
            ImageBgraPixels = bgraPixels,
            ImagePixelWidth = pxW,
            ImagePixelHeight = pxH
        };

        AddAnnotationWithUndo(page, sigAnnot);
        SelectAnnotation(sigAnnot, page);
        ActiveTool = AnnotationTool.Select;
        page.NotifyAnnotationsVisualChanged();
        AnnotationVisualsChanged?.Invoke();
        StatusMessage = $"Placed signature '{displayName}' on page {page.PageNumber} — drag to reposition.";
    }

    [RelayCommand]
    public void Undo()
    {
        if (History.Undo())
        {
            AnnotationVisualsChanged?.Invoke();
        }
    }

    [RelayCommand]
    public void Redo()
    {
        if (History.Redo())
        {
            AnnotationVisualsChanged?.Invoke();
        }
    }

    private void RebuildAnnotationList()
    {
        AllAnnotations.Clear();
        foreach (var page in Pages)
        {
            foreach (var annot in page.Annotations)
            {
                var preview = !string.IsNullOrWhiteSpace(annot.Text)
                    ? annot.Text
                    : $"{annot.Type} ({annot.Color.ToHex()})";
                AllAnnotations.Add(new AnnotationListItem(
                    annot,
                    page,
                    $"Page {page.PageNumber} • {annot.Type}",
                    preview));
            }
        }

        OnPropertyChanged(nameof(HasAnnotations));
    }

    public DocumentOverlayOptions? BuildOverlayOptions()
    {
        var opts = new DocumentOverlayOptions(
            HeaderText: string.IsNullOrWhiteSpace(HeaderText) ? null : HeaderText,
            FooterText: string.IsNullOrWhiteSpace(FooterText) ? null : FooterText,
            IncludePageNumbers: IncludePageNumbers,
            WatermarkText: string.IsNullOrWhiteSpace(WatermarkText) ? null : WatermarkText,
            WatermarkOpacity: WatermarkOpacity);

        return opts.HasAnyOverlay ? opts : null;
    }

    // ── Viewport, Page Management, Save/Export/Print ──────────────────────────

    public void UpdateViewportMetrics(double scrollOffsetY, double viewportWidth, double viewportHeight)
    {
        _lastScrollOffsetY = Math.Max(0, scrollOffsetY);
        if (viewportWidth > 50)
        {
            _lastViewportWidth = viewportWidth;
        }

        if (viewportHeight > 50)
        {
            _lastViewportHeight = viewportHeight;
        }

        if (ViewMode == PdfViewMode.Continuous && Pages.Count > 0)
        {
            var topPage = FindPageIndexAtOffset(_lastScrollOffsetY + _lastViewportHeight * 0.25);
            CurrentPage = topPage + 1;
        }

        _ = RenderVisibleRangeAsync();
    }

    public async Task SetInvertColorsAsync(bool invert)
    {
        if (InvertPageColors == invert)
        {
            return;
        }

        InvertPageColors = invert;
        InvalidateRenderedBitmaps();
        await RenderVisibleRangeAsync();
    }

    [RelayCommand]
    public Task RotateCurrentPageCwAsync() => RotateCurrentPageAsync(PageRotation.Rotate90);

    [RelayCommand]
    public Task RotateCurrentPageCcwAsync() => RotateCurrentPageAsync(PageRotation.Rotate270);

    [RelayCommand]
    public Task RotateCurrentPage180Async() => RotateCurrentPageAsync(PageRotation.Rotate180);

    public async Task RotateCurrentPageAsync(PageRotation delta)
    {
        if (Pages.Count == 0)
        {
            return;
        }

        var idx = Math.Clamp(CurrentPage - 1, 0, Pages.Count - 1);
        var page = Pages[idx];
        var oldRotation = page.PageSize.Rotation;
        var newRotation = (PageRotation)(((int)oldRotation + (int)delta) % 360);

        History.Execute(new DelegateCommandAction(
            $"Rotate page {page.PageNumber}",
            execute: () => ApplyPageRotation(page, newRotation),
            undo: () => ApplyPageRotation(page, oldRotation)));

        await RenderVisibleRangeAsync();
    }

    private void ApplyPageRotation(PdfPageViewModel page, PageRotation rotation)
    {
        page.PageSize = page.PageSize with { Rotation = rotation };
        var canvasSize = _coordinateMapper.GetCanvasSize(page.PageSize, ZoomLevel);
        page.DisplayWidth = canvasSize.Width;
        page.DisplayHeight = canvasSize.Height;

        _bitmapCache.Remove(page.CacheId);
        page.ClearImageReference();
        page.InvalidateThumbnail();
        HasUnsavedChanges = true;
        StatusMessage = $"Rotated page {page.PageNumber} to {(int)rotation}° (unsaved)";
        _ = RenderVisibleRangeAsync();
    }

    [RelayCommand]
    public async Task DeleteCurrentPageAsync()
    {
        if (Pages.Count <= 1)
        {
            StatusMessage = "Cannot delete the last remaining page.";
            return;
        }

        var idx = Math.Clamp(CurrentPage - 1, 0, Pages.Count - 1);
        var page = Pages[idx];

        History.Execute(new DelegateCommandAction(
            $"Delete page {idx + 1}",
            execute: () =>
            {
                Pages.RemoveAt(idx);
                ReindexPages();
                PageCount = Pages.Count;
                CurrentPage = Math.Clamp(idx + 1, 1, Pages.Count);
                HasUnsavedChanges = true;
                RebuildDisplayedPages();
                RebuildAnnotationList();
                StatusMessage = $"Deleted page {idx + 1} ({PageCount} pages remaining, unsaved)";
            },
            undo: () =>
            {
                Pages.Insert(Math.Clamp(idx, 0, Pages.Count), page);
                ReindexPages();
                PageCount = Pages.Count;
                CurrentPage = idx + 1;
                HasUnsavedChanges = true;
                RebuildDisplayedPages();
                RebuildAnnotationList();
                _ = RenderVisibleRangeAsync();
            }));

        await RenderVisibleRangeAsync();
    }

    [RelayCommand]
    public async Task InsertBlankPageAfterCurrentAsync()
    {
        var insertAt = Pages.Count > 0 ? Math.Clamp(CurrentPage, 0, Pages.Count) : 0;
        var referenceSize = Pages.Count > 0
            ? Pages[Math.Clamp(CurrentPage - 1, 0, Pages.Count - 1)].PageSize with { Rotation = PageRotation.Rotate0 }
            : new PdfPageSize(612, 792);

        var canvasSize = _coordinateMapper.GetCanvasSize(referenceSize, ZoomLevel);
        var blankVm = new PdfPageViewModel(insertAt, sourcePageIndex: null, referenceSize, canvasSize.Width, canvasSize.Height);

        History.Execute(new DelegateCommandAction(
            "Insert blank page",
            execute: () =>
            {
                Pages.Insert(Math.Clamp(insertAt, 0, Pages.Count), blankVm);
                ReindexPages();
                PageCount = Pages.Count;
                HasUnsavedChanges = true;
                RebuildDisplayedPages();
                StatusMessage = $"Inserted blank page at page {insertAt + 1} (unsaved)";
            },
            undo: () =>
            {
                Pages.Remove(blankVm);
                ReindexPages();
                PageCount = Pages.Count;
                CurrentPage = Math.Clamp(CurrentPage, 1, Math.Max(1, Pages.Count));
                HasUnsavedChanges = true;
                RebuildDisplayedPages();
            }));

        await JumpToPageAsync(insertAt);
    }

    [RelayCommand]
    public Task MoveCurrentPageUpAsync()
    {
        var idx = Math.Clamp(CurrentPage - 1, 0, Pages.Count - 1);
        return idx > 0 ? MovePageAsync(idx, idx - 1) : Task.CompletedTask;
    }

    [RelayCommand]
    public Task MoveCurrentPageDownAsync()
    {
        var idx = Math.Clamp(CurrentPage - 1, 0, Pages.Count - 1);
        return idx < Pages.Count - 1 ? MovePageAsync(idx, idx + 1) : Task.CompletedTask;
    }

    public async Task MovePageAsync(int fromIndex, int toIndex)
    {
        if (fromIndex < 0 || fromIndex >= Pages.Count || toIndex < 0 || toIndex >= Pages.Count || fromIndex == toIndex)
        {
            return;
        }

        History.Execute(new DelegateCommandAction(
            $"Move page {fromIndex + 1} to {toIndex + 1}",
            execute: () =>
            {
                Pages.Move(fromIndex, toIndex);
                ReindexPages();
                CurrentPage = toIndex + 1;
                HasUnsavedChanges = true;
                RebuildDisplayedPages();
                RebuildAnnotationList();
                StatusMessage = $"Moved page {fromIndex + 1} → {toIndex + 1} (unsaved)";
            },
            undo: () =>
            {
                Pages.Move(toIndex, fromIndex);
                ReindexPages();
                CurrentPage = fromIndex + 1;
                HasUnsavedChanges = true;
                RebuildDisplayedPages();
                RebuildAnnotationList();
            }));

        await RenderVisibleRangeAsync();
    }

    public IReadOnlyList<PagePlanEntry> BuildPagePlan() =>
        Pages.Select(p =>
        {
            var edits = p.EditableObjects
                .Select(o => o.ToPageObjectEdit())
                .Where(e => e is not null)
                .Cast<PageObjectEdit>()
                .ToList();

            return new PagePlanEntry(
                SourcePageIndex: p.SourcePageIndex,
                AddedRotation: p.PageSize.Rotation,
                BlankWidthPoints: p.PageSize.WidthPoints,
                BlankHeightPoints: p.PageSize.HeightPoints,
                Annotations: p.Annotations.Count > 0 ? p.Annotations.ToList() : null,
                FormFields: p.FormFields.Count > 0 ? p.FormFields.Select(f => f.ToModel()).ToList() : null,
                FlattenForms: FlattenFormsOnSave,
                ObjectEdits: edits.Count > 0 ? edits : null,
                OcrOverlay: p.PendingOcrOverlay);
        }).ToList();

    public Task SaveAsync() => SaveAsAsync(FilePath);

    public async Task SaveAsAsync(string outputPath)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            return;
        }

        ErrorMessage = null;
        IsLoading = true;
        StatusMessage = $"Saving {Path.GetFileName(outputPath)}...";

        try
        {
            var plan = BuildPagePlan();
            var overlays = BuildOverlayOptions();
            var previousPage = CurrentPage;
            var sourcePath = FilePath;

            var isOverwriteSelf = string.Equals(
                Path.GetFullPath(sourcePath),
                Path.GetFullPath(outputPath),
                StringComparison.OrdinalIgnoreCase);

            if (isOverwriteSelf)
            {
                _renderCts?.Cancel();
                _renderer.CloseDocument();
            }

            await _editor.SaveWithPagePlanAsync(sourcePath, plan, outputPath, password: null, overlayOptions: overlays);

            // Reset document-wide overlay inputs once baked into the saved PDF
            HeaderText = string.Empty;
            FooterText = string.Empty;
            IncludePageNumbers = false;
            WatermarkText = string.Empty;

            await LoadAsync(outputPath);
            await JumpToPageAsync(Math.Clamp(previousPage - 1, 0, Math.Max(0, PageCount - 1)));
            StatusMessage = $"Saved {Path.GetFileName(outputPath)} (watermark-free)";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            StatusMessage = "Failed to save PDF.";
            throw;
        }
        finally
        {
            IsLoading = false;
        }
    }

    public async Task ExtractPagesAsync(string rangeExpression, string outputPath)
    {
        ErrorMessage = null;
        var indices = PageRangeParser.Parse(rangeExpression, PageCount);
        var plan = indices.Select(i =>
        {
            var p = Pages[i];
            return new PagePlanEntry(
                p.SourcePageIndex,
                p.PageSize.Rotation,
                p.PageSize.WidthPoints,
                p.PageSize.HeightPoints,
                p.Annotations.Count > 0 ? p.Annotations.ToList() : null);
        }).ToList();

        IsLoading = true;
        StatusMessage = $"Extracting {plan.Count} {(plan.Count == 1 ? "page" : "pages")}...";

        try
        {
            await _editor.SaveWithPagePlanAsync(FilePath, plan, outputPath);
            StatusMessage = $"Extracted {plan.Count} {(plan.Count == 1 ? "page" : "pages")} to {Path.GetFileName(outputPath)}";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            StatusMessage = "Failed to extract pages.";
            throw;
        }
        finally
        {
            IsLoading = false;
        }
    }

    public async Task ExportCurrentPageAsImageAsync(string outputPath, PageImageExportFormat format, double dpi = 150.0)
    {
        if (Pages.Count == 0)
        {
            return;
        }

        var page = Pages[Math.Clamp(CurrentPage - 1, 0, Pages.Count - 1)];
        IsLoading = true;
        StatusMessage = $"Exporting page {page.PageNumber} as {format}...";

        try
        {
            var rendered = await RenderSinglePageForExportAsync(page, dpi);
            await Task.Run(() => ImageExportService.SaveRenderedPage(rendered, outputPath, format));
            StatusMessage = $"Exported page {page.PageNumber} to {Path.GetFileName(outputPath)}";
        }
        finally
        {
            IsLoading = false;
        }
    }

    public async Task ExportAllPagesAsImagesAsync(string outputFolder, PageImageExportFormat format, double dpi = 150.0)
    {
        if (Pages.Count == 0)
        {
            return;
        }

        Directory.CreateDirectory(outputFolder);
        var ext = format == PageImageExportFormat.Jpeg ? "jpg" : "png";
        var baseName = Path.GetFileNameWithoutExtension(FileName);

        IsLoading = true;
        try
        {
            for (var i = 0; i < Pages.Count; i++)
            {
                var page = Pages[i];
                StatusMessage = $"Exporting page {i + 1} of {Pages.Count} as {format}...";
                var rendered = await RenderSinglePageForExportAsync(page, dpi);
                var filePath = Path.Combine(outputFolder, $"{baseName}_page_{i + 1:D3}.{ext}");
                await Task.Run(() => ImageExportService.SaveRenderedPage(rendered, filePath, format));
            }

            StatusMessage = $"Exported {Pages.Count} pages to {outputFolder}";
        }
        finally
        {
            IsLoading = false;
        }
    }

    public async Task<RenderedPrintPage?> RenderPageForPrintPreviewAsync(int pageIndex, bool grayscale)
    {
        if (pageIndex < 0 || pageIndex >= Pages.Count)
        {
            return null;
        }

        var pageVm = Pages[pageIndex];
        if (pageVm.SourcePageIndex is not { } srcIdx)
        {
            return null;
        }

        var previewW = Math.Max(64, (int)Math.Round(pageVm.PageSize.WidthPoints * 110.0 / 72.0));
        var previewH = Math.Max(64, (int)Math.Round(pageVm.PageSize.HeightPoints * 110.0 / 72.0));
        var rendered = await _renderer.RenderPageAsync(srcIdx, previewW, previewH, pageVm.PageSize.Rotation);
        var pixels = grayscale ? PrintService.ConvertToGrayscale(rendered.BgraPixels) : rendered.BgraPixels;
        return new RenderedPrintPage(pixels, rendered.Width, rendered.Height, pageVm.PageSize.WidthPoints, pageVm.PageSize.HeightPoints);
    }

    public async Task PrintWithOptionsAsync(PrintJobOptions options)
    {
        if (string.IsNullOrWhiteSpace(FilePath) || options.PageIndices.Count == 0)
        {
            return;
        }

        ErrorMessage = null;
        IsLoading = true;
        StatusMessage = $"Preparing {options.PageIndices.Count} page(s) for '{options.PrinterName}'...";

        try
        {
            if (OperatingSystem.IsWindows())
            {
                var renderedPages = new List<RenderedPrintPage>(options.PageIndices.Count);
                foreach (var pageIdx in options.PageIndices)
                {
                    if (pageIdx < 0 || pageIdx >= Pages.Count) continue;
                    var pageVm = Pages[pageIdx];
                    if (pageVm.SourcePageIndex is not { } srcIdx) continue;

                    var printW = Math.Max(100, (int)Math.Round(pageVm.PageSize.WidthPoints * 300.0 / 72.0));
                    var printH = Math.Max(100, (int)Math.Round(pageVm.PageSize.HeightPoints * 300.0 / 72.0));
                    var rendered = await _renderer.RenderPageAsync(
                        srcIdx,
                        printW,
                        printH,
                        pageVm.PageSize.Rotation);

                    renderedPages.Add(new RenderedPrintPage(
                        rendered.BgraPixels,
                        rendered.Width,
                        rendered.Height,
                        pageVm.PageSize.WidthPoints,
                        pageVm.PageSize.HeightPoints));
                }

                await Task.Run(() => PrintService.PrintRenderedPagesWindows(FileName, renderedPages, options));
                StatusMessage = $"Sent {renderedPages.Count} page(s) × {options.Copies} to '{options.PrinterName}'.";
            }
            else
            {
                await PrintAsync();
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Printing failed: {ex.Message}";
            StatusMessage = "Printing failed.";
        }
        finally
        {
            IsLoading = false;
        }
    }

    public async Task PrintAsync()
    {
        if (string.IsNullOrWhiteSpace(FilePath))
        {
            return;
        }

        ErrorMessage = null;
        try
        {
            var pathToPrint = FilePath;
            if (HasUnsavedChanges)
            {
                var tempPrintPdf = Path.Combine(Path.GetTempPath(), $"PDFDesk_Print_{Guid.NewGuid():N}.pdf");
                await _editor.SaveWithPagePlanAsync(FilePath, BuildPagePlan(), tempPrintPdf, overlayOptions: BuildOverlayOptions());
                pathToPrint = tempPrintPdf;
            }

            var printResult = PrintService.PrintPdfFile(pathToPrint);
            StatusMessage = $"{FileName}: {printResult}";
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Printing failed: {ex.Message}";
            StatusMessage = "Printing failed.";
        }
    }

    // ── Phase 8: Privacy, Security & Optimization ─────────────────────────────

    public async Task ScrubMetadataAsync(string outputPath)
    {
        ErrorMessage = null;
        IsLoading = true;
        StatusMessage = "Scrubbing metadata (Author, Title, Creator, Timestamps, XMP)...";

        try
        {
            await _editor.ScrubMetadataAsync(FilePath, outputPath);
            StatusMessage = $"Metadata scrubbed cleanly into {Path.GetFileName(outputPath)}";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            StatusMessage = "Metadata scrubbing failed.";
            throw;
        }
        finally
        {
            IsLoading = false;
        }
    }

    public async Task OptimizeAsync(string outputPath)
    {
        ErrorMessage = null;
        IsLoading = true;
        StatusMessage = "Optimizing PDF file size...";

        try
        {
            var result = await _editor.OptimizeAsync(FilePath, outputPath);
            var origKb = result.OriginalBytes / 1024.0;
            var optKb = result.OptimizedBytes / 1024.0;
            StatusMessage = $"Optimized {Path.GetFileName(outputPath)}: {origKb:F1} KB → {optKb:F1} KB ({result.ReductionPercent:F1}% saved)";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            StatusMessage = "PDF optimization failed.";
            throw;
        }
        finally
        {
            IsLoading = false;
        }
    }

    public async Task EncryptAsync(string outputPath, PdfSecurityOptions options)
    {
        ErrorMessage = null;
        IsLoading = true;
        StatusMessage = "Encrypting PDF with AES-256...";

        try
        {
            await _editor.EncryptAsync(FilePath, outputPath, options);
            StatusMessage = $"Encrypted {Path.GetFileName(outputPath)} with AES-256.";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            StatusMessage = "PDF encryption failed.";
            throw;
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand] public Task ZoomInAsync() => SetZoomAsync(ZoomLevel + ZoomStep);
    [RelayCommand] public Task ZoomOutAsync() => SetZoomAsync(ZoomLevel - ZoomStep);
    [RelayCommand] public Task ResetZoomAsync() => SetZoomAsync(1.0);

    [RelayCommand]
    public Task FitToWidthAsync()
    {
        if (Pages.Count == 0)
        {
            return Task.CompletedTask;
        }

        var page = Pages[Math.Clamp(CurrentPage - 1, 0, Pages.Count - 1)];
        var baseWidth = _coordinateMapper.GetCanvasSize(page.PageSize, zoom: 1.0).Width;
        var availableWidth = Math.Max(200, _lastViewportWidth - ViewportPadding);
        if (ViewMode == PdfViewMode.TwoPageSpread)
        {
            availableWidth = (availableWidth - 16) / 2.0;
        }

        return SetZoomAsync(availableWidth / baseWidth);
    }

    [RelayCommand]
    public Task FitToPageAsync()
    {
        if (Pages.Count == 0)
        {
            return Task.CompletedTask;
        }

        var page = Pages[Math.Clamp(CurrentPage - 1, 0, Pages.Count - 1)];
        var baseSize = _coordinateMapper.GetCanvasSize(page.PageSize, zoom: 1.0);
        var availableWidth = Math.Max(200, _lastViewportWidth - ViewportPadding);
        var availableHeight = Math.Max(200, _lastViewportHeight - ViewportPadding);
        if (ViewMode == PdfViewMode.TwoPageSpread)
        {
            availableWidth = (availableWidth - 16) / 2.0;
        }

        return SetZoomAsync(Math.Min(availableWidth / baseSize.Width, availableHeight / baseSize.Height));
    }

    public async Task SetZoomAsync(double targetZoom)
    {
        var clamped = Math.Clamp(Math.Round(targetZoom, 2), MinZoom, MaxZoom);
        if (Math.Abs(clamped - ZoomLevel) < 0.005)
        {
            return;
        }

        ZoomLevel = clamped;
        foreach (var page in Pages)
        {
            var canvasSize = _coordinateMapper.GetCanvasSize(page.PageSize, ZoomLevel);
            page.DisplayWidth = canvasSize.Width;
            page.DisplayHeight = canvasSize.Height;

            foreach (var field in page.FormFields)
            {
                field.UpdateCanvasBounds(_coordinateMapper.PdfRectToCanvas(field.PdfBounds, page.PageSize, ZoomLevel));
            }

            foreach (var obj in page.EditableObjects)
            {
                var movedPdf = new Rect2D(
                    obj.OriginalPdfBounds.X + obj.DeltaX,
                    obj.OriginalPdfBounds.Y + obj.DeltaY,
                    obj.OriginalPdfBounds.Width * obj.ScaleX,
                    obj.OriginalPdfBounds.Height * obj.ScaleY);
                obj.UpdateCanvasBounds(
                    _coordinateMapper.PdfRectToCanvas(movedPdf, page.PageSize, ZoomLevel),
                    _coordinateMapper.PdfRectToCanvas(obj.OriginalPdfBounds, page.PageSize, ZoomLevel),
                    ZoomLevel);
            }
        }

        RebuildSearchHighlights();
        InvalidateRenderedBitmaps();
        AnnotationVisualsChanged?.Invoke();
        await RenderVisibleRangeAsync();
    }

    public async Task SetViewModeAsync(PdfViewMode mode)
    {
        if (ViewMode == mode)
        {
            return;
        }

        ViewMode = mode;
        RebuildDisplayedPages();
        if (mode == PdfViewMode.TwoPageSpread && Pages.Count > 0)
        {
            await FitToWidthAsync();
        }
        else
        {
            await RenderVisibleRangeAsync();
        }
    }

    [RelayCommand]
    public Task NextPageAsync()
    {
        if (PageCount == 0)
        {
            return Task.CompletedTask;
        }

        var step = ViewMode == PdfViewMode.TwoPageSpread ? 2 : 1;
        return JumpToPageAsync(Math.Min(PageCount - 1, (CurrentPage - 1) + step));
    }

    [RelayCommand]
    public Task PreviousPageAsync()
    {
        if (PageCount == 0)
        {
            return Task.CompletedTask;
        }

        var step = ViewMode == PdfViewMode.TwoPageSpread ? 2 : 1;
        return JumpToPageAsync(Math.Max(0, (CurrentPage - 1) - step));
    }

    public async Task JumpToPageAsync(int pageIndex)
    {
        if (Pages.Count == 0)
        {
            return;
        }

        var clamped = Math.Clamp(pageIndex, 0, Pages.Count - 1);
        CurrentPage = clamped + 1;

        if (ViewMode == PdfViewMode.Continuous)
        {
            var offsetY = ComputePageOffsetY(clamped);
            _lastScrollOffsetY = offsetY;
            ScrollOffsetRequested?.Invoke(offsetY);
        }
        else
        {
            RebuildDisplayedPages();
            ScrollOffsetRequested?.Invoke(0);
        }

        await RenderVisibleRangeAsync();
    }

    [RelayCommand] public void OpenSearch() => IsSearchOpen = true;

    [RelayCommand]
    public void CloseSearch()
    {
        IsSearchOpen = false;
        _searchCts?.Cancel();
        _searchMatches = [];
        ActiveSearchMatchIndex = -1;
        SearchStatusText = string.Empty;
        ClearAllSearchHighlights();
    }

    [RelayCommand]
    public async Task ExecuteSearchAsync()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        var token = _searchCts.Token;

        if (string.IsNullOrWhiteSpace(SearchQuery))
        {
            _searchMatches = [];
            ActiveSearchMatchIndex = -1;
            SearchStatusText = string.Empty;
            ClearAllSearchHighlights();
            return;
        }

        SearchStatusText = "Searching...";

        try
        {
            var matches = await _renderer.SearchTextAsync(SearchQuery, SearchMatchCase, token);
            if (token.IsCancellationRequested)
            {
                return;
            }

            _searchMatches = matches;
            if (matches.Count == 0)
            {
                ActiveSearchMatchIndex = -1;
                SearchStatusText = "No matches";
                ClearAllSearchHighlights();
                return;
            }

            ActiveSearchMatchIndex = 0;
            SearchStatusText = $"1 of {matches.Count}";
            RebuildSearchHighlights();
            await JumpToSourcePageAsync(matches[0].PageIndex);
        }
        catch (OperationCanceledException)
        {
        }
    }

    [RelayCommand]
    public async Task NextSearchMatchAsync()
    {
        if (_searchMatches.Count == 0)
        {
            return;
        }

        ActiveSearchMatchIndex = (ActiveSearchMatchIndex + 1) % _searchMatches.Count;
        SearchStatusText = $"{ActiveSearchMatchIndex + 1} of {_searchMatches.Count}";
        RebuildSearchHighlights();
        await JumpToSourcePageAsync(_searchMatches[ActiveSearchMatchIndex].PageIndex);
    }

    [RelayCommand]
    public async Task PreviousSearchMatchAsync()
    {
        if (_searchMatches.Count == 0)
        {
            return;
        }

        ActiveSearchMatchIndex = (ActiveSearchMatchIndex - 1 + _searchMatches.Count) % _searchMatches.Count;
        SearchStatusText = $"{ActiveSearchMatchIndex + 1} of {_searchMatches.Count}";
        RebuildSearchHighlights();
        await JumpToSourcePageAsync(_searchMatches[ActiveSearchMatchIndex].PageIndex);
    }

    private Task JumpToSourcePageAsync(int sourcePageIndex)
    {
        var matchPage = Pages.FirstOrDefault(p => p.SourcePageIndex == sourcePageIndex);
        return matchPage is not null ? JumpToPageAsync(matchPage.PageIndex) : Task.CompletedTask;
    }

    private void ReindexPages()
    {
        for (var i = 0; i < Pages.Count; i++)
        {
            Pages[i].PageIndex = i;
        }
    }

    private void RebuildDisplayedPages()
    {
        DisplayedPages.Clear();
        if (Pages.Count == 0)
        {
            return;
        }

        switch (ViewMode)
        {
            case PdfViewMode.Continuous:
                foreach (var p in Pages)
                {
                    DisplayedPages.Add(p);
                }
                break;

            case PdfViewMode.SinglePage:
                var singleIndex = Math.Clamp(CurrentPage - 1, 0, Pages.Count - 1);
                DisplayedPages.Add(Pages[singleIndex]);
                break;

            case PdfViewMode.TwoPageSpread:
                foreach (var p in Pages)
                {
                    DisplayedPages.Add(p);
                }
                break;
        }
    }

    private async Task<RenderedPageBitmap> RenderSinglePageForExportAsync(PdfPageViewModel pageVm, double dpi)
    {
        var (pxW, pxH) = _coordinateMapper.GetPixelSize(pageVm.PageSize, zoom: 1.0, dpi: dpi);
        if (pageVm.IsBlankPage)
        {
            return CreateBlankBitmap(pxW, pxH);
        }

        return await _renderer.RenderPageAsync(pageVm.SourcePageIndex!.Value, pxW, pxH, pageVm.PageSize.Rotation);
    }

    private async Task RenderVisibleRangeAsync()
    {
        if (_disposed || Pages.Count == 0)
        {
            return;
        }

        var (startIdx, endIdx) = GetTargetRenderRange();
        var generation = _renderGeneration;

        _renderCts?.Cancel();
        _renderCts?.Dispose();
        var cts = new CancellationTokenSource();
        _renderCts = cts;
        var token = cts.Token;

        try
        {
            for (var i = startIdx; i <= endIdx; i++)
            {
                token.ThrowIfCancellationRequested();

                var pageVm = Pages[i];
                if (pageVm.RenderedGeneration == generation && pageVm.Image is not null)
                {
                    continue;
                }

                var (pxW, pxH) = _coordinateMapper.GetPixelSize(pageVm.PageSize, ZoomLevel);
                var rendered = pageVm.IsBlankPage
                    ? CreateBlankBitmap(pxW, pxH)
                    : await _renderer.RenderPageAsync(
                        pageVm.SourcePageIndex!.Value,
                        pxW,
                        pxH,
                        pageVm.PageSize.Rotation,
                        token);

                token.ThrowIfCancellationRequested();

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (_disposed || token.IsCancellationRequested || generation != _renderGeneration)
                    {
                        return;
                    }

                    var bitmap = BitmapConverter.ToWriteableBitmap(rendered, InvertPageColors);
                    pageVm.SetImage(bitmap, generation);
                    _bitmapCache.Set(pageVm.CacheId, bitmap);
                });

                // Lazily load interactive AcroForm fields for this page once
                if (!pageVm.FormFieldsLoaded && !pageVm.IsBlankPage)
                {
                    var rawFields = await _renderer.GetFormFieldsAsync(pageVm.SourcePageIndex!.Value, token);
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (_disposed || token.IsCancellationRequested || pageVm.FormFieldsLoaded)
                        {
                            return;
                        }

                        pageVm.FormFieldsLoaded = true;
                        foreach (var raw in rawFields)
                        {
                            var rect = _coordinateMapper.PdfRectToCanvas(raw.PdfBounds, pageVm.PageSize, ZoomLevel);
                            pageVm.FormFields.Add(new FormFieldViewModel(raw, rect, () =>
                            {
                                HasUnsavedChanges = true;
                                StatusMessage = $"Updated form field '{raw.Name}' (unsaved)";
                            }));
                        }
                    });
                }
            }

            var thumbStart = Math.Max(0, startIdx - 4);
            var thumbEnd = Math.Min(Pages.Count - 1, endIdx + 8);
            for (var i = thumbStart; i <= thumbEnd; i++)
            {
                token.ThrowIfCancellationRequested();
                var pageVm = Pages[i];
                if (pageVm.ThumbnailLoaded)
                {
                    continue;
                }

                var canvasAt1 = _coordinateMapper.GetCanvasSize(pageVm.PageSize, zoom: 1.0);
                var aspect = canvasAt1.Height / Math.Max(1.0, canvasAt1.Width);
                var thumbH = Math.Max(1, (int)Math.Round(ThumbnailWidthPixels * aspect));

                var thumbRendered = pageVm.IsBlankPage
                    ? CreateBlankBitmap(ThumbnailWidthPixels, thumbH)
                    : await _renderer.RenderPageAsync(
                        pageVm.SourcePageIndex!.Value,
                        ThumbnailWidthPixels,
                        thumbH,
                        pageVm.PageSize.Rotation,
                        token);

                token.ThrowIfCancellationRequested();

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (!_disposed && !token.IsCancellationRequested)
                    {
                        pageVm.SetThumbnail(BitmapConverter.ToWriteableBitmap(thumbRendered, invertColors: false));
                    }
                });
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    private static RenderedPageBitmap CreateBlankBitmap(int width, int height)
    {
        var stride = width * 4;
        var pixels = new byte[stride * height];
        Array.Fill(pixels, (byte)255);
        return new RenderedPageBitmap(width, height, stride, pixels);
    }

    private (int StartIndex, int EndIndex) GetTargetRenderRange()
    {
        if (Pages.Count == 0)
        {
            return (0, -1);
        }

        if (ViewMode == PdfViewMode.SinglePage)
        {
            var first = DisplayedPages.Count > 0 ? DisplayedPages[0].PageIndex : 0;
            var last = DisplayedPages.Count > 0 ? DisplayedPages[^1].PageIndex : 0;
            return (first, last);
        }

        if (ViewMode == PdfViewMode.TwoPageSpread)
        {
            var firstSpread = FindPageIndexAtOffset(_lastScrollOffsetY);
            var lastSpread = FindPageIndexAtOffset(_lastScrollOffsetY + _lastViewportHeight);
            var startPair = Math.Max(0, firstSpread - 4);
            var endPair = Math.Min(Pages.Count - 1, lastSpread + 5);
            return (startPair, endPair);
        }

        var firstVisible = FindPageIndexAtOffset(_lastScrollOffsetY);
        var lastVisible = FindPageIndexAtOffset(_lastScrollOffsetY + _lastViewportHeight);

        var start = Math.Max(0, firstVisible - VirtualizationBufferPages);
        var end = Math.Min(Pages.Count - 1, lastVisible + VirtualizationBufferPages);
        return (start, end);
    }

    private int FindPageIndexAtOffset(double offsetY)
    {
        var y = 0.0;
        if (ViewMode == PdfViewMode.TwoPageSpread)
        {
            for (var i = 0; i < Pages.Count; i += 2)
            {
                var rowH = i + 1 < Pages.Count
                    ? Math.Max(Pages[i].DisplayHeight, Pages[i + 1].DisplayHeight)
                    : Pages[i].DisplayHeight;
                var blockHeight = rowH + PageVerticalSpacing;
                if (offsetY < y + blockHeight)
                {
                    return i;
                }

                y += blockHeight;
            }

            return Math.Max(0, Pages.Count - 1);
        }

        for (var i = 0; i < Pages.Count; i++)
        {
            var blockHeight = Pages[i].DisplayHeight + PageVerticalSpacing;
            if (offsetY < y + blockHeight)
            {
                return i;
            }

            y += blockHeight;
        }

        return Math.Max(0, Pages.Count - 1);
    }

    private double ComputePageOffsetY(int pageIndex)
    {
        var y = 0.0;
        if (ViewMode == PdfViewMode.TwoPageSpread)
        {
            var targetRow = pageIndex / 2;
            for (var row = 0; row < targetRow && row * 2 < Pages.Count; row++)
            {
                var idx = row * 2;
                var rowH = idx + 1 < Pages.Count
                    ? Math.Max(Pages[idx].DisplayHeight, Pages[idx + 1].DisplayHeight)
                    : Pages[idx].DisplayHeight;
                y += rowH + PageVerticalSpacing;
            }

            return y;
        }

        for (var i = 0; i < pageIndex && i < Pages.Count; i++)
        {
            y += Pages[i].DisplayHeight + PageVerticalSpacing;
        }

        return y;
    }

    private async Task LoadBookmarksAsync()
    {
        try
        {
            var bookmarks = await _renderer.GetBookmarksAsync();
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_disposed)
                {
                    return;
                }

                Bookmarks.Clear();
                foreach (var item in bookmarks)
                {
                    Bookmarks.Add(item);
                }

                OnPropertyChanged(nameof(HasBookmarks));
            });
        }
        catch
        {
        }
    }

    private void RebuildSearchHighlights()
    {
        ClearAllSearchHighlights();
        if (_searchMatches.Count == 0)
        {
            return;
        }

        for (var i = 0; i < _searchMatches.Count; i++)
        {
            var match = _searchMatches[i];
            var pageVm = Pages.FirstOrDefault(p => p.SourcePageIndex == match.PageIndex);
            if (pageVm is null)
            {
                continue;
            }

            var isActive = i == ActiveSearchMatchIndex;
            foreach (var pdfRect in match.PdfRects)
            {
                var canvasRect = _coordinateMapper.PdfRectToCanvas(pdfRect, pageVm.PageSize, ZoomLevel);
                pageVm.SearchHighlights.Add(new SearchHighlightRect(
                    canvasRect.X,
                    canvasRect.Y,
                    canvasRect.Width,
                    canvasRect.Height,
                    isActive));
            }
        }
    }

    private void ClearAllSearchHighlights()
    {
        foreach (var page in Pages)
        {
            page.SearchHighlights.Clear();
        }
    }

    private void InvalidateRenderedBitmaps()
    {
        _renderGeneration++;
        _renderCts?.Cancel();

        foreach (var page in Pages)
        {
            page.ClearImageReference();
        }

        _bitmapCache.Clear();
    }

    private void ClearPagesAndCache()
    {
        _renderGeneration++;
        try { _renderCts?.Cancel(); } catch { }

        // 1. Detach all UI image bindings FIRST so Avalonia's render thread stops referencing bitmaps
        var pagesToDispose = Pages.ToList();
        foreach (var page in pagesToDispose)
        {
            page.ClearImageReference();
        }

        Pages.Clear();
        DisplayedPages.Clear();

        // 2. Defer native bitmap disposal to background priority so any in-flight compositor frame completes safely
        Dispatcher.UIThread.Post(() =>
        {
            foreach (var page in pagesToDispose)
            {
                try { page.Dispose(); } catch { }
            }

            try { _bitmapCache.Clear(); } catch { }
        }, DispatcherPriority.Background);
    }

    private void OnBitmapEvicted(Guid cacheId, WriteableBitmap evictedBitmap)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var page = Pages.FirstOrDefault(p => p.CacheId == cacheId);
            if (page is not null && ReferenceEquals(page.Image, evictedBitmap))
            {
                page.ClearImageReference();
            }

            try { evictedBitmap.Dispose(); } catch { }
        }, DispatcherPriority.Background);
    }

    public void CancelPendingWork()
    {
        _renderGeneration++;
        try { _renderCts?.Cancel(); } catch { }
        try { _searchCts?.Cancel(); } catch { }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelPendingWork();

        ClearPagesAndCache();
        try { _renderer.Dispose(); } catch { }
    }
}
