namespace Carowinds.Passdown.Application.MorningMessage;

/// <summary>
/// Phase 39 (spec §24): the message-only text typed into the Morning Message for one operating date. Never part of the
/// Associate draft, the PDF, History, official data or Personal Sync; it only shapes the copied Teams post.
/// </summary>
public sealed record MorningMessageContent(string DapNote, string BreakPlan, string Reminders, string OdNotes)
{
    public static MorningMessageContent Empty { get; } = new(string.Empty, string.Empty, string.Empty, string.Empty);

    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(DapNote) && string.IsNullOrWhiteSpace(BreakPlan)
        && string.IsNullOrWhiteSpace(Reminders) && string.IsNullOrWhiteSpace(OdNotes);
}

/// <summary>
/// Phase 39 (spec §24): Morning Message settings remembered on this computer (not per date, never synchronized).
/// Phase 40 (spec §24A.6) added <paramref name="IncludePlacement"/>: the date's placement table under DAP/Placement.
/// </summary>
public sealed record MorningMessagePreferences(string Greeting, bool IncludeWeather, bool IncludeDapPlacementHeading, bool IncludePlacement = true)
{
    public const string DefaultGreeting = "Good Morning!";

    /// <summary>Built-in defaults when nothing is saved.</summary>
    public static MorningMessagePreferences BuiltIn { get; } = new(DefaultGreeting, IncludeWeather: true, IncludeDapPlacementHeading: true);
}

/// <summary>
/// Phase 39 (spec §24.7): local storage for Morning Message preferences and per-date message text. Implementations keep
/// it on this computer only, outside the database and the Personal Sync folder, and never touch the retired
/// Phase 29–30 Builder's files.
/// </summary>
public interface IMorningMessageStore
{
    /// <summary>Never throws: a missing or unreadable file returns <see cref="MorningMessagePreferences.BuiltIn"/>.</summary>
    Task<MorningMessagePreferences> LoadPreferencesAsync(CancellationToken cancellationToken = default);

    /// <summary>Writes atomically; may throw on an I/O failure (the caller logs it).</summary>
    Task SavePreferencesAsync(MorningMessagePreferences preferences, CancellationToken cancellationToken = default);

    /// <summary>Never throws: nothing saved (or an unreadable file) returns <see cref="MorningMessageContent.Empty"/>.</summary>
    Task<MorningMessageContent> LoadContentAsync(DateOnly operatingDate, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves one date's text atomically, keeping the most recent <c>60</c> dates. Saving empty content removes the date.
    /// May throw on an I/O failure (the caller logs it).
    /// </summary>
    Task SaveContentAsync(DateOnly operatingDate, MorningMessageContent content, CancellationToken cancellationToken = default);

    /// <summary>The latest saved date strictly before <paramref name="operatingDate"/> and its text, or null. Never throws.</summary>
    Task<(DateOnly OperatingDate, MorningMessageContent Content)?> LoadMostRecentBeforeAsync(DateOnly operatingDate, CancellationToken cancellationToken = default);
}
