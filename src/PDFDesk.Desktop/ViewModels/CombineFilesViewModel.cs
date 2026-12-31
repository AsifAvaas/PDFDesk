using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFDesk.Core.Interfaces;
using PDFDesk.Core.Services;
using PDFDesk.Desktop.Services;

namespace PDFDesk.Desktop.ViewModels;

/// <summary>
/// Represents a single PDF file queued in the Combine Files workspace.
/// </summary>
public sealed partial class CombineFileItemViewModel : ViewModelBase, IDisposable
{
    public string FilePath { get; }
    public string FileName { get; }
    public int PageCount { get; }
    public bool IsMultiPage => PageCount > 1;
    public string PageCountLabel => PageCount == 1 ? "1 page" : $"{PageCount} pages";

    [ObservableProperty] private int _orderNumber;
    [ObservableProperty] private WriteableBitmap? _thumbnail;
    [ObservableProperty] private bool _isSelected;

    public CombineFileItemViewModel(string filePath, int pageCount, int orderNumber, WriteableBitmap? thumbnail)
    {
        FilePath = filePath;
        FileName = Path.GetFileName(filePath);
        PageCount = pageCount;
        _orderNumber = orderNumber;
        _thumbnail = thumbnail;
    }

    public void Dispose()
    {
        var old = Thumbnail;
        Thumbnail = null;
        old?.Dispose();
    }
}

/// <summary>
/// ViewModel for the Acrobat-style Combine Files workspace supporting incremental file addition,
/// drag-and-drop sequence reordering, deletion, grid/list views, thumbnail zoom, and live multi-page preview.
/// </summary>
public sealed partial class CombineFilesViewModel : ViewModelBase, IDisposable
{
    private readonly Func<IPdfRenderer> _rendererFactory;
    private readonly IPdfEditor _pdfEditor;
    private readonly CoordinateMapper _coordinateMapper;

    public ObservableCollection<CombineFileItemViewModel> Files { get; } = [];

    [ObservableProperty] private CombineFileItemViewModel? _selectedFile;
    [ObservableProperty] private bool _isGridView = true;
    [ObservableProperty] private double _thumbnailScale = 1.0;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = "Add 2 or more PDF files, drag to arrange their order, then click Combine.";
    [ObservableProperty] private string? _errorMessage;

    // Live Multi-Page Preview Overlay state
    [ObservableProperty] private bool _isPreviewOpen;
    [ObservableProperty] private CombineFileItemViewModel? _previewFile;
    [ObservableProperty] private int _previewPageIndex;
    [ObservableProperty] private WriteableBitmap? _previewBitmap;

    public bool HasFiles => Files.Count > 0;
    public bool CanCombine => Files.Count >= 2 && !IsBusy;
    public bool HasSelectedFile => SelectedFile is not null;
    public bool IsListView => !IsGridView;
    public double CardThumbnailWidth => Math.Round(136 * ThumbnailScale);
    public double CardThumbnailHeight => Math.Round(176 * ThumbnailScale);
    public string SummaryBadge => Files.Count == 0
        ? "No files added"
        : $"{Files.Count} {(Files.Count == 1 ? "file" : "files")} • {Files.Sum(f => f.PageCount)} pages";
    public string PreviewHeaderText => PreviewFile is not null
        ? $"{PreviewFile.FileName} — Page {PreviewPageIndex + 1} of {PreviewFile.PageCount}"
        : string.Empty;
    public bool CanPreviewPrev => PreviewFile is not null && PreviewPageIndex > 0;
    public bool CanPreviewNext => PreviewFile is not null && PreviewPageIndex < PreviewFile.PageCount - 1;

    public CombineFilesViewModel(
        Func<IPdfRenderer> rendererFactory,
        IPdfEditor pdfEditor,
        CoordinateMapper coordinateMapper)
    {
        _rendererFactory = rendererFactory;
        _pdfEditor = pdfEditor;
        _coordinateMapper = coordinateMapper;
    }

    partial void OnSelectedFileChanged(CombineFileItemViewModel? value)
    {
        OnPropertyChanged(nameof(HasSelectedFile));
        foreach (var f in Files)
        {
            f.IsSelected = ReferenceEquals(f, value);
        }
    }

    partial void OnIsGridViewChanged(bool value) => OnPropertyChanged(nameof(IsListView));
    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(CanCombine));

    partial void OnThumbnailScaleChanged(double value)
    {
        OnPropertyChanged(nameof(CardThumbnailWidth));
        OnPropertyChanged(nameof(CardThumbnailHeight));
    }

    partial void OnPreviewFileChanged(CombineFileItemViewModel? value)
    {
        OnPropertyChanged(nameof(PreviewHeaderText));
        OnPropertyChanged(nameof(CanPreviewPrev));
        OnPropertyChanged(nameof(CanPreviewNext));
    }

    partial void OnPreviewPageIndexChanged(int value)
    {
        OnPropertyChanged(nameof(PreviewHeaderText));
        OnPropertyChanged(nameof(CanPreviewPrev));
        OnPropertyChanged(nameof(CanPreviewNext));
    }

    public async Task AddFilesAsync(IEnumerable<string> filePaths)
    {
        ErrorMessage = null;
        IsBusy = true;

        try
        {
            foreach (var path in filePaths)
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    continue;
                }

                StatusText = $"Loading {Path.GetFileName(path)}...";

                using var renderer = _rendererFactory();
                var info = await renderer.OpenDocumentAsync(path);
                WriteableBitmap? thumb = null;

                if (info.PageCount > 0)
                {
                    var pageSize = renderer.GetPageSize(0);
                    var aspect = pageSize.HeightPoints / Math.Max(1.0, pageSize.WidthPoints);
                    const int pxW = 220;
                    var pxH = Math.Max(1, (int)Math.Round(pxW * aspect));
                    var rendered = await renderer.RenderPageAsync(0, pxW, pxH);
                    thumb = await Dispatcher.UIThread.InvokeAsync(() => BitmapConverter.ToWriteableBitmap(rendered));
                }

                var item = new CombineFileItemViewModel(path, info.PageCount, Files.Count + 1, thumb);
                Files.Add(item);
            }

            ReindexFiles();
            NotifyCollectionChanged();
            StatusText = Files.Count >= 2
                ? $"Ready to combine {Files.Count} files ({Files.Sum(f => f.PageCount)} total pages). Drag cards to reorder."
                : "Add at least one more PDF file to combine.";
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Could not load PDF: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void MoveFile(int fromIndex, int toIndex)
    {
        if (fromIndex < 0 || fromIndex >= Files.Count || toIndex < 0 || toIndex >= Files.Count || fromIndex == toIndex)
        {
            return;
        }

        var item = Files[fromIndex];
        Files.Move(fromIndex, toIndex);
        ReindexFiles();
        SelectedFile = item;
        StatusText = $"Moved '{item.FileName}' to position #{toIndex + 1}.";
    }

    [RelayCommand]
    public void RemoveFile(CombineFileItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        if (ReferenceEquals(SelectedFile, item))
        {
            SelectedFile = null;
        }

        if (ReferenceEquals(PreviewFile, item))
        {
            ClosePreview();
        }

        Files.Remove(item);
        item.Dispose();
        ReindexFiles();
        NotifyCollectionChanged();
        StatusText = $"Removed '{item.FileName}'.";
    }

    [RelayCommand]
    public void RemoveSelectedFile() => RemoveFile(SelectedFile);

    [RelayCommand]
    private void MoveSelectedLeft()
    {
        if (SelectedFile is null) return;
        var idx = Files.IndexOf(SelectedFile);
        if (idx > 0) MoveFile(idx, idx - 1);
    }

    [RelayCommand]
    private void MoveSelectedRight()
    {
        if (SelectedFile is null) return;
        var idx = Files.IndexOf(SelectedFile);
        if (idx >= 0 && idx < Files.Count - 1) MoveFile(idx, idx + 1);
    }

    [RelayCommand] private void SetGridView() => IsGridView = true;
    [RelayCommand] private void SetListView() => IsGridView = false;
    [RelayCommand] private void ZoomInCards() => ThumbnailScale = Math.Min(1.6, Math.Round(ThumbnailScale + 0.2, 2));
    [RelayCommand] private void ZoomOutCards() => ThumbnailScale = Math.Max(0.7, Math.Round(ThumbnailScale - 0.2, 2));

    // ── Live Multi-Page Preview ───────────────────────────────────────────────

    public async Task OpenPreviewAsync(CombineFileItemViewModel item)
    {
        PreviewFile = item;
        PreviewPageIndex = 0;
        IsPreviewOpen = true;
        await RenderPreviewPageAsync();
    }

    [RelayCommand]
    public async Task PreviewPreviousPageAsync()
    {
        if (CanPreviewPrev)
        {
            PreviewPageIndex--;
            await RenderPreviewPageAsync();
        }
    }

    [RelayCommand]
    public async Task PreviewNextPageAsync()
    {
        if (CanPreviewNext)
        {
            PreviewPageIndex++;
            await RenderPreviewPageAsync();
        }
    }

    [RelayCommand]
    public void ClosePreview()
    {
        IsPreviewOpen = false;
        PreviewFile = null;
        var old = PreviewBitmap;
        PreviewBitmap = null;
        old?.Dispose();
    }

    private async Task RenderPreviewPageAsync()
    {
        if (PreviewFile is null)
        {
            return;
        }

        try
        {
            using var renderer = _rendererFactory();
            await renderer.OpenDocumentAsync(PreviewFile.FilePath);
            var size = renderer.GetPageSize(PreviewPageIndex);
            var (pxW, pxH) = _coordinateMapper.GetPixelSize(size, zoom: 1.0, dpi: 110.0);
            var rendered = await renderer.RenderPageAsync(PreviewPageIndex, pxW, pxH);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var old = PreviewBitmap;
                PreviewBitmap = BitmapConverter.ToWriteableBitmap(rendered);
                old?.Dispose();
            });
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Preview failed: {ex.Message}";
        }
    }

    // ── Final Combine & Save ──────────────────────────────────────────────────

    public async Task<bool> CombineAndSaveAsync(string outputPath)
    {
        if (Files.Count < 2 || string.IsNullOrWhiteSpace(outputPath))
        {
            return false;
        }

        ErrorMessage = null;
        IsBusy = true;
        StatusText = $"Combining {Files.Count} PDF files...";

        try
        {
            var inputPaths = Files.Select(f => f.FilePath).ToList();
            await _pdfEditor.MergeAsync(inputPaths, outputPath);
            StatusText = $"Saved combined PDF to {Path.GetFileName(outputPath)}";
            return true;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Combine failed: {ex.Message}";
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ReindexFiles()
    {
        for (var i = 0; i < Files.Count; i++)
        {
            Files[i].OrderNumber = i + 1;
        }
    }

    private void NotifyCollectionChanged()
    {
        OnPropertyChanged(nameof(HasFiles));
        OnPropertyChanged(nameof(CanCombine));
        OnPropertyChanged(nameof(SummaryBadge));
    }

    public void Dispose()
    {
        ClosePreview();
        foreach (var file in Files)
        {
            file.Dispose();
        }
        Files.Clear();
    }
}
