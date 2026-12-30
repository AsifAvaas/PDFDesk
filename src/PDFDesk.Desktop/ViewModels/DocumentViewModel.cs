using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFDesk.Core.Collections;
using PDFDesk.Core.Interfaces;
using PDFDesk.Core.Models;
using PDFDesk.Core.Services;
using PDFDesk.Desktop.Services;

namespace PDFDesk.Desktop.ViewModels;

/// <summary>
/// Represents a single open PDF document tab with independent zoom, view mode, virtualized page cache,
/// thumbnails, bookmarks, and full-text search state.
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
    private readonly CoordinateMapper _coordinateMapper;
    private readonly LruCache<int, WriteableBitmap> _bitmapCache;

    private CancellationTokenSource? _renderCts;
    private CancellationTokenSource? _searchCts;
    private int _renderGeneration;
    private double _lastScrollOffsetY;
    private double _lastViewportWidth = 900;
    private double _lastViewportHeight = 700;
    private bool _disposed;

    public ObservableCollection<PdfPageViewModel> Pages { get; } = [];
    public ObservableCollection<PdfPageViewModel> DisplayedPages { get; } = [];
    public ObservableCollection<PdfBookmarkItem> Bookmarks { get; } = [];

    private IReadOnlyList<TextSearchMatch> _searchMatches = [];

    public event Action<double>? ScrollOffsetRequested;

    [ObservableProperty]
    private string _filePath = string.Empty;

    [ObservableProperty]
    private string _fileName = "Untitled";

    [ObservableProperty]
    private int _pageCount;

    [ObservableProperty]
    private int _currentPage = 1;

    [ObservableProperty]
    private double _zoomLevel = 1.0;

    [ObservableProperty]
    private PdfViewMode _viewMode = PdfViewMode.Continuous;

    [ObservableProperty]
    private bool _invertPageColors;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _isSearchOpen;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private bool _searchMatchCase;

    [ObservableProperty]
    private int _activeSearchMatchIndex = -1;

    [ObservableProperty]
    private string _searchStatusText = string.Empty;

    public string ZoomPercentageText => $"{Math.Round(ZoomLevel * 100)}%";
    public string PageCounterText => PageCount > 0 ? $"Page {CurrentPage} of {PageCount}" : "No pages";
    public bool IsContinuousMode => ViewMode == PdfViewMode.Continuous;
    public bool IsSinglePageMode => ViewMode == PdfViewMode.SinglePage;
    public bool IsTwoPageMode => ViewMode == PdfViewMode.TwoPageSpread;
    public bool HasBookmarks => Bookmarks.Count > 0;
    public string CurrentPageDimensionsText =>
        PageCount > 0 && CurrentPage >= 1 && CurrentPage <= Pages.Count
            ? $"{Math.Round(Pages[CurrentPage - 1].PageSize.WidthPoints)} × {Math.Round(Pages[CurrentPage - 1].PageSize.HeightPoints)} pt"
            : "—";

    public DocumentViewModel(IPdfRenderer renderer, CoordinateMapper coordinateMapper, bool invertPageColors = false)
    {
        _renderer = renderer;
        _coordinateMapper = coordinateMapper;
        _invertPageColors = invertPageColors;
        _bitmapCache = new LruCache<int, WriteableBitmap>(MaxCachedPageBitmaps, OnBitmapEvicted);
    }

    partial void OnZoomLevelChanged(double value) => OnPropertyChanged(nameof(ZoomPercentageText));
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

            Pages.Clear();
            for (var i = 0; i < info.PageCount; i++)
            {
                var size = _renderer.GetPageSize(i);
                var canvasSize = _coordinateMapper.GetCanvasSize(size, ZoomLevel);
                var vm = new PdfPageViewModel(i, size, canvasSize.Width, canvasSize.Height)
                {
                    IsCurrentPage = i == 0
                };
                Pages.Add(vm);
            }

            CurrentPage = info.PageCount > 0 ? 1 : 0;
            RebuildDisplayedPages();
            StatusMessage = $"{FileName} ({PageCount} {(PageCount == 1 ? "page" : "pages")})";

            // Load bookmarks asynchronously without blocking initial page render
            _ = LoadBookmarksAsync();

            // Render only visible pages + buffer immediately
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
    public Task ZoomInAsync() => SetZoomAsync(ZoomLevel + ZoomStep);

    [RelayCommand]
    public Task ZoomOutAsync() => SetZoomAsync(ZoomLevel - ZoomStep);

    [RelayCommand]
    public Task ResetZoomAsync() => SetZoomAsync(1.0);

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

        var zoomW = availableWidth / baseSize.Width;
        var zoomH = availableHeight / baseSize.Height;
        return SetZoomAsync(Math.Min(zoomW, zoomH));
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
        }

        RebuildSearchHighlights();
        InvalidateRenderedBitmaps();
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
        await RenderVisibleRangeAsync();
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

    [RelayCommand]
    public void OpenSearch()
    {
        IsSearchOpen = true;
    }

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
            await JumpToPageAsync(matches[0].PageIndex);
        }
        catch (OperationCanceledException)
        {
            // Ignore superseded searches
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
        await JumpToPageAsync(_searchMatches[ActiveSearchMatchIndex].PageIndex);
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
        await JumpToPageAsync(_searchMatches[ActiveSearchMatchIndex].PageIndex);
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
                var pairStart = ((Math.Clamp(CurrentPage - 1, 0, Pages.Count - 1)) / 2) * 2;
                DisplayedPages.Add(Pages[pairStart]);
                if (pairStart + 1 < Pages.Count)
                {
                    DisplayedPages.Add(Pages[pairStart + 1]);
                }
                break;
        }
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
                var rendered = await _renderer.RenderPageAsync(
                    pageVm.PageIndex,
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
                    _bitmapCache.Set(pageVm.PageIndex, bitmap);
                });
            }

            // Lazily render thumbnails for nearby pages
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

                var aspect = pageVm.PageSize.HeightPoints / Math.Max(1.0, pageVm.PageSize.WidthPoints);
                var thumbH = Math.Max(1, (int)Math.Round(ThumbnailWidthPixels * aspect));
                var thumbRendered = await _renderer.RenderPageAsync(
                    pageVm.PageIndex,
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
            // Expected during rapid scrolling or zooming
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    private (int StartIndex, int EndIndex) GetTargetRenderRange()
    {
        if (Pages.Count == 0)
        {
            return (0, -1);
        }

        if (ViewMode != PdfViewMode.Continuous)
        {
            var first = DisplayedPages.Count > 0 ? DisplayedPages[0].PageIndex : 0;
            var last = DisplayedPages.Count > 0 ? DisplayedPages[^1].PageIndex : 0;
            return (first, last);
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
            // Non-fatal if bookmarks fail to parse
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
            if (match.PageIndex < 0 || match.PageIndex >= Pages.Count)
            {
                continue;
            }

            var pageVm = Pages[match.PageIndex];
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

    private void OnBitmapEvicted(int pageIndex, WriteableBitmap evictedBitmap)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (pageIndex >= 0 && pageIndex < Pages.Count && ReferenceEquals(Pages[pageIndex].Image, evictedBitmap))
            {
                Pages[pageIndex].ClearImageReference();
            }

            evictedBitmap.Dispose();
        });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _renderCts?.Cancel();
        _renderCts?.Dispose();
        _searchCts?.Cancel();
        _searchCts?.Dispose();

        foreach (var page in Pages)
        {
            page.Dispose();
        }

        Pages.Clear();
        DisplayedPages.Clear();
        _bitmapCache.Clear();
        _renderer.Dispose();
    }
}
