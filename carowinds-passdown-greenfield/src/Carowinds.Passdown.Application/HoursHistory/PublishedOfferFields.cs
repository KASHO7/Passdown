using System.Globalization;
using Carowinds.Passdown.Domain.PassPerks;
using Carowinds.Passdown.Domain.Promotions;

namespace Carowinds.Passdown.Application.HoursHistory;

/// <summary>One published part of a perk or deal, in the official words.</summary>
/// <param name="IsOfficialDate">A date the offer or its page states, as opposed to a day this computer saw it.</param>
public sealed record PublishedOfferField(string Label, string Value, bool IsOfficialDate = false);

/// <summary>
/// RC.19 Stage 6: what is published about a perk or deal, field by field. The same list decides whether something changed and shows what changed.
/// Dates are compared and shown in the official words: a year that was inferred can be read differently later without anything having changed.
/// </summary>
public static class PublishedOfferFields
{
    public static IReadOnlyList<PublishedOfferField> Of(OfficialPromotion deal)
    {
        ArgumentNullException.ThrowIfNull(deal);
        return List(
            ("Name", deal.Title, false),
            ("Price", Join(" ", deal.PriceQualifier, deal.AdvertisedPriceText ?? Money(deal.AdvertisedPriceAmount), deal.PriceUnitText), false),
            ("Regular price", Money(deal.RegularPriceAmount), false),
            ("Savings", deal.SavingsText, false),
            ("Highlight", deal.Highlight, false),
            ("Description", deal.Subtitle, false),
            ("Choices", Lines(deal.PriceOptions.Select(o => Join(" · ", o.Title, o.PriceText + o.PriceUnitText, o.Subtitle, o.SavingsText))), false),
            ("On sale from", deal.PurchaseStart?.SourceText, true),
            ("Buy by", deal.PurchaseDeadline?.SourceText, true),
            ("Page banner", deal.CampaignEnd?.SourceText, true),
            ("Valid for visits", deal.RedemptionWindow?.SourceText, true),
            ("Validity", Lines(deal.ValidityNotes), false),
            ("Terms", Lines(deal.Terms), false),
            ("Fees", Lines(deal.FeeDisclosures), false));
    }

    public static IReadOnlyList<PublishedOfferField> Of(OfficialPassPerk perk)
    {
        ArgumentNullException.ThrowIfNull(perk);
        return Perk(perk.Title, perk.DateText, perk.OfficialParagraphs);
    }

    public static IReadOnlyList<PublishedOfferField> Of(PassPerkTermsVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return Perk(version.Title, version.DateText, version.OfficialParagraphs);
    }

    /// <param name="ignoreMissing">One of the two could not be read in full: a part only one of them has is not a change.</param>
    public static bool AreSame(OfficialPromotion before, OfficialPromotion after, bool ignoreMissing) =>
        Changes(Of(before), Of(after)).All(change => ignoreMissing && (change.Before is null || change.After is null));

    /// <summary>The parts that differ, in the usual order. Null: not published in that version. The order of lines is no change.</summary>
    public static IReadOnlyList<(string Label, string? Before, string? After)> Changes(IReadOnlyList<PublishedOfferField> before, IReadOnlyList<PublishedOfferField> after) =>
        before.Select(field => field.Label).Union(after.Select(field => field.Label))
            .Select(label => (Label: label, Before: before.FirstOrDefault(f => f.Label == label)?.Value, After: after.FirstOrDefault(f => f.Label == label)?.Value))
            .Where(change => !Normal(change.Before).SequenceEqual(Normal(change.After), StringComparer.Ordinal))
            .ToList();

    private static IReadOnlyList<PublishedOfferField> Perk(string title, string? dates, IReadOnlyList<string> paragraphs) =>
        List(("Name", title, false), ("Dates", dates, true), ("Description", Lines(paragraphs), false));

    private static List<PublishedOfferField> List(params (string Label, string? Value, bool IsDate)[] fields) =>
        fields.Where(f => !string.IsNullOrWhiteSpace(f.Value)).Select(f => new PublishedOfferField(f.Label, f.Value!.Trim(), f.IsDate)).ToList();

    private static IEnumerable<string> Normal(string? value) =>
        (value ?? string.Empty).Split('\n').Select(line => string.Join(' ', line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))).Order(StringComparer.Ordinal);

    private static string Join(string separator, params string?[] parts) => string.Join(separator, parts.Where(part => !string.IsNullOrWhiteSpace(part)));

    private static string Lines(IEnumerable<string> lines) => Join("\n", [.. lines]);

    private static string? Money(decimal? amount) => amount?.ToString("$0.00", CultureInfo.InvariantCulture);
}
