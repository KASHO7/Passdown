using Carowinds.Passdown.Application.HoursHistory;

namespace Carowinds.Passdown.Desktop.Presentation;

public sealed record HistoryFact(string Label, string Value);

/// <summary>One part of an offer that changed, before and after.</summary>
public sealed record HistoryValueChange(string Label, string Before, string After);

public sealed record HistoryRevision(string HeadingText, IReadOnlyList<HistoryValueChange> Changes);

/// <summary>
/// RC.19 Stage 6 (spec §14.5): the page of one recorded perk or deal. The days this computer saw it and the dates the park published stand apart,
/// each named as what it is.
/// </summary>
public sealed record OfferHistoryPresentation(
    string Title, string? GroupText, string StateText, IReadOnlyList<HistoryFact> Seen, string? StartNote, IReadOnlyList<HistoryFact> OfficialDates,
    IReadOnlyList<HistoryFact> Published, IReadOnlyList<HistoryRevision> Revisions, string? RevisionNote)
{
    public string SeenHeading { get; init; } = "Seen by this computer";

    public bool HasOfficialDates => OfficialDates.Count > 0;

    public bool HasPublished => Published.Count > 0;

    public bool HasRevisions => Revisions.Count > 0;

    public static OfferHistoryPresentation Build(RecordedOffer offer, RecordedOffers all)
    {
        ArgumentNullException.ThrowIfNull(offer);
        ArgumentNullException.ThrowIfNull(all);

        if (offer.IsFromApplication)
        {
            return new OfferHistoryPresentation(
                offer.Title, offer.Group, $"On the official website {Day(offer.LastSeenAt)}", [new("Saved from the website", Day(offer.LastSeenAt))], "Comes with the application. This computer didn't record it itself.",
                offer.Fields.Where(field => field.IsOfficialDate).Select(Fact).ToList(),
                offer.Fields.Where(field => !field.IsOfficialDate && field.Label != "Name").Select(Fact).ToList(), [], null) { SeenHeading = "Where this comes from" };
        }

        var seen = new List<HistoryFact> { new("First seen", Day(offer.FirstSeenAt)), new("Last seen", Day(offer.LastSeenAt)) };
        if (!offer.WasListedAtLastCheck && !offer.IsUnconfirmed)
        {
            seen.Add(new("First missing", offer.NoLongerListedSince is { } since ? Day(since) : "Not recorded"));
        }

        seen.AddRange(offer.Gaps.Select(gap => new HistoryFact("Not listed in between",
            $"Last seen {Day(gap.LastSeenAt)}, " + (gap.MissingSince is { } missing ? $"gone {Day(missing)}, " : string.Empty) + $"listed again {Day(gap.ListedAgainAt)}")));

        return new OfferHistoryPresentation(
            offer.Title, offer.Group, State(offer), seen,
            all.RecordedSince is { } start && Day(start) == Day(offer.FirstSeenAt) ? "Recording began the day it was first seen, so it may have been listed earlier." : null,
            offer.Fields.Where(field => field.IsOfficialDate).Select(Fact).ToList(),
            offer.Fields.Where(field => !field.IsOfficialDate && field.Label != "Name").Select(Fact).ToList(),
            RevisionsOf(offer),
            offer.CurrentSince is null && offer.Earlier.Count == 0 ? "Whether its price or wording changed before this version of the app isn't known." : null);
    }

    public static string State(RecordedOffer offer) => offer.IsUnconfirmed
        ? "The last check couldn't tell whether it is still listed"
        : offer.WasListedAtLastCheck ? "Listed at the last check" : "No longer listed";

    /// <summary>Newest change first.</summary>
    private static List<HistoryRevision> RevisionsOf(RecordedOffer offer)
    {
        var revisions = new List<HistoryRevision>();
        for (var i = 0; i < offer.Earlier.Count; i++)
        {
            var isLast = i == offer.Earlier.Count - 1;
            var after = isLast ? offer.Fields : offer.Earlier[i + 1].Fields;
            revisions.Add(new HistoryRevision(
                isLast && offer.CurrentSince is { } since ? $"Change seen {Day(since)}" : $"Changed after {Day(offer.Earlier[i].LastSeenAt)}",
                PublishedOfferFields.Changes(offer.Earlier[i].Fields, after)
                    .Select(change => new HistoryValueChange(change.Label, change.Before ?? "Not stated", change.After ?? "Not stated")).ToList()));
        }

        revisions.Reverse();
        return revisions;
    }

    private static HistoryFact Fact(PublishedOfferField field) => new(field.Label, field.Value);

    private static string Day(DateTimeOffset instant) => HoursChangePresentation.Day(instant);
}

/// <summary>RC.19 Stage 6: what a list says about its own limits. No match, no records for that time and no records at all are different answers.</summary>
public static class HistoryCoverage
{
    public static string NameOf(RecordedOfferKind kind) => kind == RecordedOfferKind.PassPerks ? "Pass Perks" : "deals";

    public static string Offers(RecordedOffers found, RecordedOfferKind kind, HistoryQuery query)
    {
        ArgumentNullException.ThrowIfNull(found);
        ArgumentNullException.ThrowIfNull(query);
        var name = NameOf(kind);
        if (found.RecordedSince is not { } since)
        {
            return found.HasUnreadable
                ? $"This computer's saved {name} can't be read, so it can't tell. They were kept."
                : found.Items.Count > 0
                    ? $"This computer hasn't recorded any {name} itself yet, so others aren't known."
                    : $"This computer has no saved {name} yet, so it can't tell.";
        }

        var unreadable = found.HasUnreadable ? " An earlier record can't be read; it was kept." : string.Empty;
        if (found.Items.Count > 0)
        {
            return $"This computer has seen {name} since {HoursChangePresentation.Day(since)}. {(found.Items.Any(item => item.IsFromApplication) ? "Others from before" : "Earlier ones")} aren't known." + unreadable;
        }

        if (query.To < ParkHoursChange.EasternDate(since))
        {
            return $"This computer has recorded {name} only since {HoursChangePresentation.Day(since)}, so it can't tell." + unreadable;
        }

        return query.From > (found.LastCheckedAt is { } last ? ParkHoursChange.EasternDate(last) : null)
            ? $"This computer last checked {name} on {HoursChangePresentation.Day(found.LastCheckedAt!.Value)}, so it can't tell." + unreadable
            : $"No match among the {name} seen since {HoursChangePresentation.Day(since)}. Earlier ones aren't known." + unreadable;
    }

    public static string Hours(bool hasMatches, DateTimeOffset? recordedSince, HistoryQuery query, bool hasUnreadable = false)
    {
        ArgumentNullException.ThrowIfNull(query);
        var unreadable = hasUnreadable ? " Some records can't be read; they were kept." : string.Empty;
        if (recordedSince is not { } since)
        {
            return (hasMatches ? string.Empty : "No such change is recorded. ") + "This computer hasn't recorded any hours yet, so other changes aren't known." + unreadable;
        }

        return !hasMatches && query.To < ParkHoursChange.EasternDate(since)
            ? $"This computer has recorded hour changes only since {HoursChangePresentation.Day(since)}, so it can't tell." + unreadable
            : (hasMatches ? string.Empty : "No such change is recorded. ") + $"This computer has recorded hour changes since {HoursChangePresentation.Day(since)}. Other changes before that aren't known." + unreadable;
    }
}
