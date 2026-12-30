using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using PDFDesk.Core.Models;
using PDFDesk.Desktop.ViewModels;

namespace PDFDesk.Desktop.Views;

public partial class MainWindow : Window
{
    private DocumentViewModel? _subscribedDocument;
    private bool _isSyncingZoomSlider;

    public MainWindow()
    {
        InitializeComponent();
        AddHandler(PointerWheelChangedEvent, OnWindowPointerWheelChanged, RoutingStrategies.Tunnel);
        KeyDown += OnWindowKeyDown;
        DataContextChanged += OnWindowDataContextChanged;
    }

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    private void OnWindowDataContextChanged(object? sender, EventArgs e)
    {
        if (ViewModel is not null)
        {
            ViewModel.PropertyChanged += OnMainViewModelPropertyChanged;
            SubscribeToActiveDocument(ViewModel.ActiveDocument);
        }
    }

    private void OnMainViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.ActiveDocument) && ViewModel is not null)
        {
            SubscribeToActiveDocument(ViewModel.ActiveDocument);
        }
    }

    private void SubscribeToActiveDocument(DocumentViewModel? doc)
    {
        if (_subscribedDocument is not null)
        {
            _subscribedDocument.ScrollOffsetRequested -= OnDocumentScrollOffsetRequested;
        }

        _subscribedDocument = doc;

        if (_subscribedDocument is not null)
        {
            _subscribedDocument.ScrollOffsetRequested += OnDocumentScrollOffsetRequested;
            PushViewportMetrics();
        }
    }

    private void OnDocumentScrollOffsetRequested(double offsetY)
    {
        DocumentScrollViewer.Offset = new Vector(DocumentScrollViewer.Offset.X, offsetY);
    }

    private async void OnOpenFileClick(object? sender, RoutedEventArgs e)
    {
        await OpenPdfPickerAsync();
    }

    private void OnOpenSearchClick(object? sender, RoutedEventArgs e)
    {
        OpenAndFocusSearch();
    }

    private void OnDocumentTabClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DocumentViewModel doc } && ViewModel is not null)
        {
            ViewModel.SelectDocumentTabCommand.Execute(doc);
        }
    }

    private void OnCloseDocumentTabClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DocumentViewModel doc } && ViewModel is not null)
        {
            ViewModel.CloseDocumentCommand.Execute(doc);
        }
    }

    private async void OnThumbnailClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: int pageIndex } && ViewModel?.ActiveDocument is { } doc)
        {
            await doc.JumpToPageAsync(pageIndex);
        }
    }

    private async void OnBookmarkSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count > 0 &&
            e.AddedItems[0] is PdfBookmarkItem { PageIndex: { } pageIndex } &&
            ViewModel?.ActiveDocument is { } doc)
        {
            await doc.JumpToPageAsync(pageIndex);
        }
    }

    private async void OnZoomSliderValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isSyncingZoomSlider || ViewModel?.ActiveDocument is null)
        {
            return;
        }

        if (Math.Abs(e.NewValue - ViewModel.ActiveDocument.ZoomLevel) >= 0.02)
        {
            _isSyncingZoomSlider = true;
            try
            {
                await ViewModel.ActiveDocument.SetZoomAsync(e.NewValue);
            }
            finally
            {
                _isSyncingZoomSlider = false;
            }
        }
    }

    private async void OnSearchTextBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel?.ActiveDocument is not { } doc)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                await doc.PreviousSearchMatchCommand.ExecuteAsync(null);
            }
            else
            {
                await doc.ExecuteSearchCommand.ExecuteAsync(null);
            }
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            doc.CloseSearchCommand.Execute(null);
        }
    }

    private async void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        var doc = ViewModel.ActiveDocument;

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            switch (e.Key)
            {
                case Key.O:
                    e.Handled = true;
                    await OpenPdfPickerAsync();
                    return;
                case Key.W when doc is not null:
                    e.Handled = true;
                    ViewModel.CloseActiveDocumentCommand.Execute(null);
                    return;
                case Key.F when doc is not null:
                    e.Handled = true;
                    OpenAndFocusSearch();
                    return;
                case Key.OemPlus when doc is not null:
                case Key.Add when doc is not null:
                    e.Handled = true;
                    await doc.ZoomInCommand.ExecuteAsync(null);
                    return;
                case Key.OemMinus when doc is not null:
                case Key.Subtract when doc is not null:
                    e.Handled = true;
                    await doc.ZoomOutCommand.ExecuteAsync(null);
                    return;
                case Key.D0 when doc is not null:
                case Key.NumPad0 when doc is not null:
                    e.Handled = true;
                    await doc.ResetZoomCommand.ExecuteAsync(null);
                    return;
            }
        }

        if (doc is null)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Escape when doc.IsSearchOpen:
                e.Handled = true;
                doc.CloseSearchCommand.Execute(null);
                break;
            case Key.F3:
                e.Handled = true;
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                {
                    await doc.PreviousSearchMatchCommand.ExecuteAsync(null);
                }
                else
                {
                    await doc.NextSearchMatchCommand.ExecuteAsync(null);
                }
                break;
            case Key.PageDown when !doc.IsContinuousMode:
                e.Handled = true;
                await doc.NextPageCommand.ExecuteAsync(null);
                break;
            case Key.PageUp when !doc.IsContinuousMode:
                e.Handled = true;
                await doc.PreviousPageCommand.ExecuteAsync(null);
                break;
        }
    }

    private async void OnWindowPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (ViewModel?.ActiveDocument is not { } doc)
        {
            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            var delta = e.Delta.Y > 0 ? 0.25 : -0.25;
            await doc.SetZoomAsync(doc.ZoomLevel + delta);
        }
    }

    private void OnDocumentScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        PushViewportMetrics();
    }

    private void OnDocumentViewportSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        PushViewportMetrics();
    }

    private void PushViewportMetrics()
    {
        if (ViewModel?.ActiveDocument is { } doc)
        {
            doc.UpdateViewportMetrics(
                DocumentScrollViewer.Offset.Y,
                DocumentScrollViewer.Viewport.Width,
                DocumentScrollViewer.Viewport.Height);
        }
    }

    private void OpenAndFocusSearch()
    {
        if (ViewModel?.ActiveDocument is not { } doc)
        {
            return;
        }

        doc.OpenSearchCommand.Execute(null);
        SearchTextBox.Focus();
        SearchTextBox.SelectAll();
    }

    private async Task OpenPdfPickerAsync()
    {
        if (ViewModel is null || StorageProvider is null)
        {
            return;
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open PDF Document(s)",
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType("PDF Documents")
                {
                    Patterns = ["*.pdf"],
                    MimeTypes = ["application/pdf"]
                }
            ]
        });

        foreach (var file in files)
        {
            var localPath = file.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(localPath))
            {
                await ViewModel.OpenDocumentFromPathAsync(localPath);
            }
        }
    }
}
