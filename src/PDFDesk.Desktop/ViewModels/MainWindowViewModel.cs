using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFDesk.Core.Interfaces;
using PDFDesk.Core.Models;
using PDFDesk.Core.Services;
using PDFDesk.Desktop.Services;

namespace PDFDesk.Desktop.ViewModels;

public sealed partial class MainWindowViewModel : ViewModelBase, IDisposable
{
    private const double MinZoom = 0.25;
    private const double MaxZoom = 4.0;
    private const double ZoomStep = 0.25;
    private const double PageVerticalMargin = 16.0;

    private readonly IPdfRenderer _pdfRenderer;
    private readonly CoordinateMapper _coordinateMapper;
    private CancellationTokenSource? _renderCts;

    public ObservableCollection<PdfPageViewModel> Pages { get; } = [];

    [ObservableProperty]
    private string _title = "PDFDesk";

    [ObservableProperty]
    private bool _hasDocument;

    [ObservableProperty]
    private string _fileName = "No document open";

    [ObservableProperty]
    private int _pageCount;

    [ObservableProperty]
    private int _currentPage;

    [ObservableProperty]
    private double _zoomLevel = 1.0;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string _statusMessage;

    [ObservableProperty]
    private string _engineStatus;

    [ObservableProperty]
    private string? _errorMessage;

    public string ZoomPercentageText => $"{Math.Round(ZoomLevel * 100)}%";
    public string PageCounterText => HasDocument ? $"Page {CurrentPage} of {PageCount}" : "No pages";

    public MainWindowViewModel(IPdfRenderer pdfRenderer, CoordinateMapper coordinateMapper)
    {
        _pdfRenderer = pdfRenderer;
        _coordinateMapper = coordinateMapper;
        _engineStatus = _pdfRenderer.IsEngineAvailable
            ? "PDFium Engine: Ready"
            : "PDFium Engine: Unavailable";
        _statusMessage = "Open a local PDF file (Ctrl+O) to begin.";
    }

    partial void OnZoomLevelChanged(double value) => OnPropertyChanged(nameof(ZoomPercentageText));
    partial void OnHasDocumentChanged(bool value) => OnPropertyChanged(nameof(PageCounterText));
    partial void OnCurrentPageChanged(int value) => OnPropertyChanged(nameof(PageCounterText));
    partial void OnPageCountChanged(int value) => OnPropertyChanged(nameof(PageCounterText));

    public async Task OpenDocumentFromPathAsync(string filePath)
    {
        CancelActiveRender();
        ErrorMessage = null;
        IsLoading = true;
        StatusMessage = $"Opening {Path.GetFileName(filePath)}...";

        try
        {
            var info = await _pdfRenderer.OpenDocumentAsync(filePath);

            ClearPages();

            for (var i = 0; i < info.PageCount; i++)
            {
                var pageSize = _pdfRenderer.GetPageSize(i);
                var canvasSize = _coordinateMapper.GetCanvasSize(pageSize, ZoomLevel);
                Pages.Add(new PdfPageViewModel(i, pageSize, canvasSize.Width, canvasSize.Height));
            }

            FileName = info.FileName;
            Title = $"{info.FileName} — PDFDesk";
            PageCount = info.PageCount;
            CurrentPage = info.PageCount > 0 ? 1 : 0;
            HasDocument = true;
            StatusMessage = $"Loaded {info.FileName} ({info.PageCount} {(info.PageCount == 1 ? "page" : "pages")})";

            await RenderAllPagesAsync();
        }
        catch (OperationCanceledException)
        {
            // Ignore cancellation from rapid file switching
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            StatusMessage = "Failed to open PDF document.";
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private Task ZoomInAsync() => SetZoomAsync(ZoomLevel + ZoomStep);

    [RelayCommand]
    private Task ZoomOutAsync() => SetZoomAsync(ZoomLevel - ZoomStep);

    [RelayCommand]
    private Task ResetZoomAsync() => SetZoomAsync(1.0);

    public async Task SetZoomAsync(double targetZoom)
    {
        var clamped = Math.Clamp(Math.Round(targetZoom, 2), MinZoom, MaxZoom);
        if (Math.Abs(clamped - ZoomLevel) < 0.001)
        {
            return;
        }

        ZoomLevel = clamped;

        if (!HasDocument)
        {
            return;
        }

        foreach (var page in Pages)
        {
            var canvasSize = _coordinateMapper.GetCanvasSize(page.PageSize, ZoomLevel);
            page.DisplayWidth = canvasSize.Width;
            page.DisplayHeight = canvasSize.Height;
        }

        await RenderAllPagesAsync();
    }

    public void UpdateCurrentPageFromScroll(double verticalOffset)
    {
        if (!HasDocument || Pages.Count == 0)
        {
            return;
        }

        var accumulatedHeight = 0.0;
        for (var i = 0; i < Pages.Count; i++)
        {
            var pageBlockHeight = Pages[i].DisplayHeight + PageVerticalMargin;
            if (verticalOffset < accumulatedHeight + pageBlockHeight * 0.65)
            {
                CurrentPage = i + 1;
                return;
            }

            accumulatedHeight += pageBlockHeight;
        }

        CurrentPage = Pages.Count;
    }

    private async Task RenderAllPagesAsync()
    {
        CancelActiveRender();
        var cts = new CancellationTokenSource();
        _renderCts = cts;
        var token = cts.Token;

        IsLoading = true;
        StatusMessage = $"Rendering {PageCount} {(PageCount == 1 ? "page" : "pages")} at {ZoomPercentageText}...";

        try
        {
            var snapshot = Pages.ToArray();
            foreach (var pageVm in snapshot)
            {
                token.ThrowIfCancellationRequested();

                var (pxW, pxH) = _coordinateMapper.GetPixelSize(pageVm.PageSize, ZoomLevel);
                var rendered = await _pdfRenderer.RenderPageAsync(
                    pageVm.PageIndex,
                    pxW,
                    pxH,
                    pageVm.PageSize.Rotation,
                    token);

                token.ThrowIfCancellationRequested();

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (!token.IsCancellationRequested)
                    {
                        var bitmap = BitmapConverter.ToWriteableBitmap(rendered);
                        pageVm.UpdateBitmap(bitmap);
                    }
                });
            }

            if (!token.IsCancellationRequested)
            {
                StatusMessage = $"{FileName} — Ready ({ZoomPercentageText})";
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when zooming rapidly or opening another document
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            StatusMessage = "Error while rendering page.";
        }
        finally
        {
            if (_renderCts == cts)
            {
                IsLoading = false;
            }
        }
    }

    private void CancelActiveRender()
    {
        if (_renderCts is null)
        {
            return;
        }

        _renderCts.Cancel();
        _renderCts.Dispose();
        _renderCts = null;
    }

    private void ClearPages()
    {
        foreach (var page in Pages)
        {
            page.Dispose();
        }

        Pages.Clear();
    }

    public void Dispose()
    {
        CancelActiveRender();
        ClearPages();
        _pdfRenderer.Dispose();
    }
}
