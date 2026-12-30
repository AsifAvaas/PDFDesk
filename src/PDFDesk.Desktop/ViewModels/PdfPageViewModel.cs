using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using PDFDesk.Core.Models;

namespace PDFDesk.Desktop.ViewModels;

/// <summary>
/// Represents a single search highlight rectangle in UI canvas DIP coordinates.
/// </summary>
public sealed record SearchHighlightRect(double X, double Y, double Width, double Height, bool IsActive);

/// <summary>
/// Represents a single PDF page inside a document tab, including virtualized full-page bitmap,
/// thumbnail preview, structural editing metadata, annotations, and search highlights.
/// </summary>
public sealed partial class PdfPageViewModel : ViewModelBase, IDisposable
{
    public Guid CacheId { get; } = Guid.NewGuid();
    public int? SourcePageIndex { get; }
    public bool IsBlankPage => SourcePageIndex is null;

    public ObservableCollection<SearchHighlightRect> SearchHighlights { get; } = [];
    public ObservableCollection<PdfAnnotation> Annotations { get; } = [];
    public ObservableCollection<FormFieldViewModel> FormFields { get; } = [];
    public ObservableCollection<EditableObjectViewModel> EditableObjects { get; } = [];

    public bool FormFieldsLoaded { get; set; }
    public bool ObjectsLoaded { get; set; }
    public OcrPageResult? PendingOcrOverlay { get; set; }

    public event Action? AnnotationsVisualInvalidated;

    [ObservableProperty]
    private int _pageIndex;

    public int PageNumber => PageIndex + 1;

    [ObservableProperty]
    private PdfPageSize _pageSize;

    [ObservableProperty]
    private double _displayWidth;

    [ObservableProperty]
    private double _displayHeight;

    [ObservableProperty]
    private WriteableBitmap? _image;

    [ObservableProperty]
    private WriteableBitmap? _thumbnailImage;

    [ObservableProperty]
    private bool _isCurrentPage;

    public int RenderedGeneration { get; set; } = -1;
    public bool ThumbnailLoaded { get; set; }

    public PdfPageViewModel(
        int pageIndex,
        int? sourcePageIndex,
        PdfPageSize pageSize,
        double displayWidth,
        double displayHeight)
    {
        _pageIndex = pageIndex;
        SourcePageIndex = sourcePageIndex;
        _pageSize = pageSize;
        _displayWidth = displayWidth;
        _displayHeight = displayHeight;
    }

    partial void OnPageIndexChanged(int value) => OnPropertyChanged(nameof(PageNumber));

    public void NotifyAnnotationsVisualChanged() => AnnotationsVisualInvalidated?.Invoke();

    public void SetImage(WriteableBitmap bitmap, int generation)
    {
        Image = bitmap;
        RenderedGeneration = generation;
    }

    public void ClearImageReference()
    {
        Image = null;
        RenderedGeneration = -1;
    }

    public void SetThumbnail(WriteableBitmap bitmap)
    {
        var old = ThumbnailImage;
        ThumbnailImage = bitmap;
        ThumbnailLoaded = true;
        old?.Dispose();
    }

    public void InvalidateThumbnail()
    {
        ThumbnailLoaded = false;
        var old = ThumbnailImage;
        ThumbnailImage = null;
        old?.Dispose();
    }

    public void Dispose()
    {
        Image = null;
        RenderedGeneration = -1;
        InvalidateThumbnail();
    }
}
