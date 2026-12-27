using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Domain;

namespace Carowinds.Passdown.Desktop.Presentation;

/// <summary>
/// Display text for the Phase 16D conflict list/detail UI — turns <see cref="SyncConflictSummary"/>/
/// <see cref="DraftConflictDetail"/>/<see cref="NoteConflictDetail"/> into the small set of strings the
/// Settings screen's conflict panel renders. No raw GUID or internal technical metadata is exposed here
/// (spec §1) beyond what <see cref="SyncConflictSummary.DisplayLabel"/> already resolved.
/// </summary>
public static class PersonalSyncConflictStatusPresentation
{
    /// <summary>The Settings screen's one-line status callout (spec §27's "Status: Conflict attention needed / 2 conflicts").</summary>
    public static string Format(int conflictCount) =>
        conflictCount switch
        {
            0 => "No conflicts.",
            1 => "1 conflict needs your attention.",
            _ => $"{conflictCount} conflicts need your attention.",
        };
}

/// <summary>
/// The local-vs-remote comparison and available actions for one open conflict (Phase 16D §5/§6/§7/§8/§15)
/// — built from whichever of <see cref="DraftConflictDetail"/>/<see cref="NoteConflictDetail"/> the
/// ViewModel fetched, so the View only ever binds to this one shape regardless of entity type.
/// </summary>
public sealed record ConflictDetailPresentation(
    SyncEntityType EntityType,
    string EntityId,
    string Title,
    bool IsRemoteDeletion,
    bool IsLocalDeletion,
    string RemoteActivityLabel,
    string? NewerActivityNote,
    IReadOnlyList<ConflictFieldComparison> Fields)
{
    /// <summary>"This item was deleted on another device, but changed on this device." (spec §15) for a delete-vs-edit conflict; a neutral description otherwise.</summary>
    public string Explanation => HasNoKnownDevice
        ? "Another version of this item is waiting for your decision. It was saved or deleted in another window, or was already waiting when the sync folder was changed."
        : IsFromThisComputer ? $"The sync folder has {(IsRemoteDeletion ? "a deletion" : "a version")} of this item that this computer sent earlier and no longer knows. That happens after its data was lost or restored from an older copy, or after an item was deleted while another sync folder was used."
        : (IsRemoteDeletion, IsLocalDeletion) switch
    {
        (true, _) => "This item was deleted on another device, but changed on this device.",
        (_, true) => "This item was deleted on this device, but changed on another device.",
        _ => "This item was changed on another device at the same time it was changed here.",
    };

    /// <summary>The waiting version has no number of another computer: it was saved here, or waited there since another sync folder was used.</summary>
    public bool HasNoKnownDevice { get; init; }

    /// <summary>The other version is this computer's own earlier one, which its database doesn't know.</summary>
    public bool IsFromThisComputer { get; init; }

    /// <summary>What each button does, above all to text that isn't part of the choice because it could not be saved.</summary>
    public string ChoiceExplanation => (IsLocalDeletion ? "Keep This Device keeps it deleted and tells your other devices. " : "Keep This Device keeps the version saved on this computer and sends it to your other devices. ")
        + (IsRemoteDeletion ? "Accept Deletion removes it on this computer too. "
            : IsLocalDeletion ? "Use Other Device brings the other version to this computer. "
            : "Use Other Device replaces the version saved on this computer. ")
        + "Text that is not saved yet stays in its editor and is not part of either version.";

    public static ConflictDetailPresentation ForDraft(SyncConflictSummary summary, DraftConflictDetail detail) => new(
        SyncEntityType.AssociateDraft,
        summary.EntityId,
        summary.DisplayLabel,
        detail.IsRemoteDeletion,
        detail.IsLocalDeletion,
        BuildRemoteActivityLabel(detail.RemoteModifiedUtc, detail.RemoteDeviceId, summary.IsFromThisComputer),
        BuildNewerActivityNote(detail.HasNewerRemoteActivity),
        detail.BuildFieldComparisons())
    {
        HasNoKnownDevice = detail.RemoteDeviceId == Guid.Empty,
        IsFromThisComputer = summary.IsFromThisComputer,
    };

    public static ConflictDetailPresentation ForNote(SyncConflictSummary summary, NoteConflictDetail detail) => new(
        SyncEntityType.OperationalNote,
        summary.EntityId,
        summary.DisplayLabel,
        detail.IsRemoteDeletion,
        detail.IsLocalDeletion,
        BuildRemoteActivityLabel(detail.RemoteModifiedUtc, detail.RemoteDeviceId, summary.IsFromThisComputer),
        BuildNewerActivityNote(detail.HasNewerRemoteActivity),
        detail.BuildFieldComparisons())
    {
        HasNoKnownDevice = detail.RemoteDeviceId == Guid.Empty,
        IsFromThisComputer = summary.IsFromThisComputer,
    };

    /// <summary>Phase 31B: an Early Ride Time conflict — the rides compare order-independently and can be edited.</summary>
    public static ConflictDetailPresentation ForErt(SyncConflictSummary summary, ErtConflictDetail detail) => new(
        detail.EntityType,
        summary.EntityId,
        summary.DisplayLabel,
        detail.IsRemoteDeletion,
        detail.IsLocalDeletion,
        BuildRemoteActivityLabel(detail.RemoteModifiedUtc, detail.RemoteDeviceId, summary.IsFromThisComputer),
        BuildNewerActivityNote(detail.HasNewerRemoteActivity),
        detail.BuildFieldComparisons())
    {
        Ert = detail,
        HasNoKnownDevice = detail.RemoteDeviceId == Guid.Empty,
        IsFromThisComputer = summary.IsFromThisComputer,
    };

    /// <summary>Phase 31B: set for an Early Ride Time conflict, which offers "Merge or edit rides".</summary>
    public ErtConflictDetail? Ert { get; init; }

    public bool IsErtConflict => Ert is not null;

    /// <summary>Phase 31B: edited rides can be based on either side only when both sides still exist.</summary>
    public bool CanEditErtRides => Ert is { Local: not null } or { Remote: not null };

    /// <summary>Phase 31B: start time / state / note differ, so the user picks whose to keep with the edited rides.</summary>
    public bool ShowsErtBaseChoice => Ert is { OtherFieldsDiffer: true };

    public const string ErtEditHelpText = "Edit the final ride list (one ride per line). It starts as this device's rides followed by any rides only the other device has. Saving makes this the Early Ride Time on every device.";

    private static string BuildRemoteActivityLabel(DateTimeOffset remoteModifiedUtc, Guid deviceId, bool isFromThisComputer) =>
        $"Changed {(deviceId == Guid.Empty ? string.Empty : isFromThisComputer ? "on this computer " : "on another device ")}on {EasternTimestampFormat.DateAndTime(remoteModifiedUtc)}.";

    private static string? BuildNewerActivityNote(bool hasNewerRemoteActivity) =>
        hasNewerRemoteActivity ? "The other device has changed this again since. If you use its version, the newer change follows with the next sync. If you keep this device's version, the other device is asked which of the two to keep." : null;
}
