using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PDFDesk.Core.Services;
using PDFDesk.Desktop.Services;

namespace PDFDesk.Desktop.Views;

public partial class PrintDialogWindow : Window
{
    private readonly int _totalPages;
    private readonly int _currentPageIndex;
    private readonly Func<int, bool, Task<RenderedPrintPage?>> _renderPreviewAsync;
    private int _previewListIndex;
    private IReadOnlyList<int> _selectedPageIndices = [0];
    private WriteableBitmap? _currentPreviewBitmap;

    public PrintJobOptions? ResultOptions { get; private set; }

    public PrintDialogWindow()
    {
        InitializeComponent();
        _totalPages = 1;
        _currentPageIndex = 0;
        _renderPreviewAsync = (_, _) => Task.FromResult<RenderedPrintPage?>(null);
    }

    public PrintDialogWindow(
        string fileName,
        int totalPages,
        int currentPageIndex,
        Func<int, bool, Task<RenderedPrintPage?>> renderPreviewAsync)
    {
        InitializeComponent();
        Title = $"Print — {fileName}";
        _totalPages = Math.Max(1, totalPages);
        _currentPageIndex = Math.Clamp(currentPageIndex, 0, _totalPages - 1);
        _renderPreviewAsync = renderPreviewAsync;

        PopulatePrinters();
        PagesRangeTextBox.Text = $"1-{_totalPages}";
        Opened += async (_, _) => await RefreshPreviewAsync();
        Closed += (_, _) =>
        {
            PreviewImage.Source = null;
            _currentPreviewBitmap?.Dispose();
            _currentPreviewBitmap = null;
        };
    }

    private void PopulatePrinters()
    {
        var printers = PrintService.GetInstalledPrinters();
        var defaultPrinter = PrintService.GetDefaultPrinterName();

        PrinterComboBox.ItemsSource = printers;
        if (printers.Count > 0)
        {
            var idx = defaultPrinter is not null
                ? printers.ToList().FindIndex(p => string.Equals(p, defaultPrinter, StringComparison.OrdinalIgnoreCase))
                : 0;
            PrinterComboBox.SelectedIndex = idx >= 0 ? idx : 0;
        }
        else
        {
            StatusText.Text = "No printers found on this system.";
            PrintButton.IsEnabled = false;
        }
    }

    private IReadOnlyList<int> ResolveSelectedPages()
    {
        if (PagesCurrentRadio.IsChecked == true)
        {
            return [_currentPageIndex];
        }

        if (PagesCustomRadio.IsChecked == true)
        {
            try
            {
                var parsed = PageRangeParser.Parse(PagesRangeTextBox.Text ?? string.Empty, _totalPages);
                if (parsed.Count > 0)
                {
                    return parsed;
                }
            }
            catch
            {
                // Fall back to current page while user is mid-typing
            }

            return [_currentPageIndex];
        }

        return Enumerable.Range(0, _totalPages).ToList();
    }

    private async Task RefreshPreviewAsync()
    {
        _selectedPageIndices = ResolveSelectedPages();
        _previewListIndex = Math.Clamp(_previewListIndex, 0, Math.Max(0, _selectedPageIndices.Count - 1));

        var pageIdx = _selectedPageIndices[_previewListIndex];
        PreviewPageCounterText.Text = $"Page {_previewListIndex + 1} of {_selectedPageIndices.Count} (PDF p.{pageIdx + 1})";
        PrevPreviewBtn.IsEnabled = _previewListIndex > 0;
        NextPreviewBtn.IsEnabled = _previewListIndex < _selectedPageIndices.Count - 1;

        var grayscale = GrayscaleCheckBox.IsChecked == true;
        var rendered = await _renderPreviewAsync(pageIdx, grayscale);
        if (rendered is null)
        {
            return;
        }

        var wIn = rendered.WidthPoints / 72.0;
        var hIn = rendered.HeightPoints / 72.0;
        var sizingLabel = SizeFitRadio.IsChecked == true ? "Fit"
            : SizeActualRadio.IsChecked == true ? "100%"
            : SizeShrinkRadio.IsChecked == true ? "Shrink"
            : $"{(int)(CustomScaleUpDown.Value ?? 100)}%";
        PreviewMetaText.Text = $"{wIn:F1} × {hIn:F1} in  •  Scale: {sizingLabel}";

        var bmp = new WriteableBitmap(
            new PixelSize(rendered.PixelWidth, rendered.PixelHeight),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);

        using (var fb = bmp.Lock())
        {
            Marshal.Copy(rendered.BgraPixels, 0, fb.Address, rendered.BgraPixels.Length);
        }

        var old = _currentPreviewBitmap;
        _currentPreviewBitmap = bmp;
        PreviewImage.Source = bmp;
        old?.Dispose();
    }

    private async void OnPreviewOptionChanged(object? sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        await RefreshPreviewAsync();
    }

    private async void OnPagesRangeTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (!IsLoaded) return;
        if (PagesCustomRadio.IsChecked != true)
        {
            PagesCustomRadio.IsChecked = true;
        }
        await RefreshPreviewAsync();
    }

    private async void OnCustomScaleChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (!IsLoaded) return;
        if (SizeCustomRadio.IsChecked != true)
        {
            SizeCustomRadio.IsChecked = true;
        }
        await RefreshPreviewAsync();
    }

    private async void OnPrevPreviewClick(object? sender, RoutedEventArgs e)
    {
        if (_previewListIndex > 0)
        {
            _previewListIndex--;
            await RefreshPreviewAsync();
        }
    }

    private async void OnNextPreviewClick(object? sender, RoutedEventArgs e)
    {
        if (_previewListIndex < _selectedPageIndices.Count - 1)
        {
            _previewListIndex++;
            await RefreshPreviewAsync();
        }
    }

    private void OnPrintConfirmClick(object? sender, RoutedEventArgs e)
    {
        var printer = PrinterComboBox.SelectedItem as string;
        if (string.IsNullOrWhiteSpace(printer))
        {
            StatusText.Text = "Please select a printer.";
            return;
        }

        var sizing = SizeActualRadio.IsChecked == true ? PrintSizingMode.ActualSize
            : SizeShrinkRadio.IsChecked == true ? PrintSizingMode.ShrinkOversized
            : SizeCustomRadio.IsChecked == true ? PrintSizingMode.CustomScale
            : PrintSizingMode.Fit;

        var orientation = OrientPortraitRadio.IsChecked == true ? PrintOrientationMode.Portrait
            : OrientLandscapeRadio.IsChecked == true ? PrintOrientationMode.Landscape
            : PrintOrientationMode.Auto;

        ResultOptions = new PrintJobOptions(
            PrinterName: printer,
            Copies: (int)(CopiesUpDown.Value ?? 1),
            Grayscale: GrayscaleCheckBox.IsChecked == true,
            PageIndices: ResolveSelectedPages(),
            SizingMode: sizing,
            CustomScalePercent: (int)(CustomScaleUpDown.Value ?? 100),
            Orientation: orientation);

        Close();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        ResultOptions = null;
        Close();
    }
}
