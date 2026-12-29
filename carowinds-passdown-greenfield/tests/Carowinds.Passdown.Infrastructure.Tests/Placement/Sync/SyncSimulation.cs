using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Carowinds.Passdown.Infrastructure.Placement;

namespace Carowinds.Passdown.Infrastructure.Tests.Placement.Sync;

/// <summary>
/// Phase 43D2B: simulated computers. Each has its own local data and its <b>own copy</b> of the cloud folder; nothing moves between the
/// copies until a test delivers it — unlike a shared folder, which hides late delivery. Real stores, real engine, real files; synthetic
/// names; no cloud service.
/// </summary>
internal sealed class SyncSimulation : IDisposable
{
    public static readonly DateOnly Day = new(2026, 10, 17);

    private readonly string _root = Directory.CreateTempSubdirectory("placement-sync-").FullName;
    private readonly List<SimulatedComputer> _computers = [];

    public SimulatedComputer Add(string name)
    {
        var computer = new SimulatedComputer(Path.Combine(_root, name));
        _computers.Add(computer);
        return computer;
    }

    /// <summary>Everything every computer published reaches every other one.</summary>
    public void DeliverAll()
    {
        foreach (var from in _computers)
        {
            foreach (var to in _computers.Where(c => c != from))
            {
                Deliver(from, to);
            }
        }
    }

    /// <summary>What <paramref name="from"/>'s copy of the folder has in its own subfolder (or as it was in <paramref name="earlier"/>) reaches <paramref name="to"/>.</summary>
    public static void Deliver(SimulatedComputer from, SimulatedComputer to, IReadOnlyDictionary<string, string>? earlier = null)
    {
        foreach (var (name, text) in earlier ?? from.Outbox())
        {
            var path = Path.Combine(to.Exchange, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
    }

    /// <summary>Passes and deliveries until nothing changes any more; fails when that never happens.</summary>
    public async Task SettleAsync(params SimulatedComputer[] order)
    {
        order = order.Length > 0 ? order : [.. _computers];
        for (var round = 0; round < 12; round++)
        {
            var busy = false;
            foreach (var computer in order)
            {
                var result = await computer.SyncAsync();
                Assert.Equal(PlacementSyncStatus.Completed, result.Status);
                busy |= result.LocalEdits + result.Received + result.Published > 0;
                DeliverAll();
            }

            if (!busy)
            {
                return;
            }
        }

        Assert.Fail("The computers never settled.");
    }

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
    }
}

internal sealed class SimulatedComputer : IPlacementSyncPendingEntries
{
    private readonly string? _folder;

    public SimulatedComputer(string root)
    {
        Root = root;
        Directory.CreateDirectory(Local);
        Directory.CreateDirectory(Folder);
        Restart();
    }

    public string Root { get; }

    public string Local => Path.Combine(Root, "local");

    /// <summary>Its own copy of the cloud folder, unless a test gives it another one.</summary>
    public string Folder { get => _folder ?? Path.Combine(Root, "cloud"); init => _folder = value; }

    public string State => Path.Combine(Local, "placement-sync-state");

    public string Exchange => SyncPathService.GetAdmissionsPlacementDirectoryPath(Folder);

    public FilePlacementStore Placement { get; private set; } = null!;

    public FilePlacementRulesStore Rules { get; private set; } = null!;

    public FileAdmissionsRosterStore Roster { get; private set; } = null!;

    public PlacementSyncEngine Engine { get; private set; } = null!;

    public List<(DateOnly Date, PlacementField Field)> Typing { get; } = [];

    public IReadOnlyCollection<(DateOnly Date, PlacementField Field)> Current => Typing;

    public string Id => PlacementSyncStateFormat.Read(File.ReadAllText(Path.Combine(State, "computer.json"))).State!.Computer;

    /// <summary>New instances over the same files: nothing in memory survives.</summary>
    public void Restart()
    {
        Roster = new FileAdmissionsRosterStore(Path.Combine(Local, "admissions-roster.json"), records: new PlacementSyncRecordReader(State));
        Placement = new FilePlacementStore(Path.Combine(Local, "admissions-placement.json"), roster: Roster); // as the app makes them (43D4A)
        Rules = new FilePlacementRulesStore(Path.Combine(Local, "admissions-placement-rules.json"));
        Engine = new PlacementSyncEngine(Placement, Rules, Roster, Local, State, this);
    }

    public Dictionary<string, string> Outbox() => File.Exists(Path.Combine(State, "computer.json")) && Directory.Exists(Path.Combine(Exchange, Id))
        ? Directory.GetFiles(Path.Combine(Exchange, Id), "*.json").ToDictionary(f => $"{Id}/{Path.GetFileName(f)}", File.ReadAllText)
        : [];

    public async Task<PlacementSyncPassResult> JoinAsync(bool samePlaces = false)
    {
        var compared = await Engine.CompareAsync(Folder);
        Assert.Equal(PlacementSyncStatus.Completed, compared.Status);
        var result = await Engine.JoinAsync(Folder, compared.Comparison!.Token, samePlaces ? [.. compared.Comparison.SamePlaces.Select(p => p.Pair)] : null);
        Assert.Equal(PlacementSyncStatus.Completed, result.Status);
        return result;
    }

    public Task<PlacementSyncPassResult> SyncAsync(string? confirmed = null) => Engine.SyncAsync(Folder, confirmed);

    public async Task SetAsync(DateOnly date, PlacementField field, string value)
    {
        var saved = (await Placement.LoadDayAsync(date)).Value(field);
        var result = await Placement.ApplyEditAsync(new PlacementDayEdit(date, [new PlacementFieldEdit(field, saved, value)]));
        Assert.Empty(result.Conflicts);
    }

    public async Task<string> GetAsync(DateOnly date, PlacementField field) => (await Placement.LoadDayAsync(date)).Value(field);

    public async Task EditRosterAsync(Func<AdmissionsRoster, AdmissionsRoster> change)
    {
        var before = (await Roster.LoadAsync()).Roster;
        Assert.Empty((await Roster.ApplyEditAsync(AdmissionsRosterEdit.Between(before, change(before)))).Conflicts);
    }

    public async Task EditLocationsAsync(Func<IReadOnlyList<PlacementLocation>, IReadOnlyList<PlacementLocation>> change)
    {
        var before = await Placement.LoadLocationsAsync();
        Assert.Empty((await Placement.ApplyLocationsEditAsync(new PlacementLocationsEdit(before, change(before)))).Conflicts);
    }

    public async Task EditRulesAsync(params PlacementRuleChange[] changes) => Assert.Empty((await Rules.ApplyEditAsync(new PlacementRulesEdit(changes))).Conflicts);

    public async Task SetRuleAsync(string location, PlacementLocationRule rule) =>
        await EditRulesAsync(new PlacementLocationRuleChange(location, (await Rules.LoadAsync()).Rules.For(location)?.Versions ?? [], rule, SyncSimulation.Day));

    public async Task<IReadOnlyList<PlacementSyncConflict>> ConflictsAsync() => (await Engine.GetConflictsAsync())!;

    public async Task DecideAsync(PlacementSyncDecision decision, string? value = null)
    {
        var conflict = Assert.Single(await ConflictsAsync());
        var result = await Engine.DecideAsync(Folder, conflict.Id, conflict.Token, value is null ? decision : decision with { Value = value });
        Assert.Equal(PlacementSyncDecisionStatus.Decided, result.Status);
        Assert.Equal(PlacementSyncStatus.Completed, result.Pass!.Status);
    }

    /// <summary>This computer's records, as its files have them.</summary>
    public PlacementSyncRecords Records()
    {
        var own = Path.Combine(State, File.Exists(Path.Combine(State, "computer.json")) ? Id : "none");
        return new PlacementSyncRecords(!Directory.Exists(own) ? [] : Directory.GetFiles(own, "*.json").SelectMany(f => PlacementSyncStateFormat.ReadPart(File.ReadAllText(f), Path.GetFileNameWithoutExtension(f)).Fields!));
    }

    /// <summary>The local files as synchronized fields (what must be the same everywhere once nothing is open). A combined location's row may have another original's id here than there.</summary>
    public async Task<string> ShownAsync()
    {
        var (_, locations, days) = await Placement.LoadAllAsync(default);
        var local = new PlacementSyncLocal(locations, days, (await Rules.LoadAsync()).Rules, (await Roster.LoadAsync()).Roster);
        var state = File.Exists(Path.Combine(State, "computer.json")) ? PlacementSyncStateFormat.Read(await File.ReadAllTextAsync(Path.Combine(State, "computer.json"))).State : null;
        var places = Records().Places;
        string Same(string key, string value) => key == PlacementSyncKeys.Order ? string.Join(' ', value.Split(' ').Select(places.Canonical))
            : key.StartsWith("range/", StringComparison.Ordinal) && PlacementSyncText.TryRange(value, out var range) ? PlacementSyncText.Range(range, places.Canonical(range.LocationId)) : value;
        return string.Join('\n', PlacementSyncProjection.Project(local, new PlacementSyncIds(state?.Ids ?? new Dictionary<string, string>()), out _).Select(p => $"{places.CanonicalKey(p.Key)}={Same(p.Key, p.Value)}").Order(StringComparer.Ordinal));
    }
}

/// <summary>Stops the engine once, at the n-th time a step is reached.</summary>
internal sealed class StopException() : Exception("stopped by the test");

internal sealed class WriteStop(AtomicWriteStage stage, Func<string, bool> file) : IAtomicWriteFaults
{
    public bool Reached { get; private set; }

    public void At(AtomicWriteStage at, string tempPath)
    {
        if (!Reached && at == stage && file(tempPath))
        {
            Reached = true;
            throw new StopException();
        }
    }
}
