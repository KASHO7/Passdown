using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.Time;
using Carowinds.Passdown.Domain;
using Carowinds.Passdown.Domain.Retrieval;

namespace Carowinds.Passdown.Application.Refresh;

/// <summary>
/// A successful answer without main-gate hours doesn't erase the hours, or the closure, verified for today or a past date
/// (docs/park-hours-pricing-reliability.md; owner decision 2026-12-28): it is recorded as the latest attempt only. New
/// hours and an official closure (<see cref="RetrievalStatus.Closed"/>) always replace the stored value. A future date's
/// hours can still be taken back by the source.
/// </summary>
public static class VerifiedParkHoursRetention
{
    /// <summary>True for an answer that may have to leave the stored hours alone, so only then the stored row is read.</summary>
    public static bool MayRetain(SourceCategory category, DateOnly date, SourceEvidence answer, bool hasPayload)
    {
        ArgumentNullException.ThrowIfNull(answer);
        return category == SourceCategory.ParkHours
            && !hasPayload
            && answer.Status is (RetrievalStatus.NotPublished or RetrievalStatus.Unavailable)
            && date <= DateOnly.FromDateTime(EasternTimeZone.ConvertFromUtc(answer.TimeChecked.ToUniversalTime()).DateTime);
    }

    public static bool ShouldRetain(SourceCategory category, DateOnly date, DatedResultRecord? existing, SourceEvidence answer, bool hasPayload) =>
        MayRetain(category, date, answer, hasPayload)
        && existing is { SuccessEvidence.Status: RetrievalStatus.Verified, SuccessPayloadJson: not null } or { SuccessEvidence.Status: RetrievalStatus.Closed };
}
