using System.Collections.Specialized;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using PDFDesk.Core.Models;
using PDFDesk.Core.Services;
using PDFDesk.Desktop.ViewModels;
using SkiaSharp;

namespace PDFDesk.Desktop.Controls;

/// <summary>
/// Hardware-accelerated SkiaSharp canvas overlaid on each PDF page for rendering and interactively
/// drawing, selecting, and moving vector annotations, ink strokes, notes, stamps, text boxes, and images.
/// </summary>
public sealed class AnnotationOverlayControl : Control
{
    private static readonly CoordinateMapper Mapper = new();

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

    // Interactive drawing / dragging state
    private PdfAnnotation? _draftAnnotation;
    private Point2D _dragStartPdf;
    private bool _isDraggingSelection;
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
            }

            _subscribedDoc = Document;

            if (_subscribedDoc is not null)
            {
                _subscribedDoc.AnnotationVisualsChanged += OnVisualInvalidated;
            }

            InvalidateVisual();
        }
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
        var op = new AnnotationSkiaDrawOperation(
            new Rect(0, 0, Bounds.Width, Bounds.Height),
            Page.PageSize,
            Document.ZoomLevel,
            snapshot,
            selectedId);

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

        if (tool == AnnotationTool.Select)
        {
            var hit = HitTest(pdfPt);
            Document.SelectAnnotation(hit, Page);

            if (hit is not null)
            {
                _isDraggingSelection = true;
                _draggedAnnotation = hit;
                _dragStartPdf = pdfPt;
                _dragOriginalBounds = hit.PdfBounds;
                _dragOriginalPoints = [.. hit.PdfPoints];
                e.Pointer.Capture(this);
                e.Handled = true;
            }

            InvalidateVisual();
            return;
        }

        if (tool is AnnotationTool.StickyNote or AnnotationTool.TextBox or AnnotationTool.Stamp)
        {
            var created = CreatePointAnnotation(tool, pdfPt, Document);
            Document.AddAnnotationWithUndo(Page, created);
            Document.SelectAnnotation(created, Page);
            e.Handled = true;
            InvalidateVisual();
            return;
        }

        // Drag-to-draw tools: Highlight, Underline, Strikethrough, Ink, Rectangle, Ellipse, Line, Arrow
        _dragStartPdf = pdfPt;
        _draftAnnotation = new PdfAnnotation
        {
            Type = tool,
            PdfBounds = new Rect2D(pdfPt.X, pdfPt.Y, 1, 1),
            Color = Document.ActiveColor,
            StrokeWidth = Document.ActiveStrokeWidth,
            Opacity = Document.ActiveOpacity,
            FontSize = Document.ActiveFontSize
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
            return;
        }

        if (_draftAnnotation.Type == AnnotationTool.Ink)
        {
            var last = _draftAnnotation.PdfPoints[^1];
            if (Math.Abs(pdfPt.X - last.X) > 1.5 || Math.Abs(pdfPt.Y - last.Y) > 1.5)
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

            if (finished.PdfBounds.Width >= 4 || finished.PdfBounds.Height >= 4 || finished.PdfPoints.Count >= 2)
            {
                Document.AddAnnotationWithUndo(Page, finished);
                Document.SelectAnnotation(finished, Page);
            }

            InvalidateVisual();
            e.Handled = true;
        }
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
            PdfBounds = new Rect2D(pdfPt.X - 12, pdfPt.Y - 12, 24, 24),
            Color = PdfColor.Yellow,
            Opacity = 1.0,
            Text = "New comment..."
        },
        AnnotationTool.TextBox => new PdfAnnotation
        {
            Type = AnnotationTool.TextBox,
            PdfBounds = new Rect2D(pdfPt.X, pdfPt.Y - 28, 180, 32),
            Color = doc.ActiveColor,
            FontSize = doc.ActiveFontSize,
            Opacity = doc.ActiveOpacity,
            Text = "Text annotation"
        },
        AnnotationTool.Stamp => new PdfAnnotation
        {
            Type = AnnotationTool.Stamp,
            PdfBounds = new Rect2D(pdfPt.X - 65, pdfPt.Y - 18, 130, 36),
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

    // ── Hardware-Accelerated SkiaSharp Draw Operation ─────────────────────────

    private sealed class AnnotationSkiaDrawOperation(
        Rect bounds,
        PdfPageSize pageSize,
        double zoom,
        List<PdfAnnotation> annotations,
        Guid? selectedAnnotationId) : ICustomDrawOperation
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

            foreach (var annot in annotations)
            {
                DrawAnnotation(canvas, annot, scale);

                if (selectedAnnotationId == annot.Id)
                {
                    var selRect = ToSkRect(Mapper.PdfRectToCanvas(annot.PdfBounds, pageSize, zoom));
                    selRect.Inflate(3, 3);
                    using var selPaint = new SKPaint
                    {
                        Color = new SKColor(59, 130, 246, 230),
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
                        Color = new SKColor(annot.Color.R, annot.Color.G, annot.Color.B, (byte)Math.Clamp((int)(alpha * 0.40), 25, 140)),
                        Style = SKPaintStyle.Fill,
                        IsAntialias = true
                    };
                    canvas.DrawRect(canvasRect, paint);
                    break;
                }

                case AnnotationTool.Underline:
                {
                    using var paint = CreateStrokePaint(skColor, strokeW);
                    canvas.DrawLine(canvasRect.Left, canvasRect.Bottom, canvasRect.Right, canvasRect.Bottom, paint);
                    break;
                }

                case AnnotationTool.Strikethrough:
                {
                    using var paint = CreateStrokePaint(skColor, strokeW);
                    var midY = (canvasRect.Top + canvasRect.Bottom) * 0.5f;
                    canvas.DrawLine(canvasRect.Left, midY, canvasRect.Right, midY, paint);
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
                    using var fillPaint = new SKPaint { Color = skColor, Style = SKPaintStyle.Fill, IsAntialias = true };
                    using var borderPaint = new SKPaint { Color = new SKColor(120, 80, 0, 220), Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f, IsAntialias = true };
                    canvas.DrawRoundRect(canvasRect, 4, 4, fillPaint);
                    canvas.DrawRoundRect(canvasRect, 4, 4, borderPaint);

                    using var linePaint = new SKPaint { Color = new SKColor(90, 60, 0, 180), StrokeWidth = 1.2f, IsAntialias = true };
                    var pad = canvasRect.Width * 0.22f;
                    canvas.DrawLine(canvasRect.Left + pad, canvasRect.Top + canvasRect.Height * 0.36f, canvasRect.Right - pad, canvasRect.Top + canvasRect.Height * 0.36f, linePaint);
                    canvas.DrawLine(canvasRect.Left + pad, canvasRect.Top + canvasRect.Height * 0.58f, canvasRect.Right - pad * 1.3f, canvasRect.Top + canvasRect.Height * 0.58f, linePaint);
                    break;
                }

                case AnnotationTool.TextBox:
                {
                    var fontSize = (float)Math.Clamp(annot.FontSize * scale, 8, 120);
                    using var paint = new SKPaint
                    {
                        Color = skColor,
                        TextSize = fontSize,
                        Typeface = SKTypeface.Default,
                        IsAntialias = true
                    };
                    var lines = (annot.Text ?? string.Empty).Replace("\r\n", "\n").Split('\n');
                    for (var i = 0; i < lines.Length; i++)
                    {
                        canvas.DrawText(lines[i], canvasRect.Left + 2, canvasRect.Top + fontSize + i * (fontSize * 1.25f), paint);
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
