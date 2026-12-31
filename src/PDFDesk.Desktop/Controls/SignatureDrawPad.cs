using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace PDFDesk.Desktop.Controls;

/// <summary>
/// Interactive freehand signature drawing pad using direct <see cref="DrawingContext"/> rendering
/// for instant 60 FPS visible ink strokes.
/// </summary>
public sealed class SignatureDrawPad : Control
{
    private readonly List<List<(double X, double Y)>> _strokes = [];
    private List<(double X, double Y)>? _activeStroke;
    private IBrush _inkBrush = new SolidColorBrush(Color.FromRgb(17, 24, 39));

    public IReadOnlyList<IReadOnlyList<(double X, double Y)>> Strokes => _strokes;
    public bool HasStrokes => _strokes.Any(s => s.Count >= 2);

    public SignatureDrawPad()
    {
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Cross);
    }

    public void SetInkBrush(IBrush brush)
    {
        _inkBrush = brush;
        InvalidateVisual();
    }

    public void Clear()
    {
        _strokes.Clear();
        _activeStroke = null;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var pt = e.GetPosition(this);
        _activeStroke = [(pt.X, pt.Y), (pt.X + 0.5, pt.Y + 0.5)];
        _strokes.Add(_activeStroke);
        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        if (_activeStroke is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var pt = e.GetPosition(this);
        var last = _activeStroke[^1];
        if (Math.Abs(pt.X - last.X) > 0.8 || Math.Abs(pt.Y - last.Y) > 0.8)
        {
            _activeStroke.Add((pt.X, pt.Y));
            InvalidateVisual();
        }

        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        if (_activeStroke is not null)
        {
            _activeStroke = null;
            e.Pointer.Capture(null);
            e.Handled = true;
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        // Fill opaque white so hit-testing works across 100% of the pad area
        context.FillRectangle(Brushes.White, new Rect(0, 0, Bounds.Width, Bounds.Height));

        // Subtle signature baseline guide
        var guidePen = new Pen(new SolidColorBrush(Color.FromRgb(229, 231, 235)), 1, DashStyle.Dash);
        var guideY = Bounds.Height * 0.76;
        context.DrawLine(guidePen, new Point(24, guideY), new Point(Math.Max(24, Bounds.Width - 24), guideY));

        var inkPen = new Pen(_inkBrush, 3.0, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        foreach (var stroke in _strokes)
        {
            for (var i = 1; i < stroke.Count; i++)
            {
                context.DrawLine(
                    inkPen,
                    new Point(stroke[i - 1].X, stroke[i - 1].Y),
                    new Point(stroke[i].X, stroke[i].Y));
            }
        }
    }
}
