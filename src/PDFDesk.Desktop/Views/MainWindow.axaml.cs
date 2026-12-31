using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PDFDesk.Core.Interfaces;
using PDFDesk.Core.Models;
using PDFDesk.Desktop.Services;
using PDFDesk.Desktop.ViewModels;

namespace PDFDesk.Desktop.Views;

public partial class MainWindow : Window
{
    private const string ThumbnailDragFormat = "PDFDesk.ThumbnailPageIndex";
    private const double AutoScrollDeadZonePixels = 6.0;
    private const double AutoScrollMaxSpeedPerTick = 140.0;

    private DocumentViewModel? _subscribedDocument;
    private bool _isSyncingZoomSlider;
    private bool _allowCloseWithoutPrompt;
    private bool _isHandlingClosePrompt;
    private double _lastNormalWidth = 1380;
    private double _lastNormalHeight = 860;
    private WindowState _initialWindowState = WindowState.Maximized;

    // Thumbnail drag-and-drop state
    private Point _thumbnailDragStart;
    private int? _thumbnailDragSourceIndex;
    private bool _thumbnailDragStarted;

    // Acrobat-style Edit PDF object drag-to-reposition & corner resize state
    private EditableObjectViewModel? _draggingEditableObj;
    private EditableObjectSnapshot? _draggingEditableBefore;
    private bool _isResizingEditableObj;
    private Point _editableDragLastPoint;

    // Middle-mouse hold-and-drag auto-scroll state
    private readonly DispatcherTimer _autoScrollTimer;
    private bool _isAutoScrolling;
    private Point _autoScrollAnchor;
    private Point _autoScrollCurrent;

    public MainWindow()
    {
        InitializeComponent();

        _autoScrollTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _autoScrollTimer.Tick += OnAutoScrollTick;

        AddHandler(PointerWheelChangedEvent, OnWindowPointerWheelChanged, RoutingStrategies.Tunnel);
        DocumentScrollViewer.AddHandler(PointerPressedEvent, OnViewportPointerPressed, RoutingStrategies.Tunnel);
        DocumentScrollViewer.AddHandler(PointerMovedEvent, OnViewportPointerMoved, RoutingStrategies.Tunnel);
        DocumentScrollViewer.AddHandler(PointerReleasedEvent, OnViewportPointerReleased, RoutingStrategies.Tunnel);
        DocumentScrollViewer.PointerCaptureLost += (_, _) => StopAutoScroll();

        KeyDown += OnWindowKeyDown;
        Closing += OnWindowClosing;
        DataContextChanged += OnWindowDataContextChanged;

        // Restore last saved window dimensions & Maximized/FullScreen/Windowed state
        var savedState = WindowStateService.Load();
        _lastNormalWidth = Math.Clamp(savedState.Width, 960, 4096);
        _lastNormalHeight = Math.Clamp(savedState.Height, 580, 2160);
        Width = _lastNormalWidth;
        Height = _lastNormalHeight;

        if (Enum.TryParse<WindowState>(savedState.WindowState, ignoreCase: true, out var parsedState) &&
            parsedState != WindowState.Minimized)
        {
            _initialWindowState = parsedState;
        }

        Opened += (_, _) =>
        {
            if (_initialWindowState is WindowState.Maximized or WindowState.FullScreen)
            {
                WindowState = _initialWindowState;
            }
        };

        Resized += (_, e) =>
        {
            if (WindowState == WindowState.Normal && e.ClientSize.Width >= 960 && e.ClientSize.Height >= 580)
            {
                _lastNormalWidth = e.ClientSize.Width;
                _lastNormalHeight = e.ClientSize.Height;
            }
        };
    }

    private async void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowCloseWithoutPrompt || ViewModel is null)
        {
            WindowStateService.Save(WindowState, _lastNormalWidth, _lastNormalHeight);
            return;
        }

        var unsavedDocs = ViewModel.OpenDocuments.Where(d => d.HasUnsavedChanges).ToList();
        if (unsavedDocs.Count == 0)
        {
            WindowStateService.Save(WindowState, _lastNormalWidth, _lastNormalHeight);
            return;
        }

        // Cancel immediate close so we can asynchronously ask the user for each unsaved document
        e.Cancel = true;

        if (_isHandlingClosePrompt)
        {
            return;
        }

        _isHandlingClosePrompt = true;
        try
        {
            foreach (var doc in unsavedDocs)
            {
                doc.EndInlineEdit();
                var choice = await ShowUnsavedChangesDialogAsync(doc.FileName);
                if (choice == "Cancel")
                {
                    return;
                }

                if (choice == "Save")
                {
                    await doc.SaveAsync();
                }
            }

            _allowCloseWithoutPrompt = true;
            Close();
        }
        catch (Exception ex)
        {
            ViewModel.ErrorMessage = $"Could not save before closing: {ex.Message}";
        }
        finally
        {
            _isHandlingClosePrompt = false;
        }
    }

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;

    // ── Middle-Mouse Hold-and-Drag Auto-Scroll ────────────────────────────────

    private void OnViewportPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ViewModel?.ActiveDocument is null)
        {
            return;
        }

        var point = e.GetCurrentPoint(ViewportContainer);
        if (point.Properties.IsMiddleButtonPressed)
        {
            _isAutoScrolling = true;
            _autoScrollAnchor = point.Position;
            _autoScrollCurrent = point.Position;

            Canvas.SetLeft(AutoScrollIndicator, _autoScrollAnchor.X - AutoScrollIndicator.Width / 2.0);
            Canvas.SetTop(AutoScrollIndicator, _autoScrollAnchor.Y - AutoScrollIndicator.Height / 2.0);
            AutoScrollIndicator.IsVisible = true;
            DocumentScrollViewer.Cursor = new Cursor(StandardCursorType.SizeNorthSouth);

            e.Pointer.Capture(DocumentScrollViewer);
            _autoScrollTimer.Start();
            e.Handled = true;
        }
    }

    private void OnViewportPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isAutoScrolling)
        {
            return;
        }

        var point = e.GetCurrentPoint(ViewportContainer);
        if (!point.Properties.IsMiddleButtonPressed)
        {
            StopAutoScroll();
            return;
        }

        _autoScrollCurrent = point.Position;
        e.Handled = true;
    }

    private void OnViewportPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_isAutoScrolling && e.InitialPressMouseButton == MouseButton.Middle)
        {
            StopAutoScroll();
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    private void OnAutoScrollTick(object? sender, EventArgs e)
    {
        if (!_isAutoScrolling)
        {
            _autoScrollTimer.Stop();
            return;
        }

        var dx = ComputeAutoScrollVelocity(_autoScrollCurrent.X - _autoScrollAnchor.X);
        var dy = ComputeAutoScrollVelocity(_autoScrollCurrent.Y - _autoScrollAnchor.Y);

        if (Math.Abs(dx) < 0.01 && Math.Abs(dy) < 0.01)
        {
            return;
        }

        var maxX = Math.Max(0, DocumentScrollViewer.Extent.Width - DocumentScrollViewer.Viewport.Width);
        var maxY = Math.Max(0, DocumentScrollViewer.Extent.Height - DocumentScrollViewer.Viewport.Height);

        var nextX = Math.Clamp(DocumentScrollViewer.Offset.X + dx, 0, maxX);
        var nextY = Math.Clamp(DocumentScrollViewer.Offset.Y + dy, 0, maxY);

        DocumentScrollViewer.Offset = new Vector(nextX, nextY);
    }

    private static double ComputeAutoScrollVelocity(double delta)
    {
        var abs = Math.Abs(delta);
        if (abs <= AutoScrollDeadZonePixels)
        {
            return 0;
        }

        var excess = abs - AutoScrollDeadZonePixels;
        var speed = Math.Min(AutoScrollMaxSpeedPerTick, excess * 0.24 + excess * excess * 0.0025);
        return Math.Sign(delta) * speed;
    }

    private void StopAutoScroll()
    {
        if (!_isAutoScrolling)
        {
            return;
        }

        _isAutoScrolling = false;
        _autoScrollTimer.Stop();
        AutoScrollIndicator.IsVisible = false;
        DocumentScrollViewer.Cursor = Cursor.Default;
    }

    // ── Thumbnail Drag-and-Drop Reordering ────────────────────────────────────

    private void OnThumbnailContainerLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is Border border)
        {
            border.RemoveHandler(DragDrop.DragOverEvent, OnThumbnailDragOver);
            border.RemoveHandler(DragDrop.DropEvent, OnThumbnailDrop);
            border.AddHandler(DragDrop.DragOverEvent, OnThumbnailDragOver);
            border.AddHandler(DragDrop.DropEvent, OnThumbnailDrop);
        }
    }

    private void OnThumbnailPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Border { Tag: int pageIndex } border &&
            e.GetCurrentPoint(border).Properties.IsLeftButtonPressed)
        {
            _thumbnailDragStart = e.GetPosition(this);
            _thumbnailDragSourceIndex = pageIndex;
            _thumbnailDragStarted = false;
        }
    }

    private async void OnThumbnailPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_thumbnailDragSourceIndex is not { } srcIdx || _thumbnailDragStarted)
        {
            return;
        }

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _thumbnailDragSourceIndex = null;
            return;
        }

        var current = e.GetPosition(this);
        if (Math.Abs(current.X - _thumbnailDragStart.X) > 6 || Math.Abs(current.Y - _thumbnailDragStart.Y) > 6)
        {
            _thumbnailDragStarted = true;
            var data = new DataObject();
            data.Set(ThumbnailDragFormat, srcIdx);
            await DragDrop.DoDragDrop(e, data, DragDropEffects.Move);
            _thumbnailDragSourceIndex = null;
            _thumbnailDragStarted = false;
        }
    }

    private async void OnThumbnailPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_thumbnailDragStarted &&
            sender is Border { Tag: int pageIndex } &&
            ViewModel?.ActiveDocument is { } doc)
        {
            await doc.JumpToPageAsync(pageIndex);
        }

        _thumbnailDragSourceIndex = null;
        _thumbnailDragStarted = false;
    }

    private static void OnThumbnailDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.Data.Contains(ThumbnailDragFormat)
            ? DragDropEffects.Move
            : DragDropEffects.None;
    }

    private async void OnThumbnailDrop(object? sender, DragEventArgs e)
    {
        if (sender is Border { Tag: int targetIndex } &&
            e.Data.Get(ThumbnailDragFormat) is int sourceIndex &&
            ViewModel?.ActiveDocument is { } doc &&
            sourceIndex != targetIndex)
        {
            await doc.MovePageAsync(sourceIndex, targetIndex);
        }
    }

    // ── Active Document Sync ──────────────────────────────────────────────────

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
            _subscribedDocument.PropertyChanged -= OnSubscribedDocumentPropertyChanged;
            _subscribedDocument.InlineEditorFocusRequested -= OnInlineEditorFocusRequested;
        }

        _subscribedDocument = doc;

        if (_subscribedDocument is not null)
        {
            _subscribedDocument.ScrollOffsetRequested += OnDocumentScrollOffsetRequested;
            _subscribedDocument.PropertyChanged += OnSubscribedDocumentPropertyChanged;
            _subscribedDocument.InlineEditorFocusRequested += OnInlineEditorFocusRequested;
            PushViewportMetrics();
        }
    }

    private Point? _pendingRichEditorClickPoint;

    private void OnInlineEditorFocusRequested()
    {
        var clickPoint = _pendingRichEditorClickPoint;
        _pendingRichEditorClickPoint = null;

        Dispatcher.UIThread.Post(() =>
        {
            var richEditor = this.GetVisualDescendants()
                .OfType<PDFDesk.Desktop.Controls.RichTextEditor>()
                .FirstOrDefault(ed => ed.Tag as string == "InlineEditor" && ed.IsEffectivelyVisible);

            if (richEditor is not null)
            {
                richEditor.Focus();
                if (clickPoint is { } pt)
                {
                    richEditor.PlaceCaretAtPoint(pt);
                }
                else
                {
                    var end = richEditor.Text?.Length ?? 0;
                    richEditor.SelectionStart = end;
                    richEditor.SelectionEnd = end;
                }
                return;
            }

            var editor = this.GetVisualDescendants()
                .OfType<TextBox>()
                .FirstOrDefault(tb => tb.Tag as string == "InlineEditor" && tb.IsEffectivelyVisible);

            if (editor is not null)
            {
                editor.Focus();
                editor.CaretIndex = editor.Text?.Length ?? 0;
            }
        }, DispatcherPriority.Loaded);
    }

    private void OnSubscribedDocumentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (ViewModel is null || _subscribedDocument is null)
        {
            return;
        }

        if (e.PropertyName == nameof(DocumentViewModel.StatusMessage))
        {
            ViewModel.StatusMessage = _subscribedDocument.StatusMessage;
        }
        else if (e.PropertyName == nameof(DocumentViewModel.TabTitle))
        {
            Title = ViewModel.WindowTitle;
        }
    }

    private void OnDocumentScrollOffsetRequested(double offsetY)
    {
        DocumentScrollViewer.Offset = new Vector(DocumentScrollViewer.Offset.X, offsetY);
    }

    // ── File, Save, Merge, Split, Export Pickers ──────────────────────────────

    private async void OnOpenFileClick(object? sender, RoutedEventArgs e) => await OpenPdfPickerAsync();

    private void OnMenuToggleClick(object? sender, RoutedEventArgs e) =>
        ViewModel?.ToggleAllToolsCommand.Execute(null);

    private async void OnAllToolsEditPdfClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        ViewModel.SelectRibbonTabCommand.Execute("Edit");
        if (ViewModel.ActiveDocument is { } doc && !doc.IsEditContentMode)
        {
            await doc.ToggleEditContentModeCommand.ExecuteAsync(null);
        }
    }

    private void OnAllToolsOrganizePagesClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null)
        {
            ViewModel.SelectRibbonTabCommand.Execute("Pages");
            ViewModel.ToggleRightPanelCommand.Execute("Thumbnails");
        }
    }

    private async void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.ActiveDocument is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(ViewModel.ActiveDocument.FilePath))
        {
            await SaveAsPickerAsync();
            return;
        }

        await ViewModel.SaveActiveDocumentAsync();
        Title = ViewModel.WindowTitle;
    }

    private async void OnPrintClick(object? sender, RoutedEventArgs e)
    {
        await ShowPrintDialogAndPrintAsync();
    }

    private async Task ShowPrintDialogAndPrintAsync()
    {
        if (ViewModel?.ActiveDocument is not { } doc)
        {
            return;
        }

        var dlg = new PrintDialogWindow(
            doc.FileName,
            doc.PageCount,
            Math.Max(0, doc.CurrentPage - 1),
            (pageIdx, grayscale) => doc.RenderPageForPrintPreviewAsync(pageIdx, grayscale));

        await dlg.ShowDialog(this);

        if (dlg.ResultOptions is { } options)
        {
            await doc.PrintWithOptionsAsync(options);
            ViewModel.StatusMessage = doc.StatusMessage;
            if (!string.IsNullOrWhiteSpace(doc.ErrorMessage))
            {
                ViewModel.ErrorMessage = doc.ErrorMessage;
            }
        }
    }

    private void OnDocumentPropertiesClick(object? sender, RoutedEventArgs e)
    {
        ViewModel?.OpenInspectorPanel();
    }

    private async void OnMenuCloseCurrentTabClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.ActiveDocument is { } doc)
        {
            await RequestCloseDocumentAsync(doc);
        }
    }

    private void OnExitApplicationClick(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    private async void OnSaveAsClick(object? sender, RoutedEventArgs e) => await SaveAsPickerAsync();

    private async void OnMergePdfsClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        var combineVm = ViewModel.CreateCombineFilesViewModel();
        var combineWindow = new CombineFilesWindow(combineVm);
        var outputPath = await combineWindow.ShowDialog<string?>(this);

        if (!string.IsNullOrWhiteSpace(outputPath) && File.Exists(outputPath))
        {
            await ViewModel.OpenDocumentFromPathAsync(outputPath);
            ViewModel.StatusMessage = $"Combined PDF saved and opened: {Path.GetFileName(outputPath)}";
        }
    }

    private async void OnExtractPagesClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.ActiveDocument is not { } doc || StorageProvider is null)
        {
            return;
        }

        var dest = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Extracted Pages",
            SuggestedFileName = $"{Path.GetFileNameWithoutExtension(doc.FileName)}_extracted.pdf",
            DefaultExtension = "pdf",
            FileTypeChoices = [PdfFileType()]
        });

        var destPath = dest?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(destPath))
        {
            return;
        }

        try
        {
            await doc.ExtractPagesAsync(doc.SplitRangeText, destPath);
            ViewModel.StatusMessage = doc.StatusMessage;
        }
        catch (Exception ex)
        {
            ViewModel.ErrorMessage = ex.Message;
        }
    }

    private async void OnExportCurrentPngClick(object? sender, RoutedEventArgs e) =>
        await ExportCurrentPageAsync(PageImageExportFormat.Png);

    private async void OnExportCurrentJpgClick(object? sender, RoutedEventArgs e) =>
        await ExportCurrentPageAsync(PageImageExportFormat.Jpeg);

    private async Task ExportCurrentPageAsync(PageImageExportFormat format)
    {
        if (ViewModel?.ActiveDocument is not { } doc || StorageProvider is null)
        {
            return;
        }

        var ext = format == PageImageExportFormat.Jpeg ? "jpg" : "png";
        var fileType = format == PageImageExportFormat.Jpeg
            ? new FilePickerFileType("JPEG Image") { Patterns = ["*.jpg", "*.jpeg"], MimeTypes = ["image/jpeg"] }
            : new FilePickerFileType("PNG Image") { Patterns = ["*.png"], MimeTypes = ["image/png"] };

        var dest = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = $"Export Page {doc.CurrentPage} as {format}",
            SuggestedFileName = $"{Path.GetFileNameWithoutExtension(doc.FileName)}_page_{doc.CurrentPage}.{ext}",
            DefaultExtension = ext,
            FileTypeChoices = [fileType]
        });

        var destPath = dest?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(destPath))
        {
            await doc.ExportCurrentPageAsImageAsync(destPath, format);
            ViewModel.StatusMessage = doc.StatusMessage;
        }
    }

    private async void OnExportAllPngClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.ActiveDocument is not { } doc || StorageProvider is null)
        {
            return;
        }

        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose Folder to Export All Pages as PNG",
            AllowMultiple = false
        });

        var folderPath = folders.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(folderPath))
        {
            await doc.ExportAllPagesAsImagesAsync(folderPath, PageImageExportFormat.Png);
            ViewModel.StatusMessage = doc.StatusMessage;
        }
    }

    private async void OnInsertImageClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.ActiveDocument is not { } doc || StorageProvider is null)
        {
            return;
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select Image to Insert",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Images")
                {
                    Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.webp"],
                    MimeTypes = ["image/png", "image/jpeg"]
                }
            ]
        });

        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
        {
            try
            {
                doc.InsertImageOnCurrentPage(path);
                ViewModel.OpenInspectorPanel();
                ViewModel.StatusMessage = doc.StatusMessage;
            }
            catch (Exception ex)
            {
                ViewModel.ErrorMessage = ex.Message;
            }
        }
    }

    private async void OnSignDocumentClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        if (ViewModel.ActiveDocument is not { } doc)
        {
            ViewModel.StatusMessage = "Open a PDF document first to sign it.";
            return;
        }

        try
        {
            var modal = new SignatureModalWindow();
            var result = await modal.ShowDialog<SignatureModalResult?>(this);
            if (result is not null)
            {
                doc.PlaceSignatureOnCurrentPage(result.BgraPixels, result.Width, result.Height, result.DisplayName);
                ViewModel.StatusMessage = doc.StatusMessage;
            }
        }
        catch (Exception ex)
        {
            ViewModel.ErrorMessage = $"E-Sign error: {ex.Message}";
        }
    }

    private async void OnCommentItemClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: AnnotationListItem item } && ViewModel?.ActiveDocument is { } doc)
        {
            doc.SelectAnnotation(item.Annotation, item.Page);
            ViewModel.OpenInspectorPanel();
            await doc.JumpToPageAsync(item.Page.PageIndex);
        }
    }

    private void OnEditableBoxPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Border { Tag: EditableObjectViewModel obj } border ||
            ViewModel?.ActiveDocument is not { } doc ||
            !e.GetCurrentPoint(border).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (obj.IsTextObject)
        {
            // Click directly inside an existing PDF text box -> open inline editing immediately at clicked letter!
            _pendingRichEditorClickPoint = e.GetPosition(border);
            doc.SelectEditableObject(obj, startInlineTextEdit: true);
        }
        else
        {
            // Images & vectors: select and start smooth drag-to-reposition immediately!
            doc.SelectEditableObject(obj, startInlineTextEdit: false);
            _draggingEditableObj = obj;
            _draggingEditableBefore = obj.CaptureSnapshot();
            _isResizingEditableObj = false;
            _editableDragLastPoint = e.GetPosition(this);
            e.Pointer.Capture(border);
        }

        e.Handled = true;
    }

    private void OnEditableMoveHandlePressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Border { Tag: EditableObjectViewModel obj } handle ||
            ViewModel?.ActiveDocument is not { } doc ||
            !e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed)
        {
            return;
        }

        doc.SelectEditableObject(obj, startInlineTextEdit: false);
        _draggingEditableObj = obj;
        _draggingEditableBefore = obj.CaptureSnapshot();
        _isResizingEditableObj = false;
        _editableDragLastPoint = e.GetPosition(this);
        e.Pointer.Capture(handle);
        e.Handled = true;
    }

    private void OnEditableResizeHandlePressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Border { Tag: EditableObjectViewModel obj } grip ||
            ViewModel?.ActiveDocument is not { } doc ||
            !e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed)
        {
            return;
        }

        doc.SelectEditableObject(obj, startInlineTextEdit: false);
        _draggingEditableObj = obj;
        _draggingEditableBefore = obj.CaptureSnapshot();
        _isResizingEditableObj = true;
        _editableDragLastPoint = e.GetPosition(this);
        e.Pointer.Capture(grip);
        e.Handled = true;
    }

    private void OnEditableBoxPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_draggingEditableObj is null || ViewModel?.ActiveDocument is not { } doc)
        {
            return;
        }

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _draggingEditableObj = null;
            return;
        }

        var current = e.GetPosition(this);
        var dx = current.X - _editableDragLastPoint.X;
        var dy = current.Y - _editableDragLastPoint.Y;
        _editableDragLastPoint = current;

        if (_isResizingEditableObj)
        {
            _draggingEditableObj.ApplyCanvasResizeDelta(dx, dy, doc.ZoomLevel);
        }
        else
        {
            _draggingEditableObj.ApplyCanvasDragDelta(dx, dy, doc.ZoomLevel);
        }

        e.Handled = true;
    }

    private void OnEditableBoxPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_draggingEditableObj is not null)
        {
            var movedObj = _draggingEditableObj;
            var before = _draggingEditableBefore;
            var wasResize = _isResizingEditableObj;

            _draggingEditableObj = null;
            _draggingEditableBefore = null;
            _isResizingEditableObj = false;
            e.Pointer.Capture(null);

            if (before is not null && ViewModel?.ActiveDocument is { } doc)
            {
                var after = movedObj.CaptureSnapshot();
                var label = wasResize ? $"Resize {movedObj.TypeLabel}" : $"Move {movedObj.TypeLabel}";
                doc.RecordEditableObjectChangeWithUndo(movedObj, label, before, after);
            }

            e.Handled = true;
        }
    }

    private void OnEditableQuickDeleteClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: EditableObjectViewModel obj } && ViewModel?.ActiveDocument is { } doc)
        {
            doc.SelectEditableObject(obj, startInlineTextEdit: false);
            doc.DeleteSelectedEditableObjectCommand.Execute(null);
        }
    }

    private void OnEditableInlineTextBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel?.ActiveDocument is not { } doc || !e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            return;
        }

        switch (e.Key)
        {
            case Key.B:
                e.Handled = true;
                doc.ToggleSelectedObjectBoldCommand.Execute(null);
                break;
            case Key.I:
                e.Handled = true;
                doc.ToggleSelectedObjectItalicCommand.Execute(null);
                break;
            case Key.U:
                e.Handled = true;
                doc.ToggleSelectedObjectUnderlineCommand.Execute(null);
                break;
        }
    }

    // ── Phase 8: Metadata Scrub, Optimize, AES-256 Encrypt ────────────────────

    private async void OnScrubMetadataClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.ActiveDocument is not { } doc || StorageProvider is null)
        {
            return;
        }

        var dest = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Metadata-Scrubbed PDF",
            SuggestedFileName = $"{Path.GetFileNameWithoutExtension(doc.FileName)}_clean.pdf",
            DefaultExtension = "pdf",
            FileTypeChoices = [PdfFileType()]
        });

        var destPath = dest?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(destPath))
        {
            try
            {
                await doc.ScrubMetadataAsync(destPath);
                ViewModel.StatusMessage = doc.StatusMessage;
            }
            catch (Exception ex)
            {
                ViewModel.ErrorMessage = ex.Message;
            }
        }
    }

    private async void OnOptimizePdfClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.ActiveDocument is not { } doc || StorageProvider is null)
        {
            return;
        }

        var dest = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Optimized PDF",
            SuggestedFileName = $"{Path.GetFileNameWithoutExtension(doc.FileName)}_optimized.pdf",
            DefaultExtension = "pdf",
            FileTypeChoices = [PdfFileType()]
        });

        var destPath = dest?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(destPath))
        {
            try
            {
                await doc.OptimizeAsync(destPath);
                ViewModel.StatusMessage = doc.StatusMessage;
            }
            catch (Exception ex)
            {
                ViewModel.ErrorMessage = ex.Message;
            }
        }
    }

    private async void OnEncryptPdfClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.ActiveDocument is not { } doc || StorageProvider is null)
        {
            return;
        }

        var options = await ShowEncryptDialogAsync();
        if (options is null)
        {
            return;
        }

        var dest = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save AES-256 Encrypted PDF",
            SuggestedFileName = $"{Path.GetFileNameWithoutExtension(doc.FileName)}_protected.pdf",
            DefaultExtension = "pdf",
            FileTypeChoices = [PdfFileType()]
        });

        var destPath = dest?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(destPath))
        {
            try
            {
                await doc.EncryptAsync(destPath, options);
                ViewModel.StatusMessage = doc.StatusMessage;
            }
            catch (Exception ex)
            {
                ViewModel.ErrorMessage = ex.Message;
            }
        }
    }

    private async Task<PdfSecurityOptions?> ShowEncryptDialogAsync()
    {
        PdfSecurityOptions? result = null;
        var dialog = new Window
        {
            Title = "Encrypt PDF (AES-256)",
            Width = 420,
            Height = 270,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        var userPwd = new TextBox { Watermark = "User password (required to open)", PasswordChar = '•' };
        var ownerPwd = new TextBox { Watermark = "Owner password (optional)", PasswordChar = '•' };
        var allowPrint = new CheckBox { Content = "Allow Printing", IsChecked = true };
        var allowCopy = new CheckBox { Content = "Allow Copying Text/Images", IsChecked = false };

        var encryptBtn = new Button { Content = "Encrypt", Padding = new Thickness(14, 6) };
        var cancelBtn = new Button { Content = "Cancel", Padding = new Thickness(14, 6) };

        encryptBtn.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(userPwd.Text))
            {
                result = new PdfSecurityOptions(
                    UserPassword: userPwd.Text,
                    OwnerPassword: ownerPwd.Text ?? string.Empty,
                    AllowPrint: allowPrint.IsChecked == true,
                    AllowCopy: allowCopy.IsChecked == true);
                dialog.Close();
            }
        };
        cancelBtn.Click += (_, _) => dialog.Close();

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = "Set AES-256 password protection & permissions:", FontSize = 13 },
                userPwd,
                ownerPwd,
                allowPrint,
                allowCopy,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { cancelBtn, encryptBtn }
                }
            }
        };

        await dialog.ShowDialog(this);
        return result;
    }

    private void OnOpenSearchClick(object? sender, RoutedEventArgs e) => OpenAndFocusSearch();

    private void OnDocumentTabClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DocumentViewModel doc } && ViewModel is not null)
        {
            ViewModel.SelectDocumentTabCommand.Execute(doc);
        }
    }

    private async void OnCloseDocumentTabClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { Tag: DocumentViewModel doc })
        {
            try
            {
                await RequestCloseDocumentAsync(doc);
            }
            catch (Exception ex)
            {
                if (ViewModel is not null)
                {
                    ViewModel.ErrorMessage = $"Could not close tab cleanly: {ex.Message}";
                }
            }
        }
    }

    private async Task RequestCloseDocumentAsync(DocumentViewModel doc)
    {
        if (ViewModel is null)
        {
            return;
        }

        if (!doc.HasUnsavedChanges)
        {
            ViewModel.CloseDocument(doc);
            return;
        }

        var choice = await ShowUnsavedChangesDialogAsync(doc.FileName);
        if (choice == "Save")
        {
            await doc.SaveAsync();
            ViewModel.CloseDocument(doc);
        }
        else if (choice == "DontSave")
        {
            ViewModel.CloseDocument(doc);
        }
    }

    private async Task<string> ShowUnsavedChangesDialogAsync(string fileName)
    {
        var result = "Cancel";
        var dialog = new Window
        {
            Title = "Unsaved Changes",
            Width = 420,
            Height = 160,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        var saveBtn = new Button { Content = "Save", Padding = new Thickness(14, 6) };
        var dontSaveBtn = new Button { Content = "Don't Save", Padding = new Thickness(14, 6) };
        var cancelBtn = new Button { Content = "Cancel", Padding = new Thickness(14, 6) };

        saveBtn.Click += (_, _) => { result = "Save"; dialog.Close(); };
        dontSaveBtn.Click += (_, _) => { result = "DontSave"; dialog.Close(); };
        cancelBtn.Click += (_, _) => { result = "Cancel"; dialog.Close(); };

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(18),
            Spacing = 18,
            Children =
            {
                new TextBlock
                {
                    Text = $"Save changes to '{fileName}' before closing?",
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                    FontSize = 13
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { saveBtn, dontSaveBtn, cancelBtn }
                }
            }
        };

        await dialog.ShowDialog(this);
        return result;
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
                case Key.S when doc is not null && e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                    e.Handled = true;
                    await SaveAsPickerAsync();
                    return;
                case Key.S when doc is not null:
                    e.Handled = true;
                    await ViewModel.SaveActiveDocumentAsync();
                    return;
                case Key.P when doc is not null:
                    e.Handled = true;
                    await ShowPrintDialogAndPrintAsync();
                    return;
                case Key.W when doc is not null:
                    e.Handled = true;
                    await RequestCloseDocumentAsync(doc);
                    return;
                case Key.Q:
                    e.Handled = true;
                    Close();
                    return;
                case Key.F when doc is not null:
                    e.Handled = true;
                    OpenAndFocusSearch();
                    return;
                case Key.A when doc is not null && e.Source is not (TextBox or PDFDesk.Desktop.Controls.RichTextEditor):
                    e.Handled = true;
                    await doc.SelectAllTextOnCurrentPageAsync();
                    ViewModel.StatusMessage = doc.StatusMessage;
                    return;
                case Key.C when doc is not null && e.Source is not (TextBox or PDFDesk.Desktop.Controls.RichTextEditor) && !string.IsNullOrEmpty(doc.SelectedPdfText):
                    e.Handled = true;
                    if (Clipboard is not null)
                    {
                        await Clipboard.SetTextAsync(doc.SelectedPdfText);
                        ViewModel.StatusMessage = $"Copied {doc.SelectedPdfText.Length} characters to clipboard.";
                    }
                    return;
                case Key.Z when doc is not null && e.Source is not TextBox:
                    e.Handled = true;
                    doc.UndoCommand.Execute(null);
                    return;
                case Key.Y when doc is not null && e.Source is not TextBox:
                    e.Handled = true;
                    doc.RedoCommand.Execute(null);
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
            case Key.Delete when doc.HasSelectedAnnotation && e.Source is not (TextBox or PDFDesk.Desktop.Controls.RichTextEditor):
                e.Handled = true;
                doc.DeleteSelectedAnnotationCommand.Execute(null);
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
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            e.Handled = true;
            var maxX = Math.Max(0, DocumentScrollViewer.Extent.Width - DocumentScrollViewer.Viewport.Width);
            var stepX = (e.Delta.Y != 0 ? -e.Delta.Y : -e.Delta.X) * 60.0;
            var nextX = Math.Clamp(DocumentScrollViewer.Offset.X + stepX, 0, maxX);
            DocumentScrollViewer.Offset = new Vector(nextX, DocumentScrollViewer.Offset.Y);
        }
    }

    private void OnDocumentScrollChanged(object? sender, ScrollChangedEventArgs e) => PushViewportMetrics();
    private void OnDocumentViewportSizeChanged(object? sender, SizeChangedEventArgs e) => PushViewportMetrics();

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
            FileTypeFilter = [PdfFileType()]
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

    private async Task SaveAsPickerAsync()
    {
        if (ViewModel?.ActiveDocument is not { } doc || StorageProvider is null)
        {
            return;
        }

        var dest = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save PDF As",
            SuggestedFileName = doc.FileName,
            DefaultExtension = "pdf",
            FileTypeChoices = [PdfFileType()]
        });

        var destPath = dest?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(destPath))
        {
            await doc.SaveAsAsync(destPath);
            ViewModel.StatusMessage = doc.StatusMessage;
            Title = ViewModel.WindowTitle;
        }
    }

    private static FilePickerFileType PdfFileType() => new("PDF Documents")
    {
        Patterns = ["*.pdf"],
        MimeTypes = ["application/pdf"]
    };
}
