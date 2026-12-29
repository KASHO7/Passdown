using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Domain;
using Carowinds.Passdown.Domain.Retrieval;

namespace Carowinds.Passdown.Application.Refresh;

/// <summary>
/// A successful answer without main-gate hours doesn't erase the hours, or the closure, verified for that date, past or
/// future (docs/park-hours-pricing-reliability.md; owner decisions 2026-12-28 and 2026-12-29): it is recorded as the latest
/// attempt only, so the kept value counts as older information. New hours and an official closure
/// (<see cref="RetrievalStatus.Closed"/>) always replace the stored value.
/// </summary>
public static class VerifiedParkHoursRetention
{
    /// <summary>True for an answer that may have to leave the stored hours alone, so only then the stored row is read.</summary>
    public static bool MayRetain(SourceCategory category, SourceEvidence answer, bool hasPayload)
    {
        ArgumentNullException.ThrowIfNull(answer);
        return category == SourceCategory.ParkHours
            && !hasPayload
            && answer.Status is (RetrievalStatus.NotPublished or RetrievalStatus.Unavailable);
    }

    public static bool ShouldRetain(SourceCategory category, DatedResultRecord? existing, SourceEvidence answer, bool hasPayload) =>
        MayRetain(category, answer, hasPayload)
        && existing is { SuccessEvidence.Status: RetrievalStatus.Verified, SuccessPayloadJson: not null } or { SuccessEvidence.Status: RetrievalStatus.Closed };
}
