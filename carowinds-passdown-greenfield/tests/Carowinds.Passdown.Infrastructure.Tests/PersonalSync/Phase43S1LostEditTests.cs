using System.Text.Json;
using System.Text.Json.Nodes;
using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.Ert;
using Carowinds.Passdown.Application.OperationalNotes;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Domain.Ert;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Carowinds.Passdown.Infrastructure.Storage;
using Carowinds.Passdown.Infrastructure.Storage.Migrations;
using Carowinds.Passdown.Infrastructure.Storage.Repositories;
using Carowinds.Passdown.Infrastructure.Tests.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Carowinds.Passdown.Infrastructure.Tests.PersonalSync;

/// <summary>
/// Phase 43S1 reproduced five ways in which one computer's edit was lost without a question; since Phase 43S2 every one of these tests expects
/// it to be kept. Two simulated computers have their own database and their own copy of the sync folder; <see cref="Deliver"/> stands in for
/// the cloud client. Plan and rule: docs/phase43s1-personal-sync-repair-architecture.md.
/// </summary>
public sealed class Phase43S1LostEditTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"carowinds-43s1-{Guid.NewGuid():N}");
    private static readonly Guid DeviceAId = Guid.Parse("aaaaaaaa-4351-0000-0000-00000000000a");
    private static readonly Guid DeviceBId = Guid.Parse("bbbbbbbb-4351-0000-0000-00000000000b");
    private static readonly Guid NoteId = Guid.Parse("cccccccc-4351-0000-0000-00000000000c");
    private static readonly DateOnly Date = new(2026, 9, 9);
    private static readonly DateTimeOffset BaseNow = new(2026, 9, 9, 6, 0, 0, TimeSpan.Zero);

    public static TheoryData<SyncEntityType> SharedRecordTypes => new()
    {
        SyncEntityType.AssociateDraft, SyncEntityType.OperationalNote, SyncEntityType.MonthlyErt, SyncEntityType.ErtDateOverride,
    };

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    // ----- What works today and must keep working -----

    [Theory]
    [MemberData(nameof(SharedRecordTypes))]
    public async Task An_edit_that_was_not_published_yet_becomes_a_conflict(SyncEntityType type)
    {
        var (a, b) = await TwoComputersThatAgreeAsync(type);
        await a.SaveAsync(type, 111);
        await a.Sync.RunAsync();
        await b.SaveAsync(type, 222);

        Deliver(type, a, b);
        var result = await b.Sync.RunAsync();

        Assert.Equal(1, result.ConflictCount);
        Assert.Equal(222, await b.ReadAsync(type));
    }

    [Theory]
    [MemberData(nameof(SharedRecordTypes))]
    public async Task Taking_turns_never_asks(SyncEntityType type)
    {
        var (a, b) = await TwoComputersThatAgreeAsync(type);
        for (var turn = 0; turn < 4; turn++)
        {
            var (from, to) = turn % 2 == 0 ? (b, a) : (a, b);
            await from.SaveAsync(type, 200 + turn);
            await from.Sync.RunAsync();
            Deliver(type, from, to);
            Assert.Equal(0, (await to.Sync.RunAsync()).ConflictCount);
            Assert.Equal(200 + turn, await to.ReadAsync(type));
        }
    }

    // ----- One computer still has RC.16, whose files don't say what they include -----

    [Theory]
    [MemberData(nameof(SharedRecordTypes))]
    public async Task A_file_from_RC16_asks_when_it_would_replace_what_was_published_here_and_never_when_it_follows_its_own(SyncEntityType type)
    {
        var (a, b) = await TwoComputersThatAgreeAsync(type);
        await a.SaveAsync(type, 111);
        await a.Sync.RunAsync();
        WriteLikeRc16(a.FileOf(type));
        Deliver(type, a, b);
        Assert.Equal(0, (await b.Sync.RunAsync()).ConflictCount); // B held A's earlier version
        Assert.Equal(111, await b.ReadAsync(type));

        await b.SaveAsync(type, 222);
        await b.Sync.RunAsync();
        Assert.True(Includes(b.FileOf(type)).ContainsKey(DeviceAId)); // the number and computer in RC.16's file are enough to start with
        Deliver(type, b, a);
        await a.Sync.RunAsync();
        await a.SaveAsync(type, 112);
        await a.Sync.RunAsync();
        WriteLikeRc16(a.FileOf(type));
        Deliver(type, a, b);

        Assert.Equal(1, (await b.Sync.RunAsync()).ConflictCount);
        Assert.Equal(222, await b.ReadAsync(type));
    }

    /// <summary>RC.16 recorded a received version as if it had been published. Seeing the same file once more corrects that, so nobody is asked.</summary>
    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task A_state_recorded_by_RC16_is_corrected_by_the_first_pass(bool isSeenAgainFirst, int questions)
    {
        const SyncEntityType type = SyncEntityType.AssociateDraft;
        var (a, b) = await TwoComputersThatAgreeAsync(type);
        var state = (await b.States.GetAsync(type, SyncEntityIdentity.ForDraft(Date)))!;
        await b.States.UpsertAsync(state with { SyncedRevision = state.LocalRevision });
        if (isSeenAgainFirst)
        {
            await b.Sync.RunAsync();
        }

        await a.SaveAsync(type, 111);
        await a.Sync.RunAsync();
        Deliver(type, a, b);

        Assert.Equal(questions, (await b.Sync.RunAsync()).ConflictCount);
    }

    // ----- L1: both published before the files were exchanged -----

    [Theory]
    [MemberData(nameof(SharedRecordTypes))]
    public async Task L1_both_published_before_the_exchange_is_a_conflict_and_either_decision_settles_both_computers(SyncEntityType type)
    {
        foreach (var keepsOwn in new[] { true, false })
        {
            var (a, b) = await TwoComputersThatAgreeAsync(type, suffix: $"{keepsOwn}");
            await a.SaveAsync(type, 111);
            await a.Sync.RunAsync();
            await b.SaveAsync(type, 222);
            await b.Sync.RunAsync();

            // The cloud client keeps A's file under the name and renames B's.
            File.Move(b.FileOf(type), b.FileOf(type).Replace(".json", "-LAPTOP.json", StringComparison.Ordinal));
            Deliver(type, a, b);
            Assert.Equal(1, (await b.Sync.RunAsync()).ConflictCount);
            Assert.Equal(222, await b.ReadAsync(type));
            var conflict = Assert.Single(await b.Conflicts.ListAsync());

            var decided = keepsOwn
                ? await b.Resolution.ResolveKeepLocalAsync(type, conflict.EntityId)
                : await b.Resolution.ResolveUseRemoteAsync(type, conflict.EntityId);
            Assert.Equal(ConflictResolutionOutcome.Resolved, decided.Outcome);

            for (var round = 0; round < 2; round++)
            {
                Deliver(type, b, a);
                Assert.Equal(0, (await a.Sync.RunAsync()).ConflictCount);
                Deliver(type, a, b);
                Assert.Equal(0, (await b.Sync.RunAsync()).ConflictCount);
            }

            Assert.Equal(keepsOwn ? 222 : 111, await a.ReadAsync(type));
            Assert.Equal(keepsOwn ? 222 : 111, await b.ReadAsync(type));
        }
    }

    /// <summary>Removing a date's Early Ride Time is the deletion a user can make.</summary>
    [Fact]
    public async Task L1_a_removal_does_not_remove_an_edit_that_was_already_published()
    {
        const SyncEntityType type = SyncEntityType.ErtDateOverride;
        var (a, b) = await TwoComputersThatAgreeAsync(type);
        await a.SaveAsync(type, 111);
        await a.Sync.RunAsync();
        await b.Ert.RemoveOverrideAsync(Date);
        await b.Sync.RunAsync();

        Deliver(type, b, a);
        Assert.Equal(1, (await a.Sync.RunAsync()).ConflictCount);
        Assert.Equal(111, await a.ReadAsync(type));
    }

    [Fact]
    public async Task L1_a_removal_made_with_the_latest_version_still_applies_without_asking()
    {
        const SyncEntityType type = SyncEntityType.ErtDateOverride;
        var (a, b) = await TwoComputersThatAgreeAsync(type);
        await b.Ert.RemoveOverrideAsync(Date);
        await b.Sync.RunAsync();

        Deliver(type, b, a);
        Assert.Equal(0, (await a.Sync.RunAsync()).ConflictCount);
        Assert.Null(await a.ReadAsync(type));
    }

    /// <summary>The user decided about 111; A's 112 arrived since. A is asked, not overwritten.</summary>
    [Fact]
    public async Task L1_a_decision_never_replaces_a_version_that_was_not_reviewed()
    {
        const SyncEntityType type = SyncEntityType.AssociateDraft;
        var (a, b) = await TwoComputersThatAgreeAsync(type);
        await a.SaveAsync(type, 111);
        await a.Sync.RunAsync();
        await b.SaveAsync(type, 222);
        Deliver(type, a, b);
        await b.Sync.RunAsync();
        await a.SaveAsync(type, 112);
        await a.Sync.RunAsync();
        Deliver(type, a, b);

        Assert.Equal(ConflictResolutionOutcome.Resolved, (await b.Resolution.ResolveKeepLocalAsync(type, SyncEntityIdentity.ForDraft(Date))).Outcome);
        Deliver(type, b, a);

        Assert.Equal(1, (await a.Sync.RunAsync()).ConflictCount);
        Assert.Equal(112, await a.ReadAsync(type));
    }

    // ----- L2: publishing over a file that was not taken in -----

    /// <summary>B does not write; the file is left for the next pass, which records the conflict.</summary>
    [Fact]
    public async Task L2_a_file_that_could_not_be_read_is_not_replaced()
    {
        const SyncEntityType type = SyncEntityType.AssociateDraft;
        FileStream? held = null;
        var (a, b) = await TwoComputersThatAgreeAsync(type, beforePublishingOnB: () => held?.Dispose());
        await a.SaveAsync(type, 111);
        await a.Sync.RunAsync();
        await b.SaveAsync(type, 222);
        Deliver(type, a, b);

        held = new FileStream(b.FileOf(type), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var result = await b.Sync.RunAsync();

        Assert.Equal((1, 1), (result.IoFailureCount, result.HeldBackCount));
        await AssertThatBothEditsAreKeptAsync(type, a, b);
    }

    [Fact]
    public async Task L2_a_file_that_arrives_during_the_pass_is_not_replaced()
    {
        const SyncEntityType type = SyncEntityType.AssociateDraft;
        Action? arrival = null;
        var (a, b) = await TwoComputersThatAgreeAsync(type, beforePublishingOnB: () => arrival?.Invoke());
        await a.SaveAsync(type, 111);
        await a.Sync.RunAsync();
        await b.SaveAsync(type, 222);

        arrival = () => Deliver(type, a, b);
        Assert.Equal(1, (await b.Sync.RunAsync()).HeldBackCount);

        arrival = null;
        await AssertThatBothEditsAreKeptAsync(type, a, b);
    }

    /// <summary>Neither by a pass nor by a decision; the edit stays on B until B is updated.</summary>
    [Fact]
    public async Task L2_a_file_from_a_newer_version_is_not_replaced()
    {
        const SyncEntityType type = SyncEntityType.AssociateDraft;
        var (a, b) = await TwoComputersThatAgreeAsync(type);
        await a.SaveAsync(type, 111);
        await a.Sync.RunAsync();
        ChangeFile(a.FileOf(type), json => json["SyncSchemaVersion"] = 2);
        await b.SaveAsync(type, 222);

        Deliver(type, a, b);
        var result = await b.Sync.RunAsync();

        Assert.Equal((1, 1, 0), (result.MalformedCount, result.HeldBackCount, result.ExportedCount));
        Assert.Equal(await File.ReadAllTextAsync(a.FileOf(type)), await File.ReadAllTextAsync(b.FileOf(type)));
        Assert.Equal(222, await b.ReadAsync(type));

        ChangeFile(b.FileOf(type), json => json["SyncSchemaVersion"] = 1); // as if B had been updated
        await AssertThatBothEditsAreKeptAsync(type, a, b);

        ChangeFile(b.FileOf(type), json => json["SyncSchemaVersion"] = 2);
        var decided = await b.Resolution.ResolveKeepLocalAsync(type, SyncEntityIdentity.ForDraft(Date));
        Assert.Equal(ConflictResolutionOutcome.ExportUnavailable, decided.Outcome);
        Assert.Contains("newer version", decided.Message, StringComparison.Ordinal);
        Assert.Single(await b.Conflicts.ListAsync());
    }

    [Fact]
    public async Task L2_a_damaged_file_is_left_as_it_is_and_the_edit_goes_out_once_it_is_restored()
    {
        const SyncEntityType type = SyncEntityType.AssociateDraft;
        var (a, b) = await TwoComputersThatAgreeAsync(type);
        await b.SaveAsync(type, 222);
        await File.WriteAllTextAsync(b.FileOf(type), "{ \"SyncSchemaVersion\": 1, ");

        var result = await b.Sync.RunAsync();
        Assert.Equal((1, 0), (result.MalformedCount, result.ExportedCount));
        Assert.Equal([$"drafts/{SyncEntityIdentity.ForDraft(Date)}.json"], result.HeldBackFiles);
        Assert.StartsWith("{ ", await File.ReadAllTextAsync(b.FileOf(type)), StringComparison.Ordinal);

        Deliver(type, a, b); // an earlier version is restored
        Assert.Equal((1, 0), ((await b.Sync.RunAsync()).ExportedCount, (await b.Conflicts.ListAsync()).Count));
        Deliver(type, b, a);
        await a.Sync.RunAsync();
        Assert.Equal(222, await a.ReadAsync(type));
    }

    // ----- L3 and L4: a new edit under a number the other computer has already seen -----

    /// <summary>The second edit gets a number of its own.</summary>
    [Fact]
    public async Task L3_an_edit_saved_while_its_record_is_being_published_arrives()
    {
        const SyncEntityType type = SyncEntityType.AssociateDraft;
        Func<Task>? whilePublishing = null;
        var (a, b) = await TwoComputersThatAgreeAsync(type, beforeTransactionOnB: () => whilePublishing?.Invoke() ?? Task.CompletedTask);
        await b.SaveAsync(type, 222);
        whilePublishing = async () =>
        {
            if ((await File.ReadAllTextAsync(b.FileOf(type))).Contains("222", StringComparison.Ordinal)) // written, not recorded yet
            {
                whilePublishing = null;
                await b.SaveAsync(type, 223);
            }
        };
        await b.Sync.RunAsync();
        Deliver(type, b, a);
        await a.Sync.RunAsync();
        Assert.Equal(222, await a.ReadAsync(type));

        Assert.Null(whilePublishing);
        Assert.Equal(1, (await b.Sync.RunAsync()).ExportedCount);
        Deliver(type, b, a);
        Assert.Equal(0, (await a.Sync.RunAsync()).ConflictCount);
        Assert.Equal(223, await a.ReadAsync(type));
    }

    /// <summary>Changed content never goes out under a number that was already used. A save is stored first and counted second.</summary>
    [Fact]
    public async Task L3_an_edit_published_between_being_saved_and_being_counted_arrives()
    {
        const SyncEntityType type = SyncEntityType.AssociateDraft;
        var (a, b) = await TwoComputersThatAgreeAsync(type);
        await b.SaveAsync(type, 222);
        await b.Sync.RunAsync();
        Deliver(type, b, a);
        await a.Sync.RunAsync();

        var payload = AssociateDraftPayload.CreateDefault() with { ProjectedAttendance = 223 };
        await b.Drafts.SaveAsync(new AssociateDraft(Date, AssociateDraftPayload.CurrentSchemaVersion, JsonSerializer.Serialize(payload), BaseNow));
        Assert.Equal(1, (await b.Sync.RunAsync()).ExportedCount); // the pass comes in between
        await b.Tracker.MarkLocalChangeAsync(type, SyncEntityIdentity.ForDraft(Date), unitOfWork: null);
        Assert.Equal(0, (await b.Sync.RunAsync()).ExportedCount);

        Deliver(type, b, a);
        await a.Sync.RunAsync();
        Assert.Equal(223, await a.ReadAsync(type));
    }

    /// <summary>The numbers continue from the file in the folder.</summary>
    [Fact]
    public async Task L4_after_trying_another_folder_new_edits_arrive()
    {
        const SyncEntityType type = SyncEntityType.AssociateDraft;
        var (a, b) = await TwoComputersThatAgreeAsync(type);
        for (var value = 201; value <= 205; value++)
        {
            await b.SaveAsync(type, value);
            await b.Sync.RunAsync();
        }

        Deliver(type, b, a);
        await a.Sync.RunAsync();
        Assert.Equal(205, await a.ReadAsync(type));

        var usual = b.Configuration.Current.SyncRootPath;
        var other = Path.Combine(_root, "other-folder");
        Directory.CreateDirectory(other);
        b.Configuration.Current = b.Configuration.Current with { SyncRootPath = other };
        await b.Sync.RunAsync();
        b.Configuration.Current = b.Configuration.Current with { SyncRootPath = usual };
        await b.Sync.RunAsync();

        await b.SaveAsync(type, 222);
        Assert.Equal(1, (await b.Sync.RunAsync()).ExportedCount);
        Deliver(type, b, a);
        var result = await a.Sync.RunAsync();

        Assert.Equal(222, await a.ReadAsync(type));
        Assert.Equal(0, result.ConflictCount);
    }

    // ----- L5: the folder went back to an older file -----

    /// <summary>B's version includes the file that came back, so B sends it again, once. A removal is sent again the same way.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task L5_a_published_edit_is_sent_again_when_the_folder_goes_back_to_an_older_file(bool isRemoval, bool isBsOwnOlderFile)
    {
        const SyncEntityType type = SyncEntityType.ErtDateOverride;
        var (a, b) = await TwoComputersThatAgreeAsync(type);
        if (isBsOwnOlderFile)
        {
            await b.SaveAsync(type, 221);
            await b.Sync.RunAsync();
            Deliver(type, b, a);
        }

        await (isRemoval ? b.Ert.RemoveOverrideAsync(Date) : b.SaveAsync(type, 222));
        await b.Sync.RunAsync();

        Deliver(type, a, b); // A changed nothing: this is a file B has moved on from.
        Assert.Equal(1, (await b.Sync.RunAsync()).ExportedCount);
        Assert.Equal(0, (await b.Sync.RunAsync()).ExportedCount);

        Deliver(type, b, a);
        Assert.Equal(0, (await a.Sync.RunAsync()).ConflictCount);
        Assert.Equal(isRemoval ? null : 222, await a.ReadAsync(type));
    }

    // ----- Everything at once -----

    /// <summary>
    /// Random edits, passes, uploads that win or lose, and decisions, with a fixed seed. An edit may only disappear from a screen when the
    /// version that replaces it was made from it, or when somebody decided so; and in the end all computers show the same.
    /// </summary>
    [Theory]
    [InlineData(2, 1)]
    [InlineData(2, 2)]
    [InlineData(2, 3)]
    [InlineData(2, 4)]
    [InlineData(3, 5)]
    [InlineData(3, 6)]
    [InlineData(3, 7)]
    [InlineData(4, 8)]
    public async Task No_random_schedule_loses_an_edit(int computers, int seed)
    {
        var random = new Random(seed);
        var type = new[] { SyncEntityType.AssociateDraft, SyncEntityType.OperationalNote, SyncEntityType.MonthlyErt, SyncEntityType.ErtDateOverride }[seed % 4];
        var all = Enumerable.Range(0, computers).Select(i => CreateComputer($"r{i}", Guid.Parse($"{i + 1:D8}-4352-0000-0000-000000000000"), null, null)).ToList();
        var madeFrom = new Dictionary<int, HashSet<int>>(); // every version, and the ones it was made from or decided over
        var server = (Bytes: (byte[]?)null, Version: 0);
        var seen = all.ToDictionary(c => c, _ => (Bytes: (byte[]?)null, Version: 0));
        await all[0].Sync.RunAsync(); // the manifest
        foreach (var other in all.Skip(1))
        {
            var manifest = SyncPathService.GetManifestFilePath(other.Folder);
            Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
            File.Copy(SyncPathService.GetManifestFilePath(all[0].Folder), manifest);
        }

        var (next, conflicts) = (100, 0);
        for (var step = 0; step < 160; step++)
        {
            var c = all[random.Next(computers)];
            var what = random.NextDouble();
            if (what < 0.3)
            {
                var before = await c.ReadAsync(type);
                madeFrom[++next] = before is { } earlier ? [earlier, .. madeFrom[earlier]] : [];
                await c.SaveAsync(type, next);
            }
            else if (what < 0.65)
            {
                await SyncAsync(c);
            }
            else if (what < 0.93)
            {
                Exchange(c);
            }
            else
            {
                await DecideAsync(c);
            }
        }

        for (var round = 0; round < 3 * computers; round++)
        {
            foreach (var c in all)
            {
                Exchange(c);
                await SyncAsync(c);
                await DecideAsync(c);
                await SyncAsync(c);
                Exchange(c);
            }
        }

        Assert.True(conflicts > 0, "the schedule never made two computers meet");
        Assert.Single((await Task.WhenAll(all.Select(c => c.ReadAsync(type)))).Distinct());

        async Task SyncAsync(Computer c)
        {
            var before = await c.ReadAsync(type);
            conflicts += (await c.Sync.RunAsync()).ConflictCount;
            var after = await c.ReadAsync(type);
            Assert.True(before is null || before == after || madeFrom[after!.Value].Contains(before.Value), $"{before} was silently replaced by {after}");
        }

        async Task DecideAsync(Computer c)
        {
            if ((await c.Conflicts.ListAsync()).SingleOrDefault() is not { } conflict)
            {
                return;
            }

            var own = (await c.ReadAsync(type))!.Value;
            var isOwnKept = random.Next(2) == 0;
            await (isOwnKept ? c.Resolution.ResolveKeepLocalAsync(type, conflict.EntityId) : c.Resolution.ResolveUseRemoteAsync(type, conflict.EntityId));
            var theirs = isOwnKept
                ? madeFrom.Keys.Last(v => conflict.RemotePayloadJson!.Contains($"{v}", StringComparison.Ordinal))
                : (await c.ReadAsync(type))!.Value;
            var (kept, given) = isOwnKept ? (own, theirs) : (theirs, own);
            foreach (var version in madeFrom.Where(v => v.Key == kept || v.Value.Contains(kept)).Select(v => v.Value))
            {
                version.UnionWith([given, .. madeFrom[given]]);
            }
        }

        // The cloud client: an upload from an outdated copy usually loses.
        void Exchange(Computer c)
        {
            var path = c.FileOf(type);
            var local = File.Exists(path) ? File.ReadAllBytes(path) : null;
            var isChangedHere = local is not null && (seen[c].Bytes is null || !local.AsSpan().SequenceEqual(seen[c].Bytes));
            if (isChangedHere && (server.Version == seen[c].Version || random.NextDouble() < 0.3))
            {
                server = (local, server.Version + 1);
            }
            else if (server.Bytes is not null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, server.Bytes);
            }

            seen[c] = (server.Bytes, server.Version);
        }
    }

    // ----- Two computers and the folder between them -----

    private static async Task AssertThatBothEditsAreKeptAsync(SyncEntityType type, Computer a, Computer b)
    {
        Assert.Equal(1, (await b.Sync.RunAsync()).ConflictCount);
        Assert.Contains("111", (await b.Conflicts.ListAsync()).Single().RemotePayloadJson, StringComparison.Ordinal);
        Assert.Equal(222, await b.ReadAsync(type));
        Assert.Equal(111, await a.ReadAsync(type));
    }

    /// <summary>Both hold the value 100, which A published and B took in.</summary>
    private async Task<(Computer A, Computer B)> TwoComputersThatAgreeAsync(
        SyncEntityType type, Action? beforePublishingOnB = null, Func<Task>? beforeTransactionOnB = null, string suffix = "")
    {
        var a = CreateComputer("a" + suffix, DeviceAId, null, null);
        var b = CreateComputer("b" + suffix, DeviceBId, beforePublishingOnB, beforeTransactionOnB);
        await a.SaveAsync(type, 100);
        await a.Sync.RunAsync();

        foreach (var file in Directory.GetFiles(a.Folder, "*", SearchOption.AllDirectories)) // the first delivery, with the manifest
        {
            var target = Path.Combine(b.Folder, Path.GetRelativePath(a.Folder, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }

        await b.Sync.RunAsync();
        Assert.Equal(100, await b.ReadAsync(type));
        return (a, b);
    }

    private static void Deliver(SyncEntityType type, Computer from, Computer to) => File.Copy(from.FileOf(type), to.FileOf(type), overwrite: true);

    private static void WriteLikeRc16(string path) => ChangeFile(path, json => json.Remove("Includes"));

    private static IReadOnlyDictionary<Guid, int> Includes(string path) => SyncEnvelopeSerializer.Deserialize(File.ReadAllText(path)).Includes!;

    private static void ChangeFile(string path, Action<JsonObject> change)
    {
        var json = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        change(json);
        File.WriteAllText(path, json.ToJsonString());
    }

    private Computer CreateComputer(string name, Guid deviceId, Action? beforePublishing, Func<Task>? beforeTransaction) =>
        CreateComputer(Path.Combine(_root, $"{name}.db"), Path.Combine(_root, $"{name}-folder"), deviceId, beforePublishing, beforeTransaction);

    /// <param name="restarted">The same computer after a restart: nothing in memory survives, what it had saved does.</param>
    internal static Computer CreateComputer(
        string database, string folder, Guid deviceId, Action? beforePublishing = null, Func<Task>? beforeTransaction = null, Computer? restarted = null)
    {
        Directory.CreateDirectory(folder);
        var connections = new SqliteConnectionFactory(database);
        IReadOnlyList<IMigration> migrations =
        [
            new Migration0001CreateSchemaVersionTable(), new Migration0002CreateSourceStateTable(), new Migration0003CreateDatedResultsTable(),
            new Migration0004CreateCatalogProductsTable(), new Migration0005CreateProductHistoryTable(), new Migration0006CreateAssociateDraftsTable(),
            new Migration0007CreateManagerDraftsTable(), new Migration0008CreateFinalizedPassdownsTable(), new Migration0009AddFinalizedPassdownPdfColumns(),
            new Migration0010CreateOperationalNotesTable(), new Migration0011CreateDeepRefreshStatusTable(), new Migration0012CreateSyncEntityStateTable(),
            new Migration0013CreateSyncConflictsTable(), new Migration0014CreateMonthlyErtConfigurationsTable(), new Migration0015CreateErtDateOverridesTable(),
        ];
        new MigrationRunner(connections, migrations, NullLogger<MigrationRunner>.Instance).Run();

        var clock = new FakeClock(BaseNow);
        var drafts = new SqliteAssociateDraftRepository(connections);
        var notes = new SqliteOperationalNoteRepository(connections);
        var states = new SqliteSyncEntityStateRepository(connections);
        var conflicts = new SqliteSyncConflictRepository(connections);
        var monthly = new SqliteMonthlyErtRepository(connections);
        var overrides = new SqliteErtDateOverrideRepository(connections);
        var tracker = new SyncChangeTracker(states, clock);
        var device = new FakeDeviceIdProvider(deviceId);
        var configuration = restarted?.Configuration ?? new FakeSyncConfigurationStore { Current = new SyncConfiguration(true, folder) };
        var settings = new PersonalSyncSettingsService(configuration, new SyncFolderValidator(), new FakeOneDriveLocationSuggestionProvider(), device, clock);

        // Draft publishing starts with ListSavedDraftDatesAsync; a published file is recorded in a transaction of its own.
        var transactions = new SqliteUnitOfWorkFactory(connections);
        var sync = new PersonalSyncService(
            settings, configuration, device, new HookedDrafts(drafts, beforePublishing), notes, new SqliteFinalizedPassdownRepository(connections),
            states, conflicts, clock, monthly, overrides, new HookedTransactions(transactions, beforeTransaction));
        var resolution = new PersonalSyncConflictResolutionService(settings, device, drafts, notes, states, conflicts, transactions, clock, monthly, overrides);
        return new Computer(folder, sync, resolution, states, conflicts, configuration, drafts, notes, new ErtConfigurationService(monthly, overrides, clock, tracker), tracker, clock);
    }

    /// <summary>One number stands for a record's content, so that every record type can take the same path.</summary>
    internal sealed record Computer(
        string Folder, IPersonalSyncService Sync, IPersonalSyncConflictResolutionService Resolution, ISyncEntityStateRepository States, ISyncConflictRepository Conflicts, FakeSyncConfigurationStore Configuration,
        IAssociateDraftRepository Drafts, IOperationalNoteRepository Notes, IErtConfigurationService Ert, ISyncChangeTracker Tracker, FakeClock Clock)
    {
        public string FileOf(SyncEntityType type) => type switch
        {
            SyncEntityType.AssociateDraft => SyncPathService.GetDraftFilePath(Folder, Date),
            SyncEntityType.OperationalNote => SyncPathService.GetOperationalNoteFilePath(Folder, NoteId),
            SyncEntityType.MonthlyErt => SyncPathService.GetMonthlyErtFilePath(Folder, Date.Year, Date.Month),
            _ => SyncPathService.GetErtDateOverrideFilePath(Folder, Date),
        };

        public async Task SaveAsync(SyncEntityType type, int value)
        {
            var text = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            switch (type)
            {
                case SyncEntityType.AssociateDraft:
                    var payload = AssociateDraftPayload.CreateDefault() with { ProjectedAttendance = value };
                    await Drafts.SaveAsync(new AssociateDraft(Date, AssociateDraftPayload.CurrentSchemaVersion, JsonSerializer.Serialize(payload), Clock.UtcNow));
                    await Tracker.MarkLocalChangeAsync(type, SyncEntityIdentity.ForDraft(Date), unitOfWork: null);
                    break;
                case SyncEntityType.OperationalNote:
                    var note = new OperationalNote(
                        NoteId, text, null, default, default, Date, null, OperationalNoteStatus.Active, BaseNow, Clock.UtcNow, null);
                    await (await Notes.GetByIdAsync(NoteId) is null ? Notes.AddAsync(note) : Notes.UpdateAsync(note));
                    await Tracker.MarkLocalChangeAsync(type, SyncEntityIdentity.ForNote(NoteId), unitOfWork: null);
                    break;
                case SyncEntityType.MonthlyErt:
                    await Ert.SaveMonthlyAsync(new MonthlyErtDraft(Date.Year, Date.Month, ErtConfigurationState.Configured, new TimeOnly(9, 0), ["Copperhead Strike"], text));
                    break;
                default:
                    await Ert.SaveOverrideAsync(new ErtDateOverrideDraft(Date, ErtConfigurationState.Configured, new TimeOnly(9, 0), ["Copperhead Strike"], text));
                    break;
            }
        }

        public async Task<int?> ReadAsync(SyncEntityType type)
        {
            var text = type switch
            {
                SyncEntityType.OperationalNote => (await Notes.GetByIdAsync(NoteId))?.Title,
                SyncEntityType.MonthlyErt => (await Ert.GetMonthlyAsync(Date.Year, Date.Month))?.Note,
                SyncEntityType.ErtDateOverride => (await Ert.GetOverrideAsync(Date))?.Reason,
                _ => await Drafts.GetAsync(Date) is { } draft ? $"{AssociateDraftPayloadSerializer.Deserialize(draft.PayloadJson).ProjectedAttendance}" : null,
            };
            return text is null ? null : int.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    private sealed class HookedDrafts(IAssociateDraftRepository inner, Action? beforePublishing) : IAssociateDraftRepository
    {
        public Task<AssociateDraft?> GetAsync(DateOnly operatingDate, CancellationToken cancellationToken = default) => inner.GetAsync(operatingDate, cancellationToken);

        public Task SaveAsync(AssociateDraft draft, IUnitOfWork? unitOfWork = null, CancellationToken cancellationToken = default) => inner.SaveAsync(draft, unitOfWork, cancellationToken);

        public Task DeleteAsync(DateOnly operatingDate, IUnitOfWork? unitOfWork = null, CancellationToken cancellationToken = default) => inner.DeleteAsync(operatingDate, unitOfWork, cancellationToken);

        public Task<IReadOnlyList<AssociateDraft>> GetByDateRangeAsync(DateOnly startDate, DateOnly endDateInclusive, CancellationToken cancellationToken = default) => inner.GetByDateRangeAsync(startDate, endDateInclusive, cancellationToken);

        public Task<IReadOnlyList<DateOnly>> ListSavedDraftDatesAsync(CancellationToken cancellationToken = default)
        {
            beforePublishing?.Invoke();
            return inner.ListSavedDraftDatesAsync(cancellationToken);
        }
    }

    private sealed class HookedTransactions(IUnitOfWorkFactory inner, Func<Task>? before) : IUnitOfWorkFactory
    {
        public async Task<IUnitOfWork> BeginAsync(CancellationToken cancellationToken = default)
        {
            await (before?.Invoke() ?? Task.CompletedTask);
            return await inner.BeginAsync(cancellationToken);
        }
    }

    internal sealed class FakeDeviceIdProvider(Guid fixedId) : IDeviceIdProvider
    {
        public Guid GetOrCreateDeviceId() => fixedId;
    }

    internal sealed class FakeOneDriveLocationSuggestionProvider : IOneDriveLocationSuggestionProvider
    {
        public IReadOnlyList<string> GetSuggestedRoots() => [];
    }

    internal sealed class FakeSyncConfigurationStore : ISyncConfigurationStore
    {
        public SyncConfiguration Current { get; set; } = SyncConfiguration.Disabled;

        public Task<SyncConfiguration> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Current);

        public Task SaveAsync(SyncConfiguration configuration, CancellationToken cancellationToken = default)
        {
            Current = configuration;
            return Task.CompletedTask;
        }
    }
}
