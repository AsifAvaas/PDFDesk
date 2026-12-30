using Avalonia.Data.Converters;
using Avalonia.Media;

namespace PDFDesk.Desktop.Services;

public static class UiConverters
{
    private static readonly IBrush ActiveMatchBrush = new SolidColorBrush(Color.FromArgb(140, 249, 115, 22));
    private static readonly IBrush InactiveMatchBrush = new SolidColorBrush(Color.FromArgb(100, 250, 204, 21));
    private static readonly IBrush ActiveBorderBrush = new SolidColorBrush(Color.FromRgb(59, 130, 246));
    private static readonly IBrush SubtleBorderBrush = new SolidColorBrush(Color.FromArgb(60, 128, 128, 128));

    public static FuncValueConverter<bool, IBrush> SearchHighlightBrush { get; } =
        new(isActive => isActive ? ActiveMatchBrush : InactiveMatchBrush);

    public static FuncValueConverter<bool, IBrush> CurrentPageBorderBrush { get; } =
        new(isCurrent => isCurrent ? ActiveBorderBrush : SubtleBorderBrush);
}
