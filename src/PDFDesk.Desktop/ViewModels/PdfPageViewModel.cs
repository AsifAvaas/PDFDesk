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
/// thumbnail preview, and search match highlight overlays.
/// </summary>
public sealed partial class PdfPageViewModel : ViewModelBase, IDisposable
{
    public int PageIndex { get; }
    public int PageNumber => PageIndex + 1;
    public PdfPageSize PageSize { get; }

    public ObservableCollection<SearchHighlightRect> SearchHighlights { get; } = [];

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

    public PdfPageViewModel(int pageIndex, PdfPageSize pageSize, double displayWidth, double displayHeight)
    {
        PageIndex = pageIndex;
        PageSize = pageSize;
        _displayWidth = displayWidth;
        _displayHeight = displayHeight;
    }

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

    public void Dispose()
    {
        Image = null;
        RenderedGeneration = -1;

        var oldThumb = ThumbnailImage;
        ThumbnailImage = null;
        ThumbnailLoaded = false;
        oldThumb?.Dispose();
    }
}
