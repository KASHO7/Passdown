using System.Reflection;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Desktop;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Infrastructure;
using Carowinds.Passdown.Infrastructure.Logging;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Carowinds.Passdown.Infrastructure.Updates;
using Carowinds.Passdown.Ui.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;

namespace Carowinds.Passdown.Ui.Tests.PersonalSync;

/// <summary>Settings shows what is stored: the user's latest choice, also when an earlier reading arrives late or storing fails.</summary>
public class SyncSettingsChoiceTests
{
    [Fact]
    public async Task AnEarlierReadingThatArrivesLate_DoesNotShowTheOldChoice()
    {
        var service = new HeldService();
        var settings = Create(service);
        service.Held[0].SetResult(Snapshot(true));
        settings.ShowCurrentConflicts();
        var late = service.Held[1]; // read while sync was on, not delivered yet
        settings.PersonalSyncEnabled = false;
        await settings.PendingLoad;
        late.SetResult(Snapshot(true));
        await settings.PendingConflictRefresh;

        Assert.False(service.Stored);
        Assert.False(settings.PersonalSyncEnabled);
        Assert.Equal(PersonalSyncStatus.Off, settings.Status);
    }

    [Fact]
    public async Task OffAndOnAgain_ShowsTheLastChoice()
    {
        var service = new HeldService { HoldChanges = true };
        var settings = Create(service);
        service.Held[0].SetResult(Snapshot(true));
        settings.PersonalSyncEnabled = false;
        settings.PersonalSyncEnabled = true;
        service.Held[1].SetResult(Snapshot(false));
        await Task.Yield();
        Assert.True(settings.PersonalSyncEnabled);
        service.Held[2].SetResult(Snapshot(true));
        await settings.PendingLoad;
        Assert.True(settings.PersonalSyncEnabled);
    }

    [Fact]
    public async Task AChoiceThatCannotBeStored_IsTakenBackOnScreen_AndExplained()
    {
        var service = new HeldService { Fails = true };
        var settings = Create(service);
        service.Held[0].SetResult(Snapshot(true));
        service.HoldLoads = false;
        settings.PersonalSyncEnabled = false;
        await settings.PendingLoad;

        Assert.True(settings.PersonalSyncEnabled);
        Assert.Contains("could not be switched off", settings.SyncResultSummary, StringComparison.Ordinal);

        service.Fails = false;
        settings.PersonalSyncEnabled = false;
        await settings.PendingLoad;
        Assert.False(settings.PersonalSyncEnabled);
        Assert.Null(settings.SyncResultSummary); // the message must not outlive the failure
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFailureAfterStoring_IsNotCalledAFailureToStore(bool canBeReadAgain)
    {
        var service = new HeldService { Fails = true, FailsAfterStoring = true };
        var settings = Create(service);
        service.Held[0].SetResult(Snapshot(true));
        service.HoldLoads = false;
        service.LoadFails = !canBeReadAgain;
        settings.PersonalSyncEnabled = false;
        await settings.PendingLoad;

        Assert.False(settings.PersonalSyncEnabled);
        if (canBeReadAgain)
        {
            Assert.Null(settings.SyncResultSummary);
        }
        else
        {
            Assert.Contains("not certain", settings.SyncResultSummary, StringComparison.Ordinal);
            service.LoadFails = false;
            settings.ShowCurrentConflicts(); // Settings is opened again
            await settings.PendingConflictRefresh;
            Assert.False(settings.PersonalSyncEnabled);
            Assert.Null(settings.SyncResultSummary);
        }
    }

    [Fact]
    public async Task AChoiceMadeInAnotherWindow_IsShownWhenSettingsIsOpened()
    {
        var service = new HeldService { HoldLoads = false };
        var settings = Create(service);
        await settings.PendingLoad;
        service.Stored = false;
        settings.ShowCurrentConflicts();
        await settings.PendingConflictRefresh;
        Assert.False(settings.PersonalSyncEnabled);
    }

    /// <summary>In the app all three parties take turns at the same gate; with one each, a change could not wait for a running transfer.</summary>
    [Fact]
    public void TheAppUsesOneGate()
    {
        var provider = App.BuildServiceProvider();
        var gate = provider.GetRequiredService<SyncTransferGate>();
        foreach (var user in new object[]
        {
            provider.GetRequiredService<IPersonalSyncService>(), provider.GetRequiredService<IPersonalSyncSettingsService>(),
            provider.GetRequiredService<IPersonalSyncConflictResolutionService>(),
        })
        {
            var fields = user.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic).Where(field => field.FieldType == typeof(SyncTransferGate)).ToList();
            Assert.NotEmpty(fields);
            Assert.All(fields, field => Assert.Same(gate, field.GetValue(user)));
        }
    }

    /// <summary>Every place the app keeps something by default lies in the folder of the tests, so no test can reach the user's own data unnoticed.</summary>
    [Fact]
    public void EveryDefaultPath_LiesInTheFolderOfTheTests()
    {
        var paths = new[] { typeof(AppPaths).Assembly, typeof(App).Assembly }.SelectMany(assembly => assembly.GetTypes())
            .SelectMany(type => type.GetProperties(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            .Where(property => property.PropertyType == typeof(string) && property.Name is "DefaultPath" or "DefaultRoot" or "DefaultDirectory" or "LocalApplicationDataDirectory")
            .Select(property => (Name: $"{property.DeclaringType!.Name}.{property.Name}", Path: (string)property.GetValue(null)!))
            .Append((Name: "log files", Path: new FileLoggerOptions().LogDirectory))
            .Append((Name: "updates", Path: UpdatePaths.Default.Root))
            .ToList();

        Assert.True(paths.Count >= 20, $"only {paths.Count} found");
        Assert.All(paths, path => Assert.True(path.Path.StartsWith(TestStorage.Root + Path.DirectorySeparatorChar, StringComparison.Ordinal), path.Name));
    }

    private static PersonalSyncSettingsViewModel Create(IPersonalSyncSettingsService service) =>
        new(service, new FakeSyncFolderPicker(), new FakePersonalSyncConflictResolutionService(), new FakePersonalSyncCoordinator());

    private static PersonalSyncSettingsSnapshot Snapshot(bool on) =>
        new(on, "/synthetic", on ? PersonalSyncStatus.Ready : PersonalSyncStatus.Off, null, [], Guid.Empty);

    private sealed class HeldService : IPersonalSyncSettingsService
    {
        public List<TaskCompletionSource<PersonalSyncSettingsSnapshot>> Held { get; } = [];
        public bool Stored { get; set; } = true;
        public bool HoldLoads { get; set; } = true;
        public bool HoldChanges { get; init; }
        public bool Fails { get; set; }
        public bool FailsAfterStoring { get; init; }
        public bool LoadFails { get; set; }

        public Task<PersonalSyncSettingsSnapshot> LoadAsync(CancellationToken cancellationToken = default) =>
            LoadFails ? Task.FromException<PersonalSyncSettingsSnapshot>(new IOException("synthetic")) : HoldLoads ? Hold() : Task.FromResult(Snapshot(Stored));

        public Task<PersonalSyncSettingsSnapshot> SetEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
        {
            if (Fails)
            {
                Stored = FailsAfterStoring ? enabled : Stored;
                return Task.FromException<PersonalSyncSettingsSnapshot>(new IOException("synthetic"));
            }

            Stored = enabled;
            return HoldChanges ? Hold() : Task.FromResult(Snapshot(enabled));
        }

        public Task<PersonalSyncSettingsSnapshot> SetSyncRootAsync(string syncRootPath, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<PersonalSyncSettingsSnapshot> RestoreIdentityAsync(string syncRootPath, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<PersonalSyncSettingsSnapshot> DecideIdentityAsync(string syncRootPath, Guid foundSyncSpaceId, bool isSameFolder, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        private Task<PersonalSyncSettingsSnapshot> Hold()
        {
            Held.Add(new TaskCompletionSource<PersonalSyncSettingsSnapshot>());
            return Held[^1].Task;
        }
    }
}
