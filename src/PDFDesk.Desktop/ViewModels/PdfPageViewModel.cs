using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using PDFDesk.Core.Models;

namespace PDFDesk.Desktop.ViewModels;

/// <summary>
/// Represents a single PDF page inside the prototype document viewport.
/// </summary>
public sealed partial class PdfPageViewModel : ViewModelBase, IDisposable
{
    public int PageIndex { get; }
    public int PageNumber => PageIndex + 1;
    public PdfPageSize PageSize { get; }

    [ObservableProperty]
    private double _displayWidth;

    [ObservableProperty]
    private double _displayHeight;

    [ObservableProperty]
    private WriteableBitmap? _image;

    public PdfPageViewModel(int pageIndex, PdfPageSize pageSize, double displayWidth, double displayHeight)
    {
        PageIndex = pageIndex;
        PageSize = pageSize;
        _displayWidth = displayWidth;
        _displayHeight = displayHeight;
    }

    public void UpdateBitmap(WriteableBitmap newBitmap)
    {
        var old = Image;
        Image = newBitmap;
        old?.Dispose();
    }

    public void Dispose()
    {
        var old = Image;
        Image = null;
        old?.Dispose();
    }
}
