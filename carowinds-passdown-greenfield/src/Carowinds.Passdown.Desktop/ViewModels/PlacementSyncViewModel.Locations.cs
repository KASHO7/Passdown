using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Desktop.Presentation;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Carowinds.Passdown.Desktop.ViewModels;

/// <summary>
/// Phase 43D3A (owner decision 1): two locations with one name. They stay separate unless the user looks at what combining does and
/// says they are one, in the first comparison or later.
/// </summary>
public sealed partial class PlacementSyncViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSamePlaces), nameof(ShowsSamePlaces))]
    public partial IReadOnlyList<PlacementCombineViewModel> SamePlaces { get; private set; } = [];

    /// <summary>Chosen in the first comparison and not confirmed yet.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsSamePlaces))]
    public partial IReadOnlyList<PlacementCombineChosen> ChosenPlaces { get; private set; } = [];

    public bool HasSamePlaces => SamePlaces.Count > 0;

    public bool ShowsSamePlaces => (IsPreview || IsConnected) && SamePlaces.Count + ChosenPlaces.Count > 0;

    /// <summary>The pair the user is looking at.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCombining))]
    [NotifyCanExecuteChangedFor(nameof(SaveCombineCommand))]
    public partial PlacementCombineViewModel? CombineCandidate { get; private set; }

    public bool IsCombining => CombineCandidate is not null;

    partial void OnCombineCandidateChanged(PlacementCombineViewModel? oldValue, PlacementCombineViewModel? newValue)
    {
        oldValue?.PropertyChanged -= OnChoiceChanged;
        newValue?.PropertyChanged += OnChoiceChanged;
    }

    private void OnChoiceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => SaveCombineCommand.NotifyCanExecuteChanged();

    /// <summary>Always opens with nothing selected.</summary>
    [RelayCommand]
    private void ReviewCombine(PlacementCombineViewModel place)
    {
        (place.IsOne, place.IsSeparate) = (false, false);
        CombineCandidate = place;
    }

    [RelayCommand]
    private void CancelCombine() => CombineCandidate = null;

    private bool CanSaveCombine() => CombineCandidate?.HasChoice == true;

    [RelayCommand(CanExecute = nameof(CanSaveCombine))]
    private Task SaveCombineAsync() => GuardAsync(async () =>
    {
        var chosen = CombineCandidate!;
        CombineCandidate = null;
        if (!chosen.IsOne)
        {
            return; // they are separate already
        }

        Notice = null;
        if (Stage == PlacementSyncStage.Preview)
        {
            await CompareAsync([.. _preview!.SamePlaces, chosen.Merge.Pair]);
            return;
        }

        Work("Combining the two locations…");
        var result = await Task.Run(() => _workflow.CombineAsync(Folder, chosen.Merge));
        if (result.Status == PlacementSyncStatus.ComparisonChanged)
        {
            // Something in either location is newer than what was shown. Take it in, so the next look is current.
            var pass = await Task.Run(() => _workflow.FinishAsync(Folder));
            if (pass.Status != PlacementSyncStatus.Completed)
            {
                Finished(pass);
                return;
            }

            Notice = "The two locations changed since they were shown, so they were not combined. Look at them again.";
        }
        else if (result.Status is PlacementSyncStatus.Completed or PlacementSyncStatus.Interrupted)
        {
            Notice = $"The two locations named {chosen.Name} are one now. "
                + (result.Status == PlacementSyncStatus.Completed ? "Your other computers follow when they synchronize." : "A file was in use, so your other computers get this with the next synchronization.");
        }
        else
        {
            var (title, text) = PlacementSyncPresentation.Problem(result.Status);
            Notice = $"{title}. {text} The two locations are still separate.";
        }

        await ShowAsync();
    });

    [RelayCommand]
    private Task KeepSeparateAsync(PlacementCombineChosen chosen) => GuardAsync(() => CompareAsync([.. _preview!.SamePlaces.Where(p => p != chosen.Pair)]));

    private async Task LoadSamePlacesAsync()
    {
        var review = await Task.Run(() => _workflow.GetReviewAsync());
        ChosenPlaces = [];
        SamePlaces = review is null ? [] : [.. review.SamePlaces.Select(p => new PlacementCombineViewModel(p, review.Labels))];
    }
}
