using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Carowinds.Passdown.Documents.MorningMessage;

namespace Carowinds.Passdown.Desktop.Controls;

/// <summary>
/// Phase 43B (spec §24.6): the Morning Message preview text with the same emphasis Copy Formatted uses — bold headings,
/// operations labels and Break Plan locations, and (Phase 43B2) bold break times in <see cref="BreakTimeBrush"/>. Every other
/// run keeps the theme's text colour. Selecting and copying gives the plain words, as before.
/// </summary>
public sealed class MorningMessagePreviewBlock : SelectableTextBlock
{
    public static readonly StyledProperty<IReadOnlyList<MorningMessageTextRun>?> RunsProperty =
        AvaloniaProperty.Register<MorningMessagePreviewBlock, IReadOnlyList<MorningMessageTextRun>?>(nameof(Runs));

    public static readonly StyledProperty<IBrush?> BreakTimeBrushProperty =
        AvaloniaProperty.Register<MorningMessagePreviewBlock, IBrush?>(nameof(BreakTimeBrush));

    /// <summary>The break times' colour for the current theme.</summary>
    public IBrush? BreakTimeBrush
    {
        get => GetValue(BreakTimeBrushProperty);
        set => SetValue(BreakTimeBrushProperty, value);
    }

    public IReadOnlyList<MorningMessageTextRun>? Runs
    {
        get => GetValue(RunsProperty);
        set => SetValue(RunsProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != RunsProperty && change.Property != BreakTimeBrushProperty)
        {
            return;
        }

        var inlines = new InlineCollection();
        foreach (var run in Runs ?? [])
        {
            var inline = new Run(run.Text);
            switch (run.Emphasis)
            {
                case MorningMessageEmphasis.Bold:
                    inline.FontWeight = FontWeight.Bold;
                    break;
                case MorningMessageEmphasis.BreakTime:
                    inline.FontWeight = FontWeight.Bold;
                    if (BreakTimeBrush is { } brush)
                    {
                        inline.Foreground = brush;
                    }

                    break;
            }

            inlines.Add(inline);
        }

        Inlines = inlines;
    }
}
