using System.Reflection;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Infrastructure.Placement;
using Carowinds.Passdown.Ui.Tests.TestSupport;
using static Phase43D4Fixtures;

/// <summary>
/// Phase 43D4A: turning off, failures, the Admissions One refusal, the Morning Message notice, and a restore no backup can finish. The files
/// are real ones of <see cref="PlacementSyncLab"/> in a new temporary folder; synthetic names.
/// </summary>
internal static class Phase43D4AFixtures
{
    public static readonly PlacementSyncOverview TurningOff = new(PlacementSyncActivity.TurningOff, false, ShownFolder, IsOffSaved: true);
    public static readonly PlacementSyncOverview OffAgain = new(PlacementSyncActivity.Disabled, false, ShownFolder);
    public static readonly PlacementSyncOverview OffUnsaved = OffAgain with { IsSettingUnsaved = true };

    /// <summary>The roster's screens and the simulated computer's roster file have the same people; <see cref="Contradict"/> follows.</summary>
    public static PlacementSyncLab Contradicted()
    {
        var lab = NewLab("NoConflicts");
        var roster = Phase40Fixtures.Roster();
        Wait(Do(lab.Here.EditRosterAsync(_ => roster)));
        return lab;
    }

    /// <summary>A contradictory role arrived after the screen opened, and the screen wasn't told yet.</summary>
    public static void Contradict() => OpenRosterConflict.Write(State(Lab!), OpenRosterConflict.Role(Phase40Fixtures.Roster().Find("Synthetic Patel")!));

    /// <summary>Computers whose only open conflicts are these.</summary>
    public static Fixture Message(params (string Key, string[] Values)[] open)
    {
        var lab = NewLab("NoConflicts");
        Wait(Do(lab.Here.SetAsync(Fixtures.Today, PlacementField.Close("sales"), "Synthetic Kim")));
        OpenRosterConflict.Write(State(lab), open);
        var dates = new PlacementSyncDateIssueReader(lab.Here.Records, lab.Here.Placement);
        return new Fixture(placement: lab.Here.Placement, placementSync: Settings(On(PlacementSyncActivity.ConflictsNeedReview, open.Count(o => o.Values.Length > 1)), lab, dates: dates));
    }

    public static (string, string[])[] OnToday { get; } = [(PlacementSyncKeys.Day(Fixtures.Today, PlacementField.Open("guest-services"), "guest-services"), ["Synthetic Patel", "Synthetic Hayes"])];

    public static (string, string[])[] LongAgo { get; } = [(PlacementSyncKeys.Day(Fixtures.Today.AddDays(-30), PlacementField.Open("guest-services"), "guest-services"), ["Synthetic Patel", "Synthetic Hayes"])];

    public static (string, string[])[] RosterOnly { get; } = OpenRosterConflict.Role(new AdmissionsRosterMember("kim", "Synthetic Kim", AdmissionsRosterGroup.TeamLead, true));

    public static Fixture Unfinishable(string scenario)
    {
        var lab = NewLab(scenario);
        return new Fixture(placementSync: Settings(new PlacementSyncOverview(PlacementSyncActivity.RecoveryRequired, false, lab.Folder), lab));
    }

    public static PlacementSyncViewModel OpenBackups(Fixture f)
    {
        var settings = f.Vm.Settings.PlacementSync!;
        f.Vm.SelectedSection = AppSection.Settings;
        Phase43D4Fixtures.Pump();
        settings.OpenBackupsCommand.Execute(null);
        Opened(settings);
        return settings.Screen!;
    }

    public static void Run(CommunityToolkit.Mvvm.Input.IAsyncRelayCommand command)
    {
        Wait(Do(command.ExecuteAsync(null)));
        Phase43D4Fixtures.Pump();
    }

    /// <summary>One comparison, counted from 1, fails in a way nobody expected; the others are real.</summary>
    public static IPlacementSyncWorkflow FailingAt(IPlacementSyncWorkflow real, int time)
    {
        var proxy = DispatchProxy.Create<IPlacementSyncWorkflow, FailingWorkflow>();
        (((FailingWorkflow)(object)proxy).Real, ((FailingWorkflow)(object)proxy).Time) = (real, time);
        return proxy;
    }

    private static string State(PlacementSyncLab lab) => Path.Combine(lab.Here.Local, "placement-sync-state");

    private static async Task<bool> Do(Task task)
    {
        await task;
        return true;
    }
}

public class FailingWorkflow : DispatchProxy
{
    private int _comparisons;

    internal IPlacementSyncWorkflow Real { get; set; } = null!;

    internal int Time { get; set; }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method!.Name == nameof(IPlacementSyncWorkflow.CompareAsync) && ++_comparisons == Time)
        {
            throw new InvalidOperationException("synthetic");
        }

        return method.Invoke(Real, args);
    }
}
