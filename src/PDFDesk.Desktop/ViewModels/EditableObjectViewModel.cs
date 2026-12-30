using CommunityToolkit.Mvvm.ComponentModel;
using PDFDesk.Core.Models;
using PDFDesk.Core.Services;

namespace PDFDesk.Desktop.ViewModels;

/// <summary>
/// Interactive UI wrapper around an existing PDF text block, image, or vector object
/// displayed when Edit Content Mode is enabled.
/// </summary>
public sealed partial class EditableObjectViewModel : ViewModelBase
{
    private readonly Action _onChanged;
    private readonly string _originalText;

    public IReadOnlyList<int> ObjectIndices { get; }
    public PdfPageObjectType ObjectType { get; }
    public Rect2D OriginalPdfBounds { get; }
    public bool MaskOriginalBackground { get; }

    public bool IsTextObject => ObjectType == PdfPageObjectType.Text;
    public string TypeLabel => ObjectType == PdfPageObjectType.Text ? "Text Block" : ObjectType.ToString();

    [ObservableProperty] private double _x;
    [ObservableProperty] private double _y;
    [ObservableProperty] private double _width;
    [ObservableProperty] private double _height;

    [ObservableProperty] private string _text;
    [ObservableProperty] private double _fontSize;
    [ObservableProperty] private double _deltaX;
    [ObservableProperty] private double _deltaY;
    [ObservableProperty] private double _scale = 1.0;
    [ObservableProperty] private double _rotationDegrees;
    [ObservableProperty] private bool _isDeleted;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isModified;

    public EditableObjectViewModel(
        IReadOnlyList<int> objectIndices,
        PdfPageObjectType objectType,
        Rect2D originalPdfBounds,
        Rect2D canvasRect,
        string text,
        double fontSize,
        bool maskOriginalBackground,
        Action onChanged)
    {
        ObjectIndices = objectIndices;
        ObjectType = objectType;
        OriginalPdfBounds = originalPdfBounds;
        MaskOriginalBackground = maskOriginalBackground;
        _onChanged = onChanged;
        _originalText = text;
        _text = text;
        _fontSize = fontSize;
        _x = canvasRect.X;
        _y = canvasRect.Y;
        _width = Math.Max(16, canvasRect.Width);
        _height = Math.Max(14, canvasRect.Height);
    }

    partial void OnTextChanged(string value)
    {
        if (value != _originalText)
        {
            IsModified = true;
            _onChanged();
        }
    }

    partial void OnFontSizeChanged(double value)
    {
        IsModified = true;
        _onChanged();
    }

    partial void OnDeltaXChanged(double value)
    {
        IsModified = true;
        _onChanged();
    }

    partial void OnDeltaYChanged(double value)
    {
        IsModified = true;
        _onChanged();
    }

    partial void OnScaleChanged(double value)
    {
        IsModified = true;
        _onChanged();
    }

    partial void OnRotationDegreesChanged(double value)
    {
        IsModified = true;
        _onChanged();
    }

    public void UpdateCanvasBounds(Rect2D canvasRect)
    {
        X = canvasRect.X;
        Y = canvasRect.Y;
        Width = Math.Max(16, canvasRect.Width);
        Height = Math.Max(14, canvasRect.Height);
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
            ScaleX = Scale,
            ScaleY = Scale,
            RotationDegrees = RotationDegrees,
            ReplacementText = IsTextObject && (Text != _originalText || MaskOriginalBackground) ? Text : null,
            FontSize = FontSize,
            MaskOriginalBackground = MaskOriginalBackground
        };
    }
}
