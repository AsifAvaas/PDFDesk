using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Microsoft.Extensions.DependencyInjection;
using PDFDesk.Core.Commands;
using PDFDesk.Core.Interfaces;
using PDFDesk.Core.Services;
using PDFDesk.Desktop.ViewModels;
using PDFDesk.Desktop.Views;
using PDFDesk.Engines.Ocr;
using PDFDesk.Engines.Pdfium;

namespace PDFDesk.Desktop;

public partial class App : Application
{
    public IServiceProvider? Services { get; private set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        Services = ConfigureServices();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnMainWindowClose;
            var mainViewModel = Services.GetRequiredService<MainWindowViewModel>();
            var mainWindow = new MainWindow
            {
                DataContext = mainViewModel
            };
            desktop.MainWindow = mainWindow;

            var startupArgs = desktop.Args?.ToArray() ?? [];
            if (startupArgs.Length > 0)
            {
                mainWindow.Opened += async (_, _) =>
                {
                    foreach (var rawArg in startupArgs)
                    {
                        if (string.IsNullOrWhiteSpace(rawArg))
                        {
                            continue;
                        }

                        var candidate = rawArg.Trim().Trim('"');
                        if (candidate.StartsWith("file://", StringComparison.OrdinalIgnoreCase) &&
                            Uri.TryCreate(candidate, UriKind.Absolute, out var fileUri))
                        {
                            candidate = fileUri.LocalPath;
                        }

                        if (File.Exists(candidate) &&
                            string.Equals(Path.GetExtension(candidate), ".pdf", StringComparison.OrdinalIgnoreCase))
                        {
                            await mainViewModel.OpenDocumentFromPathAsync(candidate);
                        }
                    }
                };
            }

            desktop.Exit += (_, _) => mainViewModel.Dispose();
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static ServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();

        // Core & Desktop services
        services.AddSingleton<CommandHistory>();
        services.AddSingleton<CoordinateMapper>();
        services.AddSingleton<TextBlockClusterer>();
        services.AddSingleton<Services.SignatureLibraryService>();

        // Native PDF engines
        services.AddTransient<IPdfRenderer, PdfiumRenderer>();
        services.AddSingleton<Func<IPdfRenderer>>(sp => () => sp.GetRequiredService<IPdfRenderer>());
        services.AddSingleton<IPdfEditor, PdfStructuralEditor>();
        services.AddSingleton<IOcrEngine, TesseractOcrEngine>();

        // ViewModels
        services.AddTransient<MainWindowViewModel>();

        return services.BuildServiceProvider();
    }
}
