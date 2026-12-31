using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using PDFDesk.Core.Models;

namespace PDFDesk.Desktop.Controls;

/// <summary>
/// A lightweight <see cref="TextBlock"/> that renders a list of <see cref="TextRunSpan"/> items
/// with per-word Bold, Italic, Underline, and RGB Color directly on the PDF page.
/// </summary>
public sealed class RichTextPreviewBlock : TextBlock
{
    public static readonly StyledProperty<IReadOnlyList<TextRunSpan>?> SpansProperty =
        AvaloniaProperty.Register<RichTextPreviewBlock, IReadOnlyList<TextRunSpan>?>(nameof(Spans));

    public IReadOnlyList<TextRunSpan>? Spans
    {
        get => GetValue(SpansProperty);
        set => SetValue(SpansProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == SpansProperty)
        {
            RebuildInlines();
        }
    }

    private void RebuildInlines()
    {
        Inlines ??= new InlineCollection();
        Inlines.Clear();

        var spans = Spans;
        if (spans is null || spans.Count == 0)
        {
            return;
        }

        foreach (var span in spans)
        {
            var run = new Run(span.Text)
            {
                FontWeight = span.IsBold ? FontWeight.Bold : FontWeight.Normal,
                FontStyle = span.IsItalic ? FontStyle.Italic : FontStyle.Normal,
                TextDecorations = span.IsUnderline ? Avalonia.Media.TextDecorations.Underline : null
            };

            if (span.Color is { } c)
            {
                run.Foreground = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
            }

            Inlines.Add(run);
        }
    }
}
