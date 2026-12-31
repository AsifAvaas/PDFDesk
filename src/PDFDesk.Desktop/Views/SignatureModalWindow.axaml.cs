using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using PDFDesk.Desktop.Services;
using SkiaSharp;

namespace PDFDesk.Desktop.Views;

public sealed record SignatureModalResult(byte[] BgraPixels, int Width, int Height, string DisplayName);

public partial class SignatureModalWindow : Window
{
    private readonly SignatureLibraryService _libraryService;
    private SKColor _inkSkColor = new(17, 24, 39, 255);
    private IBrush _inkAvaloniaBrush = new SolidColorBrush(Color.FromRgb(17, 24, 39));
    private string? _uploadedFilePath;

    public SignatureModalResult? Result { get; private set; }

    public SignatureModalWindow() : this(new SignatureLibraryService())
    {
    }

    public SignatureModalWindow(SignatureLibraryService libraryService)
    {
        _libraryService = libraryService;
        InitializeComponent();
        RefreshSavedSignatures();
    }

    private void RefreshSavedSignatures()
    {
        SavedSignaturesPanel.Children.Clear();
        var saved = _libraryService.LoadSavedSignatures();
        if (saved.Count == 0)
        {
            SavedSignaturesPanel.Children.Add(new TextBlock
            {
                Text = "No saved signatures yet.",
                FontSize = 12,
                Opacity = 0.6,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
            });
            return;
        }

        foreach (var item in saved)
        {
            var useBtn = new Button
            {
                Content = item.Name,
                Padding = new Thickness(10, 4),
                FontSize = 12
            };
            useBtn.Click += (_, _) =>
            {
                var (pixels, w, h) = ImageLoaderService.LoadImageAsBgra(item.FilePath);
                Result = new SignatureModalResult(pixels, w, h, item.Name);
                Close(Result);
            };

            var delBtn = new Button
            {
                Content = "×",
                Padding = new Thickness(5, 4),
                FontSize = 12
            };
            delBtn.Click += (_, _) =>
            {
                _libraryService.DeleteSignature(item);
                RefreshSavedSignatures();
            };

            var group = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Spacing = 2,
                Children = { useBtn, delBtn }
            };
            SavedSignaturesPanel.Children.Add(group);
        }
    }

    private void OnInkColorClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag })
        {
            return;
        }

        (_inkSkColor, _inkAvaloniaBrush) = tag switch
        {
            "blue" => (new SKColor(29, 78, 216, 255), new SolidColorBrush(Color.FromRgb(29, 78, 216))),
            "navy" => (new SKColor(15, 23, 42, 255), new SolidColorBrush(Color.FromRgb(15, 23, 42))),
            _ => (new SKColor(17, 24, 39, 255), new SolidColorBrush(Color.FromRgb(17, 24, 39)))
        };

        TypedPreviewText.Foreground = _inkAvaloniaBrush;
        DrawPad.SetInkBrush(_inkAvaloniaBrush);

        var activeRing = new SolidColorBrush(Color.FromRgb(20, 115, 230));
        InkRingBlack.BorderBrush = tag == "black" ? activeRing : Brushes.Transparent;
        InkRingBlue.BorderBrush = tag == "blue" ? activeRing : Brushes.Transparent;
        InkRingNavy.BorderBrush = tag == "navy" ? activeRing : Brushes.Transparent;
    }

    private void OnClearDrawClick(object? sender, RoutedEventArgs e)
    {
        DrawPad.Clear();
    }

    private void OnTypedNameChanged(object? sender, TextChangedEventArgs e)
    {
        var text = TypedNameBox.Text?.Trim();
        TypedPreviewText.Text = string.IsNullOrEmpty(text) ? "Your Signature" : text;
    }

    private async void OnUploadImageClick(object? sender, RoutedEventArgs e)
    {
        if (StorageProvider is null)
        {
            return;
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select Signature Image",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Images")
                {
                    Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp"],
                    MimeTypes = ["image/png", "image/jpeg"]
                }
            ]
        });

        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
        {
            _uploadedFilePath = path;
            UploadedFileLabel.Text = System.IO.Path.GetFileName(path);
            UploadedPreviewImage.Source = new Bitmap(path);
        }
    }

    private void OnConfirmClick(object? sender, RoutedEventArgs e)
    {
        ValidationHintText.IsVisible = false;

        try
        {
            switch (ModeTabControl.SelectedIndex)
            {
                case 0: // Draw
                {
                    if (!DrawPad.HasStrokes)
                    {
                        ShowValidationHint("Please draw your signature in the white pad above first.");
                        return;
                    }

                    var w = Math.Max(480, (int)Math.Round(DrawPad.Bounds.Width > 10 ? DrawPad.Bounds.Width : 520));
                    var h = Math.Max(160, (int)Math.Round(DrawPad.Bounds.Height > 10 ? DrawPad.Bounds.Height : 170));
                    var (pixels, pxW, pxH) = SignatureLibraryService.RenderDrawnSignature(DrawPad.Strokes, w, h, _inkSkColor);
                    _libraryService.SaveSignatureFromBgra("DrawnSignature", pixels, pxW, pxH);
                    Result = new SignatureModalResult(pixels, pxW, pxH, "Drawn Signature");
                    Close(Result);
                    break;
                }

                case 1: // Type
                {
                    var name = TypedNameBox.Text?.Trim();
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        ShowValidationHint("Please type your name above first.");
                        return;
                    }

                    var (pixels, pxW, pxH) = SignatureLibraryService.RenderTypedSignature(name, _inkSkColor);
                    _libraryService.SaveSignatureFromBgra(name, pixels, pxW, pxH);
                    Result = new SignatureModalResult(pixels, pxW, pxH, name);
                    Close(Result);
                    break;
                }

                case 2: // Upload
                {
                    if (string.IsNullOrWhiteSpace(_uploadedFilePath) || !File.Exists(_uploadedFilePath))
                    {
                        ShowValidationHint("Please choose a PNG/JPG signature image first.");
                        return;
                    }

                    var (pixels, pxW, pxH) = ImageLoaderService.LoadImageAsBgra(_uploadedFilePath);
                    var name = System.IO.Path.GetFileNameWithoutExtension(_uploadedFilePath);
                    _libraryService.SaveSignatureFromBgra(name, pixels, pxW, pxH);
                    Result = new SignatureModalResult(pixels, pxW, pxH, name);
                    Close(Result);
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            ShowValidationHint($"Could not save signature: {ex.Message}");
        }
    }

    private void ShowValidationHint(string message)
    {
        ValidationHintText.Text = message;
        ValidationHintText.IsVisible = true;
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        Result = null;
        Close(null);
    }
}
