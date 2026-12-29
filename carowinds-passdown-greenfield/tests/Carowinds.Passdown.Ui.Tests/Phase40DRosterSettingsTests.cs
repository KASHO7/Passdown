using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Desktop.Views;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>Phase 40D (owner-approved 2026-12-11): Settings → Admissions Roster. Synthetic names only.</summary>
public sealed class Phase40DRosterSettingsTests
{
    private sealed class MemoryRosterStore(AdmissionsRoster? initial = null, bool readable = true) : IAdmissionsRosterStore
    {
        public AdmissionsRoster Saved { get; private set; } = initial ?? AdmissionsRoster.Empty;

        public int Loads { get; private set; }

        public int Saves { get; private set; }

        public bool FailSaves { get; set; }

        public Task<AdmissionsRosterLoadResult> LoadAsync(CancellationToken cancellationToken = default)
        {
            Loads++;
            return Task.FromResult(new AdmissionsRosterLoadResult(readable ? Saved : AdmissionsRoster.Empty, readable, Existed: true));
        }

        public Task<AdmissionsRosterEditResult> ApplyEditAsync(AdmissionsRosterEdit edit, CancellationToken cancellationToken = default)
        {
            if (FailSaves)
            {
                throw new IOException("disk full");
            }

            Saves++;
            var result = edit.ApplyTo(Saved);
            Saved = result.Roster;
            return Task.FromResult(result);
        }
    }

    private static AdmissionsRoster Seed() => AdmissionsRoster.Empty
        .Add("Synthetic Rivera", AdmissionsRosterGroup.SupervisorAndAbove)
        .Add("Synthetic Kim", AdmissionsRosterGroup.TeamLead)
        .Add("Synthetic Lopez", AdmissionsRosterGroup.TeamLead);

    private static async Task<(AdmissionsRosterSettingsViewModel Vm, MemoryRosterStore Store, AdmissionsRosterState State)> CreateAsync(
        AdmissionsRoster? initial = null, bool readable = true)
    {
        var store = new MemoryRosterStore(initial, readable);
        var state = new AdmissionsRosterState(store);
        var vm = new AdmissionsRosterSettingsViewModel(state);
        await vm.PendingLoad;
        return (vm, store, state);
    }

    [Fact]
    public async Task Load_ShowsBothGroupsAndCounts_FromOneRead()
    {
        var (vm, store, _) = await CreateAsync(Seed());

        Assert.Equal(["Synthetic Rivera"], vm.Supervisors.Select(m => m.Name));
        Assert.Equal(["Synthetic Kim", "Synthetic Lopez"], vm.TeamLeads.Select(m => m.Name));
        Assert.Equal("Supervisor & Above (1)", vm.SupervisorsHeader);
        Assert.Equal("Team Leads (2)", vm.TeamLeadsHeader);
        Assert.Equal(1, store.Loads);
    }

    [Fact]
    public async Task Add_SavesToTheChosenGroup_AndClearsTheField()
    {
        var (vm, store, state) = await CreateAsync();
        var changed = 0;
        state.Changed += (_, _) => changed++;

        vm.NewName = "  Synthetic   Patel ";
        vm.IsNewSupervisor = true;
        await vm.AddCommand.ExecuteAsync(null);

        Assert.Equal("Synthetic Patel", Assert.Single(store.Saved.Members).DisplayName);
        Assert.True(store.Saved.Members[0].IsSupervisor);
        Assert.Equal(["Synthetic Patel"], vm.Supervisors.Select(m => m.Name));
        Assert.Equal(string.Empty, vm.NewName);
        Assert.Equal(1, changed);
    }

    [Fact]
    public async Task Add_Duplicate_ShowsWhy_AndSavesNothing()
    {
        var (vm, store, _) = await CreateAsync(Seed());

        vm.NewName = "synthetic KIM";
        await vm.AddCommand.ExecuteAsync(null);

        Assert.Contains("already on the roster", vm.AddError, StringComparison.Ordinal);
        Assert.Equal(0, store.Saves);
        Assert.Equal("synthetic KIM", vm.NewName);
    }

    [Fact]
    public async Task Bulk_PreviewsThenAddsOnlyNewNames()
    {
        var (vm, store, _) = await CreateAsync(Seed());

        vm.OpenBulkCommand.Execute(null);
        vm.IsBulkTeamLead = true;
        vm.BulkText = "Synthetic Evans\nsynthetic rivera\nSynthetic Evans\nSynthetic Foster\n";
        Assert.False(vm.SaveBulkCommand.CanExecute(null)); // nothing until the list is checked
        vm.PreviewBulkCommand.Execute(null);

        Assert.Equal(4, vm.BulkLines.Count);
        Assert.Equal(2, vm.BulkAddCount);
        Assert.Equal("Add 2 people to Team Leads", vm.SaveBulkText);
        Assert.Contains("1 already on the roster", vm.BulkSummary, StringComparison.Ordinal);
        Assert.Equal(0, store.Saves);

        await vm.SaveBulkCommand.ExecuteAsync(null);

        Assert.Equal(5, store.Saved.Members.Count);
        Assert.False(vm.IsBulkOpen);
        Assert.Equal(AdmissionsRosterGroup.TeamLead, store.Saved.Find("Synthetic Foster")!.Group);
        Assert.Equal(AdmissionsRosterGroup.SupervisorAndAbove, store.Saved.Find("Synthetic Rivera")!.Group); // unchanged
    }

    [Fact]
    public async Task EditingThePastedText_DiscardsThePreview()
    {
        var (vm, _, _) = await CreateAsync();
        vm.OpenBulkCommand.Execute(null);
        vm.BulkText = "Synthetic Evans";
        vm.PreviewBulkCommand.Execute(null);
        Assert.Equal(1, vm.BulkAddCount);

        vm.BulkText = "Synthetic Evans\nSynthetic Foster";

        Assert.Empty(vm.BulkLines);
        Assert.False(vm.SaveBulkCommand.CanExecute(null));
    }

    [Fact]
    public async Task Deactivate_HidesUntilShowInactive_AndReactivateRestores()
    {
        var (vm, store, _) = await CreateAsync(Seed());

        await vm.TeamLeads.Single(m => m.Name == "Synthetic Kim").ToggleActiveCommand.ExecuteAsync(null);

        Assert.False(store.Saved.Find("Synthetic Kim")!.IsActive);
        Assert.Equal(["Synthetic Lopez"], vm.TeamLeads.Select(m => m.Name));
        Assert.Contains("1 inactive", vm.SummaryText, StringComparison.Ordinal);

        vm.ShowInactive = true;
        var kim = vm.TeamLeads.Single(m => m.Name == "Synthetic Kim");
        Assert.True(kim.IsInactive);
        Assert.Equal("Reactivate", kim.ActiveText);

        await kim.ToggleActiveCommand.ExecuteAsync(null);
        Assert.True(store.Saved.Find("Synthetic Kim")!.IsActive);
    }

    [Fact]
    public async Task Promote_MovesToSupervisors()
    {
        var (vm, store, _) = await CreateAsync(Seed());
        var lopez = vm.TeamLeads.Single(m => m.Name == "Synthetic Lopez");
        Assert.Equal("Promote to Supervisor & Above", lopez.MoveText);

        await lopez.MoveCommand.ExecuteAsync(null);

        Assert.True(store.Saved.Find("Synthetic Lopez")!.IsSupervisor);
        Assert.Contains("Synthetic Lopez", vm.Supervisors.Select(m => m.Name));
    }

    [Fact]
    public async Task Rename_RejectsAnotherMembersName_AndAcceptsANewOne()
    {
        var (vm, store, _) = await CreateAsync(Seed());
        var kim = vm.TeamLeads.Single(m => m.Name == "Synthetic Kim");
        var id = kim.Id;

        kim.StartRenameCommand.Execute(null);
        kim.EditName = "Synthetic Rivera";
        await kim.SaveRenameCommand.ExecuteAsync(null);
        Assert.Contains("already on the roster", kim.EditError, StringComparison.Ordinal);
        Assert.Equal(0, store.Saves);

        kim.EditName = "Synthetic Kim B";
        await kim.SaveRenameCommand.ExecuteAsync(null);
        Assert.Equal("Synthetic Kim B", store.Saved.FindById(id)!.DisplayName);
    }

    [Fact]
    public async Task Search_FiltersBothGroups()
    {
        var (vm, _, _) = await CreateAsync(Seed());

        vm.SearchText = "lop";

        Assert.Empty(vm.Supervisors);
        Assert.Equal(["Synthetic Lopez"], vm.TeamLeads.Select(m => m.Name));
        Assert.True(vm.HasNoSupervisorsShown);
    }

    [Fact]
    public async Task FailedSave_ChangesNothing_AndSaysSo()
    {
        var (vm, store, state) = await CreateAsync(Seed());
        store.FailSaves = true;

        vm.NewName = "Synthetic Evans";
        await vm.AddCommand.ExecuteAsync(null);

        Assert.Equal(AdmissionsRosterSettingsViewModel.SaveFailedMessage, vm.Message);
        Assert.True(vm.MessageIsError);
        Assert.Null(state.Current.Find("Synthetic Evans"));
        Assert.Equal("Synthetic Evans", vm.NewName);
    }

    [Fact]
    public async Task UnreadableFile_IsReadOnly_AndNeverSaved()
    {
        var (vm, store, _) = await CreateAsync(Seed(), readable: false);

        Assert.False(vm.CanEdit);
        Assert.Equal(AdmissionsRosterSettingsViewModel.UnreadableMessage, vm.Message);
        vm.NewName = "Synthetic Evans";
        await vm.AddCommand.ExecuteAsync(null);
        Assert.Equal(0, store.Saves);
    }

    [Fact]
    public void SettingsView_HasTheRosterSectionAndNavEntry()
    {
        var settings = new PersonalSyncSettingsViewModel(new FakePersonalSyncSettingsService(), new FakeSyncFolderPicker(),
            new FakePersonalSyncConflictResolutionService(), new FakePersonalSyncCoordinator());
        var view = new PersonalSyncSettingsView { DataContext = settings };

        Assert.NotNull(view.FindControl<Border>("AdmissionsRosterSection"));
        var nav = view.GetLogicalDescendants().OfType<Button>().Single(b => Equals(b.Tag, "AdmissionsRosterSection"));
        Assert.Equal("Go to Admissions Roster settings", AutomationProperties.GetName(nav));
        Assert.NotNull(settings.AdmissionsRoster);
    }

    [Fact]
    public void RosterMarkup_NeverOffersImportFromHistory() =>
        Assert.DoesNotContain("history", File.ReadAllText(MarkupFiles.Find("src/Carowinds.Passdown.Desktop/Views/PersonalSyncSettingsView.axaml"))
            .Split("AdmissionsRosterSection")[1].Split("CalendarDisplaySection")[0], StringComparison.OrdinalIgnoreCase);
}
