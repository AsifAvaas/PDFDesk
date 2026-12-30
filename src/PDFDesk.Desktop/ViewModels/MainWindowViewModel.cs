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
    private readonly CoordinateMapper _coordinateMapper;

    public ObservableCollection<DocumentViewModel> OpenDocuments { get; } = [];

    [ObservableProperty]
    private DocumentViewModel? _activeDocument;

    [ObservableProperty]
    private string _activeRibbonTab = "Home";

    [ObservableProperty]
    private bool _isLeftSidebarOpen = true;

    [ObservableProperty]
    private int _activeSidebarTab;

    [ObservableProperty]
    private bool _isRightInspectorOpen;

    [ObservableProperty]
    private bool _isDarkTheme = true;

    [ObservableProperty]
    private bool _invertPageColors;

    [ObservableProperty]
    private string _statusMessage = "Open a local PDF file (Ctrl+O) to begin.";

    [ObservableProperty]
    private string _engineStatus = "PDFium Engine: Ready";

    [ObservableProperty]
    private string? _errorMessage;

    public bool HasActiveDocument => ActiveDocument is not null;
    public string WindowTitle => ActiveDocument is not null ? $"{ActiveDocument.FileName} — PDFDesk" : "PDFDesk";
    public string ThemeToggleLabel => IsDarkTheme ? "Light UI" : "Dark UI";
    public bool IsHomeRibbon => ActiveRibbonTab == "Home";
    public bool IsAnnotateRibbon => ActiveRibbonTab == "Annotate";
    public bool IsEditRibbon => ActiveRibbonTab == "Edit";
    public bool IsPagesRibbon => ActiveRibbonTab == "Pages";
    public bool IsProtectRibbon => ActiveRibbonTab == "Protect";

    public MainWindowViewModel(Func<IPdfRenderer> rendererFactory, CoordinateMapper coordinateMapper)
    {
        _rendererFactory = rendererFactory;
        _coordinateMapper = coordinateMapper;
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
        OnPropertyChanged(nameof(IsHomeRibbon));
        OnPropertyChanged(nameof(IsAnnotateRibbon));
        OnPropertyChanged(nameof(IsEditRibbon));
        OnPropertyChanged(nameof(IsPagesRibbon));
        OnPropertyChanged(nameof(IsProtectRibbon));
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

        // If already open in an existing tab, activate it
        var existing = OpenDocuments.FirstOrDefault(
            d => string.Equals(d.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            ActiveDocument = existing;
            return;
        }

        var renderer = _rendererFactory();
        var docVm = new DocumentViewModel(renderer, _coordinateMapper, InvertPageColors);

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

    [RelayCommand]
    private void SelectRibbonTab(string tabName)
    {
        if (!string.IsNullOrWhiteSpace(tabName))
        {
            ActiveRibbonTab = tabName;
        }
    }

    [RelayCommand]
    private void SelectDocumentTab(DocumentViewModel document)
    {
        ActiveDocument = document;
    }

    [RelayCommand]
    private void CloseDocument(DocumentViewModel? document)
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

        document.Dispose();
    }

    [RelayCommand]
    private void CloseActiveDocument() => CloseDocument(ActiveDocument);

    [RelayCommand]
    private void ToggleLeftSidebar() => IsLeftSidebarOpen = !IsLeftSidebarOpen;

    [RelayCommand]
    private void ToggleRightInspector() => IsRightInspectorOpen = !IsRightInspectorOpen;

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
