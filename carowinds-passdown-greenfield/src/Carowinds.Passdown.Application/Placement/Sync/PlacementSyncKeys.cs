using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Carowinds.Passdown.Application.Placement.Sync;

/// <summary>
/// Phase 43D2B: the name of every synchronized field and the one text form each value has. A date's fields are
/// <c>day/2026-10-17/guest-services/open|close|closed</c> and <c>day/2026-10-17/breaker/0</c>; the rest are <c>place/&lt;id&gt;/name|visible|color|same-as</c>,
/// <c>order</c>, <c>rule/&lt;place&gt;</c>, <c>choice/&lt;place&gt;/&lt;date&gt;</c>, <c>range/&lt;id&gt;</c> and <c>person/&lt;id&gt;/name|role|active</c>.
/// A well-formed name this version doesn't know is kept and passed on unread (approved design §10). Phase 43D3A: that includes
/// <c>person/&lt;id&gt;/same-as</c>, which only earlier test builds wrote: who is the same person is not decided by synchronization.
/// </summary>
public static partial class PlacementSyncKeys
{
    public const string Order = "order";
    public const string Visible = "Visible";
    public const string Hidden = "Hidden";
    public const string Active = "Active";
    public const string Inactive = "Inactive";

    /// <summary>Longest value. Far above any name or rule; a larger one is refused.</summary>
    public const int MaxValueLength = 16 * 1024;

    public const string SetupPart = "setup";

    public static string Day(DateOnly date, PlacementField field, string place) => field.Kind switch
    {
        PlacementFieldKind.Breaker => $"day/{Format(date)}/breaker/{field.Slot}",
        PlacementFieldKind.Open => $"day/{Format(date)}/{place}/open",
        PlacementFieldKind.Close => $"day/{Format(date)}/{place}/close",
        _ => $"day/{Format(date)}/{place}/closed",
    };

    public static string Place(string id, string field) => $"place/{id}/{field}";

    public static string Person(string id, string field) => $"person/{id}/{field}";

    public static string Rule(string place) => $"rule/{place}";

    public static string Choice(string place, DateOnly date) => $"choice/{place}/{Format(date)}";

    public static string Range(string id) => $"range/{id}";

    /// <summary>Phase 43D3A: the owner's decision that this location is the same place as another, which is named by its lower id.</summary>
    public static string SameAs(string place) => $"place/{place}/same-as";

    public static bool IsSameAs(string key) => key.StartsWith("place/", StringComparison.Ordinal) && key.EndsWith("/same-as", StringComparison.Ordinal);

    /// <summary>Built-in locations have one id everywhere, so they are never duplicates of each other or of an added one.</summary>
    public static bool IsBuiltIn(string place) => PlacementDefaults.Locations.Any(l => l.Id == place);

    /// <summary>The location a field belongs to, or null (people, Breaker / Float slots, the order, and ranges, which name it in their value).</summary>
    public static string? PlaceOf(string key)
    {
        var parts = key.Split('/');
        return parts[0] switch
        {
            "day" when parts.Length == 4 && parts[2] != "breaker" => parts[2],
            "place" or "rule" or "choice" when parts.Length > 1 => parts[1],
            _ => null,
        };
    }

    /// <summary>A location's rule, colour and date choices are in the rules file; its name, visibility and dates in the placement file.</summary>
    public static bool IsInRulesFile(string key) => key.StartsWith("rule/", StringComparison.Ordinal) || key.StartsWith("choice/", StringComparison.Ordinal) || key.StartsWith("range/", StringComparison.Ordinal)
        || (key.StartsWith("place/", StringComparison.Ordinal) && key.EndsWith("/color", StringComparison.Ordinal));

    /// <summary>The same field of another location.</summary>
    public static string WithPlace(string key, string place)
    {
        var parts = key.Split('/');
        parts[parts[0] == "day" ? 2 : 1] = place;
        return string.Join('/', parts);
    }

    /// <summary>Order and colour only change how things look, so they are decided without asking (decision D4).</summary>
    public static bool IsAutomatic(string key) =>
        key == Order
        || (key.StartsWith("place/", StringComparison.Ordinal) && key.EndsWith("/color", StringComparison.Ordinal));

    /// <summary>Fields whose absence locally is an empty value. The others (a place's name, a person's role) always have one, so their absence says nothing.</summary>
    public static bool CanBeEmpty(string key) => key.StartsWith("day/", StringComparison.Ordinal) || key.StartsWith("rule/", StringComparison.Ordinal)
        || key.StartsWith("choice/", StringComparison.Ordinal) || key.StartsWith("range/", StringComparison.Ordinal);

    /// <summary>Whether this version of the app knows what the field means. Others are only kept and passed on.</summary>
    public static bool IsKnown(string key)
    {
        var parts = key.Split('/');
        return parts[0] switch
        {
            "day" => TryDay(key, out _, out _, out _, out _),
            "place" => parts is [_, _, "name" or "visible" or "color"],
            "person" => parts is [_, _, "name" or "role" or "active"],
            "rule" or "range" => parts.Length == 2,
            "choice" => parts.Length == 3,
            _ => key == Order,
        };
    }

    /// <summary>The published file a field belongs to: its month, or the setup file.</summary>
    public static string PartOf(string key) => key.StartsWith("day/", StringComparison.Ordinal) ? key[4..11] : SetupPart;

    public static bool IsPart(string part) => part == SetupPart || DateOnly.TryParseExact(part + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    /// <summary>Reads a date's field: the place is null for a Breaker / Float slot. False for any other or unknown name.</summary>
    public static bool TryDay(string key, out DateOnly date, out string? place, out PlacementFieldKind kind, out int slot)
    {
        (date, place, kind, slot) = (default, null, default, 0);
        var parts = key.Split('/');
        if (parts.Length != 4 || parts[0] != "day" || !TryDate(parts[1], out date))
        {
            return false;
        }

        if (parts[2] == "breaker" && parts[3].Length == 1 && parts[3][0] is >= '0' and <= '3')
        {
            (kind, slot) = (PlacementFieldKind.Breaker, parts[3][0] - '0');
            return true;
        }

        place = parts[2];
        switch (parts[3])
        {
            case "open": kind = PlacementFieldKind.Open; return true;
            case "close": kind = PlacementFieldKind.Close; return true;
            case "closed": kind = PlacementFieldKind.Closed; return true;
            default: return false;
        }
    }

    /// <summary>Whether a field may have this name and value. An unknown but well-formed name may have any value.</summary>
    public static bool IsValid(string key, string value)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);
        var parts = key.Split('/');
        if (key.Length > 400 || value.Length > MaxValueLength || !parts.All(IsId))
        {
            return false;
        }

        switch (parts[0])
        {
            case "day":
                return parts.Length == 4 && TryDate(parts[1], out _) && !IsLocalOnlyId(parts[2]) && parts[3] switch
                {
                    "open" or "close" => value == value.Trim(),
                    "closed" => value is "" or PlacementDay.ClosedValue,
                    _ when parts[2] == "breaker" => parts[3] is "0" or "1" or "2" or "3" && value == value.Trim(),
                    _ => true,
                };
            case "place" when parts.Length == 3:
                return !IsLocalOnlyId(parts[1]) && parts[2] switch
                {
                    "name" => value.Length > 0 && value == value.Trim(),
                    "visible" => value is Visible or Hidden,
                    "color" => ColorPattern().IsMatch(value),
                    "same-as" => IsId(value) && !IsLocalOnlyId(value) && string.CompareOrdinal(value, parts[1]) < 0 && !IsBuiltIn(value) && !IsBuiltIn(parts[1]),
                    _ => true,
                };
            case "person" when parts.Length == 3:
                return parts[2] switch
                {
                    "name" => value.Length > 0 && value == AdmissionsRoster.Clean(value),
                    "role" => value is nameof(AdmissionsRosterGroup.SupervisorAndAbove) or nameof(AdmissionsRosterGroup.TeamLead),
                    "active" => value is Active or Inactive,
                    "same-as" => IsId(value) && string.CompareOrdinal(value, parts[1]) < 0,
                    _ => true,
                };
            case "rule" when parts.Length == 2:
                return !IsLocalOnlyId(parts[1]) && (value.Length == 0 || PlacementSyncText.TryRule(value, out _));
            case "choice" when parts.Length == 3:
                return !IsLocalOnlyId(parts[1]) && TryDate(parts[2], out _) && value is "" or nameof(PlacementExceptionState.Open) or nameof(PlacementExceptionState.Closed) or nameof(PlacementExceptionState.Follow);
            case "range" when parts.Length == 2:
                return !IsLocalOnlyId(parts[1]) && (value.Length == 0 || PlacementSyncText.TryRange(value, out _));
            case Order when parts.Length == 1:
                var ids = value.Split(' ');
                return ids.All(IsId) && !ids.Any(IsLocalOnlyId) && ids.Distinct(StringComparer.Ordinal).Count() == ids.Length;
            default:
                return true;
        }
    }

    /// <summary>Text that can be one part of a field name. Ids never become a file or folder name.</summary>
    public static bool IsId(string? id) => id is { Length: > 0 and <= 120 } && id.All(c => c is > ' ' and not '/' and not '\\' && !char.IsControl(c) && !char.IsWhiteSpace(c));

    /// <summary>
    /// "custom-1" and "x1" ids from before Phase 43D2A mean different things on different computers, so they are never shared as
    /// they are (approved design §7.5).
    /// </summary>
    public static bool IsLocalOnlyId(string id) => LocalOnlyPattern().IsMatch(id);

    /// <summary>The shared id of such an entry: the same every time it is worked out on the computer that has it.</summary>
    public static string SharedId(string localId, string computer) => $"{localId}-{computer}";

    internal static string Format(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    internal static bool TryDate(string? text, out DateOnly date) => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    [GeneratedRegex("^(custom-|x)[0-9]{1,9}$", RegexOptions.CultureInvariant)]
    private static partial Regex LocalOnlyPattern();

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$", RegexOptions.CultureInvariant)]
    private static partial Regex ColorPattern();
}

/// <summary>Phase 43D2B: the one exact text of a rule history and of a date range, so equal ones are equal text on every computer.</summary>
public static class PlacementSyncText
{
    private static readonly JsonSerializerOptions Options = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Rule(IReadOnlyList<PlacementRuleVersion> versions)
    {
        ArgumentNullException.ThrowIfNull(versions);
        return versions.Count == 0 ? string.Empty : JsonSerializer.Serialize(versions.OrderBy(v => v.EffectiveFrom).Select(v => new RuleText(
            v.EffectiveFrom == DateOnly.MinValue ? null : PlacementSyncKeys.Format(v.EffectiveFrom),
            v.Rule.Kind.ToString(),
            Days(v.Rule.Weekdays),
            [.. v.Rule.Seasons.OrderBy(s => s.Start).Select(s => new SeasonText(PlacementSyncKeys.Format(s.Start), s.End is { } end ? PlacementSyncKeys.Format(end) : null, Days(s.Weekdays)))],
            v.Rule.RequiresParkOperating)), Options);
    }

    /// <summary>False unless the text is exactly what <see cref="Rule"/> writes for some rule history.</summary>
    public static bool TryRule(string text, out IReadOnlyList<PlacementRuleVersion> versions)
    {
        versions = [];
        try
        {
            if (text.Length > 0)
            {
                versions = [.. JsonSerializer.Deserialize<List<RuleText>>(text, Options)!.Select(r => new PlacementRuleVersion(
                    r.From is null ? DateOnly.MinValue : Date(r.From),
                    new PlacementLocationRule(Named<PlacementRuleKind>(r.Kind), Days(r.Weekdays), [.. r.Seasons.Select(s => new PlacementSeason(Date(s.Start), s.End is null ? null : Date(s.End), Days(s.Weekdays)))], r.Park)))];
            }

            return Rule(versions) == text;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException or NullReferenceException or OverflowException)
        {
            versions = [];
            return false;
        }
    }

    public static string Range(PlacementLocationException range, string place)
    {
        ArgumentNullException.ThrowIfNull(range);
        return JsonSerializer.Serialize(new RangeText(place, PlacementSyncKeys.Format(range.From), PlacementSyncKeys.Format(range.To), range.State.ToString(), range.CreatedAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)), Options);
    }

    /// <summary>The range, with an empty id; its location is the shared one.</summary>
    public static bool TryRange(string text, out PlacementLocationException range)
    {
        range = null!;
        try
        {
            var r = JsonSerializer.Deserialize<RangeText>(text, Options)!;
            range = new PlacementLocationException(string.Empty, r.Place, Date(r.From), Date(r.To), Named<PlacementExceptionState>(r.State), DateTimeOffset.ParseExact(r.Created, "O", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal));
            return PlacementSyncKeys.IsId(r.Place) && !PlacementSyncKeys.IsLocalOnlyId(r.Place) && range.To > range.From && Range(range, r.Place) == text;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException or NullReferenceException or OverflowException)
        {
            return false;
        }
    }

    private static string[] Days(IEnumerable<DayOfWeek> days) => [.. days.Distinct().Order().Select(d => d.ToString())];

    private static DayOfWeek[] Days(string[] days) => [.. days.Select(Named<DayOfWeek>)];

    private static T Named<T>(string name)
        where T : struct, Enum => Enum.Parse<T>(name) is var value && Enum.IsDefined(value) ? value : throw new FormatException("Not a known name.");

    private static DateOnly Date(string text) => DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private sealed record RuleText(string? From, string Kind, string[] Weekdays, SeasonText[] Seasons, bool Park);

    private sealed record SeasonText(string Start, string? End, string[] Weekdays);

    private sealed record RangeText(string Place, string From, string To, string State, string Created);
}
