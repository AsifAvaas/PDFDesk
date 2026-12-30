using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using PDFDesk.Desktop.ViewModels;

namespace PDFDesk.Desktop.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        AddHandler(PointerWheelChangedEvent, OnWindowPointerWheelChanged, RoutingStrategies.Tunnel);
        KeyDown += OnWindowKeyDown;
    }

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    private async void OnOpenFileClick(object? sender, RoutedEventArgs e)
    {
        await OpenPdfPickerAsync();
    }

    private async void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            switch (e.Key)
            {
                case Key.O:
                    e.Handled = true;
                    await OpenPdfPickerAsync();
                    break;
                case Key.OemPlus:
                case Key.Add:
                    e.Handled = true;
                    await ViewModel.ZoomInCommand.ExecuteAsync(null);
                    break;
                case Key.OemMinus:
                case Key.Subtract:
                    e.Handled = true;
                    await ViewModel.ZoomOutCommand.ExecuteAsync(null);
                    break;
                case Key.D0:
                case Key.NumPad0:
                    e.Handled = true;
                    await ViewModel.ResetZoomCommand.ExecuteAsync(null);
                    break;
            }
        }
    }

    private async void OnWindowPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (ViewModel is null || !ViewModel.HasDocument)
        {
            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            var delta = e.Delta.Y > 0 ? 0.25 : -0.25;
            await ViewModel.SetZoomAsync(ViewModel.ZoomLevel + delta);
        }
    }

    private void OnDocumentScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (sender is ScrollViewer scrollViewer)
        {
            ViewModel?.UpdateCurrentPageFromScroll(scrollViewer.Offset.Y);
        }
    }

    private async Task OpenPdfPickerAsync()
    {
        if (ViewModel is null || StorageProvider is null)
        {
            return;
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open PDF Document",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("PDF Documents")
                {
                    Patterns = ["*.pdf"],
                    MimeTypes = ["application/pdf"]
                }
            ]
        });

        var selectedFile = files.FirstOrDefault();
        var localPath = selectedFile?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(localPath))
        {
            await ViewModel.OpenDocumentFromPathAsync(localPath);
        }
    }
}
