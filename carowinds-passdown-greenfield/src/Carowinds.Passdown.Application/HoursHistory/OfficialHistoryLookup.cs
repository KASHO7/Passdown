using System.Globalization;
using System.Text.RegularExpressions;
using Carowinds.Passdown.Application.PassPerks;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.Seasons;
using Carowinds.Passdown.Application.Time;

namespace Carowinds.Passdown.Application.HoursHistory;

/// <summary>A Pass Perk or deal this computer saw on the official pages. The dates are days it was seen, not its official start and end.</summary>
public sealed record RecordedOffer(string Title, DateTimeOffset FirstSeenAt, DateTimeOffset LastSeenAt, bool WasListedAtLastCheck);

/// <summary>One kind of recorded offer. <paramref name="RecordedSince"/> null: nothing was ever recorded, which is not "none existed".</summary>
public sealed record RecordedOffers(IReadOnlyList<RecordedOffer> Items, DateTimeOffset? RecordedSince)
{
    public static RecordedOffers NotRecorded { get; } = new([], null);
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
}

/// <summary>RC.19 Stage 5 (spec §9.4): finds changed hours, perks and deals in what is saved here.</summary>
public sealed partial class OfficialHistoryLookup(IParkHoursHistoryService hours, IOfficialReferenceDocumentRepository documents, IClock clock) : IOfficialHistoryLookup
{
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("en-US");
    private static readonly string[] FormatsWithYear = ["M/d/yyyy", "yyyy-M-d", "MMM d yyyy", "MMMM d yyyy"];
    private static readonly string[] FormatsWithoutYear = ["M/d/yyyy", "MMM d yyyy", "MMMM d yyyy"];

    [GeneratedRegex(@"[\p{L}\p{N}%$]+")]
    private static partial Regex Words();

    public async Task<HistoryLookupResult> SearchAsync(string query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var text = query.Trim();
        if (ParseDate(text, ParkHoursChange.EasternDate(clock.UtcNow)) is { } date)
        {
            var day = (await hours.GetRangeAsync(date, date, cancellationToken).ConfigureAwait(false))[date];
            return new HistoryLookupResult(text, day, false, [], null, false, RecordedOffers.NotRecorded, RecordedOffers.NotRecorded);
        }

        var words = Words().Matches(text).Select(match => match.Value.ToLowerInvariant()).ToList();
        var overview = await hours.GetChangesAsync(cancellationToken).ConfigureAwait(false);
        var filter = HoursFilter(words);
        var changes = filter is null ? [] : overview.Changes.Where(filter).ToList();

        var perks = await LoadPerksAsync(cancellationToken).ConfigureAwait(false);
        var deals = await LoadDealsAsync(cancellationToken).ConfigureAwait(false);
        return new HistoryLookupResult(text, null, filter is not null, changes, overview.RecordingSince, words.Count > 0,
            Match(perks, words, "perk", "perks", "pass"), Match(deals, words, "deal", "deals"));
    }

    public async Task<RecordedOffers> GetDealsSeenAsync(DateOnly date, CancellationToken cancellationToken = default)
    {
        var deals = await LoadDealsAsync(cancellationToken).ConfigureAwait(false);
        return deals with
        {
            Items = deals.Items.Where(deal => ParkHoursChange.EasternDate(deal.FirstSeenAt) <= date && ParkHoursChange.EasternDate(deal.LastSeenAt) >= date).ToList(),
        };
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

    /// <summary>Every word has to be in the name, in any order. A word for the kind itself ("all deals") lists everything.</summary>
    private static RecordedOffers Match(RecordedOffers offers, IReadOnlyList<string> words, params string[] kind)
    {
        var names = words.Where(word => !kind.Contains(word) && word != "all").ToList();
        var asksForAll = names.Count == 0 && words.Any(kind.Contains);
        return offers with
        {
            Items = offers.Items
                .Where(offer => asksForAll || (names.Count > 0 && names.Any(name => name.Length > 1) && names.All(name => offer.Title.Contains(name, StringComparison.OrdinalIgnoreCase))))
                .OrderByDescending(offer => offer.LastSeenAt).ThenBy(offer => offer.Title, StringComparer.Ordinal).ToList(),
        };
    }

    private async Task<RecordedOffers> LoadPerksAsync(CancellationToken cancellationToken)
    {
        var record = await documents.GetAsync(PassPerksDocumentIds.PassPerks, cancellationToken).ConfigureAwait(false);
        return OfficialSeasonJson.TryDeserialize<PassPerksDocument>(record?.SuccessPayloadJson) is { Perks.Count: > 0 } document
            ? Recorded(document.Perks.Select(perk => new RecordedOffer(perk.Title, perk.FirstSeenAt, perk.LastVerifiedAt, perk.LastVerifiedAt >= record!.SuccessCheckedAt)))
            : RecordedOffers.NotRecorded;
    }

    private async Task<RecordedOffers> LoadDealsAsync(CancellationToken cancellationToken)
    {
        var record = await documents.GetAsync(OfficialReferenceDocumentIds.Deals, cancellationToken).ConfigureAwait(false);
        return OfficialSeasonJson.TryDeserialize<OfficialDealsDocument>(record?.SuccessPayloadJson) is { Promotions.Count: > 0 } document
            ? Recorded(document.Promotions.Select(deal => new RecordedOffer(deal.Title, deal.FirstSeenAt == default ? deal.LastVerifiedAt : deal.FirstSeenAt, deal.LastVerifiedAt, deal.LastVerifiedAt >= record!.SuccessCheckedAt)))
            : RecordedOffers.NotRecorded;
    }

    private static RecordedOffers Recorded(IEnumerable<RecordedOffer> offers)
    {
        var items = offers.ToList();
        return new RecordedOffers(items, items.Min(item => item.FirstSeenAt));
    }
}
