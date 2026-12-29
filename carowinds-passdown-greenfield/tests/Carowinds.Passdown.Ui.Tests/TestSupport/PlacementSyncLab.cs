using System.Reflection;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Carowinds.Passdown.Infrastructure.Placement;

namespace Carowinds.Passdown.Ui.Tests.TestSupport;

/// <summary>
/// Phase 43D3: simulated computers for the comparison and review screens — used by the UI tests, the screenshot harness and the separate
/// Windows check program (tools/placement-sync-preview). Real stores, engine and files in a new folder under the temporary folder; each computer
/// has its own copy of the "cloud" folder. Synthetic names only; no app data, no cloud service, no network.
/// </summary>
internal sealed class PlacementSyncLab : IDisposable
{
    public static readonly DateOnly Day = new(2026, 10, 17);

    private PlacementSyncLab()
    {
        Root = Directory.CreateTempSubdirectory("placement-sync-preview-").FullName;
        Here = new LabComputer(Path.Combine(Root, "This computer"));
        Folder = Here.Folder;
    }

    public string Root { get; }

    public LabComputer Here { get; }

    /// <summary>The folder this computer is pointed at.</summary>
    public string Folder { get; private set; }

    public List<LabComputer> Others { get; } = [];

    public static IReadOnlyList<(string Name, string Title, Func<PlacementSyncLab, Task> Arrange)> Scenarios { get; } =
    [
        ("Empty", "1. First computer, empty folder", async lab => await lab.Here.FillAsync("Synthetic Rivera", "Synthetic Patel")),
        ("NoConflicts", "2. Folder with data, no conflicts", async lab =>
        {
            var other = await lab.AddOtherAsync();
            await other.FillAsync("Synthetic Rivera", "Synthetic Patel");
            await other.JoinAsync();
            await lab.Here.FillAsync("Synthetic Rivera", "Synthetic Patel");
            await lab.Here.SetAsync(Day.AddDays(7), PlacementField.Open("guest-services"), "Synthetic Hayes");
            await other.SetAsync(Day.AddDays(8), PlacementField.Close("guest-services"), "Synthetic Kim");
            await other.FinishAsync();
            lab.FolderArrives(other);
        }),
        ("Conflicts", "3. Folder with conflicts of every kind", ArrangeConflictsAsync),
        ("ThreeComputers", "4. Three computers, three names", async lab =>
        {
            var one = await lab.AddOtherAsync();
            await one.SetAsync(Day, PlacementField.Open("guest-services"), "Synthetic Rivera");
            await one.JoinAsync();
            var two = await lab.AddOtherAsync();
            await two.SetAsync(Day, PlacementField.Open("guest-services"), "Synthetic Kim");
            Copy(one.Folder, two.Folder);
            await two.JoinAsync();
            await lab.Here.SetAsync(Day, PlacementField.Open("guest-services"), "Synthetic Patel");
            lab.FolderArrives(two);
        }),
        ("Joined", "5. Already combined, conflicts still open", async lab =>
        {
            await ArrangeConflictsAsync(lab);
            await lab.Here.JoinAsync();
        }),
        ("Interrupted", "6. First synchronization was interrupted", async lab =>
        {
            await ArrangeConflictsAsync(lab);
            lab.Here.InterruptNextConfirm();
            await lab.Here.JoinAsync(isInterrupted: true);
            lab.Here.Restart();
        }),
        ("InterruptedRestore", "7. Restore was interrupted", async lab =>
        {
            await ArrangeConflictsAsync(lab);
            await lab.Here.JoinAsync();
            lab.Here.InterruptNextRestore();
            await lab.Here.Workflow.RestoreAsync((await lab.Here.Workflow.ListBackupsAsync())[0].Id);
            lab.Here.Restart();
        }),
        ("Backups", "8. Five backups, one of them damaged", async lab =>
        {
            await ArrangeConflictsAsync(lab);
            await lab.Here.JoinAsync();
            for (var i = 0; i < 2; i++)
            {
                await lab.Here.Workflow.RestoreAsync((await lab.Here.Workflow.ListBackupsAsync())[0].Id);
                await lab.Here.JoinAsync();
            }

            var oldest = (await lab.Here.Workflow.ListBackupsAsync())[^1];
            File.AppendAllText(Path.Combine(lab.Here.Backups, oldest.Id, "admissions-placement.json"), " ");
        }),
        ("Places", "9. One location added on two computers", lab => ArrangePlacesAsync(lab, "Synthetic Kiosk", 1)),
        ("PlacesJoined", "10. The same, already connected", async lab =>
        {
            await ArrangePlacesAsync(lab, "Synthetic Kiosk", 1);
            await lab.Here.JoinAsync();
        }),
        ("LongNames", "11. Long names and many conflicts", async lab =>
        {
            await ArrangePlacesAsync(lab, "Synthetic Guest Services Annex at the North Gate, upper level, beside the First Aid entrance (seasonal)", 60);
            var other = lab.Others[0];
            for (var i = 0; i < 60; i++)
            {
                await lab.Here.SetAsync(Day.AddDays(i), PlacementField.Open("guest-services"), $"Synthetic Maximiliana Featherstonehaugh-Wintersmith {i + 1}");
                await other.SetAsync(Day.AddDays(i), PlacementField.Open("guest-services"), $"Synthetic Bartholomew Cholmondeley-Montgomery {i + 1}");
            }

            await other.FinishAsync();
            lab.FolderArrives(other);
            await lab.Here.JoinAsync();
        }),
        ("CopiedFolder", "12. A copied folder, and the original is gone", async lab =>
        {
            await ArrangeConflictsAsync(lab);
            var drive = Path.Combine(lab.Root, "Drive");
            var original = Path.Combine(Directory.CreateDirectory(drive).FullName, "Sync");
            Copy(lab.Here.Folder, original);
            var result = await lab.Here.Workflow.ConfirmAsync(await lab.Here.Workflow.CompareAsync(original));
            if (result.Status != PlacementSyncStatus.Completed)
            {
                throw new InvalidOperationException($"The scenario could not be prepared: {result.Status}.");
            }

            lab.Folder = Directory.CreateDirectory(Path.Combine(lab.Root, "Copy of the sync folder")).FullName;
            Copy(original, lab.Folder);
            Directory.Move(drive, drive + " (disconnected)");
        }),
        ("NoBackupReady", "13. Restore stopped, no usable backup, files belong together", lab => ArrangeNoBackupAsync(lab, "ready")),
        ("NoBackupMixed", "14. The same, files of different times", lab => ArrangeNoBackupAsync(lab, "mixed")),
        ("NoBackupDamaged", "15. The same, one file is damaged", lab => ArrangeNoBackupAsync(lab, "damaged")),
        ("RoleChanges", "16. Synthetic Kim's role changed on two computers (not exchanged yet)", async lab =>
        {
            var other = await lab.AddOtherAsync();
            await other.EditRosterAsync(r => r.Add("Synthetic Kim", AdmissionsRosterGroup.SupervisorAndAbove).Add("Synthetic Patel", AdmissionsRosterGroup.SupervisorAndAbove));
            await other.JoinAsync();
            lab.FolderArrives(other);
            await lab.Here.JoinAsync();
            await other.EditRosterAsync(r => r.Move(r.Find("Synthetic Kim")!.Id, AdmissionsRosterGroup.TeamLead));
            await other.FinishAsync();
            foreach (var group in new[] { AdmissionsRosterGroup.TeamLead, AdmissionsRosterGroup.SupervisorAndAbove }) // changed here too, and back
            {
                await lab.Here.EditRosterAsync(r => r.Move(r.Find("Synthetic Kim")!.Id, group));
                await lab.Here.FinishAsync();
            }
        }),
    ];

    /// <summary>Phase 43D4A: a restore stopped after one file, and what the backups hold is damaged.</summary>
    /// <param name="files">"ready": as before the restore. "mixed": the roster is from another time than the placements. "damaged": the rules can't be read.</param>
    private static async Task ArrangeNoBackupAsync(PlacementSyncLab lab, string files)
    {
        await ArrangeConflictsAsync(lab);
        await lab.Here.JoinAsync();
        string[] names = ["admissions-placement.json", "admissions-placement-rules.json", "admissions-roster.json"];
        var before = names.Select(n => Path.Combine(lab.Here.Local, n)).Where(File.Exists).ToDictionary(f => f, File.ReadAllBytes);
        lab.Here.InterruptNextRestore();
        await lab.Here.Workflow.RestoreAsync((await lab.Here.Workflow.ListBackupsAsync())[0].Id);
        lab.Here.Restart();
        if (files == "ready")
        {
            foreach (var (file, content) in before)
            {
                await File.WriteAllBytesAsync(file, content);
            }
        }
        else if (files == "mixed")
        {
            await lab.Here.EditRosterAsync(r => r.Add("Synthetic Other", AdmissionsRosterGroup.TeamLead));
        }
        else
        {
            await File.WriteAllTextAsync(Path.Combine(lab.Here.Local, names[1]), "{");
        }

        foreach (var file in Directory.GetFiles(lab.Here.Backups, "admissions-*.json", SearchOption.AllDirectories))
        {
            await File.WriteAllTextAsync(file, "{");
        }
    }

    /// <summary>The same place entered on two computers before they met: dates of their own, one date in common and contradictions on others.</summary>
    private static async Task ArrangePlacesAsync(PlacementSyncLab lab, string name, int contradictions)
    {
        var other = await lab.AddOtherAsync();
        var (mine, theirs) = (NewLocationId(), NewLocationId());
        await lab.Here.EditLocationsAsync(l => [.. l, new PlacementLocation(mine, name)]);
        await other.EditLocationsAsync(l => [.. l, new PlacementLocation(theirs, name)]);
        for (var i = 0; i < contradictions; i++)
        {
            await lab.Here.SetAsync(Day.AddDays(i), PlacementField.Open(mine), "Synthetic Kim");
            await other.SetAsync(Day.AddDays(i), PlacementField.Open(theirs), "Synthetic Rivera");
        }

        await lab.Here.SetAsync(Day, PlacementField.Close(mine), "Synthetic Hayes");
        await other.SetAsync(Day, PlacementField.Close(theirs), "Synthetic Hayes"); // the same in both
        await lab.Here.SetAsync(Day.AddDays(contradictions), PlacementField.Open(mine), "Synthetic Avery");
        await other.SetAsync(Day.AddDays(contradictions), PlacementField.Closed(theirs), PlacementDay.ClosedValue);
        await lab.Here.SetAsync(Day.AddDays(contradictions + 1), PlacementField.Open(mine), "Synthetic Patel");
        await other.SetAsync(Day.AddDays(contradictions + 2), PlacementField.Close(theirs), "Synthetic Morgan");
        await lab.Here.SetRuleAsync(mine, PlacementLocationRule.FollowsPark);
        await other.SetRuleAsync(theirs, PlacementLocationRule.ClosedUntilReopened);
        await other.JoinAsync();
        lab.FolderArrives(other);
    }

    public static async Task<PlacementSyncLab> CreateAsync(string scenario)
    {
        var lab = new PlacementSyncLab();
        await Scenarios.Single(s => s.Name == scenario).Arrange(lab);
        return lab;
    }

    private static async Task ArrangeConflictsAsync(PlacementSyncLab lab)
    {
        var (open, close) = (PlacementField.Open("guest-services"), PlacementField.Close("guest-services"));
        var other = await lab.AddOtherAsync();
        await other.FillAsync("Synthetic Rivera", "Synthetic Patel");
        await other.SetAsync(Day.AddDays(1), open, "Synthetic Hayes");
        await other.EditRosterAsync(r => r.Add("Synthetic Morgan", AdmissionsRosterGroup.TeamLead));
        await other.SetRuleAsync("waterpark-gate", PlacementLocationRule.FollowsPark);
        await other.EditLocationsAsync(l => [.. l, new PlacementLocation(NewLocationId(), "Synthetic Kiosk")]);
        await other.JoinAsync();
        await other.SetAsync(Day.AddDays(1), open, string.Empty); // cleared on purpose
        await other.SetAsync(Day.AddDays(2), PlacementField.Closed("toll-plaza"), PlacementDay.ClosedValue);
        await other.FinishAsync();

        await lab.Here.FillAsync("Synthetic Kim", "Synthetic Patel");
        await lab.Here.SetAsync(Day.AddDays(1), open, "Synthetic Avery");
        await lab.Here.SetAsync(Day.AddDays(2), PlacementField.Open("toll-plaza"), "Synthetic Avery");
        await lab.Here.SetAsync(Day.AddDays(7), close, "Synthetic Hayes");
        await lab.Here.EditRosterAsync(r => r.Add("Synthetic Morgan", AdmissionsRosterGroup.SupervisorAndAbove));
        await lab.Here.SetRuleAsync("waterpark-gate", PlacementLocationRule.ClosedUntilReopened);
        await lab.Here.EditLocationsAsync(l => [.. l, new PlacementLocation(NewLocationId(), "Synthetic Kiosk")]);
        lab.FolderArrives(other);
    }

    private static string NewLocationId() => $"custom-{Guid.NewGuid():N}";

    public async Task<LabComputer> AddOtherAsync()
    {
        var other = new LabComputer(Path.Combine(Root, $"Other computer {Others.Count + 1}"));
        Others.Add(other);
        await Task.CompletedTask;
        return other;
    }

    /// <summary>Everything in the other computer's copy of the folder, identity included, reaches this one.</summary>
    public void FolderArrives(LabComputer other) => Copy(other.Folder, Folder);

    /// <summary>The other computer saves a new name for the first date and synchronizes; its files arrive here.</summary>
    public async Task OtherComputerChangesAsync(string name)
    {
        var other = Others.Count > 0 ? Others[0] : await AddOtherAsync();
        if (!Directory.EnumerateFileSystemEntries(other.Folder).Any())
        {
            Copy(Folder, other.Folder);
        }

        await other.SetAsync(Day, PlacementField.Close("guest-services"), name);
        if ((await other.Workflow.LookAsync(other.Folder)).IsJoined)
        {
            await other.FinishAsync();
        }
        else
        {
            await other.JoinAsync();
        }

        FolderArrives(other);
    }

    /// <summary>What this computer published reaches the others, they synchronize, and their files come back.</summary>
    public async Task ExchangeAsync()
    {
        foreach (var other in Others)
        {
            Copy(Folder, other.Folder);
            await other.FinishAsync();
            FolderArrives(other);
        }

        await Here.FinishAsync(Folder);
    }

    /// <summary>Points this computer at a new, empty folder, or back at the first one.</summary>
    public void UseOtherFolder() => Folder = Folder == Here.Folder ? Directory.CreateDirectory(Path.Combine(Root, "Second folder")).FullName : Here.Folder;

    /// <summary>A file where the backup folder has to be: no backup can be made.</summary>
    public void BlockBackups(bool isBlocked)
    {
        var aside = Here.Backups + "-aside";
        if (isBlocked && !File.Exists(Here.Backups))
        {
            if (Directory.Exists(Here.Backups))
            {
                Directory.Move(Here.Backups, aside);
            }

            File.WriteAllText(Here.Backups, string.Empty);
        }
        else if (!isBlocked && File.Exists(Here.Backups))
        {
            File.Delete(Here.Backups);
            if (Directory.Exists(aside))
            {
                Directory.Move(aside, Here.Backups);
            }
        }
    }

    /// <summary>Hides the folder, as when the cloud program isn't running, or brings it back.</summary>
    public void HideFolder(bool isHidden)
    {
        var aside = Folder + " (away)";
        if (isHidden && Directory.Exists(Folder))
        {
            Directory.Move(Folder, aside);
        }
        else if (!isHidden && Directory.Exists(aside))
        {
            Directory.Move(aside, Folder);
        }
    }

    internal static void Copy(string from, string to)
    {
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".lock", StringComparison.Ordinal)))
        {
            var path = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(file, path, overwrite: true);
        }
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left for the system's own cleanup of the temporary folder.
        }
    }
}

internal sealed class LabComputer
{
    public LabComputer(string root)
    {
        Local = Directory.CreateDirectory(Path.Combine(root, "App data")).FullName;
        Folder = Directory.CreateDirectory(Path.Combine(root, "Cloud folder")).FullName;
        Restart();
    }

    public string Local { get; }

    public string Folder { get; }

    public string Backups => Path.Combine(Local, "placement-backups");

    /// <summary>What the ordinary Placement screen uses to notice and finish an interrupted restore.</summary>
    public PlacementRestoreRecovery Recovery => new(Path.Combine(Local, "placement-sync-state"), (startAgain, stop) => Workflow.FinishRestoreAsync(startAgain, stop));

    public FilePlacementStore Placement { get; private set; } = null!;

    public FilePlacementRulesStore Rules { get; private set; } = null!;

    public FileAdmissionsRosterStore Roster { get; private set; } = null!;

    public PlacementSyncWorkflow Workflow { get; private set; } = null!;

    public PlacementSyncRecordReader Records => new(Path.Combine(Local, "placement-sync-state"));

    /// <summary>New instances over the same files, as after closing and opening the app.</summary>
    public void Restart()
    {
        Roster = new FileAdmissionsRosterStore(Path.Combine(Local, "admissions-roster.json"), records: Records); // as the app makes them (43D4A)
        Placement = new FilePlacementStore(Path.Combine(Local, "admissions-placement.json"), roster: Roster);
        Rules = new FilePlacementRulesStore(Path.Combine(Local, "admissions-placement-rules.json"));
        Workflow = new PlacementSyncWorkflow(Placement, Rules, Roster, Local, Path.Combine(Local, "placement-sync-state"), Backups);
    }

    /// <summary>The next confirmation fails after the locations are written, as when a file is in use.</summary>
    public void InterruptNextConfirm() => StopOnce(Hidden(Workflow, "Engine")!, "LocationsWritten");

    public void InterruptNextRestore() => StopOnce(Workflow, "FileWritten");

    public async Task SetAsync(DateOnly date, PlacementField field, string value)
    {
        var saved = (await Placement.LoadDayAsync(date)).Value(field);
        await Placement.ApplyEditAsync(new PlacementDayEdit(date, [new PlacementFieldEdit(field, saved, value)]));
    }

    public async Task FillAsync(string open, string close)
    {
        await SetAsync(PlacementSyncLab.Day, PlacementField.Open("guest-services"), open);
        await SetAsync(PlacementSyncLab.Day, PlacementField.Close("guest-services"), close);
    }

    public async Task EditRosterAsync(Func<AdmissionsRoster, AdmissionsRoster> change)
    {
        var before = (await Roster.LoadAsync()).Roster;
        await Roster.ApplyEditAsync(AdmissionsRosterEdit.Between(before, change(before)));
    }

    public async Task EditLocationsAsync(Func<IReadOnlyList<PlacementLocation>, IReadOnlyList<PlacementLocation>> change)
    {
        var before = await Placement.LoadLocationsAsync();
        await Placement.ApplyLocationsEditAsync(new PlacementLocationsEdit(before, change(before)));
    }

    public async Task SetRuleAsync(string location, PlacementLocationRule rule) => await Rules.ApplyEditAsync(new PlacementRulesEdit(
        [new PlacementLocationRuleChange(location, (await Rules.LoadAsync()).Rules.For(location)?.Versions ?? [], rule, PlacementSyncLab.Day)]));

    public async Task JoinAsync(bool isInterrupted = false)
    {
        var result = await Workflow.ConfirmAsync(await Workflow.CompareAsync(Folder));
        if (result.Status != (isInterrupted ? PlacementSyncStatus.Interrupted : PlacementSyncStatus.Completed))
        {
            throw new InvalidOperationException($"The scenario could not be prepared: {result.Status}.");
        }
    }

    public async Task FinishAsync(string? folder = null)
    {
        var result = await Workflow.FinishAsync(folder ?? Folder);
        if (result.Status != PlacementSyncStatus.Completed)
        {
            throw new InvalidOperationException($"The simulated computer could not synchronize: {result.Status}.");
        }
    }

    /// <summary>Every entered name, for checking by eye.</summary>
    public async Task<IReadOnlyList<string>> ShowAsync()
    {
        var locations = await Placement.LoadLocationsAsync();
        var lines = new List<string>();
        for (var date = PlacementSyncLab.Day; date <= PlacementSyncLab.Day.AddDays(8); date = date.AddDays(1))
        {
            var day = await Placement.LoadDayAsync(date);
            foreach (var location in locations)
            {
                var (open, close) = (day.Value(PlacementField.Open(location.Id)), day.Value(PlacementField.Close(location.Id)));
                var parts = new[] { day.Value(PlacementField.Closed(location.Id)).Length > 0 ? "Closed" : null, open.Length > 0 ? "Opening " + open : null, close.Length > 0 ? "Closing " + close : null }.OfType<string>().ToArray();
                if (parts.Length > 0)
                {
                    lines.Add($"{date:MMM d} · {location.Name}: {string.Join(", ", parts)}");
                }
            }
        }

        lines.AddRange((await Roster.LoadAsync()).Roster.Members.Select(m => $"Roster: {m.DisplayName} ({m.Group}, {(m.IsActive ? "active" : "inactive")})"));
        return lines;
    }

    // The engine's test hooks are internal; this stays out of the app's assemblies.
    private static object? Hidden(object from, string name) => from.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(from);

    private static void StopOnce(object target, string step)
    {
        var property = target.GetType().GetProperty("At", BindingFlags.Instance | BindingFlags.NonPublic)!;
        property.SetValue(target, (Action<string>)(at =>
        {
            if (at == step)
            {
                property.SetValue(target, null);
                throw new IOException("stopped by the simulation");
            }
        }));
    }
}
