using System.Collections.Specialized;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using PDFDesk.Core.Models;
using PDFDesk.Core.Services;
using PDFDesk.Desktop.ViewModels;
using SkiaSharp;

namespace PDFDesk.Desktop.Controls;

/// <summary>
/// Hardware-accelerated SkiaSharp canvas overlaid on each PDF page for:
/// - Rendering annotations, rich-text boxes, sticky notes, multi-line text highlights, and blue text selections
/// - Live PDF text selection (for Ctrl+C / Ctrl+A) and text-hugging Highlight / Underline / Strikethrough
/// - Custom tool cursors (Pencil for Freehand Ink, I-Beam for Highlight/Text, Crosshair for Shapes)
/// - Triggering live inline editors for TextBox and StickyNote annotations
/// </summary>
public sealed class AnnotationOverlayControl : Control
{
    private static readonly CoordinateMapper Mapper = new();
    private static readonly Lazy<Cursor> PencilCursor = new(CreatePencilCursor);
    private static readonly Lazy<Cursor> EraserCursor = new(CreateEraserCursor);

    public static readonly StyledProperty<PdfPageViewModel?> PageProperty =
        AvaloniaProperty.Register<AnnotationOverlayControl, PdfPageViewModel?>(nameof(Page));

    public static readonly StyledProperty<DocumentViewModel?> DocumentProperty =
        AvaloniaProperty.Register<AnnotationOverlayControl, DocumentViewModel?>(nameof(Document));

    public PdfPageViewModel? Page
    {
        get => GetValue(PageProperty);
        set => SetValue(PageProperty, value);
    }

    public DocumentViewModel? Document
    {
        get => GetValue(DocumentProperty);
        set => SetValue(DocumentProperty, value);
    }

    private PdfPageViewModel? _subscribedPage;
    private DocumentViewModel? _subscribedDoc;

    // Interactive drawing / selection / dragging state
    private PdfAnnotation? _draftAnnotation;
    private Point2D _dragStartPdf;
    private bool _isDraggingSelection;
    private bool _isSelectingText;
    private bool _isErasing;
    private PdfAnnotation? _draggedAnnotation;
    private Rect2D _dragOriginalBounds;
    private List<Point2D>? _dragOriginalPoints;

    static AnnotationOverlayControl()
    {
        AffectsRender<AnnotationOverlayControl>(PageProperty, DocumentProperty);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == PageProperty)
        {
            if (_subscribedPage is not null)
            {
                _subscribedPage.Annotations.CollectionChanged -= OnAnnotationsCollectionChanged;
                _subscribedPage.AnnotationsVisualInvalidated -= OnVisualInvalidated;
            }

            _subscribedPage = Page;

            if (_subscribedPage is not null)
            {
                _subscribedPage.Annotations.CollectionChanged += OnAnnotationsCollectionChanged;
                _subscribedPage.AnnotationsVisualInvalidated += OnVisualInvalidated;
            }

            InvalidateVisual();
        }
        else if (change.Property == DocumentProperty)
        {
            if (_subscribedDoc is not null)
            {
                _subscribedDoc.AnnotationVisualsChanged -= OnVisualInvalidated;
                _subscribedDoc.PropertyChanged -= OnDocumentPropertyChanged;
            }

            _subscribedDoc = Document;

            if (_subscribedDoc is not null)
            {
                _subscribedDoc.AnnotationVisualsChanged += OnVisualInvalidated;
                _subscribedDoc.PropertyChanged += OnDocumentPropertyChanged;
                UpdateCursorForActiveTool();
            }

            InvalidateVisual();
        }
    }

    private void OnDocumentPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DocumentViewModel.ActiveTool))
        {
            UpdateCursorForActiveTool();
        }
    }

    private void UpdateCursorForActiveTool()
    {
        if (Document is null)
        {
            Cursor = Cursor.Default;
            return;
        }

        Cursor = Document.ActiveTool switch
        {
            AnnotationTool.Ink => PencilCursor.Value,
            AnnotationTool.Eraser => EraserCursor.Value,
            AnnotationTool.Highlight or AnnotationTool.Underline or AnnotationTool.Strikethrough or AnnotationTool.TextBox
                => new Cursor(StandardCursorType.Ibeam),
            AnnotationTool.Rectangle or AnnotationTool.Ellipse or AnnotationTool.Line or AnnotationTool.Arrow or AnnotationTool.Redaction
                => new Cursor(StandardCursorType.Cross),
            AnnotationTool.StickyNote or AnnotationTool.Stamp
                => new Cursor(StandardCursorType.Hand),
            _ => Cursor.Default
        };
    }

    private void OnAnnotationsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => InvalidateVisual();
    private void OnVisualInvalidated() => InvalidateVisual();

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        if (Page is null || Document is null || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }

        var snapshot = Page.Annotations.ToList();
        if (_draftAnnotation is not null)
        {
            snapshot.Add(_draftAnnotation);
        }

        var selectedId = Document.SelectedAnnotation?.Id;
        var inlineEditingTextBoxId = Document.InlineEditingAnnotation is { Type: AnnotationTool.TextBox } tb
            ? tb.Id
            : (Guid?)null;

        var selectionRects = Page.TextSelectionPdfRects.ToList();

        var op = new AnnotationSkiaDrawOperation(
            new Rect(0, 0, Bounds.Width, Bounds.Height),
            Page.PageSize,
            Document.ZoomLevel,
            snapshot,
            selectionRects,
            selectedId,
            inlineEditingTextBoxId);

        context.Custom(op);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        if (Page is null || Document is null)
        {
            return;
        }

        var props = e.GetCurrentPoint(this).Properties;
        if (!props.IsLeftButtonPressed)
        {
            return;
        }

        var pos = e.GetPosition(this);
        var pdfPt = Mapper.CanvasToPdf(new Point2D(pos.X, pos.Y), Page.PageSize, Document.ZoomLevel);
        var tool = Document.ActiveTool;

        // First click outside an active Sticky Note, Text Box, or Edit-PDF inline text box ONLY closes that editor
        if (Document.InlineEditingAnnotation is not null)
        {
            Document.EndInlineEdit();
            e.Handled = true;
            InvalidateVisual();
            return;
        }

        if (Document.SelectedEditableObject is { IsEditingText: true })
        {
            Document.EndEditableObjectTextEdit();
            e.Handled = true;
            return;
        }

        Document.HideStickyHoverPreview(Page);

        if (tool == AnnotationTool.Eraser)
        {
            _isErasing = true;
            EraseAtPoint(pdfPt);
            e.Pointer.Capture(this);
            e.Handled = true;
            InvalidateVisual();
            return;
        }

        if (tool == AnnotationTool.Select)
        {
            var hit = HitTest(pdfPt);
            if (hit is not null)
            {
                Document.ClearTextSelection();
                Document.SelectAnnotation(hit, Page);

                // Click sticky note or double-click text box -> open inline editor right on the page!
                if (hit.Type == AnnotationTool.StickyNote || (hit.Type == AnnotationTool.TextBox && e.ClickCount >= 2))
                {
                    Document.BeginInlineEdit(hit, Page);
                    e.Handled = true;
                    InvalidateVisual();
                    return;
                }

                _isDraggingSelection = true;
                _draggedAnnotation = hit;
                _dragStartPdf = pdfPt;
                _dragOriginalBounds = hit.PdfBounds;
                _dragOriginalPoints = [.. hit.PdfPoints];
                e.Pointer.Capture(this);
                e.Handled = true;
                InvalidateVisual();
                return;
            }

            // No annotation hit -> start live PDF text selection!
            Document.SelectAnnotation(null, null);
            Document.ClearTextSelection();
            _isSelectingText = true;
            _dragStartPdf = pdfPt;
            e.Pointer.Capture(this);
            e.Handled = true;
            InvalidateVisual();
            return;
        }

        if (tool is AnnotationTool.StickyNote or AnnotationTool.TextBox or AnnotationTool.Stamp)
        {
            // If clicking an existing sticky note while in StickyNote mode, open/drag it instead of stacking
            if (tool == AnnotationTool.StickyNote && HitTest(pdfPt) is { Type: AnnotationTool.StickyNote } existingNote)
            {
                Document.SelectAnnotation(existingNote, Page);
                Document.BeginInlineEdit(existingNote, Page);
                e.Handled = true;
                InvalidateVisual();
                return;
            }

            var created = CreatePointAnnotation(tool, pdfPt, Document);
            Document.AddAnnotationWithUndo(Page, created);
            Document.SelectAnnotation(created, Page);

            if (tool is AnnotationTool.StickyNote or AnnotationTool.TextBox)
            {
                Document.BeginInlineEdit(created, Page);
            }

            e.Handled = true;
            InvalidateVisual();
            return;
        }

        // Drag-to-draw tools: Highlight, Underline, Strikethrough, Ink, Rectangle, Ellipse, Line, Arrow, Redaction
        _dragStartPdf = pdfPt;
        _draftAnnotation = new PdfAnnotation
        {
            Type = tool,
            PdfBounds = new Rect2D(pdfPt.X, pdfPt.Y, 1, 1),
            Color = Document.ActiveColor,
            StrokeWidth = Document.ActiveStrokeWidth,
            Opacity = Document.ActiveOpacity,
            FontSize = Document.ActiveFontSize,
            IsBold = Document.ActiveIsBold,
            IsItalic = Document.ActiveIsItalic,
            IsUnderline = Document.ActiveIsUnderline
        };

        if (tool is AnnotationTool.Ink or AnnotationTool.Line or AnnotationTool.Arrow)
        {
            _draftAnnotation.PdfPoints.Add(pdfPt);
            _draftAnnotation.PdfPoints.Add(pdfPt);
        }

        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        if (Page is null || Document is null)
        {
            return;
        }

        var pos = e.GetPosition(this);
        var pdfPt = Mapper.CanvasToPdf(new Point2D(pos.X, pos.Y), Page.PageSize, Document.ZoomLevel);

        if (_isErasing)
        {
            EraseAtPoint(pdfPt);
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (_isSelectingText)
        {
            Document.UpdateTextSelection(Page, _dragStartPdf, pdfPt);
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (_isDraggingSelection && _draggedAnnotation is not null)
        {
            var dx = pdfPt.X - _dragStartPdf.X;
            var dy = pdfPt.Y - _dragStartPdf.Y;

            _draggedAnnotation.PdfBounds = new Rect2D(
                _dragOriginalBounds.X + dx,
                _dragOriginalBounds.Y + dy,
                _dragOriginalBounds.Width,
                _dragOriginalBounds.Height);

            if (_dragOriginalPoints is { Count: > 0 })
            {
                _draggedAnnotation.PdfPoints.Clear();
                foreach (var pt in _dragOriginalPoints)
                {
                    _draggedAnnotation.PdfPoints.Add(new Point2D(pt.X + dx, pt.Y + dy));
                }
            }

            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (_draftAnnotation is null)
        {
            // Hover preview when moving over a Sticky Note (without dragging)
            var hovered = HitTest(pdfPt);
            if (hovered is { Type: AnnotationTool.StickyNote })
            {
                Document.ShowStickyHoverPreview(Page, hovered);
            }
            else
            {
                Document.HideStickyHoverPreview(Page);
            }

            return;
        }

        if (_draftAnnotation.Type is AnnotationTool.Highlight or AnnotationTool.Underline or AnnotationTool.Strikethrough)
        {
            // Try true PDF text selection first so highlights hug exact text lines!
            var textSel = Document.QueryTextSelection(Page, _dragStartPdf, pdfPt);
            if (textSel.PdfRects.Count > 0)
            {
                _draftAnnotation.PdfQuadRects.Clear();
                _draftAnnotation.PdfQuadRects.AddRange(textSel.PdfRects);
                _draftAnnotation.Text = textSel.Text;
                _draftAnnotation.PdfBounds = UnionRects(textSel.PdfRects);
            }
            else
            {
                // Graceful fallback for scanned/image-only PDFs with no selectable text layer
                _draftAnnotation.PdfQuadRects.Clear();
                var minX = Math.Min(_dragStartPdf.X, pdfPt.X);
                var minY = Math.Min(_dragStartPdf.Y, pdfPt.Y);
                var maxX = Math.Max(_dragStartPdf.X, pdfPt.X);
                var maxY = Math.Max(_dragStartPdf.Y, pdfPt.Y);
                _draftAnnotation.PdfBounds = new Rect2D(minX, minY, Math.Max(4, maxX - minX), Math.Max(4, maxY - minY));
            }
        }
        else if (_draftAnnotation.Type == AnnotationTool.Ink)
        {
            var last = _draftAnnotation.PdfPoints[^1];
            if (Math.Abs(pdfPt.X - last.X) > 1.2 || Math.Abs(pdfPt.Y - last.Y) > 1.2)
            {
                _draftAnnotation.PdfPoints.Add(pdfPt);
                UpdateBoundsFromPoints(_draftAnnotation);
            }
        }
        else if (_draftAnnotation.Type is AnnotationTool.Line or AnnotationTool.Arrow)
        {
            _draftAnnotation.PdfPoints[^1] = pdfPt;
            UpdateBoundsFromPoints(_draftAnnotation);
        }
        else
        {
            var minX = Math.Min(_dragStartPdf.X, pdfPt.X);
            var minY = Math.Min(_dragStartPdf.Y, pdfPt.Y);
            var maxX = Math.Max(_dragStartPdf.X, pdfPt.X);
            var maxY = Math.Max(_dragStartPdf.Y, pdfPt.Y);
            _draftAnnotation.PdfBounds = new Rect2D(minX, minY, Math.Max(4, maxX - minX), Math.Max(4, maxY - minY));
        }

        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        if (Page is null || Document is null)
        {
            return;
        }

        if (_isErasing)
        {
            _isErasing = false;
            e.Pointer.Capture(null);
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (_isSelectingText)
        {
            _isSelectingText = false;
            e.Pointer.Capture(null);
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (_isDraggingSelection && _draggedAnnotation is not null)
        {
            var moved = _draggedAnnotation;
            var newBounds = moved.PdfBounds;
            var newPoints = moved.PdfPoints.ToList();
            var oldBounds = _dragOriginalBounds;
            var oldPoints = _dragOriginalPoints ?? [];

            _isDraggingSelection = false;
            _draggedAnnotation = null;
            _dragOriginalPoints = null;
            e.Pointer.Capture(null);

            if (Math.Abs(newBounds.X - oldBounds.X) > 0.5 || Math.Abs(newBounds.Y - oldBounds.Y) > 0.5)
            {
                Document.RecordAnnotationMoveWithUndo(Page, moved, oldBounds, oldPoints, newBounds, newPoints);
            }

            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (_draftAnnotation is not null)
        {
            var finished = _draftAnnotation;
            _draftAnnotation = null;
            e.Pointer.Capture(null);

            if (finished.PdfQuadRects.Count > 0 ||
                finished.PdfBounds.Width >= 4 ||
                finished.PdfBounds.Height >= 4 ||
                finished.PdfPoints.Count >= 2)
            {
                Document.AddAnnotationWithUndo(Page, finished);
                // Keep freehand drawings, shapes, and highlights clean/permanent (no persistent selection box!)
                Document.SelectAnnotation(null, null);
            }

            InvalidateVisual();
            e.Handled = true;
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (Page is not null && Document is not null)
        {
            Document.HideStickyHoverPreview(Page);
        }
    }

    private void EraseAtPoint(Point2D pdfPt)
    {
        if (Page is null || Document is null)
        {
            return;
        }

        var hit = HitTestForErase(pdfPt);
        if (hit is not null)
        {
            Document.DeleteAnnotationWithUndo(Page, hit);
        }
    }

    private PdfAnnotation? HitTestForErase(Point2D pdfPt)
    {
        if (Page is null)
        {
            return null;
        }

        const double inkHitRadius = 10.0;
        for (var i = Page.Annotations.Count - 1; i >= 0; i--)
        {
            var a = Page.Annotations[i];
            if (a.Type == AnnotationTool.Ink && a.PdfPoints.Count > 0)
            {
                foreach (var pt in a.PdfPoints)
                {
                    if (Math.Abs(pt.X - pdfPt.X) <= inkHitRadius && Math.Abs(pt.Y - pdfPt.Y) <= inkHitRadius)
                    {
                        return a;
                    }
                }
                continue;
            }

            if (a.PdfQuadRects.Count > 0)
            {
                if (a.PdfQuadRects.Any(r => pdfPt.X >= r.X - 4 && pdfPt.X <= r.Right + 4 && pdfPt.Y >= r.Y - 4 && pdfPt.Y <= r.Bottom + 4))
                {
                    return a;
                }
                continue;
            }

            var b = a.PdfBounds;
            if (pdfPt.X >= b.X - 6 && pdfPt.X <= b.Right + 6 && pdfPt.Y >= b.Y - 6 && pdfPt.Y <= b.Bottom + 6)
            {
                return a;
            }
        }

        return null;
    }

    private PdfAnnotation? HitTest(Point2D pdfPt)
    {
        if (Page is null)
        {
            return null;
        }

        const double hitPadding = 8.0;
        for (var i = Page.Annotations.Count - 1; i >= 0; i--)
        {
            var a = Page.Annotations[i];
            var b = a.PdfBounds;
            if (pdfPt.X >= b.X - hitPadding &&
                pdfPt.X <= b.Right + hitPadding &&
                pdfPt.Y >= b.Y - hitPadding &&
                pdfPt.Y <= b.Bottom + hitPadding)
            {
                return a;
            }
        }

        return null;
    }

    private static PdfAnnotation CreatePointAnnotation(AnnotationTool tool, Point2D pdfPt, DocumentViewModel doc) => tool switch
    {
        AnnotationTool.StickyNote => new PdfAnnotation
        {
            Type = AnnotationTool.StickyNote,
            PdfBounds = new Rect2D(pdfPt.X - doc.ActiveStickyNoteSize / 2.0, pdfPt.Y - doc.ActiveStickyNoteSize / 2.0, doc.ActiveStickyNoteSize, doc.ActiveStickyNoteSize),
            Color = doc.ActiveColor,
            Opacity = 1.0,
            Text = string.Empty
        },
        AnnotationTool.TextBox => new PdfAnnotation
        {
            Type = AnnotationTool.TextBox,
            PdfBounds = new Rect2D(pdfPt.X, pdfPt.Y - 28, 220, 34),
            Color = doc.ActiveColor,
            FontSize = doc.ActiveFontSize,
            IsBold = doc.ActiveIsBold,
            IsItalic = doc.ActiveIsItalic,
            IsUnderline = doc.ActiveIsUnderline,
            Opacity = doc.ActiveOpacity,
            Text = string.Empty
        },
        AnnotationTool.Stamp => new PdfAnnotation
        {
            Type = AnnotationTool.Stamp,
            PdfBounds = new Rect2D(pdfPt.X - 68, pdfPt.Y - 19, 136, 38),
            Color = doc.ActiveColor,
            StrokeWidth = 2.5,
            Opacity = doc.ActiveOpacity,
            Text = doc.ActiveStampText
        },
        _ => throw new ArgumentOutOfRangeException(nameof(tool))
    };

    private static void UpdateBoundsFromPoints(PdfAnnotation annot)
    {
        if (annot.PdfPoints.Count == 0)
        {
            return;
        }

        var minX = annot.PdfPoints.Min(p => p.X);
        var minY = annot.PdfPoints.Min(p => p.Y);
        var maxX = annot.PdfPoints.Max(p => p.X);
        var maxY = annot.PdfPoints.Max(p => p.Y);
        annot.PdfBounds = new Rect2D(minX, minY, Math.Max(4, maxX - minX), Math.Max(4, maxY - minY));
    }

    private static Rect2D UnionRects(IReadOnlyList<Rect2D> rects)
    {
        var minX = rects.Min(r => r.X);
        var minY = rects.Min(r => r.Y);
        var maxX = rects.Max(r => r.Right);
        var maxY = rects.Max(r => r.Bottom);
        return new Rect2D(minX, minY, Math.Max(2, maxX - minX), Math.Max(2, maxY - minY));
    }

    private static Cursor CreatePencilCursor()
    {
        try
        {
            const int size = 24;
            var info = new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var skBmp = new SKBitmap(info);
            using (var canvas = new SKCanvas(skBmp))
            {
                canvas.Clear(SKColors.Transparent);

                // Draw crisp angled pencil body + tip at bottom-left (2, 22)
                using var bodyPaint = new SKPaint { Color = new SKColor(245, 158, 11, 255), Style = SKPaintStyle.Fill, IsAntialias = true };
                using var outlinePaint = new SKPaint { Color = new SKColor(31, 41, 55, 255), Style = SKPaintStyle.Stroke, StrokeWidth = 1.6f, IsAntialias = true };
                using var tipPaint = new SKPaint { Color = new SKColor(31, 41, 55, 255), Style = SKPaintStyle.Fill, IsAntialias = true };

                using var body = new SKPath();
                body.MoveTo(6, 14);
                body.LineTo(17, 3);
                body.LineTo(21, 7);
                body.LineTo(10, 18);
                body.Close();
                canvas.DrawPath(body, bodyPaint);
                canvas.DrawPath(body, outlinePaint);

                using var tip = new SKPath();
                tip.MoveTo(2, 22);
                tip.LineTo(6, 14);
                tip.LineTo(10, 18);
                tip.Close();
                canvas.DrawPath(tip, tipPaint);
            }

            var wb = new WriteableBitmap(new PixelSize(size, size), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            using (var fb = wb.Lock())
            {
                var bytes = new byte[skBmp.ByteCount];
                Marshal.Copy(skBmp.GetPixels(), bytes, 0, bytes.Length);
                Marshal.Copy(bytes, 0, fb.Address, bytes.Length);
            }

            return new Cursor(wb, new PixelPoint(2, 22));
        }
        catch
        {
            return new Cursor(StandardCursorType.Cross);
        }
    }

    private static Cursor CreateEraserCursor()
    {
        try
        {
            const int size = 24;
            var info = new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var skBmp = new SKBitmap(info);
            using (var canvas = new SKCanvas(skBmp))
            {
                canvas.Clear(SKColors.Transparent);
                using var fill = new SKPaint { Color = new SKColor(251, 207, 232, 240), Style = SKPaintStyle.Fill, IsAntialias = true };
                using var stroke = new SKPaint { Color = new SKColor(31, 41, 55, 255), Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f, IsAntialias = true };

                using var path = new SKPath();
                path.MoveTo(4, 15);
                path.LineTo(14, 5);
                path.LineTo(21, 12);
                path.LineTo(13, 20);
                path.LineTo(8, 20);
                path.Close();
                canvas.DrawPath(path, fill);
                canvas.DrawPath(path, stroke);
            }

            var wb = new WriteableBitmap(new PixelSize(size, size), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            using (var fb = wb.Lock())
            {
                var bytes = new byte[skBmp.ByteCount];
                Marshal.Copy(skBmp.GetPixels(), bytes, 0, bytes.Length);
                Marshal.Copy(bytes, 0, fb.Address, bytes.Length);
            }

            return new Cursor(wb, new PixelPoint(6, 18));
        }
        catch
        {
            return new Cursor(StandardCursorType.Cross);
        }
    }

    // ── Hardware-Accelerated SkiaSharp Draw Operation ─────────────────────────

    private sealed class AnnotationSkiaDrawOperation(
        Rect bounds,
        PdfPageSize pageSize,
        double zoom,
        List<PdfAnnotation> annotations,
        List<Rect2D> textSelectionRects,
        Guid? selectedAnnotationId,
        Guid? inlineEditingTextBoxId) : ICustomDrawOperation
    {
        public Rect Bounds { get; } = bounds;
        public void Dispose() { }
        public bool HitTest(Point p) => Bounds.Contains(p);
        public bool Equals(ICustomDrawOperation? other) => false;

        public void Render(ImmediateDrawingContext context)
        {
            var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (leaseFeature is null)
            {
                return;
            }

            using var lease = leaseFeature.Lease();
            var canvas = lease.SkCanvas;
            var scale = (float)CoordinateMapper.GetScaleFactor(zoom);

            // 1. Render live PDF text selection rectangles (classic translucent blue)
            if (textSelectionRects.Count > 0)
            {
                using var selFill = new SKPaint
                {
                    Color = new SKColor(20, 115, 230, 88),
                    Style = SKPaintStyle.Fill,
                    IsAntialias = true
                };
                foreach (var pdfRect in textSelectionRects)
                {
                    canvas.DrawRect(ToSkRect(Mapper.PdfRectToCanvas(pdfRect, pageSize, zoom)), selFill);
                }
            }

            // 2. Render all annotations
            foreach (var annot in annotations)
            {
                if (inlineEditingTextBoxId == annot.Id)
                {
                    continue;
                }

                DrawAnnotation(canvas, annot, scale);

                if (selectedAnnotationId == annot.Id)
                {
                    var selRect = ToSkRect(Mapper.PdfRectToCanvas(annot.PdfBounds, pageSize, zoom));
                    selRect.Inflate(3, 3);
                    using var selPaint = new SKPaint
                    {
                        Color = new SKColor(20, 115, 230, 235),
                        Style = SKPaintStyle.Stroke,
                        StrokeWidth = 1.5f,
                        IsAntialias = true,
                        PathEffect = SKPathEffect.CreateDash([4, 3], 0)
                    };
                    canvas.DrawRect(selRect, selPaint);
                }
            }
        }

        private void DrawAnnotation(SKCanvas canvas, PdfAnnotation annot, float scale)
        {
            var alpha = (byte)Math.Clamp((int)Math.Round(annot.Color.A * annot.Opacity), 0, 255);
            var skColor = new SKColor(annot.Color.R, annot.Color.G, annot.Color.B, alpha);
            var canvasRect = ToSkRect(Mapper.PdfRectToCanvas(annot.PdfBounds, pageSize, zoom));
            var strokeW = Math.Max(1f, (float)annot.StrokeWidth * scale);

            switch (annot.Type)
            {
                case AnnotationTool.Highlight:
                {
                    using var paint = new SKPaint
                    {
                        Color = new SKColor(annot.Color.R, annot.Color.G, annot.Color.B, (byte)Math.Clamp((int)(alpha * 0.42), 30, 145)),
                        Style = SKPaintStyle.Fill,
                        IsAntialias = true
                    };

                    if (annot.PdfQuadRects.Count > 0)
                    {
                        foreach (var r in annot.PdfQuadRects)
                        {
                            canvas.DrawRect(ToSkRect(Mapper.PdfRectToCanvas(r, pageSize, zoom)), paint);
                        }
                    }
                    else
                    {
                        canvas.DrawRect(canvasRect, paint);
                    }
                    break;
                }

                case AnnotationTool.Underline:
                {
                    using var paint = CreateStrokePaint(skColor, strokeW);
                    var rects = annot.PdfQuadRects.Count > 0
                        ? annot.PdfQuadRects.Select(r => ToSkRect(Mapper.PdfRectToCanvas(r, pageSize, zoom)))
                        : [canvasRect];
                    foreach (var r in rects)
                    {
                        canvas.DrawLine(r.Left, r.Bottom, r.Right, r.Bottom, paint);
                    }
                    break;
                }

                case AnnotationTool.Strikethrough:
                {
                    using var paint = CreateStrokePaint(skColor, strokeW);
                    var rects = annot.PdfQuadRects.Count > 0
                        ? annot.PdfQuadRects.Select(r => ToSkRect(Mapper.PdfRectToCanvas(r, pageSize, zoom)))
                        : [canvasRect];
                    foreach (var r in rects)
                    {
                        var midY = (r.Top + r.Bottom) * 0.5f;
                        canvas.DrawLine(r.Left, midY, r.Right, midY, paint);
                    }
                    break;
                }

                case AnnotationTool.Ink:
                {
                    if (annot.PdfPoints.Count < 2)
                    {
                        break;
                    }

                    using var path = new SKPath();
                    var p0 = Mapper.PdfToCanvas(annot.PdfPoints[0], pageSize, zoom);
                    path.MoveTo((float)p0.X, (float)p0.Y);
                    for (var i = 1; i < annot.PdfPoints.Count; i++)
                    {
                        var pt = Mapper.PdfToCanvas(annot.PdfPoints[i], pageSize, zoom);
                        path.LineTo((float)pt.X, (float)pt.Y);
                    }

                    using var paint = CreateStrokePaint(skColor, strokeW);
                    canvas.DrawPath(path, paint);
                    break;
                }

                case AnnotationTool.Rectangle:
                {
                    using var paint = CreateStrokePaint(skColor, strokeW);
                    canvas.DrawRect(canvasRect, paint);
                    break;
                }

                case AnnotationTool.Ellipse:
                {
                    using var paint = CreateStrokePaint(skColor, strokeW);
                    canvas.DrawOval(canvasRect, paint);
                    break;
                }

                case AnnotationTool.Line:
                case AnnotationTool.Arrow:
                {
                    if (annot.PdfPoints.Count < 2)
                    {
                        break;
                    }

                    var c0 = Mapper.PdfToCanvas(annot.PdfPoints[0], pageSize, zoom);
                    var c1 = Mapper.PdfToCanvas(annot.PdfPoints[^1], pageSize, zoom);
                    using var paint = CreateStrokePaint(skColor, strokeW);
                    canvas.DrawLine((float)c0.X, (float)c0.Y, (float)c1.X, (float)c1.Y, paint);

                    if (annot.Type == AnnotationTool.Arrow)
                    {
                        var angle = Math.Atan2(c1.Y - c0.Y, c1.X - c0.X);
                        var headLen = Math.Max(10.0, strokeW * 4.0);
                        var spread = Math.PI / 6.0;
                        canvas.DrawLine((float)c1.X, (float)c1.Y,
                            (float)(c1.X - headLen * Math.Cos(angle - spread)),
                            (float)(c1.Y - headLen * Math.Sin(angle - spread)), paint);
                        canvas.DrawLine((float)c1.X, (float)c1.Y,
                            (float)(c1.X - headLen * Math.Cos(angle + spread)),
                            (float)(c1.Y - headLen * Math.Sin(angle + spread)), paint);
                    }
                    break;
                }

                case AnnotationTool.StickyNote:
                {
                    // Subtle, modern pastel sticky note icon with soft shadow and crisp lines
                    var softR = (byte)Math.Min(255, (int)(annot.Color.R * 0.45 + 255 * 0.55));
                    var softG = (byte)Math.Min(255, (int)(annot.Color.G * 0.45 + 255 * 0.55));
                    var softB = (byte)Math.Min(255, (int)(annot.Color.B * 0.45 + 255 * 0.55));

                    var shadowRect = canvasRect;
                    shadowRect.Offset(1.5f, 2f);
                    using var shadowPaint = new SKPaint { Color = new SKColor(0, 0, 0, 30), Style = SKPaintStyle.Fill, IsAntialias = true };
                    canvas.DrawRoundRect(shadowRect, 5, 5, shadowPaint);

                    using var fillPaint = new SKPaint { Color = new SKColor(softR, softG, softB, 238), Style = SKPaintStyle.Fill, IsAntialias = true };
                    using var borderPaint = new SKPaint { Color = new SKColor(annot.Color.R, annot.Color.G, annot.Color.B, 170), Style = SKPaintStyle.Stroke, StrokeWidth = 1.2f, IsAntialias = true };
                    canvas.DrawRoundRect(canvasRect, 5, 5, fillPaint);
                    canvas.DrawRoundRect(canvasRect, 5, 5, borderPaint);

                    using var linePaint = new SKPaint { Color = new SKColor(55, 65, 81, 145), StrokeWidth = 1.1f, StrokeCap = SKStrokeCap.Round, IsAntialias = true };
                    var pad = canvasRect.Width * 0.24f;
                    canvas.DrawLine(canvasRect.Left + pad, canvasRect.Top + canvasRect.Height * 0.36f, canvasRect.Right - pad, canvasRect.Top + canvasRect.Height * 0.36f, linePaint);
                    canvas.DrawLine(canvasRect.Left + pad, canvasRect.Top + canvasRect.Height * 0.56f, canvasRect.Right - pad * 1.35f, canvasRect.Top + canvasRect.Height * 0.56f, linePaint);
                    canvas.DrawLine(canvasRect.Left + pad, canvasRect.Top + canvasRect.Height * 0.74f, canvasRect.Right - pad * 1.6f, canvasRect.Top + canvasRect.Height * 0.74f, linePaint);
                    break;
                }

                case AnnotationTool.TextBox:
                {
                    var fontSize = (float)Math.Clamp(annot.FontSize * scale, 8, 120);
                    var weight = annot.IsBold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal;
                    var slant = annot.IsItalic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright;
                    using var typeface = SKTypeface.FromFamilyName(null, weight, SKFontStyleWidth.Normal, slant);
                    using var paint = new SKPaint
                    {
                        Color = skColor,
                        TextSize = fontSize,
                        Typeface = typeface,
                        IsAntialias = true
                    };
                    var lines = (annot.Text ?? string.Empty).Replace("\r\n", "\n").Split('\n');
                    for (var i = 0; i < lines.Length; i++)
                    {
                        var baselineY = canvasRect.Top + fontSize + i * (fontSize * 1.25f);
                        canvas.DrawText(lines[i], canvasRect.Left + 2, baselineY, paint);

                        if (annot.IsUnderline && !string.IsNullOrEmpty(lines[i]))
                        {
                            var lineW = paint.MeasureText(lines[i]);
                            using var ulPaint = CreateStrokePaint(skColor, Math.Max(1f, fontSize * 0.07f));
                            canvas.DrawLine(canvasRect.Left + 2, baselineY + 2, canvasRect.Left + 2 + lineW, baselineY + 2, ulPaint);
                        }
                    }
                    break;
                }

                case AnnotationTool.Stamp:
                {
                    var label = string.IsNullOrWhiteSpace(annot.Text) ? "APPROVED" : annot.Text.Trim().ToUpperInvariant();
                    using var borderPaint = CreateStrokePaint(skColor, Math.Max(2f, 2.5f * scale));
                    canvas.DrawRoundRect(canvasRect, 4, 4, borderPaint);

                    var fontSize = Math.Clamp(canvasRect.Height * 0.52f, 10f, 42f);
                    using var typeface = SKTypeface.FromFamilyName(null, SKFontStyleWeight.Bold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
                    using var textPaint = new SKPaint
                    {
                        Color = skColor,
                        TextSize = fontSize,
                        Typeface = typeface,
                        IsAntialias = true
                    };
                    var textWidth = textPaint.MeasureText(label);
                    var tx = canvasRect.Left + (canvasRect.Width - textWidth) * 0.5f;
                    var ty = canvasRect.Top + (canvasRect.Height + fontSize * 0.72f) * 0.5f;
                    canvas.DrawText(label, tx, ty, textPaint);
                    break;
                }

                case AnnotationTool.Image:
                {
                    if (annot.ImageBgraPixels is { Length: > 0 } && annot.ImagePixelWidth > 0 && annot.ImagePixelHeight > 0)
                    {
                        var info = new SKImageInfo(annot.ImagePixelWidth, annot.ImagePixelHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
                        using var skBmp = new SKBitmap(info);
                        Marshal.Copy(annot.ImageBgraPixels, 0, skBmp.GetPixels(), Math.Min(annot.ImageBgraPixels.Length, skBmp.ByteCount));
                        canvas.DrawBitmap(skBmp, canvasRect);
                    }
                    break;
                }

                case AnnotationTool.Redaction:
                {
                    using var fillPaint = new SKPaint
                    {
                        Color = new SKColor(15, 15, 15, 185),
                        Style = SKPaintStyle.Fill,
                        IsAntialias = true
                    };
                    using var borderPaint = CreateStrokePaint(new SKColor(239, 68, 68, 255), 2f);
                    canvas.DrawRect(canvasRect, fillPaint);
                    canvas.DrawRect(canvasRect, borderPaint);
                    break;
                }
            }
        }

        private static SKPaint CreateStrokePaint(SKColor color, float width) => new()
        {
            Color = color,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = width,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
            IsAntialias = true
        };

        private static SKRect ToSkRect(Rect2D r) =>
            new((float)r.Left, (float)r.Top, (float)r.Right, (float)r.Bottom);
    }
}
