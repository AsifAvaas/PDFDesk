using Avalonia.Data.Converters;
using Avalonia.Media;

namespace PDFDesk.Desktop.Services;

public static class UiConverters
{
    private static readonly IBrush ActiveMatchBrush = new SolidColorBrush(Color.FromArgb(140, 249, 115, 22));
    private static readonly IBrush InactiveMatchBrush = new SolidColorBrush(Color.FromArgb(100, 250, 204, 21));
    private static readonly IBrush ActiveBorderBrush = new SolidColorBrush(Color.FromRgb(20, 115, 230));
    private static readonly IBrush SubtleBorderBrush = new SolidColorBrush(Color.FromArgb(70, 128, 128, 128));
    private static readonly IBrush ActiveToolBg = new SolidColorBrush(Color.FromRgb(20, 115, 230));
    private static readonly IBrush TransparentBg = Brushes.Transparent;
    private static readonly IBrush ActiveToolFg = Brushes.White;
    private static readonly IBrush InactiveToolFg = new SolidColorBrush(Color.FromRgb(44, 44, 44));
    private static readonly IBrush SelectedSwatchRing = new SolidColorBrush(Color.FromRgb(20, 115, 230));

    public static FuncValueConverter<bool, IBrush> SearchHighlightBrush { get; } =
        new(isActive => isActive ? ActiveMatchBrush : InactiveMatchBrush);

    public static FuncValueConverter<bool, IBrush> CurrentPageBorderBrush { get; } =
        new(isCurrent => isCurrent ? ActiveBorderBrush : SubtleBorderBrush);

    public static FuncValueConverter<bool, IBrush> ActiveToolBackground { get; } =
        new(isActive => isActive ? ActiveToolBg : TransparentBg);

    public static FuncValueConverter<bool, IBrush> ActiveToolForeground { get; } =
        new(isActive => isActive ? ActiveToolFg : InactiveToolFg);

    public static FuncValueConverter<bool, IBrush> SelectedSwatchBorderBrush { get; } =
        new(isSelected => isSelected ? SelectedSwatchRing : TransparentBg);
}
