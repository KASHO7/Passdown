using System.Text.Json;
using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.OperationalNotes;
using Carowinds.Passdown.Domain;

namespace Carowinds.Passdown.Application.PersonalSync;

/// <summary>One row for the conflict list (Phase 16D §4) — enough to distinguish and understand a conflict without exposing raw GUIDs as the primary label.</summary>
public sealed record SyncConflictSummary(
    SyncEntityType EntityType,
    string EntityId,
    string DisplayLabel,
    bool IsRemoteDeletion,
    bool IsLocalDeletion,
    Guid RemoteDeviceId,
    int RemoteRevision,
    DateTimeOffset RemoteModifiedUtc,
    DateTimeOffset DetectedAtUtc,
    bool HasNewerRemoteActivity)
{
    /// <summary>The other version was sent by this computer itself, before its data was lost or replaced by an older copy.</summary>
    public bool IsFromThisComputer { get; init; }
}

/// <summary>One labeled field for a conflict's local-vs-remote comparison (Phase 16D §5/§6) — a summarized comparison, not a raw JSON dump.</summary>
public sealed record ConflictFieldComparison(string Label, string LocalValue, string RemoteValue)
{
    public bool Differs => !string.Equals(LocalValue, RemoteValue, StringComparison.Ordinal);
}

/// <summary>
/// A focused Associate draft conflict comparison (Phase 16D §5) — <see cref="Local"/> is null only for
/// the "local considered this entity deleted, remote sent live content" mirror case (§17);
/// <see cref="Remote"/> is null only when <see cref="IsRemoteDeletion"/> is true.
/// </summary>
public sealed record DraftConflictDetail(
    DateOnly OperatingDate,
    AssociateDraftPayload? Local,
    AssociateDraftPayload? Remote,
    bool IsRemoteDeletion,
    bool IsLocalDeletion,
    Guid RemoteDeviceId,
    DateTimeOffset RemoteModifiedUtc,
    bool HasNewerRemoteActivity)
{
    public IReadOnlyList<ConflictFieldComparison> BuildFieldComparisons() => DraftConflictComparer.Compare(Local, Remote);
}

/// <summary>A focused Operational Note conflict comparison (Phase 16D §6). Same null-only-for-deletion/local-absence convention as <see cref="DraftConflictDetail"/>.</summary>
public sealed record NoteConflictDetail(
    Guid NoteId,
    OperationalNote? Local,
    OperationalNoteSyncPayload? Remote,
    bool IsRemoteDeletion,
    bool IsLocalDeletion,
    Guid RemoteDeviceId,
    DateTimeOffset RemoteModifiedUtc,
    bool HasNewerRemoteActivity)
{
    public IReadOnlyList<ConflictFieldComparison> BuildFieldComparisons() => NoteConflictComparer.Compare(Local, Remote);
}

/// <summary>
/// Builds the summarized (not raw-JSON) side-by-side field comparison for a draft conflict (Phase 16D
/// §5/§24) — every persisted, user-authored field that can differ between two devices' copies of the
/// same operating date. "(deleted on this device)"/"(deleted on other device)" stands in for a null side.
/// </summary>
internal static class DraftConflictComparer
{
    public static IReadOnlyList<ConflictFieldComparison> Compare(AssociateDraftPayload? local, AssociateDraftPayload? remote)
    {
        const string LocalDeletedLabel = "(deleted on this device)";
        const string RemoteDeletedLabel = "(deleted on other device)";

        string L(Func<AssociateDraftPayload, string> selector) => local is null ? LocalDeletedLabel : selector(local);
        string R(Func<AssociateDraftPayload, string> selector) => remote is null ? RemoteDeletedLabel : selector(remote);

        List<ConflictFieldComparison> rows =
        [
            new ConflictFieldComparison("Manual Hours", L(FormatManualHours), R(FormatManualHours)),
            new ConflictFieldComparison("Private Buyout", L(FormatPrivateBuyout), R(FormatPrivateBuyout)),
            new ConflictFieldComparison("North Gate Override", L(p => FormatGateOverride(p.NorthGateOpeningOverride)), R(p => FormatGateOverride(p.NorthGateOpeningOverride))),
            new ConflictFieldComparison("Avenue Override", L(p => FormatGateOverride(p.AvenueOpeningOverride)), R(p => FormatGateOverride(p.AvenueOpeningOverride))),
            new ConflictFieldComparison("Projected Attendance", L(p => OperationalCount.Format(p.ProjectedAttendance, "—")), R(p => OperationalCount.Format(p.ProjectedAttendance, "—"))),
            new ConflictFieldComparison("Pre-Solds", L(p => OperationalCount.Format(p.PreSolds, "—")), R(p => OperationalCount.Format(p.PreSolds, "—"))),
            new ConflictFieldComparison("Daily Feature", L(FormatDailyFeature), R(FormatDailyFeature)),
            new ConflictFieldComparison("Daily Notes", L(FormatDailyNotes), R(FormatDailyNotes)),
            new ConflictFieldComparison("Product Overrides", L(p => p.ProductOverrides.Count.ToString(PresentationCulture.UnitedStates)), R(p => p.ProductOverrides.Count.ToString(PresentationCulture.UnitedStates))),
            new ConflictFieldComparison("Custom Products", L(FormatCustomProducts), R(FormatCustomProducts)),
            new ConflictFieldComparison("Selected Operational Notes", L(FormatSelectedNotes), R(FormatSelectedNotes)),
            new ConflictFieldComparison("Shows", L(FormatShows), R(FormatShows)),
        ];

        // The rows above only name or count these; without a word, two versions that differ nowhere else would look the same.
        ConflictFieldComparison[] details =
        [
            new("Included Note Details", L(FormatNoteDetails), R(FormatNoteDetails)),
            new("Show Details", L(FormatShowDetails), R(FormatShowDetails)),
            new("Custom Product Notes", L(FormatCustomProductNotes), R(FormatCustomProductNotes)),
        ];
        rows.AddRange(details.Where(row => local is not null && remote is not null && row.Differs));
        if (local is not null && remote is not null && (local.SectionSelection != remote.SectionSelection || !SameProducts(local, remote)))
        {
            rows.Add(new ConflictFieldComparison("Product and Section Choices", "As chosen here", "Different"));
        }

        if (local is not null && remote is not null && !rows.Exists(row => row.Differs) && JsonSerializer.Serialize(local) != JsonSerializer.Serialize(remote))
        {
            rows.Add(new ConflictFieldComparison("Other Details", "As saved here", "Only values that are switched off, or the time something was selected, are different"));
        }

        return rows;
    }

    private static bool SameProducts(AssociateDraftPayload local, AssociateDraftPayload remote) =>
        local.ProductOverrides.Count == remote.ProductOverrides.Count
        && local.ProductOverrides.All(product => remote.ProductOverrides.TryGetValue(product.Key, out var other) && other == product.Value)
        && local.CustomProducts.SequenceEqual(remote.CustomProducts);

    private static string FormatNoteDetails(AssociateDraftPayload p) => p.SelectedOperationalNotes.Count == 0 ? "None" : string.Join("; ", p.SelectedOperationalNotes.Select(n =>
        string.Create(PresentationCulture.UnitedStates, $"{n.Title}: {n.Body ?? "no text"} ({n.Category}, {n.Priority}, {n.EffectiveFrom:M/d/yyyy} – {(n.EffectiveThrough is { } end ? end.ToString("M/d/yyyy", PresentationCulture.UnitedStates) : "open")})")));

    private static string FormatShowDetails(AssociateDraftPayload p) => p.Shows is not { SelectedShows.Count: > 0 } shows ? "None" : string.Join("; ", shows.SelectedShows.Select(s =>
        $"{s.Name}: {string.Join(", ", s.Times.Select(t => t.ToString("h:mm tt", PresentationCulture.UnitedStates)))}{(s.Venue is null ? "" : $" ({s.Venue})")}"));

    private static string FormatCustomProductNotes(AssociateDraftPayload p) => p.CustomProducts.All(c => string.IsNullOrEmpty(c.Notes)) ? "None"
        : string.Join("; ", p.CustomProducts.Select(c => $"{c.DisplayName}: {c.Notes}"));

    private static string FormatDailyNotes(AssociateDraftPayload p) => p.OperationalNotes.Count == 0 ? "None" : string.Join("; ", p.OperationalNotes);

    private static string FormatManualHours(AssociateDraftPayload p) => p.ManualHoursOverride.Enabled
        ? string.Create(PresentationCulture.UnitedStates, $"{p.ManualHoursOverride.OpeningTime:h\\:mm tt} – {p.ManualHoursOverride.ClosingTime:h\\:mm tt}")
        : "Off";

    private static string FormatPrivateBuyout(AssociateDraftPayload p) => p.PrivateBuyout.Enabled
        ? string.Create(PresentationCulture.UnitedStates, $"{p.PrivateBuyout.OpeningTime:h\\:mm tt} – {p.PrivateBuyout.ClosingTime:h\\:mm tt}{(string.IsNullOrWhiteSpace(p.PrivateBuyout.Details) ? "" : $" ({p.PrivateBuyout.Details})")}")
        : "Off";

    /// <summary>Phase 18D: "Default" when no override is stored — the calculated default itself is not part of the draft.</summary>
    private static string FormatGateOverride(TimeOnly? time) =>
        time is { } value ? value.ToString("h:mm tt", PresentationCulture.UnitedStates) : "Default";

    private static string FormatDailyFeature(AssociateDraftPayload p) =>
        p.DailyFeatureType is null ? "—" : $"{p.DailyFeatureType}: {p.DailyFeatureText}";

    private static string FormatCustomProducts(AssociateDraftPayload p) =>
        p.CustomProducts.Count == 0 ? "None" : string.Join("; ", p.CustomProducts.Select(c => $"{c.DisplayName}{(c.Price is { } price ? $" ({PresentationCulture.FormatUsd(price)})" : "")}"));

    private static string FormatSelectedNotes(AssociateDraftPayload p) =>
        p.SelectedOperationalNotes.Count == 0 ? "None" : string.Join("; ", p.SelectedOperationalNotes.Select(n => n.Title));

    /// <summary>Phase 21C: section on/off plus the chosen show names.</summary>
    private static string FormatShows(AssociateDraftPayload p) => p.Shows switch
    {
        null => "Off",
        { SelectedShows.Count: 0 } shows => shows.IncludeInPassdown ? "On — none selected" : "Off",
        var shows => $"{(shows.IncludeInPassdown ? "On" : "Off")} — {string.Join("; ", shows.SelectedShows.Select(s => s.Name))}",
    };
}

/// <summary>Builds the side-by-side field comparison for a note conflict (Phase 16D §6/§25).</summary>
internal static class NoteConflictComparer
{
    public static IReadOnlyList<ConflictFieldComparison> Compare(OperationalNote? local, OperationalNoteSyncPayload? remote)
    {
        const string LocalDeletedLabel = "(deleted on this device)";
        const string RemoteDeletedLabel = "(deleted on other device)";

        string title = local?.Title ?? LocalDeletedLabel;
        string remoteTitle = remote?.Title ?? RemoteDeletedLabel;
        string body = local is null ? LocalDeletedLabel : (local.Body ?? "—");
        string remoteBody = remote is null ? RemoteDeletedLabel : (remote.Body ?? "—");
        string category = local is null ? LocalDeletedLabel : local.Category.ToString();
        string remoteCategory = remote is null ? RemoteDeletedLabel : remote.Category.ToString();
        string priority = local is null ? LocalDeletedLabel : local.Priority.ToString();
        string remotePriority = remote is null ? RemoteDeletedLabel : remote.Priority.ToString();
        string dates = local is null ? LocalDeletedLabel : FormatDateRange(local.EffectiveFrom, local.EffectiveThrough);
        string remoteDates = remote is null ? RemoteDeletedLabel : FormatDateRange(remote.EffectiveFrom, remote.EffectiveThrough);
        string status = local is null ? LocalDeletedLabel : local.Status.ToString();
        string remoteStatus = remote is null ? RemoteDeletedLabel : remote.Status.ToString();

        return
        [
            new ConflictFieldComparison("Title", title, remoteTitle),
            new ConflictFieldComparison("Body", body, remoteBody),
            new ConflictFieldComparison("Category", category, remoteCategory),
            new ConflictFieldComparison("Priority", priority, remotePriority),
            new ConflictFieldComparison("Effective Dates", dates, remoteDates),
            new ConflictFieldComparison("Status", status, remoteStatus),
        ];
    }

    private static string FormatDateRange(DateOnly from, DateOnly? through) =>
        through is null
            ? string.Create(PresentationCulture.UnitedStates, $"{from:MMM d, yyyy} onward")
            : string.Create(PresentationCulture.UnitedStates, $"{from:MMM d, yyyy} – {through:MMM d, yyyy}");
}

/// <summary>How one conflict-resolution command ended (Phase 16D §7/§8/§21/§32) — never a thrown exception for an expected, retryable condition.</summary>
public enum ConflictResolutionOutcome
{
    /// <summary>The chosen side was applied/exported and the conflict is now cleared.</summary>
    Resolved,

    /// <summary>No unresolved conflict exists for this entity — either already resolved by a prior call/retry, or it converged on its own. Treated as success (idempotence, §21), not an error.</summary>
    NoConflictFound,

    /// <summary>The configured sync folder is unavailable right now — the conflict is left exactly as it was, safely retryable (§7/§32).</summary>
    ExportUnavailable,

    /// <summary>The requested action does not match the conflict's actual shape (e.g. "Use Other Device" on a remote deletion, which must go through Accept Deletion instead — §15) — nothing was changed.</summary>
    WrongActionForConflict,
}

public sealed record ConflictResolutionResult(ConflictResolutionOutcome Outcome, string? Message)
{
    public static ConflictResolutionResult Resolved() => new(ConflictResolutionOutcome.Resolved, null);

    public static ConflictResolutionResult NoConflictFound() => new(ConflictResolutionOutcome.NoConflictFound, "No unresolved conflict was found for this item — it may already be resolved.");

    public static ConflictResolutionResult ExportUnavailable() => new(ConflictResolutionOutcome.ExportUnavailable, "The sync folder is unavailable right now. Nothing was lost — try again once it's reachable.");

    /// <summary>Another sync folder was chosen and nothing has been compared with it yet.</summary>
    public static ConflictResolutionResult SyncFirst() => new(ConflictResolutionOutcome.ExportUnavailable, "The sync folder was changed. Nothing was decided. Choose Sync Now first, then decide again.");

    /// <summary>Sync was switched off, or another folder chosen, while the decision was on its way.</summary>
    public static ConflictResolutionResult SettingsChanged() => new(ConflictResolutionOutcome.ExportUnavailable, "The sync settings were changed or could not be read. Nothing was decided. Check them, sync, and decide again.");

    /// <summary>Phase 43S2: the folder is there, but its file must not be replaced.</summary>
    public static ConflictResolutionResult FileNotReplaceable() => new(ConflictResolutionOutcome.ExportUnavailable, "The file in the sync folder can't be read right now, or is from a newer version of the app, so it was not replaced. Nothing was lost.");

    public static ConflictResolutionResult WrongActionForConflict(string message) => new(ConflictResolutionOutcome.WrongActionForConflict, message);
}

/// <summary>
/// Application service owning every step of conflict review/resolution (Phase 16D §19) — validation,
/// persistence, revision/rebase changes, export, and conflict clearing. ViewModels only ever coordinate
/// UX through this seam; none of this logic lives in a ViewModel.
/// </summary>
public interface IPersonalSyncConflictResolutionService
{
    Task<IReadOnlyList<SyncConflictSummary>> GetConflictsAsync(CancellationToken cancellationToken = default);

    Task<DraftConflictDetail?> GetDraftConflictDetailAsync(DateOnly operatingDate, CancellationToken cancellationToken = default);

    Task<NoteConflictDetail?> GetNoteConflictDetailAsync(Guid noteId, CancellationToken cancellationToken = default);

    /// <summary>"Keep This Device" (§7): the current local content (or current local deletion) becomes the new authoritative revision, exported and rebased so future syncs see it as clean.</summary>
    Task<ConflictResolutionResult> ResolveKeepLocalAsync(SyncEntityType entityType, string entityId, CancellationToken cancellationToken = default);

    /// <summary>"Use Other Device" (§8): the persisted conflicting remote payload replaces local content. Refused (<see cref="ConflictResolutionOutcome.WrongActionForConflict"/>) when the conflict is actually a remote deletion — use <see cref="ResolveAcceptDeletionAsync"/> instead (§15).</summary>
    Task<ConflictResolutionResult> ResolveUseRemoteAsync(SyncEntityType entityType, string entityId, CancellationToken cancellationToken = default);

    /// <summary>"Accept Deletion" (§15): the remote tombstone wins — the local record is deleted and the tombstone accepted. Refused when the conflict is not actually a remote deletion.</summary>
    Task<ConflictResolutionResult> ResolveAcceptDeletionAsync(SyncEntityType entityType, string entityId, CancellationToken cancellationToken = default);

    /// <summary>Phase 31B: the side-by-side Early Ride Time comparison for a monthly or per-date ERT conflict (null when none exists).</summary>
    Task<ErtConflictDetail?> GetErtConflictDetailAsync(SyncEntityType entityType, string entityId, CancellationToken cancellationToken = default) =>
        Task.FromResult<ErtConflictDetail?>(null);

    /// <summary>
    /// Phase 31B: "Merge or edit": the edited ride list (with the other ERT fields of the chosen side)
    /// becomes the resolved canonical value — saved locally, exported as a new revision and synchronized
    /// normally. The conflict record is removed only in the same transaction that saves the result, after
    /// the export succeeded; any failure leaves the conflict and local data exactly as they were.
    /// </summary>
    Task<ConflictResolutionResult> ResolveWithEditedErtRidesAsync(
        SyncEntityType entityType, string entityId, ErtConflictEditedResolution resolution, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConflictResolutionResult.WrongActionForConflict("Editing an Early Ride Time conflict is not available."));
}

/// <summary>Phase 31B: one side of an Early Ride Time conflict, as the user authored it.</summary>
/// <param name="Note">The monthly note, or a date override's reason.</param>
public sealed record ErtSelectionSnapshot(
    Domain.Ert.ErtConfigurationState State,
    TimeOnly? StartTime,
    IReadOnlyList<string> Rides,
    string? Note);

/// <summary>Phase 31B: which side's start time, state and note an edited ERT resolution keeps.</summary>
public enum ErtResolutionBase
{
    ThisDevice,
    OtherDevice,
}

/// <summary>Phase 31B: the user's edited final ERT selection for a conflict.</summary>
public sealed record ErtConflictEditedResolution(ErtResolutionBase BaseSide, IReadOnlyList<string> Rides);

/// <summary>
/// Phase 31B: a focused Early Ride Time conflict comparison. <see cref="Local"/> is null when this device
/// considers the entity deleted; <see cref="Remote"/> is null for a remote deletion. Ride equality is
/// order-independent (<see cref="Domain.Ert.ErtRideSelection"/>).
/// </summary>
public sealed record ErtConflictDetail(
    SyncEntityType EntityType,
    string EntityId,
    ErtSelectionSnapshot? Local,
    ErtSelectionSnapshot? Remote,
    bool IsRemoteDeletion,
    bool IsLocalDeletion,
    Guid RemoteDeviceId,
    DateTimeOffset RemoteModifiedUtc,
    bool HasNewerRemoteActivity)
{
    public bool RidesDiffer => !Domain.Ert.ErtRideSelection.SameSelection(Local?.Rides, Remote?.Rides);

    /// <summary>Start time, scheduled/no-ERT state or note differ (shown so an edit never hides them).</summary>
    public bool OtherFieldsDiffer => Local is not null && Remote is not null &&
        (Local.State != Remote.State || Local.StartTime != Remote.StartTime ||
         !string.Equals(Local.Note?.Trim(), Remote.Note?.Trim(), StringComparison.Ordinal));

    /// <summary>A starting point for "Merge or edit": this device's rides in its order, then the other device's additional rides.</summary>
    public IReadOnlyList<string> SuggestedMergedRides => Domain.Ert.ErtRideSelection.Merge(Local?.Rides, Remote?.Rides);

    public IReadOnlyList<ConflictFieldComparison> BuildFieldComparisons()
    {
        static string State(ErtSelectionSnapshot? s) => s is null ? "(deleted)" : s.State == Domain.Ert.ErtConfigurationState.NoErt ? "No Early Ride Time" : "Early Ride Time scheduled";
        static string Time(ErtSelectionSnapshot? s) => s?.StartTime?.ToString("h:mm tt", System.Globalization.CultureInfo.GetCultureInfo("en-US")) ?? "—";
        static string Rides(ErtSelectionSnapshot? s) => s is null || s.Rides.Count == 0 ? "—" : string.Join(", ", s.Rides);
        static string Note(ErtSelectionSnapshot? s) => string.IsNullOrWhiteSpace(s?.Note) ? "—" : s!.Note!.Trim();

        var rides = new ConflictFieldComparison("Rides", Rides(Local), Rides(Remote));
        if (!RidesDiffer && rides.Differs)
        {
            // Same rides in another order: shown, but labeled so it never reads as a real difference.
            rides = rides with { Label = "Rides (same rides, different order)" };
        }

        return
        [
            new ConflictFieldComparison("Early Ride Time", State(Local), State(Remote)),
            new ConflictFieldComparison("Start time", Time(Local), Time(Remote)),
            rides,
            new ConflictFieldComparison(EntityType == SyncEntityType.ErtDateOverride ? "Reason" : "Note", Note(Local), Note(Remote)),
        ];
    }
}
