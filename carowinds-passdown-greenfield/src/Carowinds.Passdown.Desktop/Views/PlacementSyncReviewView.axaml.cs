using Avalonia.Controls;

namespace Carowinds.Passdown.Desktop.Views;

/// <summary>Phase 43D3: see the markup. Presentation only.</summary>
public partial class PlacementSyncReviewView : UserControl
{
    public PlacementSyncReviewView()
    {
        InitializeComponent();
        ConflictList.SelectionChanged += (_, _) => DetailScroll.Offset = default;
    }

    /// <summary>The field for a new name opens below the choices; in a small window that is out of view.</summary>
    private void OnNameShown(object? sender, SizeChangedEventArgs e)
    {
        if (e.PreviousSize.Height == 0 && sender is Control name)
        {
            name.BringIntoView();
        }
    }

    /// <summary>The list, on the conflict that is shown.</summary>
    public void FocusList()
    {
        if (ConflictList.SelectedIndex >= 0 && ConflictList.ContainerFromIndex(ConflictList.SelectedIndex) is { } row)
        {
            row.Focus();
        }
        else
        {
            CloseButton.Focus();
        }
    }
}
