using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using PDFDesk.Desktop.ViewModels;

namespace PDFDesk.Desktop.Views;

public partial class CombineFilesWindow : Window
{
    private const string CombineDragFormat = "PDFDesk.CombineFileIndex";

    private Point _dragStartPoint;
    private CombineFileItemViewModel? _dragSourceItem;
    private bool _dragStarted;

    /// <summary>
    /// Populated with the saved combined PDF path when the user completes Combine &amp; Save.
    /// </summary>
    public string? OutputPdfPath { get; private set; }

    public CombineFilesWindow()
    {
        InitializeComponent();
        KeyDown += OnWindowKeyDown;
    }

    public CombineFilesWindow(CombineFilesViewModel viewModel) : this()
    {
        DataContext = viewModel;
    }

    private CombineFilesViewModel? ViewModel => DataContext as CombineFilesViewModel;

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        if (e.Key == Key.Delete && ViewModel.HasSelectedFile && !ViewModel.IsPreviewOpen)
        {
            ViewModel.RemoveSelectedFileCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && ViewModel.IsPreviewOpen)
        {
            ViewModel.ClosePreviewCommand.Execute(null);
            e.Handled = true;
        }
    }

    private async void OnAddFilesClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null || StorageProvider is null)
        {
            return;
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Add PDF Files to Combine",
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

        var paths = files
            .Select(f => f.TryGetLocalPath())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Cast<string>()
            .ToList();

        if (paths.Count > 0)
        {
            await ViewModel.AddFilesAsync(paths);
        }
    }

    private async void OnCombineClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null || StorageProvider is null || !ViewModel.CanCombine)
        {
            return;
        }

        var dest = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Combined PDF",
            SuggestedFileName = "Combined.pdf",
            DefaultExtension = "pdf",
            FileTypeChoices =
            [
                new FilePickerFileType("PDF Documents")
                {
                    Patterns = ["*.pdf"],
                    MimeTypes = ["application/pdf"]
                }
            ]
        });

        var destPath = dest?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(destPath))
        {
            return;
        }

        var saved = await ViewModel.CombineAndSaveAsync(destPath);
        if (saved)
        {
            OutputPdfPath = destPath;
            Close(destPath);
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        OutputPdfPath = null;
        Close(null);
    }

    private async void OnPreviewCardClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CombineFileItemViewModel item } && ViewModel is not null)
        {
            await ViewModel.OpenPreviewAsync(item);
        }
    }

    private void OnRemoveCardClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CombineFileItemViewModel item } && ViewModel is not null)
        {
            ViewModel.RemoveFileCommand.Execute(item);
        }
    }

    // ── Drag-and-Drop Card Reordering ─────────────────────────────────────────

    private void OnFileCardLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is Border border)
        {
            border.RemoveHandler(DragDrop.DragOverEvent, OnFileCardDragOver);
            border.RemoveHandler(DragDrop.DropEvent, OnFileCardDrop);
            border.AddHandler(DragDrop.DragOverEvent, OnFileCardDragOver);
            border.AddHandler(DragDrop.DropEvent, OnFileCardDrop);
        }
    }

    private async void OnFileCardPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Border { Tag: CombineFileItemViewModel item } || ViewModel is null)
        {
            return;
        }

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        ViewModel.SelectedFile = item;

        if (e.ClickCount >= 2)
        {
            await ViewModel.OpenPreviewAsync(item);
            return;
        }

        _dragStartPoint = e.GetPosition(this);
        _dragSourceItem = item;
        _dragStarted = false;
    }

    private async void OnFileCardPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragSourceItem is null || _dragStarted || ViewModel is null)
        {
            return;
        }

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _dragSourceItem = null;
            return;
        }

        var current = e.GetPosition(this);
        if (Math.Abs(current.X - _dragStartPoint.X) > 6 || Math.Abs(current.Y - _dragStartPoint.Y) > 6)
        {
            _dragStarted = true;
            var srcIndex = ViewModel.Files.IndexOf(_dragSourceItem);
            if (srcIndex >= 0)
            {
                var data = new DataObject();
                data.Set(CombineDragFormat, srcIndex);
                await DragDrop.DoDragDrop(e, data, DragDropEffects.Move);
            }

            _dragSourceItem = null;
            _dragStarted = false;
        }
    }

    private static void OnFileCardDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.Data.Contains(CombineDragFormat)
            ? DragDropEffects.Move
            : DragDropEffects.None;
    }

    private void OnFileCardDrop(object? sender, DragEventArgs e)
    {
        if (sender is Border { Tag: CombineFileItemViewModel targetItem } &&
            e.Data.Get(CombineDragFormat) is int sourceIndex &&
            ViewModel is not null)
        {
            var targetIndex = ViewModel.Files.IndexOf(targetItem);
            if (targetIndex >= 0 && sourceIndex != targetIndex)
            {
                ViewModel.MoveFile(sourceIndex, targetIndex);
            }
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        ViewModel?.Dispose();
    }
}
