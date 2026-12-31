using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFDesk.Core.Interfaces;
using PDFDesk.Core.Models;
using PDFDesk.Core.Services;

namespace PDFDesk.Desktop.ViewModels;

public sealed partial class MainWindowViewModel : ViewModelBase, IDisposable
{
    private readonly Func<IPdfRenderer> _rendererFactory;
    private readonly IPdfEditor _pdfEditor;
    private readonly IOcrEngine _ocrEngine;
    private readonly CoordinateMapper _coordinateMapper;
    private readonly TextBlockClusterer _textBlockClusterer;

    public ObservableCollection<DocumentViewModel> OpenDocuments { get; } = [];

    [ObservableProperty]
    private DocumentViewModel? _activeDocument;

    [ObservableProperty]
    private string _activeRibbonTab = "AllTools";

    [ObservableProperty]
    private bool _isAllToolsOpen = true;

    [ObservableProperty]
    private string _activeRightPanel = "None";

    [ObservableProperty]
    private bool _isDarkTheme;

    [ObservableProperty]
    private bool _invertPageColors;

    [ObservableProperty]
    private string _statusMessage = "Open a local PDF file (Ctrl+O) to begin.";

    [ObservableProperty]
    private string _engineStatus;

    [ObservableProperty]
    private string? _errorMessage;

    public bool HasActiveDocument => ActiveDocument is not null;
    public string WindowTitle => ActiveDocument is not null ? $"{ActiveDocument.TabTitle} — PDFDesk" : "PDFDesk";
    public string ThemeToggleLabel => IsDarkTheme ? "Light" : "Dark";

    public bool IsAllToolsTab => ActiveRibbonTab == "AllTools";
    public bool IsEditRibbon => ActiveRibbonTab == "Edit";
    public bool IsPagesRibbon => ActiveRibbonTab == "Pages";
    public bool IsAnnotateRibbon => ActiveRibbonTab == "Annotate";
    public bool IsProtectRibbon => ActiveRibbonTab == "Protect";
    public bool ShowContextSubBar => IsPagesRibbon || IsAnnotateRibbon || IsProtectRibbon;
    public bool ShowEditPdfLeftPanel => IsEditRibbon;
    public bool ShowAllToolsLeftPanel => IsAllToolsOpen && !IsEditRibbon;

    public bool IsRightDrawerOpen => ActiveRightPanel != "None";
    public bool IsThumbnailsPanel => ActiveRightPanel == "Thumbnails";
    public bool IsOutlinePanel => ActiveRightPanel == "Outline";
    public bool IsCommentsPanel => ActiveRightPanel == "Comments";
    public bool IsInspectorPanel => ActiveRightPanel == "Inspector";
    public string RightPanelTitle => ActiveRightPanel switch
    {
        "Thumbnails" => "Page thumbnails",
        "Outline" => "Bookmarks",
        "Comments" => "Comments",
        "Inspector" => "Properties & Inspector",
        _ => string.Empty
    };

    public MainWindowViewModel(
        Func<IPdfRenderer> rendererFactory,
        IPdfEditor pdfEditor,
        IOcrEngine ocrEngine,
        CoordinateMapper coordinateMapper,
        TextBlockClusterer textBlockClusterer)
    {
        _rendererFactory = rendererFactory;
        _pdfEditor = pdfEditor;
        _ocrEngine = ocrEngine;
        _coordinateMapper = coordinateMapper;
        _textBlockClusterer = textBlockClusterer;

        var engines = new List<string> { "PDFium" };
        if (_pdfEditor.IsQpdfAvailable) engines.Add("qpdf");
        if (_ocrEngine.IsAvailable) engines.Add("Tesseract");
        _engineStatus = $"{string.Join(" + ", engines)}";
    }

    partial void OnActiveDocumentChanged(DocumentViewModel? value)
    {
        OnPropertyChanged(nameof(HasActiveDocument));
        OnPropertyChanged(nameof(WindowTitle));

        if (value is not null)
        {
            StatusMessage = value.StatusMessage;
            _ = value.SetInvertColorsAsync(InvertPageColors);
        }
        else
        {
            StatusMessage = "Open a local PDF file (Ctrl+O) to begin.";
        }
    }

    partial void OnActiveRibbonTabChanged(string value)
    {
        OnPropertyChanged(nameof(IsAllToolsTab));
        OnPropertyChanged(nameof(IsEditRibbon));
        OnPropertyChanged(nameof(IsPagesRibbon));
        OnPropertyChanged(nameof(IsAnnotateRibbon));
        OnPropertyChanged(nameof(IsProtectRibbon));
        OnPropertyChanged(nameof(ShowContextSubBar));
        OnPropertyChanged(nameof(ShowEditPdfLeftPanel));
        OnPropertyChanged(nameof(ShowAllToolsLeftPanel));
    }

    partial void OnIsAllToolsOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowAllToolsLeftPanel));
    }

    partial void OnActiveRightPanelChanged(string value)
    {
        OnPropertyChanged(nameof(IsRightDrawerOpen));
        OnPropertyChanged(nameof(IsThumbnailsPanel));
        OnPropertyChanged(nameof(IsOutlinePanel));
        OnPropertyChanged(nameof(IsCommentsPanel));
        OnPropertyChanged(nameof(IsInspectorPanel));
        OnPropertyChanged(nameof(RightPanelTitle));
    }

    partial void OnIsDarkThemeChanged(bool value)
    {
        OnPropertyChanged(nameof(ThemeToggleLabel));
        if (Application.Current is not null)
        {
            Application.Current.RequestedThemeVariant = value ? ThemeVariant.Dark : ThemeVariant.Light;
        }
    }

    public async Task OpenDocumentFromPathAsync(string filePath)
    {
        ErrorMessage = null;

        var existing = OpenDocuments.FirstOrDefault(
            d => string.Equals(d.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            ActiveDocument = existing;
            return;
        }

        var renderer = _rendererFactory();
        var docVm = new DocumentViewModel(renderer, _pdfEditor, _ocrEngine, _coordinateMapper, _textBlockClusterer, InvertPageColors);

        try
        {
            StatusMessage = $"Opening {Path.GetFileName(filePath)}...";
            await docVm.LoadAsync(filePath);
            OpenDocuments.Add(docVm);
            ActiveDocument = docVm;
            StatusMessage = docVm.StatusMessage;
        }
        catch (Exception ex)
        {
            docVm.Dispose();
            ErrorMessage = ex.Message;
            StatusMessage = "Failed to open PDF document.";
        }
    }

    public CombineFilesViewModel CreateCombineFilesViewModel() =>
        new(_rendererFactory, _pdfEditor, _coordinateMapper);

    public async Task MergePdfsAsync(IReadOnlyList<string> inputPaths, string outputPath)
    {
        ErrorMessage = null;
        try
        {
            StatusMessage = $"Merging {inputPaths.Count} PDF files...";
            await _pdfEditor.MergeAsync(inputPaths, outputPath);
            await OpenDocumentFromPathAsync(outputPath);
            StatusMessage = $"Merged {inputPaths.Count} PDFs into {Path.GetFileName(outputPath)}";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            StatusMessage = "Failed to merge PDFs.";
        }
    }

    [RelayCommand]
    public async Task SaveActiveDocumentAsync()
    {
        if (ActiveDocument is null)
        {
            return;
        }

        ErrorMessage = null;
        try
        {
            ActiveDocument.EndInlineEdit();
            ActiveDocument.SelectEditableObject(null);
            await ActiveDocument.SaveAsync();
            StatusMessage = ActiveDocument.StatusMessage;
            OnPropertyChanged(nameof(WindowTitle));
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            StatusMessage = "Failed to save PDF.";
        }
    }

    [RelayCommand]
    public async Task PrintActiveDocumentAsync()
    {
        if (ActiveDocument is null)
        {
            return;
        }

        ErrorMessage = null;
        await ActiveDocument.PrintAsync();
        StatusMessage = ActiveDocument.StatusMessage;
        if (!string.IsNullOrWhiteSpace(ActiveDocument.ErrorMessage))
        {
            ErrorMessage = ActiveDocument.ErrorMessage;
        }
    }

    [RelayCommand]
    private void SelectRibbonTab(string tabName)
    {
        if (string.IsNullOrWhiteSpace(tabName))
        {
            return;
        }

        ActiveRibbonTab = tabName;
        if (tabName == "AllTools")
        {
            IsAllToolsOpen = true;
        }
    }

    [RelayCommand]
    private void ExitToViewMode()
    {
        if (ActiveDocument is { } doc)
        {
            doc.EndInlineEdit();
            if (doc.IsEditContentMode)
            {
                doc.IsEditContentMode = false;
            }
            doc.SelectEditableObject(null);
            doc.SelectToolCommand.Execute("Select");
            doc.StatusMessage = "Viewing mode";
        }

        ActiveRibbonTab = "AllTools";
        IsAllToolsOpen = false;
        StatusMessage = "Returned to normal PDF viewing mode.";
    }

    [RelayCommand]
    private void CloseEditPdfPanel()
    {
        ExitToViewMode();
    }

    [RelayCommand]
    private void ToggleAllTools() => IsAllToolsOpen = !IsAllToolsOpen;

    [RelayCommand]
    private void CloseAllTools() => IsAllToolsOpen = false;

    [RelayCommand]
    private void ToggleRightPanel(string panelName)
    {
        ActiveRightPanel = ActiveRightPanel == panelName ? "None" : panelName;
    }

    [RelayCommand]
    private void CloseRightPanel() => ActiveRightPanel = "None";

    public void OpenInspectorPanel() => ActiveRightPanel = "Inspector";

    [RelayCommand]
    private void SelectDocumentTab(DocumentViewModel document)
    {
        ActiveDocument = document;
    }

    [RelayCommand]
    public void CloseDocument(DocumentViewModel? document)
    {
        if (document is null)
        {
            return;
        }

        var index = OpenDocuments.IndexOf(document);
        if (index < 0)
        {
            return;
        }

        OpenDocuments.RemoveAt(index);

        if (ReferenceEquals(ActiveDocument, document))
        {
            ActiveDocument = OpenDocuments.Count > 0
                ? OpenDocuments[Math.Clamp(index, 0, OpenDocuments.Count - 1)]
                : null;
        }

        // Cancel background renders immediately, then defer native bitmap & PDFium disposal
        // until after Avalonia's compositor finishes detaching the outgoing tab's Image controls!
        document.CancelPendingWork();
        Avalonia.Threading.Dispatcher.UIThread.Post(
            () =>
            {
                try
                {
                    document.Dispose();
                }
                catch
                {
                    // Ignore cleanup races on closed tab
                }
            },
            Avalonia.Threading.DispatcherPriority.Background);
    }

    [RelayCommand]
    private void ToggleTheme() => IsDarkTheme = !IsDarkTheme;

    [RelayCommand]
    private async Task ToggleInvertPageColorsAsync()
    {
        InvertPageColors = !InvertPageColors;
        if (ActiveDocument is not null)
        {
            await ActiveDocument.SetInvertColorsAsync(InvertPageColors);
        }
    }

    [RelayCommand]
    private Task SetContinuousModeAsync() =>
        ActiveDocument?.SetViewModeAsync(PdfViewMode.Continuous) ?? Task.CompletedTask;

    [RelayCommand]
    private Task SetSinglePageModeAsync() =>
        ActiveDocument?.SetViewModeAsync(PdfViewMode.SinglePage) ?? Task.CompletedTask;

    [RelayCommand]
    private Task SetTwoPageModeAsync() =>
        ActiveDocument?.SetViewModeAsync(PdfViewMode.TwoPageSpread) ?? Task.CompletedTask;

    public void Dispose()
    {
        foreach (var doc in OpenDocuments)
        {
            doc.Dispose();
        }

        OpenDocuments.Clear();
        ActiveDocument = null;
    }
}
