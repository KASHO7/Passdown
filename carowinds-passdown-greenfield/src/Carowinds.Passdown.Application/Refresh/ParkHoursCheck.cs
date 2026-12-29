using Carowinds.Passdown.Application.Finalization;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.Time;
using Carowinds.Passdown.Domain;
using Carowinds.Passdown.Domain.Retrieval;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Application.Refresh;

/// <summary>
/// Checks only the official park hours, apart from ticket prices and every other source
/// (docs/park-hours-pricing-reliability.md): today's every <see cref="Interval"/> while the app is open, an ended
/// date's once more after midnight, and an ended date's before its Passdown is finalized. Writes dated_results
/// through the ordinary park-hours registration, never the sources' schedule rows, so the four-hour check keeps its
/// own clock. Callers hold the <see cref="Concurrency.IOfficialRefreshGate"/> or the scheduled-refresh lock.
/// </summary>
public interface IParkHoursCheck
{
    /// <summary>The dates whose hours should be asked for now, read from the stored results: every other check that asked for them counts too.</summary>
    Task<IReadOnlyList<DateOnly>> DueDatesAsync(CancellationToken cancellationToken = default);

    /// <summary>When <see cref="DueDatesAsync"/> can next have something new, assuming today's hours were just looked at.</summary>
    Task<DateTimeOffset> NextLookAtAsync(CancellationToken cancellationToken = default);

    /// <summary>Asks for the hours of each date, one after the other. A failure is recorded and logged, never thrown.</summary>
    Task CheckAsync(IReadOnlyList<DateOnly> dates, CancellationToken cancellationToken = default);

    /// <summary>
    /// Asks for the hours of ended dates that weren't checked since they could first be finalized, newest first. Takes at
    /// most <see cref="ParkHoursCheck.FinalizationTimeLimit"/> altogether; whatever happens, finalization goes on with the stored hours.
    /// </summary>
    Task CheckBeforeFinalizationAsync(IReadOnlyList<DateOnly> dates, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IParkHoursCheck"/>
public sealed class ParkHoursCheck(
    IReadOnlyList<SourceRegistration> registrations,
    IDatedResultRepository datedResultRepository,
    IClock clock,
    ILogger<ParkHoursCheck>? logger = null,
    TimeSpan? finalizationTimeLimit = null) : IParkHoursCheck
{
    /// <summary>How often today's hours are asked for while the app is open (owner decision 2026-12-28), and how soon a failed last check is repeated.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(30);

    /// <summary>The last check waits this long after midnight, so that it can't be answered from a response fetched just before (<c>CoalescingRetrievalHttpClient</c>).</summary>
    public static readonly TimeSpan DelayAfterMidnight = TimeSpan.FromMinutes(5);

    /// <summary>The most time the check before finalization may take, for all dates together.</summary>
    public static readonly TimeSpan FinalizationTimeLimit = TimeSpan.FromSeconds(15);

    /// <summary>How many ended dates get their last check later, when the app was closed. Older ones only before finalization.</summary>
    public const int EndedDays = 7;

    private readonly SourceRegistration? _parkHours =
        registrations.FirstOrDefault(r => r is { Category: SourceCategory.ParkHours, Scope: SourceScope.Dated });

    public async Task<IReadOnlyList<DateOnly>> DueDatesAsync(CancellationToken cancellationToken = default)
    {
        if (_parkHours is null)
        {
            return [];
        }

        var now = clock.UtcNow;
        var today = EasternDate(now);
        var stored = await datedResultRepository
            .GetByCategoryAndDateRangeAsync(SourceCategory.ParkHours, today.AddDays(-EndedDays), today, cancellationToken)
            .ConfigureAwait(false);

        var due = new List<DateOnly>();
        if (stored.FirstOrDefault(r => r.Key.Date == today) is not { } current || !IsRecent(current, now))
        {
            due.Add(today);
        }

        // A past date without any stored answer belongs to the historical backfill.
        due.AddRange(stored
            .Where(r => r.Key.Date < today
                && now >= EndOf(r.Key.Date) + DelayAfterMidnight
                && !WasCheckedSince(r, EndOf(r.Key.Date) + DelayAfterMidnight)
                && (r.LastAttemptEvidence.Status.IsSuccessfulCompletion() || !IsRecent(r, now)))
            .Select(r => r.Key.Date)
            .OrderDescending());
        return due;
    }

    public async Task<DateTimeOffset> NextLookAtAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        var today = EasternDate(now);
        var stored = await datedResultRepository.GetAsync(new DatedResultKey(SourceCategory.ParkHours, today), cancellationToken).ConfigureAwait(false);
        var nextToday = stored is not null && IsRecent(stored, now) ? stored.LastAttemptEvidence.TimeChecked + Interval : now + Interval;
        var afterMidnight = EndOf(today) + DelayAfterMidnight;
        var lastCheckOfYesterday = EndOf(today.AddDays(-1)) + DelayAfterMidnight;
        return new[] { nextToday, afterMidnight, lastCheckOfYesterday }.Where(at => at > now).Min().ToUniversalTime();
    }

    public async Task CheckAsync(IReadOnlyList<DateOnly> dates, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dates);
        if (_parkHours is null)
        {
            return;
        }

        foreach (var date in dates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var result = await _parkHours.ExecuteAsync(date, cancellationToken).ConfigureAwait(false);
                logger?.LogInformation("Park hours for {OperatingDate:yyyy-MM-dd} checked: {Status}.", date, result.Status);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                logger?.LogWarning(ex, "Park hours for {OperatingDate:yyyy-MM-dd} could not be checked; the stored hours were kept.", date);
            }
        }
    }

    public async Task CheckBeforeFinalizationAsync(IReadOnlyList<DateOnly> dates, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dates);
        using var limit = new CancellationTokenSource(finalizationTimeLimit ?? FinalizationTimeLimit);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        try
        {
            // WaitAsync: also a request that ignores its cancellation can't hold finalization back.
            await CheckOutstandingAsync(dates, linked.Token).WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger?.LogWarning(ex, "The last park-hours check before finalization did not finish; the stored hours are used.");
        }
    }

    private async Task CheckOutstandingAsync(IReadOnlyList<DateOnly> dates, CancellationToken cancellationToken)
    {
        var outstanding = new List<DateOnly>();
        foreach (var date in dates.OrderDescending())
        {
            var stored = await datedResultRepository.GetAsync(new DatedResultKey(SourceCategory.ParkHours, date), cancellationToken).ConfigureAwait(false);
            if (stored is null || !WasCheckedSince(stored, FinalizationEligibility.EligibleForFinalizationAt(date)))
            {
                outstanding.Add(date);
            }
        }

        await CheckAsync(outstanding, cancellationToken).ConfigureAwait(false);
    }

    private static bool WasCheckedSince(DatedResultRecord record, DateTimeOffset instant) =>
        record.LastAttemptEvidence.Status.IsSuccessfulCompletion() && record.LastAttemptEvidence.TimeChecked >= instant;

    /// <summary>Attempted less than one interval ago. A time in the future (the clock was set back) doesn't count.</summary>
    private static bool IsRecent(DatedResultRecord record, DateTimeOffset now) =>
        now - record.LastAttemptEvidence.TimeChecked is var age && age < Interval && age > -DelayAfterMidnight;

    private static DateOnly EasternDate(DateTimeOffset instant) => DateOnly.FromDateTime(EasternTimeZone.ConvertFromUtc(instant.ToUniversalTime()).DateTime);

    /// <summary>Midnight Eastern after <paramref name="date"/>.</summary>
    private static DateTimeOffset EndOf(DateOnly date)
    {
        var midnight = date.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return new DateTimeOffset(midnight, EasternTimeZone.Instance.GetUtcOffset(midnight));
    }
}
