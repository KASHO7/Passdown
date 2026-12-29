using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Desktop.Presentation;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Carowinds.Passdown.Desktop.ViewModels;

/// <summary>One of the two locations, in words. <paramref name="Lines"/> tells them apart.</summary>
public sealed record PlacementCombineSide(string Heading, IReadOnlyList<string> Lines)
{
    public string AutomationName => $"{Heading}: {string.Join("; ", Lines)}";
}

/// <summary>
/// Phase 43D3A: two locations with one name, and exactly what combining them would do. Nothing is selected until the user selects it,
/// and selecting does nothing until it is saved.
/// </summary>
public sealed partial class PlacementCombineViewModel : ObservableObject
{
    /// <summary>Longest list of conflicts; their number is always complete.</summary>
    internal const int ConflictRows = 50;

    public PlacementCombineViewModel(PlacementSyncPlaceMerge merge, PlacementSyncLabels labels)
    {
        ArgumentNullException.ThrowIfNull(merge);
        Merge = merge;
        // This computer's own comes first; which id is lower means nothing to the user.
        var sides = new[] { merge.One, merge.Other }.OrderBy(p => IsOnlyElsewhere(p) ? 1 : 0).ThenBy(p => Computers(p).Count()).ToArray();
        Sides = [Side("First location", sides[0]), Side("Second location", sides[1])];
        Together = Side("After combining", merge.Together) with
        {
            Lines =
            [
                $"One location: {merge.Together.Name}",
                Amount(merge.Together),
                merge.SharedDates == 0 ? "The two have no dates in common" : $"{PlacementSyncPresentation.Count(merge.SharedDates, "date has", "dates have")} entries from both",
                .. merge.SameEntries > 0 ? [$"{PlacementSyncPresentation.Count(merge.SameEntries, "entry is", "entries are")} the same in both and counted once"] : Array.Empty<string>(),
                "Every entry of both is kept",
            ],
        };
        ConflictText = merge.Conflicts.Count == 0 ? "The two don't contradict each other, so nothing needs review."
            : $"{PlacementSyncPresentation.Count(merge.Conflicts.Count, "entry differs", "entries differ")}. Nothing is chosen for you: each becomes a conflict to review, with both values kept until you decide.";
        Conflicts = [.. merge.Conflicts.Take(ConflictRows).Select(c =>
        {
            var text = PlacementSyncPresentation.Describe(c, labels);
            var values = c.Kind == PlacementSyncConflictKind.ClosedAndNames ? ["Closed", .. text.Choices[1].Lines.Where(l => l != "Not closed")] : text.Choices.Select(x => string.Join("; ", x.Lines));
            return new PlacementSyncDetailRow(text.Context, string.Join("  or  ", values));
        })];
        MoreConflicts = merge.Conflicts.Count > ConflictRows ? $"and {merge.Conflicts.Count - ConflictRows:N0} more" : null;

        bool IsOnlyElsewhere(PlacementSyncPlaceHistory place) => !place.Computers.Contains(labels.ThisComputer);

        // After a new confirmation this computer also has what others added, and has an earlier reference of its own: so where each one is, not who added it.
        IEnumerable<string> Computers(PlacementSyncPlaceHistory place) => place.Computers
            .Where(c => IsOnlyElsewhere(place) || !labels.EarlierHere.Contains(c))
            .OrderBy(c => c == labels.ThisComputer ? 0 : 1).Select(c => PlacementSyncPresentation.ComputerName(c, labels)).DefaultIfEmpty("Not known").Distinct();

        PlacementCombineSide Side(string heading, PlacementSyncPlaceHistory place) => new(heading,
        [
            place.Name,
            "Found on: " + string.Join(", ", Computers(place)),
            Amount(place),
            place.HasRule ? "Has an operating rule" : "No operating rule",
            .. place.DateChoices > 0 ? [$"{PlacementSyncPresentation.Count(place.DateChoices, "open or closed choice")} for dates"] : Array.Empty<string>(),
            .. place.IsHidden ? ["Hidden"] : Array.Empty<string>(),
        ]);
    }

    public PlacementSyncPlaceMerge Merge { get; }

    public string Name => Merge.One.Name;

    public string ReviewName => $"Review whether the two locations named {Name} are one";

    public string Summary => string.Join(Environment.NewLine, Sides.Select(s => $"{s.Heading}: {s.Lines[1][0..1].ToLowerInvariant()}{s.Lines[1][1..]}, {s.Lines[2]}"));

    public IReadOnlyList<PlacementCombineSide> Sides { get; }

    public PlacementCombineSide Together { get; }

    public string ConflictText { get; }

    public IReadOnlyList<PlacementSyncDetailRow> Conflicts { get; }

    public bool HasConflicts => Conflicts.Count > 0;

    public string? MoreConflicts { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChoice), nameof(SaveText))]
    public partial bool IsSeparate { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChoice), nameof(SaveText))]
    public partial bool IsOne { get; set; }

    public bool HasChoice => IsSeparate || IsOne;

    public string SaveText => IsOne ? "Combine locations" : IsSeparate ? "Keep separate" : "Choose first";

    private static string Amount(PlacementSyncPlaceHistory place) => place.Dates == 0 ? "No dates yet"
        : $"{PlacementSyncPresentation.Count(place.Assignments, "assignment")} on {PlacementSyncPresentation.Count(place.Dates, "date")}, "
            + (place.First == place.Last ? PlacementSyncPresentation.ShortDate(place.First!.Value) : $"{PlacementSyncPresentation.ShortDate(place.First!.Value)} – {PlacementSyncPresentation.ShortDate(place.Last!.Value)}");
}

/// <summary>Two locations the user said are one in the first comparison; done only when that is confirmed.</summary>
public sealed record PlacementCombineChosen(PlacementSyncSamePlace Pair)
{
    public string Text => $"{Pair.Name}: the two will be combined when you confirm.";

    public string UndoName => $"Keep the two locations named {Pair.Name} separate";
}
