namespace Carowinds.Passdown.Domain;

/// <summary>RC.19 Stage 6: a time a perk or deal was not listed between two times it was. Kept when it is listed again, so the pause isn't forgotten.</summary>
/// <param name="LastSeenAt">The last check that listed it before the pause.</param>
/// <param name="MissingSince">The first check that no longer listed it; null when that wasn't recorded.</param>
public sealed record OfficialListingGap(DateTimeOffset LastSeenAt, DateTimeOffset? MissingSince, DateTimeOffset ListedAgainAt);
