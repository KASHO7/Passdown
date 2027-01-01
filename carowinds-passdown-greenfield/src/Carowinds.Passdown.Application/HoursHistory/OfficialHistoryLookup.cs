using System.Globalization;
using System.Text.RegularExpressions;
using Carowinds.Passdown.Application.PassPerks;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.Seasons;
using Carowinds.Passdown.Application.Time;
using Carowinds.Passdown.Domain;
using Carowinds.Passdown.Domain.Promotions;

namespace Carowinds.Passdown.Application.HoursHistory;

/// <summary>A Pass Perk or deal this computer saw on the official pages. The dates are days it was seen, not its official start and end.</summary>
public sealed record RecordedOffer(string Title, DateTimeOffset FirstSeenAt, DateTimeOffset LastSeenAt, bool WasListedAtLastCheck)
{
    /// <summary>Its identity in the records; two perks of different months may have the same name.</summary>
    public string Key { get; init; } = Title;

    /// <summary>The official heading it was listed under, for perks: "November Perks".</summary>
    public string? Group { get; init; }

    /// <summary>The first day of the month it was listed for; perks only.</summary>
    public DateOnly? Month { get; init; }

    /// <summary>
    /// A ticket sold every open day with nothing special about it (owner, 2026-12-31): left out of lists of deals, found when its name is searched. It is still recorded.
    /// </summary>
    public bool IsEveryday { get; init; }

    /// <summary>Comes with the application (<see cref="KnownOffers"/>); this computer didn't see it itself. Its days are when the page was saved.</summary>
    public bool IsFromApplication { get; init; }

    /// <summary>The first day the offer itself states, where it was only seen later.</summary>
    public DateOnly? OfficialStart { get; init; }

    /// <summary>The last day the offer itself states; only for one that comes with the application.</summary>
    public DateOnly? OfficialEnd { get; init; }

    /// <summary>The last successful check couldn't tell whether it is still listed.</summary>
    public bool IsUnconfirmed { get; init; }

    /// <summary>The first check that no longer listed it; null while listed or when that wasn't recorded.</summary>
    public DateTimeOffset? NoLongerListedSince { get; init; }

    public IReadOnlyList<PublishedOfferField> Fields { get; init; } = [];

    /// <summary>The check that first found the current price and wording; null when that wasn't recorded.</summary>
    public DateTimeOffset? CurrentSince { get; init; }

    /// <summary>Earlier prices and wordings, oldest first.</summary>
    public IReadOnlyList<RecordedOfferVersion> Earlier { get; init; } = [];

    public IReadOnlyList<OfficialListingGap> Gaps { get; init; } = [];

    /// <summary>Seen on or around at least one day of the period: first seen by its end, last seen from its start, and not in a pause.</summary>
    public bool WasSeenBetween(DateOnly from, DateOnly to) =>
        (OfficialStart ?? ParkHoursChange.EasternDate(FirstSeenAt)) <= to && (OfficialEnd ?? ParkHoursChange.EasternDate(LastSeenAt)) >= from
        && !Gaps.Any(gap => ParkHoursChange.EasternDate(gap.LastSeenAt) < from && ParkHoursChange.EasternDate(gap.ListedAgainAt) > to);
}

public sealed record RecordedOfferVersion(DateTimeOffset LastSeenAt, IReadOnlyList<PublishedOfferField> Fields);

public enum RecordedOfferKind
{
    PassPerks,
    Deals,
}

/// <summary>One kind of recorded offer. <paramref name="RecordedSince"/> null: nothing was ever recorded, which is not "none existed".</summary>
public sealed record RecordedOffers(IReadOnlyList<RecordedOffer> Items, DateTimeOffset? RecordedSince)
{
    public static RecordedOffers NotRecorded { get; } = new([], null);

    /// <summary>The last successful check; later days are not covered.</summary>
    public DateTimeOffset? LastCheckedAt { get; init; }

    /// <summary>There is a record, the only one or an earlier one, that can't be read. It is kept.</summary>
    public bool HasUnreadable { get; init; }
}

/// <summary>What a search asks for: a day or period, or words. RC.19 Stage 6, the same in the Calendar and in History.</summary>
public sealed partial record HistoryQuery(string Text, IReadOnlyList<string> Words, DateOnly? From, DateOnly? To)
{
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("en-US");
    private static readonly string[] MonthFormats = ["MMM yyyy", "MMMM yyyy", "M/yyyy", "yyyy-M"];

    public bool IsEmpty => Words.Count == 0 && From is null;

    public DateOnly? Date => From == To ? From : null;

    [GeneratedRegex(@"[\p{L}\p{N}%$]+")]
    private static partial Regex WordPattern();

    /// <summary>"Nov 22", "11/22/2026", "yesterday" are days; "Nov 2026", "November" (the last one) and "2026" are periods; everything else is words.</summary>
    public static HistoryQuery Parse(string? query, DateOnly today)
    {
        var text = (query ?? string.Empty).Trim();
        if (OfficialHistoryLookup.ParseDate(text, today) is { } date)
        {
            return new HistoryQuery(text, [], date, date);
        }

        if (text.Length == 4 && int.TryParse(text, NumberStyles.None, Culture, out var year) && year is >= 2000 and < 2100)
        {
            return new HistoryQuery(text, [], new DateOnly(year, 1, 1), new DateOnly(year, 12, 31));
        }

        var month = Month(text) ?? Month($"{text} {today.Year}");
        if (month is { } first)
        {
            var wasNamedAlone = Month(text) is null;
            first = wasNamedAlone && first > today ? first.AddYears(-1) : first;
            return new HistoryQuery(text, [], first, first.AddMonths(1).AddDays(-1));
        }

        return new HistoryQuery(text, WordPattern().Matches(text).Select(match => match.Value.ToLowerInvariant()).ToList(), null, null);
    }

    private static DateOnly? Month(string text) => DateOnly.TryParseExact(text, MonthFormats, Culture, DateTimeStyles.None, out var month) ? month : null;
}

/// <param name="Date">The date the search names, with what is known of its hours.</param>
/// <param name="AsksForHours">The words ask for changed hours, so an empty list is an answer.</param>
/// <param name="AsksForOffers">The words may name a perk or deal, so empty lists are an answer.</param>
public sealed record HistoryLookupResult(
    string Query, ParkHoursDayHistory? Date, bool AsksForHours, IReadOnlyList<ParkHoursChange> Changes, DateTimeOffset? HoursRecordedSince,
    bool AsksForOffers, RecordedOffers Perks, RecordedOffers Deals)
{
    public bool HasMatches => Date is not null || Changes.Count + Perks.Items.Count + Deals.Items.Count > 0;
}

public interface IOfficialHistoryLookup
{
    /// <summary>Reads only this computer's saved records; never checks online.</summary>
    Task<HistoryLookupResult> SearchAsync(string query, CancellationToken cancellationToken = default);

    /// <summary>The deals seen on or around <paramref name="date"/>: first seen on it or before, last seen on it or after.</summary>
    Task<RecordedOffers> GetDealsSeenAsync(DateOnly date, CancellationToken cancellationToken = default);

    /// <summary>Everything recorded of one kind, with its earlier prices and wordings.</summary>
    Task<RecordedOffers> GetOffersAsync(RecordedOfferKind kind, CancellationToken cancellationToken = default);

    Task<ParkHoursChangesOverview> GetChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>What is known of one date's hours, also when they didn't change.</summary>
    Task<ParkHoursDayHistory> GetHoursAsync(DateOnly date, CancellationToken cancellationToken = default);
}

/// <summary>RC.19 Stage 5 (spec §9.4): finds changed hours, perks and deals in what is saved here.</summary>
public sealed partial class OfficialHistoryLookup(IParkHoursHistoryService hours, IOfficialReferenceDocumentRepository documents, IClock clock) : IOfficialHistoryLookup
{
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("en-US");
    private static readonly string[] FormatsWithYear = ["M/d/yyyy", "yyyy-M-d", "MMM d yyyy", "MMMM d yyyy"];
    private static readonly string[] FormatsWithoutYear = ["M/d/yyyy", "MMM d yyyy", "MMMM d yyyy"];

    // The records grow for good and SQLite reads synchronously: reading and unpacking them must not hold up the window.
    public Task<HistoryLookupResult> SearchAsync(string query, CancellationToken cancellationToken = default) => Task.Run(() => SearchCoreAsync(query, cancellationToken), cancellationToken);

    public Task<RecordedOffers> GetOffersAsync(RecordedOfferKind kind, CancellationToken cancellationToken = default) =>
        Task.Run(() => kind == RecordedOfferKind.PassPerks ? LoadPerksAsync(cancellationToken) : LoadDealsAsync(cancellationToken), cancellationToken);

    public Task<ParkHoursChangesOverview> GetChangesAsync(CancellationToken cancellationToken = default) => Task.Run(() => hours.GetChangesAsync(cancellationToken), cancellationToken);

    public async Task<ParkHoursDayHistory> GetHoursAsync(DateOnly date, CancellationToken cancellationToken = default) =>
        (await hours.GetRangeAsync(date, date, cancellationToken).ConfigureAwait(false))[date];

    private async Task<HistoryLookupResult> SearchCoreAsync(string query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var asked = HistoryQuery.Parse(query, ParkHoursChange.EasternDate(clock.UtcNow));
        if (asked.Date is { } date)
        {
            var day = await GetHoursAsync(date, cancellationToken).ConfigureAwait(false);
            return new HistoryLookupResult(asked.Text, day, false, [], null, false, RecordedOffers.NotRecorded, RecordedOffers.NotRecorded);
        }

        var overview = await hours.GetChangesAsync(cancellationToken).ConfigureAwait(false);
        var perks = await LoadPerksAsync(cancellationToken).ConfigureAwait(false);
        var deals = await LoadDealsAsync(cancellationToken).ConfigureAwait(false);
        return new HistoryLookupResult(asked.Text, null, asked.From is not null || HoursFilter(asked.Words) is not null, Find(overview.Changes, asked), overview.RecordingSince,
            !asked.IsEmpty, Find(perks, asked, RecordedOfferKind.PassPerks), Find(deals, asked, RecordedOfferKind.Deals));
    }

    /// <summary>The changes a search asks for; all of them for an empty one.</summary>
    public static IReadOnlyList<ParkHoursChange> Find(IReadOnlyList<ParkHoursChange> changes, HistoryQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        Func<ParkHoursChange, bool>? filter = query.IsEmpty ? _ => true
            : query is { From: { } from, To: { } to } ? change => change.Date >= from && change.Date <= to
            : HoursFilter(query.Words);
        return filter is null ? [] : changes.Where(filter).ToList();
    }

    public async Task<RecordedOffers> GetDealsSeenAsync(DateOnly date, CancellationToken cancellationToken = default)
    {
        var deals = await GetOffersAsync(RecordedOfferKind.Deals, cancellationToken).ConfigureAwait(false);
        return deals with { Items = deals.Items.Where(deal => !deal.IsEveryday && deal.WasSeenBetween(date, date)).ToList() };
    }

    /// <summary>"Nov 22", "11/22", "November 22, 2026", "2026-11-22", "yesterday". Without a year: the nearest such date.</summary>
    public static DateOnly? ParseDate(string text, DateOnly today)
    {
        var plain = string.Join(' ', text.Replace(',', ' ').Replace('.', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries));
        switch (plain.ToLowerInvariant())
        {
            case "today": return today;
            case "yesterday": return today.AddDays(-1);
            case "tomorrow": return today.AddDays(1);
        }

        if (DateOnly.TryParseExact(plain, FormatsWithYear, Culture, DateTimeStyles.None, out var exact))
        {
            return exact;
        }

        return new[] { today.Year - 1, today.Year, today.Year + 1 }
            .SelectMany(year => FormatsWithoutYear.Select(format =>
                DateOnly.TryParseExact(plain + (format.Contains('/') ? "/" : " ") + year.ToString(Culture), format, Culture, DateTimeStyles.None, out var found) ? found : (DateOnly?)null))
            .Where(found => found is not null)
            .OrderBy(found => Math.Abs(found!.Value.DayNumber - today.DayNumber))
            .FirstOrDefault();
    }

    /// <summary>Which changes the words ask for; null when they don't ask about hours. "Closed early" also finds days that were closed altogether.</summary>
    private static Func<ParkHoursChange, bool>? HoursFilter(IReadOnlyList<string> words)
    {
        bool Any(params string[] wanted) => words.Any(wanted.Contains);
        if (Any("extended", "extend", "extension", "longer", "later"))
        {
            return change => change.Kind == HoursChangeKind.Extended;
        }

        if (Any("closed", "close", "closing", "closings", "closure", "closures", "early", "earlier", "shortened"))
        {
            return Any("day") && Any("all", "full", "whole")
                ? change => change.Kind == HoursChangeKind.ClosedAllDay
                : change => change.Kind is HoursChangeKind.EarlierClosing or HoursChangeKind.ClosedAllDay;
        }

        return Any("hours", "changed", "change", "changes", "schedule") ? _ => true : null;
    }

    /// <summary>
    /// The offers a search asks for, last seen first; all of them for an empty one. Every word has to be in the name or the published price and wording,
    /// earlier ones included, in any order. A word for the kind itself ("all deals") lists everything.
    /// </summary>
    public static RecordedOffers Find(RecordedOffers offers, HistoryQuery query, RecordedOfferKind kind)
    {
        ArgumentNullException.ThrowIfNull(offers);
        ArgumentNullException.ThrowIfNull(query);
        string[] kindWords = kind == RecordedOfferKind.PassPerks ? ["perk", "perks", "pass"] : ["deal", "deals"];
        var wanted = query.Words.Where(word => !kindWords.Contains(word) && word != "all").ToList();
        var asksForAll = query.IsEmpty || (wanted.Count == 0 && query.Words.Any(kindWords.Contains));
        return offers with
        {
            Items = offers.Items
                .Where(offer => !offer.IsEveryday || (wanted.Count > 0 && wanted.All(word => offer.Title.Contains(word, StringComparison.OrdinalIgnoreCase))))
                .Where(offer => asksForAll
                    || (query is { From: { } from, To: { } to } ? offer.WasSeenBetween(from, to) : wanted.Any(word => word.Length > 1) && wanted.All(word => Mentions(offer, word))))
                .OrderByDescending(offer => offer.Month).ThenByDescending(offer => offer.LastSeenAt).ThenBy(offer => offer.Title, StringComparer.Ordinal).ToList(),
        };
    }

    private static bool Mentions(RecordedOffer offer, string word) =>
        offer.Title.Contains(word, StringComparison.OrdinalIgnoreCase)
        || offer.Fields.Concat(offer.Earlier.SelectMany(version => version.Fields)).Any(field => field.Value.Contains(word, StringComparison.OrdinalIgnoreCase));

    private async Task<RecordedOffers> LoadPerksAsync(CancellationToken cancellationToken)
    {
        var record = await documents.GetAsync(PassPerksDocumentIds.PassPerks, cancellationToken).ConfigureAwait(false);
        var document = OfficialSeasonJson.TryDeserialize<PassPerksDocument>(record?.SuccessPayloadJson);
        return KnownOffers.AddTo(Recorded(record, document?.HasUnreadablePast, document?.Perks?.Select(perk => new RecordedOffer(
            perk.Title, perk.FirstSeenAt, perk.LastVerifiedAt, perk.NoLongerListedSince is null && !perk.LastCheckIncomplete && perk.LastVerifiedAt >= record!.SuccessCheckedAt)
        {
            Key = perk.PerkId,
            Group = perk.Campaign.OfficialHeading,
            Month = perk.Campaign.FirstDay,
            IsUnconfirmed = perk.LastCheckIncomplete,
            NoLongerListedSince = perk.NoLongerListedSince,
            Fields = PublishedOfferFields.Of(perk),
            CurrentSince = perk.TermsFirstSeenAt ?? (perk.PreviousVersions.Count == 0 ? perk.FirstSeenAt : null),
            Earlier = perk.PreviousVersions.Select(version => new RecordedOfferVersion(version.LastVerifiedAt, PublishedOfferFields.Of(version))).ToList(),
            Gaps = perk.ListingGaps,
        })), KnownOffers.Perks);
    }

    private async Task<RecordedOffers> LoadDealsAsync(CancellationToken cancellationToken)
    {
        var record = await documents.GetAsync(OfficialReferenceDocumentIds.Deals, cancellationToken).ConfigureAwait(false);
        var document = OfficialSeasonJson.TryDeserialize<OfficialDealsDocument>(record?.SuccessPayloadJson);
        var recorded = Recorded(record, document?.HasUnreadablePast, document?.Promotions?.Select(deal => new RecordedOffer(
            deal.Title, deal.FirstSeenAt == default ? deal.LastVerifiedAt : deal.FirstSeenAt, deal.LastVerifiedAt, !deal.LastCheckUnreadable && deal.LastVerifiedAt >= record!.SuccessCheckedAt)
        {
            Key = deal.PromotionId,
            IsEveryday = IsEveryday(deal) && deal.PreviousVersions.All(version => IsEveryday(version.Offer)),
            IsUnconfirmed = deal.LastCheckUnreadable,
            NoLongerListedSince = deal.NoLongerListedSince,
            Fields = PublishedOfferFields.Of(deal),
            CurrentSince = deal.TermsFirstSeenAt,
            Earlier = deal.PreviousVersions.Select(version => new RecordedOfferVersion(version.LastVerifiedAt, PublishedOfferFields.Of(version.Offer))).ToList(),
            Gaps = deal.ListingGaps,
        }));
        return KnownOffers.AddTo(recorded, KnownOffers.Deals);
    }

    /// <summary>The usual saving of Bring-A-Friend is not special; a price cut on the Park Ticket is. A highlight, own dates or choices make either a deal.</summary>
    private static bool IsEveryday(OfficialPromotion deal)
    {
        var isPlain = deal.Highlight is null && deal.PurchaseDeadline is null && deal.PurchaseStart is null && deal.CampaignEnd is null && deal.PriceOptions.Count == 0;
        return isPlain && deal.Title.Trim().ToUpperInvariant() switch
        {
            "BRING-A-FRIEND TICKET" => true,
            "PARK TICKET" => deal.RegularPriceAmount is null && deal.SavingsText is null,
            _ => false,
        };
    }

    private static RecordedOffers Recorded(OfficialReferenceDocumentRecord? record, bool? hasUnreadablePast, IEnumerable<RecordedOffer>? offers)
    {
        var items = offers?.ToList() ?? [];
        return new RecordedOffers(items, items.Count == 0 ? null : items.Min(item => item.FirstSeenAt))
        {
            LastCheckedAt = record?.SuccessCheckedAt,
            HasUnreadable = hasUnreadablePast ?? !string.IsNullOrWhiteSpace(record?.SuccessPayloadJson),
        };
    }
}
