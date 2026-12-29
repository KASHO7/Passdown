using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using Carowinds.Passdown.Application.Placement;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Carowinds.Passdown.Desktop.ViewModels;

/// <summary>Phase 40C (spec §24A.10): one choice in a location's "Operating rule" list.</summary>
public sealed record PlacementRuleOption(PlacementRuleKind Kind, string Label, string Description)
{
    public static IReadOnlyList<PlacementRuleOption> All { get; } =
    [
        new(PlacementRuleKind.Manual, "Manual", "No automatic status. Assign names or close it for a date."),
        new(PlacementRuleKind.FollowsPark, "Follows park operations", "Open whenever the park operates, including private buyouts and manual hours; closed when the park is closed."),
        new(PlacementRuleKind.Weekdays, "Selected weekdays", "Open on the chosen weekdays."),
        new(PlacementRuleKind.Seasonal, "Seasonal", "Open inside the date ranges below, each with its own weekdays."),
        new(PlacementRuleKind.ClosedUntilReopened, "Closed until reopened", "Closed with no end date until you change this. (Hidden is different: it removes the location from new dates.)"),
    ];

    public static PlacementRuleOption For(PlacementRuleKind kind) => All.First(o => o.Kind == kind);
}

/// <summary>Phase 40C: one weekday checkbox (Mon–Sun).</summary>
public sealed partial class PlacementWeekdayToggle(DayOfWeek day, bool isChecked, Action? changed = null) : ObservableObject
{
    private static readonly CultureInfo UnitedStates = CultureInfo.GetCultureInfo("en-US");

    /// <summary>Monday first, as the Week view reads.</summary>
    public static IReadOnlyList<DayOfWeek> Order { get; } =
        [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday];

    public DayOfWeek Day { get; } = day;

    public string ShortName => UnitedStates.DateTimeFormat.GetAbbreviatedDayName(Day);

    public string AutomationName => $"Open on {UnitedStates.DateTimeFormat.GetDayName(Day)}s";

    [ObservableProperty]
    public partial bool IsChecked { get; set; } = isChecked;

    partial void OnIsCheckedChanged(bool value) => changed?.Invoke();

    public static ObservableCollection<PlacementWeekdayToggle> Create(IReadOnlyList<DayOfWeek> selected, Action? changed = null) =>
        new(Order.Select(d => new PlacementWeekdayToggle(d, selected.Contains(d), changed)));

    /// <summary>Selected days; every day selected (or none) is stored as "every day" (an empty list).</summary>
    public static IReadOnlyList<DayOfWeek> Selected(IEnumerable<PlacementWeekdayToggle> toggles)
    {
        var days = toggles.Where(t => t.IsChecked).Select(t => t.Day).Order().ToArray();
        return days.Length == 7 ? [] : days;
    }
}

/// <summary>Phase 40C (spec §24A.10): one seasonal date range being edited.</summary>
public sealed partial class PlacementSeasonEditorViewModel : ObservableObject
{
    private readonly Action<PlacementSeasonEditorViewModel> _remove;
    private readonly Action _changed;

    public PlacementSeasonEditorViewModel(PlacementSeason season, Action<PlacementSeasonEditorViewModel> remove, Action changed)
    {
        _remove = remove;
        _changed = changed;
        Start = season.Start;
        End = season.End ?? season.Start;
        IsOpenEnded = season.End is null;
        Weekdays = PlacementWeekdayToggle.Create(season.Weekdays.Count == 0 ? PlacementWeekdayToggle.Order : season.Weekdays, changed);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StartForPicker), nameof(Error), nameof(HasError))]
    public partial DateOnly Start { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EndForPicker), nameof(Error), nameof(HasError))]
    public partial DateOnly End { get; set; }

    /// <summary>Still operating, last day not known yet (no invented end date).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Error), nameof(HasError))]
    public partial bool IsOpenEnded { get; set; }

    public ObservableCollection<PlacementWeekdayToggle> Weekdays { get; }

    public DateTime? StartForPicker
    {
        get => Start.ToDateTime(TimeOnly.MinValue);
        set
        {
            if (value is { } picked)
            {
                Start = DateOnly.FromDateTime(picked);
            }
        }
    }

    public DateTime? EndForPicker
    {
        get => End.ToDateTime(TimeOnly.MinValue);
        set
        {
            if (value is { } picked)
            {
                End = DateOnly.FromDateTime(picked);
            }
        }
    }

    public string? Error =>
        !IsOpenEnded && End < Start ? "The last day is before the first day."
        : Weekdays.All(w => !w.IsChecked) ? "Choose at least one weekday."
        : null;

    public bool HasError => Error is not null;

    partial void OnStartChanged(DateOnly value) => _changed();

    partial void OnEndChanged(DateOnly value) => _changed();

    partial void OnIsOpenEndedChanged(bool value) => _changed();

    internal void RefreshError()
    {
        OnPropertyChanged(nameof(Error));
        OnPropertyChanged(nameof(HasError));
    }

    public PlacementSeason ToSeason() => new(Start, IsOpenEnded ? null : End, PlacementWeekdayToggle.Selected(Weekdays));

    [RelayCommand]
    private void Remove() => _remove(this);
}

/// <summary>
/// Phase 40 (spec §24A.4) / 40C (spec §24A.10): one location in Edit locations and operating rules — name, hidden,
/// order, and its operating rule.
/// </summary>
public sealed partial class PlacementLocationEditorViewModel : ObservableObject
{
    private static readonly CultureInfo UnitedStates = CultureInfo.GetCultureInfo("en-US");

    public PlacementLocationEditorViewModel(string id, string name, bool isHidden, PlacementLocationRule? rule = null, string? colorHex = null)
    {
        Id = id;
        OriginalName = name;
        Name = name;
        IsHidden = isHidden;
        OriginalRule = rule ?? PlacementLocationRule.Manual;
        ColorBrush = colorHex is null ? null : SolidColorBrush.Parse(colorHex);
        SelectedRule = PlacementRuleOption.For(OriginalRule.Kind);
        RequiresParkOperating = OriginalRule.RequiresParkOperating;
        Weekdays = PlacementWeekdayToggle.Create(
            OriginalRule.Kind == PlacementRuleKind.Weekdays && OriginalRule.Weekdays.Count > 0 ? OriginalRule.Weekdays : PlacementWeekdayToggle.Order,
            RefreshSummary);
        foreach (var season in OriginalRule.Seasons)
        {
            Seasons.Add(new PlacementSeasonEditorViewModel(season, RemoveSeason, RefreshSummary));
        }
    }

    public string Id { get; }

    /// <summary>The name before editing, restored if the field is left blank.</summary>
    public string OriginalName { get; }

    /// <summary>The rule in effect when the editor opened.</summary>
    public PlacementLocationRule OriginalRule { get; }

    /// <summary>True when the name, visibility or rule differs from the stored location (unsaved changes).</summary>
    internal bool IsChangedFrom(PlacementLocation stored) =>
        HasError || !string.Equals((Name ?? string.Empty).Trim(), stored.Name, StringComparison.Ordinal) || IsHidden != stored.IsHidden || !ToRule().SameAs(OriginalRule);

    /// <summary>The location's colour (null for a location added in this edit; it gets one when saved).</summary>
    public IBrush? ColorBrush { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutomationName), nameof(RuleAutomationName))]
    public partial string Name { get; set; }

    [ObservableProperty]
    public partial bool IsHidden { get; set; }

    public static IReadOnlyList<PlacementRuleOption> RuleOptions => PlacementRuleOption.All;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsWeekdays), nameof(ShowsSeasons), nameof(ShowsParkRequirement), nameof(HasRuleDetails), nameof(RuleSummary), nameof(Error), nameof(HasError))]
    public partial PlacementRuleOption SelectedRule { get; set; }

    /// <summary>Whether the rule details (weekdays, seasons) are expanded.</summary>
    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RuleSummary))]
    public partial bool RequiresParkOperating { get; set; }

    public ObservableCollection<PlacementWeekdayToggle> Weekdays { get; }

    public ObservableCollection<PlacementSeasonEditorViewModel> Seasons { get; } = [];

    public bool ShowsWeekdays => SelectedRule.Kind == PlacementRuleKind.Weekdays;

    public bool ShowsSeasons => SelectedRule.Kind == PlacementRuleKind.Seasonal;

    public bool ShowsParkRequirement => SelectedRule.Kind is PlacementRuleKind.Weekdays or PlacementRuleKind.Seasonal;

    public bool HasRuleDetails => ShowsWeekdays || ShowsSeasons;

    public string AutomationName => $"Location name {Name}";

    public string RuleAutomationName => $"Operating rule for {Name}";

    /// <summary>One line describing the rule, shown beside the location.</summary>
    public string RuleSummary
    {
        get
        {
            var park = ShowsParkRequirement && !RequiresParkOperating ? ", even when the park is closed" : string.Empty;
            return SelectedRule.Kind switch
            {
                PlacementRuleKind.FollowsPark => "Opens with the park",
                PlacementRuleKind.Weekdays => DaysText(PlacementWeekdayToggle.Selected(Weekdays)) + park,
                PlacementRuleKind.Seasonal => Seasons.Count switch
                {
                    0 => "No season dates set yet",
                    1 => SeasonText(Seasons[0]) + park,
                    _ => $"{Seasons.Count} date ranges" + park,
                },
                PlacementRuleKind.ClosedUntilReopened => "Closed until you reopen it",
                _ => "Manual",
            };
        }
    }

    public string? Error =>
        ShowsWeekdays && Weekdays.All(w => !w.IsChecked) ? $"{Name}: choose at least one weekday."
        : ShowsSeasons && Seasons.FirstOrDefault(s => s.HasError) is { } bad ? $"{Name}: {bad.Error}"
        : null;

    public bool HasError => Error is not null;

    partial void OnSelectedRuleChanged(PlacementRuleOption value)
    {
        if (value.Kind is PlacementRuleKind.Weekdays or PlacementRuleKind.Seasonal)
        {
            IsExpanded = true;
        }
    }

    /// <summary>The rule as edited.</summary>
    public PlacementLocationRule ToRule() => SelectedRule.Kind switch
    {
        PlacementRuleKind.Weekdays => new PlacementLocationRule(PlacementRuleKind.Weekdays, PlacementWeekdayToggle.Selected(Weekdays), [], RequiresParkOperating),
        PlacementRuleKind.Seasonal => new PlacementLocationRule(PlacementRuleKind.Seasonal, [], Seasons.Select(s => s.ToSeason()).OrderBy(s => s.Start).ToArray(), RequiresParkOperating),
        PlacementRuleKind.FollowsPark => PlacementLocationRule.FollowsPark,
        PlacementRuleKind.ClosedUntilReopened => PlacementLocationRule.ClosedUntilReopened,
        _ => PlacementLocationRule.Manual,
    };

    /// <summary>Adds a season starting the day after the last one ends (or today), every day, open-ended.</summary>
    [RelayCommand]
    private void AddSeason(DateOnly? today)
    {
        var start = Seasons.Count > 0
            ? (Seasons[^1].IsOpenEnded ? Seasons[^1].Start.AddDays(1) : Seasons[^1].End.AddDays(1))
            : today ?? DateOnly.FromDateTime(DateTime.Today);
        Seasons.Add(new PlacementSeasonEditorViewModel(new PlacementSeason(start, null, []), RemoveSeason, RefreshSummary));
        RefreshSummary();
    }

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;

    private void RemoveSeason(PlacementSeasonEditorViewModel season)
    {
        Seasons.Remove(season);
        RefreshSummary();
    }

    private void RefreshSummary()
    {
        foreach (var season in Seasons)
        {
            season.RefreshError();
        }

        OnPropertyChanged(nameof(RuleSummary));
        OnPropertyChanged(nameof(Error));
        OnPropertyChanged(nameof(HasError));
    }

    private static string SeasonText(PlacementSeasonEditorViewModel season)
    {
        var range = season.IsOpenEnded
            ? $"From {season.Start.ToString("MMM d, yyyy", UnitedStates)}"
            : $"{season.Start.ToString("MMM d", UnitedStates)} – {season.End.ToString("MMM d, yyyy", UnitedStates)}";
        var days = PlacementWeekdayToggle.Selected(season.Weekdays);
        return days.Count == 0 ? range : $"{range} · {DaysText(days)}";
    }

    internal static string DaysText(IReadOnlyList<DayOfWeek> days)
    {
        if (days.Count == 0)
        {
            return "Every day";
        }

        if (days.Count == 2 && days.Contains(DayOfWeek.Saturday) && days.Contains(DayOfWeek.Sunday))
        {
            return "Weekends";
        }

        return string.Join(", ", PlacementWeekdayToggle.Order.Where(days.Contains).Select(d => UnitedStates.DateTimeFormat.GetAbbreviatedDayName(d)));
    }
}

/// <summary>Phase 40C (spec §24A.11): a choice for a date-range exception.</summary>
public sealed record PlacementExceptionStateOption(PlacementExceptionState State, string Label)
{
    public static IReadOnlyList<PlacementExceptionStateOption> All { get; } =
    [
        new(PlacementExceptionState.Open, "Open"),
        new(PlacementExceptionState.Closed, "Closed"),
        new(PlacementExceptionState.Follow, "Follow its rule"),
    ];

    public override string ToString() => Label;
}

/// <summary>Phase 40C: one saved exception in the Day view's date-range panel ("Closed Oct 3 – Oct 9, 2026").</summary>
public sealed class PlacementExceptionItemViewModel(PlacementLocationException exception)
{
    private static readonly System.Globalization.CultureInfo UnitedStates = System.Globalization.CultureInfo.GetCultureInfo("en-US");

    public string Id { get; } = exception.Id;

    public string Text { get; } = $"{PlacementExceptionStateOption.All.First(o => o.State == exception.State).Label} " +
        (exception.IsSingleDate
            ? exception.From.ToString("ddd, MMM d, yyyy", UnitedStates)
            : $"{exception.From.ToString("MMM d", UnitedStates)} – {exception.To.ToString("MMM d, yyyy", UnitedStates)}");

    public string RemoveAutomationName => $"Remove: {Text}";
}
