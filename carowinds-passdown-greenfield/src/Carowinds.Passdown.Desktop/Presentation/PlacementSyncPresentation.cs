using System.Globalization;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Domain;

namespace Carowinds.Passdown.Desktop.Presentation;

public enum PlacementSyncGroup
{
    Assignments,
    Roster,
    Locations,
    Rules,
}

/// <summary>One of the answers offered for a conflict. Nothing is chosen until the user chooses.</summary>
/// <param name="Action">What choosing it does.</param>
/// <param name="Lines">The value in words; more than one line for rules.</param>
/// <param name="Source">Whose value it is.</param>
/// <param name="Decision">What is recorded; null when a name must be entered first (<paramref name="Person"/> gets it).</param>
public sealed record PlacementSyncChoice(string Action, IReadOnlyList<string> Lines, string Source, PlacementSyncDecision? Decision, string? Person = null)
{
    public string Text => string.Join(Environment.NewLine, Lines);

    public string AutomationName => $"{Action}: {string.Join("; ", Lines)}. {Source}";
}

/// <summary>Phase 43D3: a conflict in words: where it is, and the answers offered.</summary>
public sealed record PlacementSyncConflictText(PlacementSyncGroup Group, string Title, string Field, string? Date, string Explanation, IReadOnlyList<PlacementSyncChoice> Choices)
{
    public string Context => Date is null ? Field : $"{Field} · {Date}";
}

/// <summary>
/// Phase 43D3: turns synchronized fields, conflicts and results into the words of the Placement screens. Never shows ids, versions or
/// file names. Pure.
/// </summary>
public static class PlacementSyncPresentation
{
    public const string ClearedText = "No name (cleared)";
    private static readonly CultureInfo UnitedStates = PresentationCulture.UnitedStates;

    public static PlacementSyncGroup GroupOf(string key) => key.Split('/')[0] switch
    {
        "day" => PlacementSyncGroup.Assignments,
        "person" => PlacementSyncGroup.Roster,
        "place" or PlacementSyncKeys.Order => PlacementSyncGroup.Locations,
        _ => PlacementSyncGroup.Rules,
    };

    public static string GroupName(PlacementSyncGroup group) => group switch
    {
        PlacementSyncGroup.Assignments => "Assignments",
        PlacementSyncGroup.Roster => "Roster",
        PlacementSyncGroup.Locations => "Locations",
        _ => "Operating rules",
    };

    public static string LongDate(DateOnly date) => date.ToString("dddd, MMMM d, yyyy", UnitedStates);

    public static string ShortDate(DateOnly date) => date.ToString("MMM d, yyyy", UnitedStates);

    public static string Count(int count, string one, string? many = null) => $"{count.ToString("N0", UnitedStates)} {(count == 1 ? one : many ?? one + "s")}";

    /// <summary>Where a field is, for example "Guest Services · Opening" on a date.</summary>
    public static (string Title, string Field, DateOnly? Date) Describe(string key, string value, PlacementSyncLabels labels)
    {
        ArgumentNullException.ThrowIfNull(labels);
        var parts = key.Split('/');
        if (PlacementSyncKeys.TryDay(key, out var date, out var place, out var kind, out var slot))
        {
            return kind switch
            {
                PlacementFieldKind.Breaker => ("Breaker / Float", $"Slot {slot + 1}", date),
                PlacementFieldKind.Open => (Place(place!), "Opening", date),
                PlacementFieldKind.Close => (Place(place!), "Closing", date),
                _ => (Place(place!), "Closed for this date", date),
            };
        }

        return parts switch
        {
            ["place", var id, "name"] => (Place(id), "Location name", null),
            ["place", var id, "visible"] => (Place(id), "Shown or hidden", null),
            ["place", var id, _] => (Place(id), "Color", null),
            ["person", var id, "name"] => (Person(id), "Name", null),
            ["person", var id, "role"] => (Person(id), "Role", null),
            ["person", var id, _] => (Person(id), "Active or inactive", null),
            ["rule", var id] => (Place(id), "Operating rule", null),
            ["choice", var id, var on] when DateOnly.TryParseExact(on, "yyyy-MM-dd", out var day) => (Place(id), "Open or closed for this date", day),
            ["range", _] => (PlacementSyncText.TryRange(value, out var range) ? Place(range.LocationId) : "Date range", "Open or closed for a date range", null),
            _ => ("Locations", "Order", null),
        };

        string Place(string id) => labels.Places.GetValueOrDefault(id, "A location that isn't here yet");
        string Person(string id) => labels.People.GetValueOrDefault(id)?.Name ?? "A person who isn't here yet";
    }

    /// <summary>A value in words. An empty one is always said in words too.</summary>
    public static IReadOnlyList<string> ValueLines(string key, string value)
    {
        var parts = key.Split('/');
        return parts[0] switch
        {
            "day" when key.EndsWith("/closed", StringComparison.Ordinal) => [value.Length > 0 ? "Closed" : "Not closed"],
            "day" => [value.Length > 0 ? value : ClearedText],
            "place" when parts[^1] == "visible" => [value == PlacementSyncKeys.Hidden ? "Hidden" : "Shown"],
            "person" when parts[^1] == "role" => [RoleText(value)],
            "person" when parts[^1] == "active" => [value == PlacementSyncKeys.Active ? "Active" : "Inactive"],
            "rule" => value.Length == 0 ? ["No rule: names or Closed are entered by hand"] : PlacementSyncText.TryRule(value, out var versions) ? RuleLines(versions) : ["A rule this version can't show"],
            "choice" => [value switch
            {
                nameof(PlacementExceptionState.Open) => "Open for this date",
                nameof(PlacementExceptionState.Closed) => "Closed for this date",
                nameof(PlacementExceptionState.Follow) => "Follows the operating rule",
                _ => "No choice for this date (removed)",
            }],
            "range" => [value.Length == 0 ? "Removed" : PlacementSyncText.TryRange(value, out var range)
                ? $"{ShortDate(range.From)} – {ShortDate(range.To)}: {(range.State == PlacementExceptionState.Follow ? "follows the operating rule" : range.State.ToString().ToLowerInvariant())}"
                : "A date range this version can't show"],
            _ => [value],
        };
    }

    public static string RoleText(string role) => role == nameof(AdmissionsRosterGroup.TeamLead) ? "Team Lead" : "Supervisor & Above";

    /// <summary>"This computer", "The other computer", or numbered names where there are several.</summary>
    public static string ComputerName(string computer, PlacementSyncLabels labels)
    {
        ArgumentNullException.ThrowIfNull(labels);
        return computer == labels.ThisComputer ? "This computer"
            : labels.EarlierHere.Contains(computer) ? "This computer, before"
            : labels.Others.Count == 1 ? "The other computer"
            : labels.Others.ToList().IndexOf(computer) is >= 0 and var index ? $"Computer {index + 2}"
            : "Another computer";
    }

    public static PlacementSyncConflictText Describe(PlacementSyncConflict conflict, PlacementSyncLabels labels)
    {
        ArgumentNullException.ThrowIfNull(conflict);
        ArgumentNullException.ThrowIfNull(labels);
        var first = conflict.Candidates[0];
        var (title, field, date) = Describe(first.Key, conflict.Candidates.FirstOrDefault(c => c.Value.Length > 0)?.Value ?? string.Empty, labels);
        var dateText = date is { } d ? LongDate(d) : null;
        switch (conflict.Kind)
        {
            case PlacementSyncConflictKind.ClosedAndNames:
                var names = conflict.Candidates.Where(c => !c.Key.EndsWith("/closed", StringComparison.Ordinal) && c.Value.Length > 0)
                    .OrderBy(c => c.Key.EndsWith("/open", StringComparison.Ordinal) ? 0 : 1)
                    .Select(c => (Text: $"{(c.Key.EndsWith("/open", StringComparison.Ordinal) ? "Opening" : "Closing")}: {c.Value}", c.Computers)).ToArray();
                var closed = conflict.Candidates.First(c => c.Key.EndsWith("/closed", StringComparison.Ordinal) && c.Value.Length > 0);
                return new PlacementSyncConflictText(PlacementSyncGroup.Assignments, title, "Closed or staffed", dateText,
                    "One computer closed this location for the date while names were changed on another.",
                    [
                        new PlacementSyncChoice("Keep it closed", ["Closed", "The names are removed"], Sources(closed.Computers, closed.IsHere), new PlacementSyncDecision(PlacementSyncDecisionKind.Closed)),
                        new PlacementSyncChoice("Keep the names", [.. names.Select(n => n.Text), "Not closed"], Sources([.. names.SelectMany(n => n.Computers).Distinct()], false), new PlacementSyncDecision(PlacementSyncDecisionKind.Names)),
                        new PlacementSyncChoice("Keep both", ["Closed", .. names.Select(n => n.Text)], "Closed, with the names still noted", new PlacementSyncDecision(PlacementSyncDecisionKind.ClosedAndNames)),
                    ]);

            case PlacementSyncConflictKind.SameName:
                return new PlacementSyncConflictText(PlacementSyncGroup.Roster, first.Value, "One name, " + Count(conflict.Candidates.Count, "roster entry", "roster entries"), null,
                    "The roster can show a name only once, so each computer shows its own record until one has a different name. Both records are kept with their own role and status. Whether they are one person isn't decided here, and saved placements keep their text. Making a record inactive keeps this open until one is renamed.",
                    [.. conflict.Candidates.SelectMany(c =>
                    {
                        var id = c.Key.Split('/')[1];
                        var person = labels.People.GetValueOrDefault(id);
                        var details = new[] { person?.Role is { } role ? RoleText(role.ToString()) : null, person?.IsActive switch { true => "Active", false => "Inactive", _ => null } }.OfType<string>();
                        IReadOnlyList<string> lines = [string.Join(", ", details.DefaultIfEmpty("No details yet"))];
                        var source = "Added on: " + Sources(c.Computers, false);
                        var rename = new PlacementSyncChoice("Rename this record", lines, source, null, id);
                        return person?.IsActive != false ? [rename, new PlacementSyncChoice("Make this record inactive", lines, source, new PlacementSyncDecision(PlacementSyncDecisionKind.Deactivate, string.Empty, id))] : new[] { rename };
                    })]);

            default:
                return new PlacementSyncConflictText(GroupOf(first.Key), title, field, dateText, "This was changed separately on more than one computer.", ValueChoices(conflict, labels));
        }

        string Sources(IReadOnlyList<string> computers, bool isHere)
        {
            var text = computers.Count == 0 ? "An earlier choice" : string.Join(", ", computers.OrderBy(c => c == labels.ThisComputer ? 0 : 1).Select(c => ComputerName(c, labels)));
            return isHere && !computers.Contains(labels.ThisComputer) ? text + " · shown here now" : text;
        }
    }

    private static PlacementSyncChoice[] ValueChoices(PlacementSyncConflict conflict, PlacementSyncLabels labels)
    {
        var lines = conflict.Candidates.ToDictionary(c => c, c => ValueLines(c.Key, c.Value));
        if (conflict.Candidates[0].Key.StartsWith("rule/", StringComparison.Ordinal))
        {
            // Only what differs: the rest of a long history would hide it.
            var same = lines.Values.Aggregate((IEnumerable<string>)lines.Values.First(), (all, l) => all.Intersect(l, StringComparer.Ordinal)).ToHashSet(StringComparer.Ordinal);
            lines = same.Count == 0 ? lines : lines.ToDictionary(l => l.Key, l => (IReadOnlyList<string>)[.. l.Value.Where(x => !same.Contains(x)).DefaultIfEmpty("No later change"), Count(same.Count, "other entry is", "other entries are") + " the same"]);
        }

        return [.. conflict.Candidates
            .OrderBy(c => IsHere(c) ? 0 : 1).ThenBy(c => c.Computers.Count > 0 ? ComputerName(c.Computers[0], labels) : "~", StringComparer.Ordinal)
            .Select(c => new PlacementSyncChoice(ActionOf(c), lines[c], SourceOf(c), new PlacementSyncDecision(PlacementSyncDecisionKind.Use, c.Value)))];

        bool IsFromHere(PlacementSyncCandidate c) => c.Computers.Contains(labels.ThisComputer);

        bool IsHere(PlacementSyncCandidate c) => c.IsHere || IsFromHere(c);

        string ActionOf(PlacementSyncCandidate c) => c.IsClear && c.Key.StartsWith("day/", StringComparison.Ordinal) && !c.Key.EndsWith("/closed", StringComparison.Ordinal) ? "Keep it cleared"
            : c.IsHere && !IsFromHere(c) && conflict.Candidates.Any(IsFromHere) ? "Keep the value shown here now" // combined locations: the remaining row can show the other one's entry
            : !c.IsHere && IsFromHere(c) && conflict.Candidates.Any(x => x.IsHere) ? "Use the value entered on this computer"
            : IsHere(c) ? "Keep this computer's value"
            : c.Computers.Count == 0 ? "Use this value"
            : ComputerName(c.Computers[0], labels) is var name && name == "The other computer" ? "Use the other computer's value"
            : name.StartsWith("This computer", StringComparison.Ordinal) ? "Use the value from before"
            : $"Use {name}'s value";

        string SourceOf(PlacementSyncCandidate c) =>
            (c.Computers.Count == 0 ? "An earlier choice" : string.Join(", ", c.Computers.OrderBy(x => x == labels.ThisComputer ? 0 : 1).Select(x => ComputerName(x, labels))))
            + (c.IsHere ? " · shown here now" : string.Empty);
    }

    private static List<string> RuleLines(IReadOnlyList<PlacementRuleVersion> versions) =>
        [.. versions.Select(v => $"{(v.EffectiveFrom == DateOnly.MinValue ? "From the start" : "From " + ShortDate(v.EffectiveFrom))}: {RuleText(v.Rule)}")];

    private static string RuleText(PlacementLocationRule rule)
    {
        var park = rule.Kind is PlacementRuleKind.Weekdays or PlacementRuleKind.Seasonal && !rule.RequiresParkOperating ? ", even when the park is closed" : string.Empty;
        return rule.Kind switch
        {
            PlacementRuleKind.FollowsPark => "opens with the park",
            PlacementRuleKind.Weekdays => $"open {Days(rule.Weekdays)}{park}",
            PlacementRuleKind.Seasonal when rule.Seasons.Count == 0 => "seasonal, no dates set yet",
            PlacementRuleKind.Seasonal => "open " + string.Join("; ", rule.Seasons.Select(s => $"{ShortDate(s.Start)} – {(s.End is { } end ? ShortDate(end) : "no end date")}{(s.Weekdays.Count is 0 or 7 ? string.Empty : $", {Days(s.Weekdays)}")}")) + park,
            PlacementRuleKind.ClosedUntilReopened => "closed until you reopen it",
            _ => "manual",
        };
    }

    private static string Days(IReadOnlyList<DayOfWeek> days) =>
        days.Count is 0 or 7 ? "every day" : string.Join(", ", days.OrderBy(d => ((int)d + 6) % 7).Select(d => UnitedStates.DateTimeFormat.GetAbbreviatedDayName(d)));

    /// <summary>Phase 43D4A: an error nothing foresaw. What was done by then can't be known here, so it isn't claimed.</summary>
    public static (string Title, string Text) UnexpectedProblem => ("That step stopped", "Something unexpected stopped it. No placement is lost: every file is replaced whole or not at all. Check again to see how things are now.");

    /// <summary>Why nothing could be done, in words. <paramref name="Title"/> is what happened; the text says what it means and what to do.</summary>
    public static (string Title, string Text) Problem(PlacementSyncStatus status) => status switch
    {
        PlacementSyncStatus.Busy => ("Another check is running", "Placement is being checked in another window or copy of the app. Try again in a moment."),
        PlacementSyncStatus.FolderUnavailable => ("The sync folder isn't available", "It can't be opened on this computer right now. Nothing was changed, and the folder is not treated as empty. If OneDrive is starting or paused, check again when it is ready."),
        PlacementSyncStatus.FolderUnreadable => ("The sync folder can't be identified", "The file that identifies the folder (manifest.json) is missing, damaged or hasn't finished downloading. Nothing was changed. If it doesn't come back, restore it on a computer that has synchronized with this folder, or choose another folder."),
        PlacementSyncStatus.UpdateNeeded => ("Update this computer", "The sync folder was used by a newer version of Carowinds Operations. Nothing was changed. Update this computer, then check again."),
        PlacementSyncStatus.LocalFileUnreadable => ("Placement on this computer can't be read", "One of this computer's Placement files is damaged or in use. Nothing was compared or shared. A backup can be restored."),
        PlacementSyncStatus.LocalFileMissing => ("A Placement file is missing on this computer", "This is not treated as clearing your placements, so nothing was shared. A backup can be restored."),
        PlacementSyncStatus.StateUnreadable => ("The sync record on this computer can't be opened", "It may be in use or from a newer version. Nothing was changed. Close other copies of the app, then check again."),
        PlacementSyncStatus.BackupFailed => ("The backup couldn't be made", "Nothing was combined or shared, because a checked backup comes first. Make sure this computer has free space, then try again."),
        PlacementSyncStatus.RestoreUnfinished => ("A restore isn't finished", "Finish restoring the backup first."),
        PlacementSyncStatus.SettingNotSaved => ("Placement Sync isn't on", "This computer and the sync folder were combined as you confirmed, and that stays. But the choice to keep synchronizing couldn't be saved on this computer. Make sure it has free space, then turn Placement Sync on again in Settings."),
        PlacementSyncStatus.OtherFolder => ("This is a different folder", "It isn't the folder you confirmed before. Compare it and confirm first."),
        PlacementSyncStatus.NewReference => ("Compare again", "This computer's sync record was also used by a copy or an older backup of it. Nothing was combined. Compare again and confirm."),
        PlacementSyncStatus.ManyDates => ("Many dates would change", "Continuing would replace names on more than 20 dates. Nothing was changed yet."),
        PlacementSyncStatus.Interrupted => ("Not finished yet", "Your confirmation was saved, but a file was in use or couldn't be written. Nothing is lost; finish it when you are ready."),
        _ => ("Compare again", "The data changed, so nothing was combined."),
    };

    public static string BackupReasonText(PlacementBackupReason reason) => reason switch
    {
        PlacementBackupReason.FirstSync => "Before the first synchronization",
        PlacementBackupReason.OtherFolder => "Before using another folder",
        PlacementBackupReason.Locations => "Before combining two locations",
        PlacementBackupReason.BeforeRestore => "Before a restore",
        PlacementBackupReason.Preserved => "Kept when a restore could not be finished with a backup",
        _ => "What it was made for can't be read",
    };
}
