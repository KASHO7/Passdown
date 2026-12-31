using Avalonia.Controls;

namespace Carowinds.Passdown.Desktop.Views;

/// <summary>
/// Phase 44B2, RC.19 Stage 7 (spec §24A.15): Placement's Insights. Layout only: how wide the details are, and which columns a
/// smaller window leaves out. The chosen period's column always stays.
/// </summary>
public partial class PlacementInsightsView : UserControl
{
    internal const double WideFrom = 1540;
    internal const double MediumFrom = 1040;
    internal const double NarrowFrom = 800;

    public PlacementInsightsView()
    {
        InitializeComponent();
        Fit(WideFrom);
        SizeChanged += (_, e) => Fit(e.NewSize.Width);
    }

    private void Fit(double width)
    {
        Classes.Set("medium", width < WideFrom); // and every smaller one
        Classes.Set("narrow", width < MediumFrom);
        Classes.Set("tight", width < NarrowFrom);
        Tag = width >= WideFrom ? 640d : width >= NarrowFrom ? 572d : 452d; // the details' width
    }
}
