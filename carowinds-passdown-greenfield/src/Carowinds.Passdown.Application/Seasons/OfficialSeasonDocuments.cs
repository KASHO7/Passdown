using System.Text.Json;
using Carowinds.Passdown.Application.HoursHistory;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Domain;
using Carowinds.Passdown.Domain.Promotions;
using Carowinds.Passdown.Domain.Seasons;

namespace Carowinds.Passdown.Application.Seasons;

/// <summary>Phase 31: the reference-document source ids (rows in the local official reference document cache).</summary>
public static class OfficialReferenceDocumentIds
{
    public const string OperatingEvents = "operating-events.official";

    /// <summary>Written by the Promotions catalog refresh alongside its catalog reconciliation.</summary>
    public const string Deals = "deals.official";
}

/// <summary>Phase 31: what one successful official event-schedule check observed.</summary>
public sealed record OperatingEventsPayload(IReadOnlyList<OfficialOperatingEvent> Events)
{
    /// <summary>Non-fatal notes, e.g. one event page could not be read while the listing was.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>
/// Phase 31: what one successful official deals check observed. <see cref="UnreadableOfferIds"/> lists
/// offers whose card was present but could not be read — they keep their last verified details and
/// are not treated as removed. <see cref="UnreachablePageUrls"/> are optional campaign pages that
/// failed; offers previously seen only there are likewise kept, not expired.
/// </summary>
public sealed record OfficialDealsObservation(IReadOnlyList<OfficialPromotion> Promotions)
{
    public IReadOnlyList<string> UnreadableOfferIds { get; init; } = [];

    public IReadOnlyList<Uri> UnreachablePageUrls { get; init; } = [];

    /// <summary>False when something on the pages couldn't be read and it isn't known what: an offer that is missing then may still be listed.</summary>
    public bool IsComplete { get; init; } = true;

    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>Phase 31: the stored last-known-good deals document (current and previously verified offers).</summary>
public sealed record OfficialDealsDocument(IReadOnlyList<OfficialPromotion> Promotions)
{
    public static OfficialDealsDocument Empty { get; } = new([]);

    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>An earlier document couldn't be read. It was kept aside; what it said is not known here.</summary>
    public bool HasUnreadablePast { get; init; }

    /// <summary>
    /// Merges a successful check. Nothing is ever dropped (RC.19 Stage 6, owner decision of 2026-12-30):
    /// <list type="bullet">
    /// <item>a listed offer keeps when it was first seen; if its price or wording changed, the previous one is added to
    /// <see cref="OfficialPromotion.PreviousVersions"/>, and a time it was not listed to <see cref="OfficialPromotion.ListingGaps"/>;</item>
    /// <item>an offer that is missing is marked <see cref="OfficialPromotion.NoLongerListedSince"/> only when the check could tell. If its card or
    /// page couldn't be read, or the check found no offers at all, it is kept as last verified, flagged <see cref="OfficialPromotion.LastCheckUnreadable"/>.</item>
    /// </list>
    /// </summary>
    /// <param name="previousCheckedAt">The successful check before this one. An offer last verified earlier than that had already ended; when, was not recorded.</param>
    public OfficialDealsDocument Merge(OfficialDealsObservation observation, DateTimeOffset checkedAt, DateTimeOffset? previousCheckedAt = null)
    {
        ArgumentNullException.ThrowIfNull(observation);

        var canTell = observation.IsComplete && observation.Promotions.Count > 0;
        var isReadInFull = observation.IsComplete && observation.UnreachablePageUrls.Count == 0;
        var previousById = Promotions.ToDictionary(p => p.PromotionId, StringComparer.Ordinal);
        var merged = new Dictionary<string, OfficialPromotion>(StringComparer.Ordinal);

        bool HasEnded(OfficialPromotion offer) =>
            offer.NoLongerListedSince is not null || (!offer.LastCheckUnreadable && offer.LastVerifiedAt < previousCheckedAt);

        foreach (var fresh in observation.Promotions)
        {
            merged[fresh.PromotionId] = previousById.TryGetValue(fresh.PromotionId, out var previous)
                ? Update(previous, fresh, checkedAt, isReadInFull, HasEnded(previous))
                : fresh with { TermsFirstSeenAt = checkedAt };
        }

        var unreadable = observation.UnreadableOfferIds.ToHashSet(StringComparer.Ordinal);
        var unreachable = observation.UnreachablePageUrls.Select(u => u.AbsoluteUri).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var previous in Promotions.Where(offer => !merged.ContainsKey(offer.PromotionId)))
        {
            var onlyOnUnreachablePage = previous.SourceUrls.Count > 0 && previous.SourceUrls.All(u => unreachable.Contains(u.AbsoluteUri));
            merged[previous.PromotionId] = unreadable.Contains(previous.PromotionId)
                ? previous with { LastCheckUnreadable = true }
                : HasEnded(previous)
                    ? previous with { LastCheckUnreadable = false }
                    : onlyOnUnreachablePage || !canTell
                        ? previous with { LastCheckUnreadable = true }
                        : previous with { LastCheckUnreadable = false, NoLongerListedSince = checkedAt };
        }

        return new OfficialDealsDocument(merged.Values.OrderBy(p => p.Title, StringComparer.Ordinal).ToList())
        {
            Warnings = observation.Warnings,
            HasUnreadablePast = HasUnreadablePast,
        };
    }

    private static OfficialPromotion Update(OfficialPromotion previous, OfficialPromotion fresh, DateTimeOffset checkedAt, bool isReadInFull, bool hadEnded)
    {
        var isPartial = fresh.IsPartialReading || !isReadInFull;
        var isSame = PublishedOfferFields.AreSame(previous, fresh, ignoreMissing: isPartial || previous.IsPartialReading);

        // A check that read less, and nothing different, confirms the fuller details instead of replacing them.
        var current = isSame && isPartial && !previous.IsPartialReading ? previous : fresh;
        return current with
        {
            FirstSeenAt = previous.FirstSeenAt == default ? fresh.FirstSeenAt : Min(previous.FirstSeenAt, fresh.FirstSeenAt),
            LastVerifiedAt = fresh.LastVerifiedAt,
            LastCheckUnreadable = false,
            NoLongerListedSince = null,
            TermsFirstSeenAt = isSame ? previous.TermsFirstSeenAt : checkedAt,
            ListingGaps = hadEnded ? [.. previous.ListingGaps, new OfficialListingGap(previous.LastVerifiedAt, previous.NoLongerListedSince, checkedAt)] : previous.ListingGaps,
            PreviousVersions = isSame
                ? previous.PreviousVersions
                : [.. previous.PreviousVersions, new OfficialPromotionVersion(previous.TermsFirstSeenAt, previous.LastVerifiedAt, previous with { PreviousVersions = [], ListingGaps = [] })],
        };
    }

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
}

/// <summary>Phase 31: JSON for the reference documents (stable, indented-free, enum names as strings).</summary>
public static class OfficialSeasonJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    /// <summary>Returns null for a missing or unreadable payload — a damaged cache row is "unknown", never an exception on screen.</summary>
    public static T? TryDeserialize<T>(string? json) where T : class
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(json, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>Phase 31: freshness of a reference document as shown to the user.</summary>
public enum OfficialDocumentFreshness
{
    /// <summary>Never successfully checked and no attempt recorded.</summary>
    NotChecked,

    /// <summary>The latest attempt succeeded.</summary>
    Current,

    /// <summary>The latest attempt failed; any shown data is the previously verified copy.</summary>
    LastCheckFailed,
}

/// <summary>Phase 31: last-checked / last-error facts for a reference document.</summary>
public sealed record OfficialDocumentStatus(
    OfficialDocumentFreshness Freshness,
    DateTimeOffset? LastSuccessAt,
    DateTimeOffset? LastAttemptAt,
    string? LastError,
    Uri? SourceUrl)
{
    public static OfficialDocumentStatus NotChecked { get; } = new(OfficialDocumentFreshness.NotChecked, null, null, null, null);

    public bool HasVerifiedData => LastSuccessAt is not null;

    public static OfficialDocumentStatus From(OfficialReferenceDocumentRecord? record)
    {
        if (record is null)
        {
            return NotChecked;
        }

        return new OfficialDocumentStatus(
            record.LastAttemptFailed ? OfficialDocumentFreshness.LastCheckFailed : OfficialDocumentFreshness.Current,
            record.SuccessCheckedAt,
            record.LastAttemptCheckedAt,
            record.LastAttemptFailed ? record.LastAttemptDetail : null,
            record.SuccessSourceUrl ?? record.LastAttemptSourceUrl);
    }
}
