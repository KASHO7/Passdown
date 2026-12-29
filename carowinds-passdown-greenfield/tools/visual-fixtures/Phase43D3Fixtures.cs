using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.Threading;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Desktop.Views;
using Carowinds.Passdown.Ui.Tests.TestSupport;

/// <summary>
/// Phase 43D3: the Placement comparison, review and restore screens over the real services and the simulated computers of
/// <see cref="PlacementSyncLab"/>. These views are not part of the app's window, so they have their own list. Run with the filter
/// "P43D3"; everything else about the arguments is the same.
/// </summary>
internal static class Phase43D3Fixtures
{
    private static readonly (string Name, string Scenario, Func<PlacementSyncLab, PlacementSyncViewModel, Task> Arrange)[] Shots =
    [
        ("P43D3-Preview-EmptyFolder", "Empty", (_, _) => Task.CompletedTask),
        ("P43D3-Preview-NoConflicts", "NoConflicts", (_, vm) => { vm.ShowsDetails = true; return Task.CompletedTask; }),
        ("P43D3-Preview-Conflicts", "Conflicts", (_, _) => Task.CompletedTask),
        ("P43D3-Stale", "Conflicts", async (lab, vm) => { await lab.OtherComputerChangesAsync("Synthetic Newer"); await vm.ConfirmCommand.ExecuteAsync(null); }),
        ("P43D3-BackupFailed", "Conflicts", async (lab, vm) => { lab.BlockBackups(true); await vm.ConfirmCommand.ExecuteAsync(null); }),
        ("P43D3-FolderUnavailable", "Conflicts", async (lab, vm) => { lab.HideFolder(true); await vm.LoadCommand.ExecuteAsync(null); }),
        ("P43D3-Review-Assignment", "Conflicts", (_, vm) => OpenAsync(vm, i => i.Text.Date?.Contains("October 17") == true)),
        ("P43D3-Review-Cleared", "Conflicts", (_, vm) => OpenAsync(vm, i => i.Text.Date?.Contains("October 18") == true)),
        ("P43D3-Review-ClosedAndNames", "Joined", (_, vm) => OpenAsync(vm, i => i.Conflict.Kind == PlacementSyncConflictKind.ClosedAndNames)),
        ("P43D3-Review-ThreeComputers", "ThreeComputers", (_, vm) => OpenAsync(vm, _ => true)),
        ("P43D3-Review-SameName", "Joined", async (_, vm) => { await OpenAsync(vm, i => i.Text.Group == PlacementSyncGroup.Roster); vm.Review!.Current!.Choices[0].IsSelected = true; vm.Review.Current.NewName = "Synthetic Morgan"; }),
        ("P43D3-Review-Rule", "Joined", (_, vm) => OpenAsync(vm, i => i.Text.Field == "Operating rule")),
        ("P43D3-Review-AllSettled", "Joined", async (_, vm) =>
        {
            await vm.ReviewCommand.ExecuteAsync(null);
            for (var i = 0; i < 20 && !vm.Review!.IsAllSettled; i++)
            {
                vm.Review.Current = vm.Review.Items.First(x => x.IsOpen);
                vm.Review.Current.NewName = vm.Review.Current.Text.Group == PlacementSyncGroup.Roster ? "Synthetic Morgan B" : string.Empty;
                vm.Review.Current.Choices[0].IsSelected = true;
                await vm.Review.UseSelectedCommand.ExecuteAsync(null);
            }
        }),
        ("P43D3-Connected", "Joined", (_, _) => Task.CompletedTask),
        ("P43D3-Interrupted", "Interrupted", (_, _) => Task.CompletedTask),
        ("P43D3-InterruptedRestore", "InterruptedRestore", (_, _) => Task.CompletedTask),
        ("P43D3-Backups", "Backups", (_, vm) => vm.ShowBackupsCommand.ExecuteAsync(null)),
        ("P43D3-RestoreQuestion", "Backups", async (_, vm) => { await vm.ShowBackupsCommand.ExecuteAsync(null); vm.ChooseBackupCommand.Execute(vm.Backups[0]); }),

        // Phase 43D3A
        ("P43D3A-SamePlaces-Separate", "Places", (_, _) => Task.CompletedTask),
        ("P43D3A-Combine-Nothing", "PlacesJoined", (_, vm) => { vm.ReviewCombineCommand.Execute(vm.SamePlaces[0]); return Task.CompletedTask; }),
        ("P43D3A-Combine-One", "PlacesJoined", (_, vm) => { vm.ReviewCombineCommand.Execute(vm.SamePlaces[0]); vm.SamePlaces[0].IsOne = true; return Task.CompletedTask; }),
        ("P43D3A-Combine-LongNames", "LongNames", (_, vm) => { vm.ReviewCombineCommand.Execute(vm.SamePlaces[0]); return Task.CompletedTask; }),
        ("P43D3A-Combine-Chosen", "Places", async (_, vm) => { var p = vm.SamePlaces[0]; vm.ReviewCombineCommand.Execute(p); p.IsOne = true; await vm.SaveCombineCommand.ExecuteAsync(null); }),
        ("P43D3A-Review-RosterDuplicate", "Joined", (_, vm) => OpenAsync(vm, i => i.Text.Group == PlacementSyncGroup.Roster)),
        ("P43D3A-Review-LongNames", "LongNames", async (_, vm) =>
        {
            vm.ReviewCombineCommand.Execute(vm.SamePlaces[0]);
            vm.SamePlaces[0].IsOne = true;
            await vm.SaveCombineCommand.ExecuteAsync(null);
            await OpenAsync(vm, i => i.Text.Title.Contains("Annex") && i.Text.Date?.Contains("October 29") == true);
        }),
        ("P43D3A-CopiedFolder", "CopiedFolder", (_, _) => Task.CompletedTask),
        ("P43D3A-Details-Hidden", "NoConflicts", (_, _) => Task.CompletedTask),
        ("P43D3A-Details-Shown", "NoConflicts", (_, vm) => { vm.ShowsDetails = true; return Task.CompletedTask; }),
        ("P43D3A-Settled", "Joined", async (_, vm) =>
        {
            await vm.ReviewCommand.ExecuteAsync(null);
            var item = vm.Review!.Items.First(i => i.Text.Group != PlacementSyncGroup.Roster);
            vm.Review.Current = item;
            item.Choices[0].IsSelected = true;
            await vm.Review.UseSelectedCommand.ExecuteAsync(null);
            vm.Review.Current = item;
        }),
        ("P43D3A-Backups", "Backups", (_, vm) => vm.ShowBackupsCommand.ExecuteAsync(null)),
        ("P43D3A-Placement-UnfinishedRestore", "InterruptedRestore", (_, _) => Task.CompletedTask),
        ("P43D3A-Placement-NewerChanges", "InterruptedRestore", async (lab, _) => await lab.Here.SetAsync(PlacementSyncLab.Day.AddDays(3), Carowinds.Passdown.Application.Placement.PlacementField.Open("sales"), "Synthetic Newer")),
    ];

    private static async Task OpenAsync(PlacementSyncViewModel vm, Func<PlacementSyncConflictViewModel, bool> which)
    {
        await vm.ReviewCommand.ExecuteAsync(null);
        vm.Review!.Current = vm.Review.Items.First(which);
    }

    public static int Run(string filter, (int W, int H)[] sizes, CaptureBudget budget, Action<Window, string> shot)
    {
        var shots = Shots.Where(s => s.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
        var planned = shots.Length * sizes.Length * 2;
        if (planned > budget.MaxCaptures)
        {
            Console.Error.WriteLine(budget.TooManyCapturesMessage(planned));
            return 2;
        }

        SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext());
        var taken = 0;
        foreach (var (w, h) in sizes)
        {
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                foreach (var (name, scenario, arrange) in shots)
                {
                    if (budget.IsWorkingSetExceeded(out var megabytes))
                    {
                        Console.Error.WriteLine(budget.WorkingSetExceededMessage(megabytes, taken, planned));
                        return 3;
                    }

                    Avalonia.Application.Current!.RequestedThemeVariant = theme;
                    using var lab = Wait(PlacementSyncLab.CreateAsync(scenario));
                    var vm = new PlacementSyncViewModel(lab.Here.Workflow, lab.Folder);
                    var window = new Window { Width = w, Height = h, Content = name.StartsWith("P43D3A-Placement", StringComparison.Ordinal) ? null : new PlacementSyncView { DataContext = vm } };
                    window.Bind(Window.BackgroundProperty, window.GetResourceObservable("PassdownAppBackgroundBrush"));
                    window.Show();
                    Wait(vm.LoadCommand.ExecuteAsync(null));
                    Wait(arrange(lab, vm));
                    if (window.Content is null) // the ordinary Placement screen, over the same files
                    {
                        var placement = new PlacementViewModel(lab.Here.Placement, null, null, null, null, () => PlacementSyncLab.Day, rulesStore: lab.Here.Rules, restore: lab.Here.Recovery);
                        window.Content = new PlacementView { DataContext = placement };
                        Wait(placement.ActivateAsync());
                        if (name.EndsWith("NewerChanges", StringComparison.Ordinal))
                        {
                            Wait(placement.FinishRestoreCommand.ExecuteAsync(null));
                        }
                    }

                    Settle();
                    shot(window, $"{name}-{theme}-{w}x{h}");
                    taken++;
                    window.Close();
                    Settle();
                }
            }
        }

        Console.WriteLine($"{taken} captures");
        return 0;
    }

    private static void Settle()
    {
        for (var i = 0; i < 25; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
    }

    private static T Wait<T>(Task<T> task)
    {
        Wait((Task)task);
        return task.Result;
    }

    private static void Wait(Task task)
    {
        for (var i = 0; i < 3000 && !task.IsCompleted; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }

        task.WaitAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
    }
}
