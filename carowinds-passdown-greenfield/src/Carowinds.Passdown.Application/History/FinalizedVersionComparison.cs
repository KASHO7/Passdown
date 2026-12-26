using System.Text.Json;
using Carowinds.Passdown.Application.Finalization;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.PersonalSync;

namespace Carowinds.Passdown.Application.History;

/// <summary>How a kept finalized version relates to this computer's record of its date.</summary>
public enum FinalizedVersionRelation
{
    /// <summary>This computer has no record of the date and the record number is free, so the version can still become the record.</summary>
    Waiting,

    /// <summary>The same content; only the printed creation time, Scheduled or Recovery, or the PDF's style may differ.</summary>
    SameContent,

    /// <summary>Different content, a comparison that can't be relied on, or a record number that already stands for something else.</summary>
    Different,
}

/// <summary>The parts of a finalized passdown a difference is reported for, in the order the History page shows them.</summary>
public enum FinalizedPassdownSection
{
    ParkHours,
    Attendance,
    EarlyRideTime,
    DailyFeature,
    Products,
    PriceNote,
    Shows,
    OperationalNotes,
    Other,
}

/// <param name="Sections">Where the content differs. Empty with <see cref="FinalizedVersionRelation.Different"/> when the texts are equal and only the record itself isn't.</param>
/// <param name="IsComparable">False when one of the texts can't be read or belongs to a newer version of the app.</param>
public sealed record FinalizedVersionDifference(FinalizedVersionRelation Relation, IReadOnlyList<FinalizedPassdownSection> Sections, bool IsComparable);

/// <summary>
/// Decides whether a kept version has other content than this computer's record of the date. Only <c>GeneratedAtText</c>, the printed creation
/// time, is left out of the content. The record's number, finalized time, origin and PDF describe how it was made and aren't content; the
/// version's own data shows them. When in doubt the answer is <see cref="FinalizedVersionRelation.Different"/>.
/// </summary>
public static class FinalizedVersionComparison
{
    private static readonly FinalizedVersionDifference NotComparable = new(FinalizedVersionRelation.Different, [], IsComparable: false);

    public static FinalizedVersionDifference Compare(FinalizedVersionReviewRow row, FinalizedVersionTexts texts)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(texts);
        var identity = row.Summary.Identity;
        try
        {
            var payload = FinalizedPassdownSyncPayloadSerializer.Deserialize(texts.PayloadJson);
            if (payload.ToIdentity() != identity
                || !IsReadable(payload.SnapshotSchemaVersion, payload.SnapshotJson, identity.ContentHash)
                || !IsReadable(texts.PrimarySnapshotSchemaVersion, texts.PrimarySnapshotJson, texts.PrimaryContentHash))
            {
                return NotComparable;
            }

            // The JSON itself is compared, not what this version of the app understands of it: an unknown part must not look equal.
            using var other = JsonDocument.Parse(payload.SnapshotJson);
            using var own = JsonDocument.Parse(texts.PrimarySnapshotJson);
            if (Parts(other) is not { } otherParts || Parts(own) is not { } ownParts)
            {
                return NotComparable;
            }

            var sections = otherParts.Keys.Union(ownParts.Keys)
                .Where(name => name != nameof(FinalizedPassdownSnapshot.GeneratedAtText)
                    && !(otherParts.TryGetValue(name, out var left) && ownParts.TryGetValue(name, out var right) && JsonElement.DeepEquals(left, right)))
                .Select(SectionOf).Distinct().Order().ToList();

            // One record number stands for one record. The same number with any other data is never "the same content"; Scheduled or Recovery alone isn't such data.
            return new FinalizedVersionDifference(
                sections.Count == 0 && (identity.RecordId != row.PrimaryRecordId || row.DiffersOnlyInOrigin) ? FinalizedVersionRelation.SameContent : FinalizedVersionRelation.Different, sections, IsComparable: true);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or FormatException)
        {
            return NotComparable;
        }
    }

    private static bool IsReadable(int schemaVersion, string json, string contentHash) =>
        schemaVersion <= FinalizedPassdownSnapshot.CurrentSchemaVersion
        && string.Equals(FinalizedPassdownSnapshotSerializer.ComputeContentHash(json), contentHash, StringComparison.OrdinalIgnoreCase)
        && FinalizedPassdownSnapshotSerializer.Deserialize(json).SchemaVersion == schemaVersion;

    /// <summary>Null when a part is there twice: which one counts would be a guess.</summary>
    private static Dictionary<string, JsonElement>? Parts(JsonDocument document)
    {
        var parts = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (!parts.TryAdd(property.Name, property.Value))
            {
                return null;
            }
        }

        return parts;
    }

    private static FinalizedPassdownSection SectionOf(string name) => name switch
    {
        nameof(FinalizedPassdownSnapshot.ParkHours) => FinalizedPassdownSection.ParkHours,
        nameof(FinalizedPassdownSnapshot.Attendance) => FinalizedPassdownSection.Attendance,
        nameof(FinalizedPassdownSnapshot.EarlyRideTime) => FinalizedPassdownSection.EarlyRideTime,
        nameof(FinalizedPassdownSnapshot.DailyFeature) => FinalizedPassdownSection.DailyFeature,
        nameof(FinalizedPassdownSnapshot.ProductCategories) => FinalizedPassdownSection.Products,
        nameof(FinalizedPassdownSnapshot.HasUnverifiedProductPricing) => FinalizedPassdownSection.PriceNote,
        nameof(FinalizedPassdownSnapshot.Shows) => FinalizedPassdownSection.Shows,
        nameof(FinalizedPassdownSnapshot.OperationalNotes) => FinalizedPassdownSection.OperationalNotes,
        _ => FinalizedPassdownSection.Other,
    };
}
