using Carowinds.Passdown.Application.Dashboard;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.ViewModels;

namespace Carowinds.Passdown.Desktop.Presentation;

/// <summary>What the Dashboard could learn about today's placement: its progress, or in words why it can't be told.</summary>
public sealed record DashboardPlacementStatus(PlacementDayProgress? Progress, string? Problem = null);

/// <summary>
/// RC.19 Stage 4 (spec §8): "Today's work" — where Placement, the Morning Message and the Passdown stand, and which of them is next. The
/// order is only a suggestion: every one can be opened at any time, and nothing here warns or blocks.
/// </summary>
public sealed record DashboardDayWork(
    string PlacementText,
    string? PlacementDetail,
    bool IsPlacementNext,
    string MessageText,
    bool IsMessageNext,
    bool IsPassdownNext)
{
    public bool HasPlacementDetail => PlacementDetail is not null;

    public static DashboardDayWork Build(bool hasPlacement, DashboardPlacementStatus? placement, MorningMessageCopyState? copied, OperationsDashboardSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var isClosed = snapshot.ParkStatus.Status == DashboardParkStatus.Closed;
        var isFinalized = snapshot.PassdownStatus.Status == DashboardPassdownStatus.Finalized;
        var progress = placement?.Progress;

        var isPlacementNext = !isFinalized && !isClosed && progress is { HasOpenWork: true };
        var isReading = hasPlacement && placement is null; // nothing is pointed at before it is known
        var isMessageNext = !isFinalized && !isClosed && !isPlacementNext && !isReading && copied is null;
        return new DashboardDayWork(
            placement?.Problem ?? (progress is null ? "Reading today's placement…" : Summary(progress)),
            progress is null ? null : Detail(progress),
            isPlacementNext,
            copied?.Text ?? "Not copied since the app was opened",
            isMessageNext,
            !isFinalized && !isPlacementNext && !isMessageNext && !isReading);
    }

    private static string Summary(PlacementDayProgress p) => p switch
    {
        { IsStarted: false, IsParkClosed: true } => "Park closed, nothing placed",
        { IsStarted: false } => "No names yet",
        { Open: 0 } => "Saved, no open locations",
        { Missing.Count: 0, Open: 1 } => "The open location has its names",
        { Missing.Count: 0 } => $"All {p.Open} open locations have names",
        _ => $"{p.Filled} of {p.Open} open locations have names",
    };

    private static string? Detail(PlacementDayProgress p)
    {
        string?[] parts =
        [
            p.Missing.Count == 0 ? null : $"Still to enter: {string.Join(", ", p.Missing)}",
            p.OneNameOnly.Count == 0 ? null : $"One name only: {string.Join(", ", p.OneNameOnly)}",
        ];
        var text = string.Join("\n", parts.OfType<string>());
        return text.Length == 0 ? null : text;
    }
}
