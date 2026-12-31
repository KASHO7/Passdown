using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Carowinds.Passdown.Desktop.Controls;

/// <summary>
/// RC.19 Stage 7: a part of a whole as a thin bar on its track. Decoration beside its numbers: the line's own accessible name
/// says the counts.
/// </summary>
public sealed class PlacementShareTrack : Control
{
    public static readonly StyledProperty<double> ShareProperty = AvaloniaProperty.Register<PlacementShareTrack, double>(nameof(Share));
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<PlacementShareTrack, IBrush?>(nameof(Fill));
    public static readonly StyledProperty<IBrush?> TrackProperty = AvaloniaProperty.Register<PlacementShareTrack, IBrush?>(nameof(Track));

    static PlacementShareTrack() => AffectsRender<PlacementShareTrack>(ShareProperty, FillProperty, TrackProperty);

    /// <summary>0 to 1.</summary>
    public double Share { get => GetValue(ShareProperty); set => SetValue(ShareProperty, value); }

    public IBrush? Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }

    public IBrush? Track { get => GetValue(TrackProperty); set => SetValue(TrackProperty, value); }

    public override void Render(DrawingContext context)
    {
        var radius = Bounds.Height / 2;
        context.DrawRectangle(Track, null, new Rect(Bounds.Size), radius, radius);
        if (Share > 0)
        {
            // Never thinner than a dot, so a single date isn't lost.
            context.DrawRectangle(Fill, null, new Rect(0, 0, Math.Clamp(Bounds.Width * Share, Bounds.Height, Bounds.Width), Bounds.Height), radius, radius);
        }
    }
}
