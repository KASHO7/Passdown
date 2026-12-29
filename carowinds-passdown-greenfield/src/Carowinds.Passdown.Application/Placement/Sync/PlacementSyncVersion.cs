namespace Carowinds.Passdown.Application.Placement.Sync;

/// <summary>
/// Phase 43D2B (approved Phase 43C design §7.2): for each computer, the number of its latest edit a value takes into account.
/// Comparing two versions of one field says whether one edit was made with knowledge of the other; no clock or file time is
/// involved. Immutable; entries are sorted by computer.
/// </summary>
public sealed class PlacementSyncVersion : IEquatable<PlacementSyncVersion>
{
    private readonly KeyValuePair<string, long>[] _entries;

    private PlacementSyncVersion(KeyValuePair<string, long>[] entries) => _entries = entries;

    public static PlacementSyncVersion None { get; } = new([]);

    public IReadOnlyList<KeyValuePair<string, long>> Entries => _entries;

    public bool IsNone => _entries.Length == 0;

    public static PlacementSyncVersion From(IEnumerable<KeyValuePair<string, long>> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var sorted = entries.OrderBy(e => e.Key, StringComparer.Ordinal).ToArray();
        return sorted.Length == 0 ? None : new PlacementSyncVersion(sorted);
    }

    public long this[string computer]
    {
        get
        {
            foreach (var entry in _entries)
            {
                if (entry.Key == computer)
                {
                    return entry.Value;
                }
            }

            return 0;
        }
    }

    /// <summary>True when everything <paramref name="other"/> takes into account is taken into account here too (equal versions include each other).</summary>
    public bool Includes(PlacementSyncVersion other)
    {
        ArgumentNullException.ThrowIfNull(other);
        foreach (var entry in other._entries)
        {
            if (this[entry.Key] < entry.Value)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Includes <paramref name="other"/> and more: a value with this version was made knowing the other one.</summary>
    public bool Supersedes(PlacementSyncVersion other) => Includes(other) && !other.Includes(this);

    public PlacementSyncVersion Combine(PlacementSyncVersion other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Includes(other) ? this
            : other.Includes(this) ? other
            : From(_entries.Concat(other._entries).GroupBy(e => e.Key, StringComparer.Ordinal).Select(g => KeyValuePair.Create(g.Key, g.Max(e => e.Value))));
    }

    public PlacementSyncVersion With(string computer, long number) => Combine(From([KeyValuePair.Create(computer, number)]));

    public bool Equals(PlacementSyncVersion? other) => other is not null && Includes(other) && other.Includes(this);

    public override bool Equals(object? obj) => Equals(obj as PlacementSyncVersion);

    public override int GetHashCode() => _entries.Aggregate(0, (hash, e) => HashCode.Combine(hash, e.Key, e.Value));

    /// <summary>A fixed text form ("a:3 b:1"), for comparing and for tokens.</summary>
    public override string ToString() => string.Join(' ', _entries.Select(e => $"{e.Key}:{e.Value}"));
}
