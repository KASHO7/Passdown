using System.Globalization;
using System.Text;

namespace Carowinds.Passdown.Application.Placement;

/// <summary>Phase 40D (owner-approved 2026-12-11): which Admissions locations a roster member may be placed at.</summary>
public enum AdmissionsRosterGroup
{
    /// <summary>Eligible for every location, including Admissions One, and Breaker / Float.</summary>
    SupervisorAndAbove,

    /// <summary>Eligible for every location except Admissions One, and Breaker / Float.</summary>
    TeamLead,
}

/// <summary>
/// One person on the Admissions roster: a stable id, the name shown in Placement, an eligibility group and whether they
/// are active. Nothing else is kept (no employee numbers, contact details or schedules).
/// </summary>
public sealed record AdmissionsRosterMember(string Id, string DisplayName, AdmissionsRosterGroup Group, bool IsActive)
{
    public bool IsSupervisor => Group == AdmissionsRosterGroup.SupervisorAndAbove;
}

/// <summary>What a pasted line becomes when several names are added at once.</summary>
public enum AdmissionsRosterBulkStatus
{
    /// <summary>Will be added.</summary>
    New,

    /// <summary>The same name is already on the roster (any group, active or not); not added.</summary>
    AlreadyOnRoster,

    /// <summary>The same name appears earlier in the pasted list; not added twice.</summary>
    RepeatedInList,

    /// <summary>Looks like an existing name written differently (e.g. "Alex R" and "Alex R."); not added.</summary>
    PossibleDuplicate,

    /// <summary>Cannot be a roster name as written (e.g. contains / or ,); not added.</summary>
    NeedsAttention,
}

public sealed record AdmissionsRosterBulkLine(string Name, AdmissionsRosterBulkStatus Status, string Note)
{
    public bool WillBeAdded => Status == AdmissionsRosterBulkStatus.New;
}

/// <summary>The roster as loaded; an unreadable or newer-version file is reported so it is never replaced.</summary>
public sealed record AdmissionsRosterLoadResult(AdmissionsRoster Roster, bool IsReadable, bool Existed);

/// <summary>The local roster file. Never synchronized; names are never logged.</summary>
public interface IAdmissionsRosterStore
{
    /// <summary>Never throws. No file = an empty roster. A file that exists but cannot be read = empty, IsReadable false.</summary>
    Task<AdmissionsRosterLoadResult> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>Writes atomically. Throws on an I/O failure, and refuses to replace a file it cannot read.</summary>
    Task SaveAsync(AdmissionsRoster roster, CancellationToken cancellationToken = default);
}

/// <summary>
/// Phase 40D: the Admissions roster — immutable; every change returns a new roster. Names are matched ignoring case and
/// extra spaces, and must be unique on the roster (two people with the same name are given distinguishing display
/// names, e.g. a last initial). A name may not contain "/" or "," because a placement field uses them to separate people.
/// </summary>
public sealed class AdmissionsRoster
{
    public const int MaxNameLength = 60;

    private readonly Dictionary<string, AdmissionsRosterMember> _byName;

    public AdmissionsRoster(IEnumerable<AdmissionsRosterMember> members)
    {
        ArgumentNullException.ThrowIfNull(members);
        Members = members
            .OrderBy(m => m.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
        _byName = new Dictionary<string, AdmissionsRosterMember>(StringComparer.Ordinal);
        foreach (var member in Members)
        {
            _byName.TryAdd(Normalize(member.DisplayName), member);
        }
    }

    public static AdmissionsRoster Empty { get; } = new([]);

    /// <summary>Every member, sorted by name.</summary>
    public IReadOnlyList<AdmissionsRosterMember> Members { get; }

    public bool HasActiveSupervisor => Members.Any(m => m.IsActive && m.IsSupervisor);

    /// <summary>The comparison form of a name: trimmed, inner spaces collapsed, lower case.</summary>
    public static string Normalize(string? name) => Clean(name).ToLowerInvariant();

    /// <summary>The display form of a typed name: trimmed, inner spaces collapsed.</summary>
    public static string Clean(string? name) =>
        string.Join(' ', (name ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>The member with this name (any group, active or not), or null.</summary>
    public AdmissionsRosterMember? Find(string? name) => _byName.GetValueOrDefault(Normalize(name));

    public AdmissionsRosterMember? FindById(string id) => Members.FirstOrDefault(m => m.Id == id);

    /// <summary>Why <paramref name="name"/> can't be used for a member (other than <paramref name="exceptId"/>), or null.</summary>
    public string? NameProblem(string? name, string? exceptId = null)
    {
        var clean = Clean(name);
        if (clean.Length == 0)
        {
            return "Enter a name.";
        }

        if (clean.Contains('/', StringComparison.Ordinal) || clean.Contains(',', StringComparison.Ordinal))
        {
            return "A name can't contain / or , because placements use them to separate people.";
        }

        if (clean.Length > MaxNameLength)
        {
            return $"Use at most {MaxNameLength} characters.";
        }

        if (Find(clean) is { } existing && existing.Id != exceptId)
        {
            return $"{existing.DisplayName} is already on the roster ({Describe(existing)}). Use a different display name for a different person, for example with a last initial.";
        }

        return null;
    }

    public AdmissionsRoster Add(string name, AdmissionsRosterGroup group, Func<string>? newId = null)
    {
        ThrowIfProblem(name, null);
        return new AdmissionsRoster(Members.Append(new AdmissionsRosterMember((newId ?? NewId)(), Clean(name), group, IsActive: true)));
    }

    public AdmissionsRoster Rename(string id, string name)
    {
        ThrowIfProblem(name, id);
        return Replace(id, m => m with { DisplayName = Clean(name) });
    }

    public AdmissionsRoster Move(string id, AdmissionsRosterGroup group) => Replace(id, m => m with { Group = group });

    public AdmissionsRoster SetActive(string id, bool isActive) => Replace(id, m => m with { IsActive = isActive });

    /// <summary>Reads pasted text (one name per line; blank lines ignored) and says what each line would become.</summary>
    public IReadOnlyList<AdmissionsRosterBulkLine> PreviewBulk(string? text)
    {
        var lines = new List<AdmissionsRosterBulkLine>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in (text ?? string.Empty).Split('\n'))
        {
            var name = Clean(raw.TrimEnd('\r'));
            if (name.Length == 0)
            {
                continue;
            }

            var key = Normalize(name);
            if (!seen.Add(key))
            {
                lines.Add(new AdmissionsRosterBulkLine(name, AdmissionsRosterBulkStatus.RepeatedInList, "Listed more than once"));
            }
            else if (Find(name) is { } existing)
            {
                lines.Add(new AdmissionsRosterBulkLine(name, AdmissionsRosterBulkStatus.AlreadyOnRoster, "Already on the roster — " + Describe(existing)));
            }
            else if (NameProblem(name) is { } problem)
            {
                lines.Add(new AdmissionsRosterBulkLine(name, AdmissionsRosterBulkStatus.NeedsAttention, problem));
            }
            else if (Members.FirstOrDefault(m => Loose(m.DisplayName) == Loose(name)) is { } similar)
            {
                lines.Add(new AdmissionsRosterBulkLine(name, AdmissionsRosterBulkStatus.PossibleDuplicate, $"Looks like {similar.DisplayName} ({Describe(similar)})"));
            }
            else
            {
                lines.Add(new AdmissionsRosterBulkLine(name, AdmissionsRosterBulkStatus.New, "New"));
            }
        }

        // A later line that only differs from an earlier new line by punctuation is a possible duplicate too.
        var looseNew = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].Status == AdmissionsRosterBulkStatus.New && !looseNew.Add(Loose(lines[i].Name)))
            {
                lines[i] = lines[i] with { Status = AdmissionsRosterBulkStatus.PossibleDuplicate, Note = "Looks like a name earlier in the list" };
            }
        }

        return lines;
    }

    /// <summary>Adds every line of <paramref name="preview"/> that <see cref="AdmissionsRosterBulkLine.WillBeAdded"/>, to one group.</summary>
    public AdmissionsRoster AddBulk(IEnumerable<AdmissionsRosterBulkLine> preview, AdmissionsRosterGroup group, Func<string>? newId = null)
    {
        var roster = this;
        foreach (var line in preview.Where(l => l.WillBeAdded))
        {
            if (roster.NameProblem(line.Name) is null)
            {
                roster = roster.Add(line.Name, group, newId);
            }
        }

        return roster;
    }

    public static string GroupName(AdmissionsRosterGroup group) =>
        group == AdmissionsRosterGroup.SupervisorAndAbove ? "Supervisor & Above" : "Team Leads";

    private static string Describe(AdmissionsRosterMember member) =>
        member.IsActive ? GroupName(member.Group) : GroupName(member.Group) + ", inactive";

    /// <summary>Letters and digits only, lower case: "Alex R." and "alex r" look alike.</summary>
    private static string Loose(string name)
    {
        var builder = new StringBuilder(name.Length);
        foreach (var c in name.Normalize(NormalizationForm.FormD))
        {
            if (char.IsLetterOrDigit(c))
            {
                builder.Append(char.ToLower(c, CultureInfo.InvariantCulture));
            }
        }

        return builder.ToString();
    }

    private static string NewId() => Guid.NewGuid().ToString("N");

    private void ThrowIfProblem(string name, string? exceptId)
    {
        if (NameProblem(name, exceptId) is { } problem)
        {
            throw new ArgumentException(problem, nameof(name));
        }
    }

    private AdmissionsRoster Replace(string id, Func<AdmissionsRosterMember, AdmissionsRosterMember> change)
    {
        if (FindById(id) is null)
        {
            throw new ArgumentException("That person is no longer on the roster.", nameof(id));
        }

        return new AdmissionsRoster(Members.Select(m => m.Id == id ? change(m) : m));
    }
}
