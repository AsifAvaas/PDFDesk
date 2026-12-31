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
            desktop.MainWindow = new MainWindow
            {
                DataContext = mainViewModel
            };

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
