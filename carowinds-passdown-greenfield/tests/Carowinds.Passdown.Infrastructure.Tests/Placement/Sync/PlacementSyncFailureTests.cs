using System.Diagnostics;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Carowinds.Passdown.Infrastructure.Placement;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Infrastructure.Tests.Placement.Sync;

/// <summary>Phase 43D2B: stops, late and damaged files, copied profiles, several processes, and privacy.</summary>
public sealed class PlacementSyncFailureTests : IDisposable
{
    private static readonly DateOnly Day = SyncSimulation.Day;
    private static readonly PlacementField Open = PlacementField.Open("guest-services");

    private readonly SyncSimulation _cloud = new();

    public void Dispose() => _cloud.Dispose();

    private async Task<SimulatedComputer[]> JoinedAsync(int count = 2)
    {
        var computers = Enumerable.Range(0, count).Select(i => _cloud.Add($"{(char)('a' + i)}")).ToArray();
        foreach (var computer in computers)
        {
            await computer.JoinAsync();
            _cloud.DeliverAll();
        }

        await _cloud.SettleAsync();
        return computers;
    }

    private static async Task AssertSameAsync(params SimulatedComputer[] computers)
    {
        var first = await computers[0].ShownAsync();
        foreach (var computer in computers)
        {
            Assert.Empty(await computer.ConflictsAsync());
            Assert.Equal(first, await computer.ShownAsync());
        }
    }

    // ---- Stops at every step (brief §24) ----

    public static TheoryData<string> Steps => new(
        "NumberSaved", "RecordsSaved", "LocationsWritten", "RulesWritten", "RosterWritten", "DatesWritten", "WrittenRecorded", "Published", "Done",
        "temp:computer.json", "temp:setup.json", "temp:2026-10.json", "replace:computer.json", "replace:setup.json", "replace:2026-10.json");

    [Theory]
    [MemberData(nameof(Steps))]
    public async Task A_stop_at_any_step_is_finished_by_the_next_pass_without_a_false_conflict(string step)
    {
        var computers = await JoinedAsync();
        var (a, b) = (computers[0], computers[1]);

        // B has something of every kind to receive, and something of its own to publish.
        await a.EditLocationsAsync(l => [new PlacementLocation("custom-new", "Synthetic Booth"), .. l.Reverse()]);
        await a.SetRuleAsync("custom-new", PlacementLocationRule.FollowsPark);
        await a.EditRosterAsync(r => r.Add("Synthetic One", AdmissionsRosterGroup.TeamLead, () => "p1"));
        await a.SetAsync(Day, Open, "Synthetic A");
        await a.SetAsync(Day, PlacementField.Open("custom-new"), "Synthetic B");
        await a.SyncAsync();
        _cloud.DeliverAll();
        await b.SetAsync(Day, PlacementField.Close("sales"), "Synthetic C");
        await b.EditRosterAsync(r => r.Add("Synthetic Two", AdmissionsRosterGroup.TeamLead, () => "p2"));

        var stopped = false;
        var parts = step.Split(':');
        var fault = parts.Length == 2 ? new WriteStop(parts[0] == "temp" ? AtomicWriteStage.DuringWrite : AtomicWriteStage.BeforeReplace, p => Path.GetFileName(p).StartsWith(parts[1], StringComparison.Ordinal)) : null;
        b.Engine.WriteFaults = fault;
        b.Engine.At = at =>
        {
            if (fault is null && at == step && !stopped)
            {
                stopped = true;
                throw new StopException();
            }
        };
        await Assert.ThrowsAsync<StopException>(() => b.SyncAsync());
        Assert.True(stopped || fault!.Reached);

        b.Restart();
        _cloud.DeliverAll(); // whatever B managed to publish is complete and valid
        await _cloud.SettleAsync();
        await AssertSameAsync(a, b);
        Assert.Equal("Synthetic A", await b.GetAsync(Day, Open));
        Assert.Equal("Synthetic B", await b.GetAsync(Day, PlacementField.Open("custom-new")));
        Assert.Equal("Synthetic C", await a.GetAsync(Day, PlacementField.Close("sales")));
        Assert.Equal(2, (await a.Roster.LoadAsync()).Roster.Members.Count);
        Assert.Equal("custom-new", (await b.Placement.LoadLocationsAsync())[0].Id);
        Assert.Empty(Directory.GetFiles(b.Root, "*.tmp-*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("NumberSaved")]
    [InlineData("RecordsSaved")]
    [InlineData("DatesWritten")]
    [InlineData("Published")]
    public async Task A_stop_after_a_received_value_was_written_and_then_an_edit_keeps_both_straight(string step)
    {
        var computers = await JoinedAsync();
        var (a, b) = (computers[0], computers[1]);
        await a.SetAsync(Day, Open, "Synthetic First");
        await a.SyncAsync();
        _cloud.DeliverAll();
        b.Engine.At = at => _ = at == step ? throw new StopException() : 0;
        await Assert.ThrowsAsync<StopException>(() => b.SyncAsync());
        b.Restart();
        await a.SetAsync(Day, Open, "Synthetic Second"); // a newer value arrives before B's next pass
        await a.SyncAsync();
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await AssertSameAsync(a, b);
        Assert.Equal("Synthetic Second", await b.GetAsync(Day, Open));
    }

    [Fact]
    public async Task A_choice_that_comes_too_late_still_says_that_a_file_was_skipped()
    {
        var (a, b) = (_cloud.Add("a"), _cloud.Add("b"));
        await a.SetAsync(SyncSimulation.Day, PlacementField.Open("sales"), "Synthetic One");
        await a.JoinAsync();
        _cloud.DeliverAll();
        await b.JoinAsync();
        await _cloud.SettleAsync();
        await File.WriteAllTextAsync(Path.Combine(b.Exchange, a.Id, "setup.json"), "{");
        Assert.Single((await b.SyncAsync()).Skipped);
        var late = await b.Engine.DecideAsync(b.Folder, "day/2026-10-17/sales/open", "old", new PlacementSyncDecision(PlacementSyncDecisionKind.Use, "x"));
        Assert.Equal(PlacementSyncDecisionStatus.NotFound, late.Status);
        Assert.Single(late.Pass!.Skipped);
    }

    [Fact]
    public async Task A_stop_during_a_decision_keeps_the_conflict_or_the_decision_never_half()
    {
        foreach (var step in new[] { "NumberSaved", "RecordsSaved", "DatesWritten", "WrittenRecorded", "Published", "Done" })
        {
            using var cloud = new SyncSimulation();
            var (a, b) = (cloud.Add("a"), cloud.Add("b"));
            await a.JoinAsync();
            cloud.DeliverAll();
            await b.JoinAsync();
            await a.SetAsync(Day, Open, "Synthetic 111");
            await b.SetAsync(Day, Open, "Synthetic 222");
            await a.SyncAsync();
            await b.SyncAsync();
            cloud.DeliverAll();
            await cloud.SettleAsync();
            var conflict = Assert.Single(await a.ConflictsAsync());
            a.Engine.At = at => _ = at == step ? throw new StopException() : 0;
            await Assert.ThrowsAsync<StopException>(() => a.Engine.DecideAsync(a.Folder, conflict.Id, conflict.Token, new PlacementSyncDecision(PlacementSyncDecisionKind.Use, "Synthetic 222")));
            a.Restart();
            await a.SyncAsync();
            cloud.DeliverAll();
            await cloud.SettleAsync();
            if (step == "NumberSaved")
            {
                Assert.Equal(conflict.Token, Assert.Single(await a.ConflictsAsync()).Token);
                Assert.Equal("Synthetic 111", await a.GetAsync(Day, Open));
            }
            else
            {
                await AssertSameAsync(a, b);
                Assert.Equal("Synthetic 222", await a.GetAsync(Day, Open));
            }
        }
    }

    [Fact]
    public async Task A_save_between_reading_and_writing_is_never_replaced()
    {
        var computers = await JoinedAsync();
        var (a, b) = (computers[0], computers[1]);
        await a.SetAsync(Day, Open, "Synthetic A");
        await a.SyncAsync();
        _cloud.DeliverAll();
        b.Engine.At = at =>
        {
            if (at == "RecordsSaved")
            {
                b.Engine.At = null;
                b.SetAsync(Day, Open, "Synthetic B").GetAwaiter().GetResult();
            }
        };
        Assert.Equal(0, (await b.SyncAsync()).Received);
        Assert.Equal("Synthetic B", await b.GetAsync(Day, Open));
        await _cloud.SettleAsync();
        Assert.Single(await a.ConflictsAsync());
        Assert.Equal("Synthetic B", await b.GetAsync(Day, Open));
    }

    // ---- What a cloud service can do to files (brief §21) ----

    [Fact]
    public async Task Damaged_partial_newer_and_foreign_files_are_skipped_untouched_and_the_rest_still_works()
    {
        var computers = await JoinedAsync(3);
        var (a, b, c) = (computers[0], computers[1], computers[2]);
        await a.SetAsync(Day, Open, "Synthetic A");
        await a.SyncAsync();
        await c.SetAsync(Day, PlacementField.Open("sales"), "Synthetic C");
        await c.SyncAsync();
        var whole = a.Outbox();
        var month = whole.Keys.Single(k => k.EndsWith("2026-10.json", StringComparison.Ordinal));
        _cloud.DeliverAll();
        var path = Path.Combine(b.Exchange, month);
        foreach (var (text, status) in new[]
        {
            (whole[month][..(whole[month].Length / 2)], PlacementSyncFileStatus.Incomplete),
            ("", PlacementSyncFileStatus.Incomplete),
            (whole[month].Replace("Synthetic A", "Synthetic X", StringComparison.Ordinal), PlacementSyncFileStatus.Malformed),
            (whole[month].Replace("\"FormatVersion\": 1", "\"FormatVersion\": 2", StringComparison.Ordinal), PlacementSyncFileStatus.UnsupportedVersion),
            (c.Outbox().Single(f => f.Key.EndsWith("2026-10.json", StringComparison.Ordinal)).Value, PlacementSyncFileStatus.InvalidComputer),
        })
        {
            await File.WriteAllTextAsync(path, text);
            var result = await b.SyncAsync();
            Assert.Equal(PlacementSyncStatus.Completed, result.Status);
            Assert.Equal(status, Assert.Single(result.Skipped).Status);
            Assert.Equal(text, await File.ReadAllTextAsync(path));
            Assert.Equal("", await b.GetAsync(Day, Open)); // never taken for anything, not for empty either
            Assert.Equal("Synthetic C", await b.GetAsync(Day, PlacementField.Open("sales")));
        }

        // Things that are not exchange files at all.
        await File.WriteAllTextAsync(path + ".tmp-" + new string('a', 32), whole[month]);
        Directory.CreateDirectory(Path.Combine(b.Exchange, "not-a-computer"));
        await File.WriteAllTextAsync(Path.Combine(b.Exchange, "not-a-computer", "setup.json"), "{");
        File.Delete(path);
        Assert.Empty((await b.SyncAsync()).Skipped);

        SyncSimulation.Deliver(a, b);
        Assert.Equal(1, (await b.SyncAsync()).Received);
        Assert.Equal("Synthetic A", await b.GetAsync(Day, Open));

        // This computer's own file is written again in the same pass, so nothing is missing afterwards.
        var own = Directory.GetFiles(Path.Combine(b.Exchange, b.Id), "setup.json").Single();
        await File.WriteAllTextAsync(own, "{");
        var repaired = await b.SyncAsync();
        Assert.Equal((PlacementSyncStatus.Completed, 0), (repaired.Status, repaired.Skipped.Count));
        Assert.True((await File.ReadAllTextAsync(own)).Length > 1);
    }

    [Fact]
    public async Task A_conflict_copy_made_by_the_cloud_service_is_one_more_version()
    {
        var computers = await JoinedAsync();
        var (a, b) = (computers[0], computers[1]);
        await a.SetAsync(Day, Open, "Synthetic Old");
        await a.SyncAsync();
        var old = a.Outbox().Single(f => f.Key.EndsWith("2026-10.json", StringComparison.Ordinal));
        await a.SetAsync(Day, Open, "Synthetic New");
        await a.SyncAsync();
        _cloud.DeliverAll();
        await File.WriteAllTextAsync(Path.Combine(b.Exchange, Path.GetDirectoryName(old.Key)!, "2026-10-LAPTOP.json"), old.Value);
        await b.SyncAsync();
        Assert.Equal("Synthetic New", await b.GetAsync(Day, Open));

        // Also in this computer's own subfolder.
        await File.WriteAllTextAsync(Path.Combine(a.Exchange, Path.GetDirectoryName(old.Key)!, "2026-10 (1).json"), old.Value);
        Assert.Equal((PlacementSyncStatus.Completed, 0), ((await a.SyncAsync()).Status, (await a.SyncAsync()).Received));
        await _cloud.SettleAsync();
        await AssertSameAsync(a, b);
    }

    [Fact]
    public async Task Files_that_disappear_are_never_a_deletion_and_the_owner_publishes_again()
    {
        var computers = await JoinedAsync();
        var (a, b) = (computers[0], computers[1]);
        await a.SetAsync(Day, Open, "Synthetic A");
        await _cloud.SettleAsync();
        Directory.Delete(Path.Combine(a.Exchange, a.Id), recursive: true);
        Directory.Delete(Path.Combine(b.Exchange, a.Id), recursive: true);
        Assert.Equal(2, (await a.SyncAsync()).Published);
        await b.SyncAsync();
        Assert.Equal("Synthetic A", await b.GetAsync(Day, Open));

        var away = b.Folder + "-away";
        Directory.Move(b.Folder, away);
        Assert.Equal(PlacementSyncStatus.FolderUnavailable, (await b.SyncAsync()).Status);
        Assert.False(Directory.Exists(b.Folder));
        await b.SetAsync(Day, Open, "Synthetic While Away");
        Directory.Move(away, b.Folder);
        await _cloud.SettleAsync();
        await AssertSameAsync(a, b);
        Assert.Equal("Synthetic While Away", await a.GetAsync(Day, Open));
    }

    [Fact]
    public async Task Three_computers_agree_whatever_the_order_lateness_and_repetition()
    {
        foreach (var order in new[] { new[] { 0, 1, 2 }, [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0] })
        {
            using var cloud = new SyncSimulation();
            var computers = new[] { cloud.Add("a"), cloud.Add("b"), cloud.Add("c") };
            foreach (var computer in computers)
            {
                await computer.JoinAsync();
                cloud.DeliverAll();
            }

            await cloud.SettleAsync();
            var early = new List<(SimulatedComputer From, Dictionary<string, string> Files)>();
            for (var round = 0; round < 3; round++)
            {
                for (var i = 0; i < 3; i++)
                {
                    var computer = computers[order[i]];
                    await computer.SetAsync(Day.AddDays(round), PlacementField.Breaker(i), $"Synthetic {round}{i}");
                    await computer.SetAsync(Day, PlacementField.Close("sales"), round == 2 ? "" : "Synthetic Same");
                    await computer.SyncAsync();
                    early.Add((computer, computer.Outbox()));
                }
            }

            foreach (var (from, files) in early.AsEnumerable().Reverse().Concat(early))
            {
                foreach (var to in computers.Where(c => c != from))
                {
                    SyncSimulation.Deliver(from, to, files);
                    await to.SyncAsync();
                }
            }

            cloud.DeliverAll();
            await cloud.SettleAsync([.. order.Select(i => computers[i])]);
            await AssertSameAsync(computers);
            Assert.Equal("", await computers[0].GetAsync(Day, PlacementField.Close("sales")));
            Assert.Equal("Synthetic 12", await computers[0].GetAsync(Day.AddDays(1), PlacementField.Breaker(2)));
        }
    }

    /// <summary>Found by the Windows check program on its first run: the newer version was then never published.</summary>
    [Fact]
    public async Task A_published_file_in_use_during_a_pass_is_published_later()
    {
        var computers = await JoinedAsync();
        var (a, b) = (computers[0], computers[1]);
        await a.SetAsync(Day, Open, "Synthetic A");
        await a.SyncAsync();
        await a.SetAsync(Day, Open, "Synthetic B");
        using (new FileStream(Path.Combine(a.Exchange, a.Id, "2026-10.json"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = await a.SyncAsync();
            Assert.Equal((PlacementSyncStatus.Interrupted, 0), (result.Status, result.Published));
            Assert.Equal(PlacementSyncFileStatus.Inaccessible, Assert.Single(result.Skipped).Status);
        }

        a.Restart();
        Assert.Equal(1, (await a.SyncAsync()).Published);
        await _cloud.SettleAsync();
        Assert.Equal("Synthetic B", await b.GetAsync(Day, Open));

        // Another computer's file in use: nothing is concluded from it, and it is read later.
        await a.SetAsync(Day, Open, "Synthetic C");
        await a.SyncAsync();
        _cloud.DeliverAll();
        using (new FileStream(Path.Combine(b.Exchange, a.Id, "2026-10.json"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Equal((PlacementSyncStatus.Completed, 0), ((await b.SyncAsync()).Status, (await b.SyncAsync()).Received));
        }

        Assert.Equal(1, (await b.SyncAsync()).Received);
        Assert.Equal("Synthetic C", await b.GetAsync(Day, Open));
    }

    /// <summary>The owner's Windows runs of 2026-12-20: replacing a published file was refused while a reader that shares everything had it open.</summary>
    [Theory]
    [InlineData(5)]
    [InlineData(32)]
    public async Task A_replace_refused_because_of_a_reader_uses_the_posix_rename_or_waits_for_the_next_pass(int error)
    {
        var computers = await JoinedAsync();
        var (a, b) = (computers[0], computers[1]);
        await a.SetAsync(Day, Open, "Synthetic A");
        await a.SyncAsync();
        var path = Path.Combine(a.Exchange, a.Id, "2026-10.json");
        var before = await File.ReadAllTextAsync(path);
        void Refuse(string source, string target)
        {
            if (target == path)
            {
                throw error == 5 ? new UnauthorizedAccessException() : new IOException("in use", unchecked((int)0x80070000) | error);
            }

            File.Move(source, target, overwrite: true);
        }

        // Refused both ways: the old file stays whole, nothing is called published, no temporary file stays.
        await a.SetAsync(Day, Open, "Synthetic B");
        a.Engine.Replace = (s, t) => SharedFileReplace.Replace(s, t, Refuse, (_, _) => error);
        var refused = await a.SyncAsync();
        Assert.Equal((PlacementSyncStatus.Interrupted, 0), (refused.Status, refused.Published));
        Assert.Equal(new PlacementSyncBlockedFile("2026-10", error, true, error), Assert.Single(refused.Blocked));
        Assert.Equal(before, await File.ReadAllTextAsync(path));
        Assert.Empty(Directory.GetFiles(a.Root, "*.tmp-*", SearchOption.AllDirectories));

        // The reader is gone: published by the next pass, also after a restart.
        a.Restart();
        Assert.Equal(1, (await a.SyncAsync()).Published);

        // Refused the ordinary way only: published at once.
        await a.SetAsync(Day, Open, "Synthetic C");
        a.Engine.Replace = (s, t) => SharedFileReplace.Replace(s, t, Refuse, (source, target) =>
        {
            File.Move(source, target, overwrite: true);
            return 0;
        });
        var published = await a.SyncAsync();
        Assert.Equal((PlacementSyncStatus.Completed, 1), (published.Status, published.Published));
        await _cloud.SettleAsync();
        Assert.Equal("Synthetic C", await b.GetAsync(Day, Open));
    }

    [Fact]
    public void Only_a_refused_replace_asks_for_the_posix_rename_and_the_first_error_is_kept()
    {
        var asked = 0;
        int Rename(string source, string target) => ++asked * 0 + 87;
        SharedFileReplace.Replace("a", "b", (_, _) => { }, Rename);
        Assert.Throws<FileNotFoundException>(() => SharedFileReplace.Replace("a", "b", (_, _) => throw new FileNotFoundException(), Rename));
        Assert.Throws<IOException>(() => SharedFileReplace.Replace("a", "b", (_, _) => throw new IOException("full", unchecked((int)0x80070070)), Rename));
        Assert.Equal(0, asked);
        var first = new UnauthorizedAccessException();
        var both = Assert.Throws<SharedFileReplaceException>(() => SharedFileReplace.Replace("a", "b", (_, _) => throw first, Rename));
        Assert.Equal((first, 5, 87), (both.InnerException, both.FirstError, both.SecondError));
        Assert.Equal(1, asked);
        Assert.Throws<UnauthorizedAccessException>(() => SharedFileReplace.Replace("a", "b", (_, _) => throw first, null));

        // A Windows without the call is one more refusal, with the file that was there untouched.
        Assert.Equal(SharedFileReplace.NotSupported, Assert.Throws<SharedFileReplaceException>(() => SharedFileReplace.Replace("a", "b", (_, _) => throw first, (_, _) => throw new EntryPointNotFoundException())).SecondError);
    }

    [Fact]
    public void The_windows_rename_request_has_the_layout_of_64_bit_windows()
    {
        var info = SharedFileReplace.RenameInfo("ab", 3);
        Assert.Equal(20 + 4 + 2, info.Length);
        Assert.Equal((3, 0L, 4), (BitConverter.ToInt32(info, 0), BitConverter.ToInt64(info, 8), BitConverter.ToInt32(info, 16)));
        Assert.Equal("ab\0", System.Text.Encoding.Unicode.GetString(info, 20, 6));
    }

    [Fact]
    public async Task Clocks_and_file_times_play_no_part()
    {
        var computers = await JoinedAsync();
        var (a, b) = (computers[0], computers[1]);
        await a.SetAsync(Day, Open, "Synthetic Old");
        await a.SyncAsync();
        var old = a.Outbox();
        await a.SetAsync(Day, Open, "Synthetic New");
        await _cloud.SettleAsync();
        SyncSimulation.Deliver(a, b, old);
        foreach (var file in Directory.GetFiles(b.Folder, "*", SearchOption.AllDirectories))
        {
            File.SetLastWriteTimeUtc(file, new DateTime(2040, 1, 1, 0, 0, 0, DateTimeKind.Utc)); // the old file looks like the newest there is
        }

        await b.SyncAsync();
        Assert.Equal("Synthetic New", await b.GetAsync(Day, Open));
        Assert.Empty(await b.ConflictsAsync());
    }

    /// <summary>Received values are written in the files' existing version 1 shape, which RC.16 reads; what RC.16 then saves is an ordinary local edit.</summary>
    [Fact]
    public async Task Local_files_keep_their_format_and_an_edit_by_an_earlier_version_is_picked_up()
    {
        var computers = await JoinedAsync();
        var (a, b) = (computers[0], computers[1]);
        await a.SetAsync(Day, Open, "Synthetic A");
        await a.EditRosterAsync(r => r.Add("Synthetic One", AdmissionsRosterGroup.TeamLead, () => "p1"));
        await a.SetRuleAsync("sales", PlacementLocationRule.ClosedUntilReopened);
        await a.EditLocationsAsync(l => [.. l.Select(x => x.Id == "sales" ? x with { Name = "Synthetic Sales" } : x)]);
        await _cloud.SettleAsync();
        foreach (var (path, names) in new[]
        {
            (b.Placement.FilePath, "Assignments Breakers Close Dates Id IsClosed IsHidden LocationId Locations Name Open Version"),
            (b.Rules.FilePath, "Color EffectiveFrom Exceptions Kind LocationId Locations RequiresParkOperating Rules Seasons Version Weekdays"),
            (b.Roster.FilePath, "DisplayName Group Id IsActive Members Version"),
        })
        {
            var text = await File.ReadAllTextAsync(path);
            Assert.Contains("\"Version\": 1", text, StringComparison.Ordinal);
            Assert.Equal(names.Split(' '), System.Text.RegularExpressions.Regex.Matches(text, "\"([A-Z][A-Za-z]+)\":").Select(m => m.Groups[1].Value).Distinct().Order(StringComparer.Ordinal));
        }

        await File.WriteAllTextAsync(b.Placement.FilePath, (await File.ReadAllTextAsync(b.Placement.FilePath)).Replace("Synthetic A", "Synthetic By RC16", StringComparison.Ordinal));
        await _cloud.SettleAsync();
        Assert.Equal("Synthetic By RC16", await a.GetAsync(Day, Open));
    }

    [Fact]
    public async Task Three_different_choices_are_listed_together_and_one_decision_settles_them()
    {
        var computers = await JoinedAsync(3);
        for (var i = 0; i < 3; i++)
        {
            await computers[i].SetAsync(Day, Open, $"Synthetic {i}");
            await computers[i].SyncAsync();
        }

        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        Assert.All(await computers[2].ConflictsAsync(), c => Assert.Equal(3, c.Candidates.Count));
        await computers[2].DecideAsync(new PlacementSyncDecision(PlacementSyncDecisionKind.Use), "Synthetic 0");
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await AssertSameAsync(computers);
    }

    // ---- Local files and state ----

    [Fact]
    public async Task An_unreadable_or_vanished_local_file_stops_everything_and_publishes_nothing()
    {
        var computers = await JoinedAsync();
        var (a, b) = (computers[0], computers[1]);
        await a.SetAsync(Day, Open, "Synthetic A");
        await a.EditRosterAsync(r => r.Add("Synthetic One", AdmissionsRosterGroup.TeamLead, () => "p1"));
        await _cloud.SettleAsync();
        var published = a.Outbox();
        foreach (var path in new[] { a.Placement.FilePath, a.Roster.FilePath })
        {
            var good = await File.ReadAllTextAsync(path);
            await File.WriteAllTextAsync(path, "{ damaged");
            Assert.Equal(PlacementSyncStatus.LocalFileUnreadable, (await a.SyncAsync()).Status);
            Assert.Equal("{ damaged", await File.ReadAllTextAsync(path));
            File.Delete(path);
            Assert.Equal(PlacementSyncStatus.LocalFileMissing, (await a.SyncAsync()).Status);
            Assert.False(File.Exists(path));
            await File.WriteAllTextAsync(path, good);
        }

        Assert.Equal(published, a.Outbox());
        Assert.Equal(PlacementSyncStatus.Completed, (await a.SyncAsync()).Status);
        Assert.Equal("Synthetic A", await b.GetAsync(Day, Open));
    }

    [Fact]
    public async Task Lost_or_damaged_records_are_rebuilt_without_losing_or_resurrecting_anything()
    {
        var computers = await JoinedAsync();
        var (a, b) = (computers[0], computers[1]);
        await a.SetAsync(Day, Open, "Synthetic A");
        await a.SetAsync(Day, PlacementField.Open("sales"), "Synthetic Cleared");
        await _cloud.SettleAsync();
        await a.SetAsync(Day, PlacementField.Open("sales"), "");
        await _cloud.SettleAsync();
        var records = Path.Combine(a.State, a.Id, "2026-10.json");
        foreach (var damage in new Action[] { () => File.Delete(records), () => File.WriteAllText(records, "{") })
        {
            damage();
            a.Restart();
            await _cloud.SettleAsync();
            await AssertSameAsync(a, b);
            Assert.Equal(("Synthetic A", ""), (await b.GetAsync(Day, Open), await b.GetAsync(Day, PlacementField.Open("sales"))));
        }

        // Identity lost: a new reference, and nothing without a new confirmation.
        var before = a.Id;
        await File.WriteAllTextAsync(Path.Combine(a.State, "computer.json"), "{");
        Assert.Equal(PlacementSyncStatus.NotJoined, (await a.SyncAsync()).Status);
        Assert.Empty((await a.Engine.CompareAsync(a.Folder)).Comparison!.Conflicts);
        await a.JoinAsync();
        Assert.NotEqual(before, a.Id);
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        await AssertSameAsync(a, b);
        Assert.Single(Directory.GetFiles(a.State, "computer.json.damaged-*"));
    }

    [Fact]
    public async Task State_from_a_newer_version_or_in_use_is_left_alone()
    {
        var a = (await JoinedAsync())[0];
        var path = Path.Combine(a.State, "computer.json");
        var good = await File.ReadAllTextAsync(path);
        var newer = good.Replace("\"Version\": 1", "\"Version\": 2", StringComparison.Ordinal);
        await File.WriteAllTextAsync(path, newer);
        Assert.Equal(PlacementSyncStatus.StateUnreadable, (await a.SyncAsync()).Status);
        Assert.Equal(newer, await File.ReadAllTextAsync(path));
        await File.WriteAllTextAsync(path, good);

        // Its own published file from a newer version: not replaced.
        var own = Path.Combine(a.Exchange, a.Id, "setup.json");
        var text = (await File.ReadAllTextAsync(own)).Replace("\"FormatVersion\": 1", "\"FormatVersion\": 2", StringComparison.Ordinal);
        await File.WriteAllTextAsync(own, text);
        await a.SetAsync(Day, Open, "Synthetic A");
        Assert.Equal(PlacementSyncStatus.UpdateNeeded, (await a.SyncAsync()).Status);
        Assert.Equal(text, await File.ReadAllTextAsync(own));
    }

    // ---- One reference, one writer (brief §6) ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_copied_profile_never_shares_one_reference_unnoticed(bool sameFolderCopy)
    {
        var computers = await JoinedAsync();
        var (a, b) = (computers[0], computers[1]);
        await a.SetAsync(Day, Open, "Synthetic Start");
        await _cloud.SettleAsync();

        var clone = _cloud.Add("clone");
        Copy(a.Local, clone.Local);
        Copy(a.Folder, clone.Folder);
        clone.Restart();
        await a.SetAsync(Day, Open, "Synthetic A");
        await clone.SetAsync(Day, Open, "Synthetic Clone");
        await a.SyncAsync();
        if (sameFolderCopy)
        {
            SyncSimulation.Deliver(a, clone); // the clone sees a newer file of "its own"
            Assert.Equal(PlacementSyncStatus.NewReference, (await clone.SyncAsync()).Status);
        }
        else
        {
            // Both wrote edit number n before seeing each other.
            await clone.SyncAsync();
            SyncSimulation.Deliver(clone, a);
            Assert.Equal(PlacementSyncStatus.NewReference, (await a.SyncAsync()).Status);
            Assert.Equal(PlacementSyncStatus.NotJoined, (await a.SyncAsync()).Status);
            await a.JoinAsync();
        }

        if (!(await clone.SyncAsync()).Status.Equals(PlacementSyncStatus.Completed))
        {
            await clone.JoinAsync();
        }

        Assert.NotEqual(a.Id, clone.Id);
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        Assert.Equal(["Synthetic A", "Synthetic Clone"], Assert.Single(await b.ConflictsAsync()).Candidates.Select(c => c.Value));
    }

    [Fact]
    public async Task A_state_put_back_from_a_backup_takes_a_new_reference()
    {
        var computers = await JoinedAsync();
        var (a, b) = (computers[0], computers[1]);
        Copy(a.Local, a.Local + "-backup");
        await a.SetAsync(Day, Open, "Synthetic Later");
        await _cloud.SettleAsync();
        Directory.Delete(a.Local, recursive: true);
        Copy(a.Local + "-backup", a.Local);
        a.Restart();
        await a.SetAsync(Day, Open, "Synthetic Again");
        Assert.Equal(PlacementSyncStatus.NewReference, (await a.SyncAsync()).Status);
        await a.JoinAsync();
        _cloud.DeliverAll();
        await _cloud.SettleAsync();
        Assert.Equal(["Synthetic Again", "Synthetic Later"], Assert.Single(await b.ConflictsAsync()).Candidates.Select(c => c.Value));
    }

    private static void Copy(string from, string to)
    {
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".lock", StringComparison.Ordinal)))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    // ---- Several passes and processes (brief §25) ----

    [Fact]
    public async Task Passes_and_saves_at_the_same_time_lose_nothing()
    {
        var computers = await JoinedAsync();
        var (a, b) = (computers[0], computers[1]);
        for (var i = 0; i < 12; i++)
        {
            await b.SetAsync(Day.AddDays(i), PlacementField.Close("sales"), $"Synthetic B{i}");
        }

        await b.SyncAsync();
        _cloud.DeliverAll();
        await Task.WhenAll(
            Task.Run(async () =>
            {
                for (var i = 0; i < 12; i++)
                {
                    await a.SetAsync(Day.AddDays(i), Open, $"Synthetic A{i}");
                }
            }),
            Task.Run(() => a.SyncAsync()),
            Task.Run(() => a.SyncAsync()),
            Task.Run(() => a.SyncAsync()));
        await _cloud.SettleAsync();
        await AssertSameAsync(a, b);
        Assert.Equal(("Synthetic A11", "Synthetic B11"), (await b.GetAsync(Day.AddDays(11), Open), await a.GetAsync(Day.AddDays(11), PlacementField.Close("sales"))));
    }

    [Fact]
    public async Task Two_processes_take_turns_and_a_killed_one_leaves_nothing_locked()
    {
        var computers = await JoinedAsync();
        var (a, b) = (computers[0], computers[1]);
        using (var holder = Start("sync-hold", a.Root))
        {
            Assert.Equal("held", await holder.StandardOutput.ReadLineAsync());
            Assert.Equal(PlacementSyncStatus.Busy, (await a.SyncAsync()).Status);
            holder.Kill();
            await holder.WaitForExitAsync();
        }

        Assert.Equal(PlacementSyncStatus.Completed, (await a.SyncAsync()).Status);

        using var other = Start("sync", a.Root, "15");
        for (var i = 0; i < 15; i++)
        {
            await a.SetAsync(Day.AddDays(i), Open, $"Synthetic {i}");
            await a.SyncAsync();
        }

        await other.WaitForExitAsync();
        Assert.Equal(0, other.ExitCode);
        await _cloud.SettleAsync();
        await AssertSameAsync(a, b);
        Assert.Equal("Synthetic 14", await b.GetAsync(Day.AddDays(14), Open));
    }

    [Fact]
    public async Task A_pass_killed_at_any_moment_is_finished_by_the_next()
    {
        var computers = await JoinedAsync();
        var (a, b) = (computers[0], computers[1]);
        for (var i = 0; i < 6; i++)
        {
            await b.SetAsync(Day.AddDays(i), Open, $"Synthetic B{i}");
            await b.SyncAsync();
            SyncSimulation.Deliver(b, a);
            await a.SetAsync(Day.AddDays(i), PlacementField.Close("sales"), $"Synthetic A{i}");
            using var process = Start("sync", a.Root, "500");
            await Task.Delay(120 + (i * 23));
            process.Kill();
            await process.WaitForExitAsync();
        }

        await _cloud.SettleAsync();
        await AssertSameAsync(a, b);
        Assert.Equal(("Synthetic B5", "Synthetic A5"), (await a.GetAsync(Day.AddDays(5), Open), await b.GetAsync(Day.AddDays(5), PlacementField.Close("sales"))));
    }

    private static Process Start(params string[] args)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath is { } host && Path.GetFileNameWithoutExtension(host) == "dotnet" ? host : "dotnet") { RedirectStandardOutput = true, UseShellExecute = false };
        start.ArgumentList.Add(typeof(PlacementWriterProcess).Assembly.Location);
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        return Process.Start(start)!;
    }

    // ---- Privacy and staying switched off (brief §4, §26) ----

    [Fact]
    public async Task Only_agreed_data_is_published_and_no_name_is_ever_logged()
    {
        var computers = await JoinedAsync();
        var (a, b) = (computers[0], computers[1]);
        var log = new List<string>();
        var engine = new PlacementSyncEngine(a.Placement, a.Rules, a.Roster, a.Local, a.State, logger: new ListLogger(log));
        await a.SetAsync(Day, Open, "Synthetic Marker");
        await a.EditRosterAsync(r => r.Add("Synthetic Marker", AdmissionsRosterGroup.TeamLead, () => "p1"));
        await engine.SyncAsync(a.Folder);
        await File.WriteAllTextAsync(Path.Combine(a.Exchange, b.Id, "setup.json"), "Synthetic Marker {");
        await engine.SyncAsync(a.Folder);
        Directory.Delete(a.Exchange, recursive: true);
        await File.WriteAllTextAsync(a.Exchange, "in the way");
        Assert.Equal(PlacementSyncStatus.Interrupted, (await engine.SyncAsync(a.Folder)).Status);
        File.Delete(a.Exchange);
        await engine.SyncAsync(a.Folder);

        Assert.NotEmpty(log);
        Assert.All(log, l => Assert.False(l.Contains("Marker", StringComparison.Ordinal) || l.Contains(a.Root, StringComparison.Ordinal) || l.Contains(a.Id, StringComparison.Ordinal), l));
        Assert.All(a.Outbox(), f =>
        {
            Assert.Matches("^[0-9a-f]{32}/(setup|[0-9]{4}-[0-9]{2})\\.json$", f.Key);
            Assert.DoesNotContain(a.Root, f.Value, StringComparison.Ordinal);
            Assert.DoesNotContain(Environment.MachineName, f.Value, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Environment.UserName, f.Value, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Shown", f.Value, StringComparison.Ordinal);
        });
        Assert.Equal([a.Id], Directory.GetDirectories(a.Exchange).Select(Path.GetFileName)); // only its own subfolder
    }

    /// <summary>
    /// Phase 43D4 replaces the Phase 43D3 guard that the app neither registered nor used the engine: the app now uses it, but only through one
    /// coordinator that is off until the user confirms. Every file that names Placement synchronization is listed here, so anything new that
    /// reaches it has to be looked at; the opt-in itself is guarded in <c>Phase43D4PlacementSyncIntegrationTests</c>.
    /// </summary>
    [Fact]
    public void Only_these_files_of_the_app_use_Placement_synchronization()
    {
        var root = Phase43D4PlacementSyncIntegrationTests.RepositoryRoot();
        var users = Directory.GetFiles(Path.Combine(root, "src"), "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".axaml", StringComparison.Ordinal))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f).Contains("PlacementSync", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(Path.Combine(root, "src"), f).Replace('\\', '/'))
            .Where(f => !f.StartsWith("Carowinds.Passdown.Application/Placement/Sync/", StringComparison.Ordinal));

        Assert.Equal(
            [
                "Carowinds.Passdown.Desktop/App.axaml.cs",
                "Carowinds.Passdown.Desktop/Presentation/PlacementCurrentDataPresentation.cs",
                "Carowinds.Passdown.Desktop/Presentation/PlacementSyncPresentation.cs",
                "Carowinds.Passdown.Desktop/Presentation/PlacementSyncStatusPresentation.cs",
                "Carowinds.Passdown.Desktop/Services/AppShutdownSequence.cs", // 43D4A: a comment only
                "Carowinds.Passdown.Desktop/ViewModels/MainViewModel.cs",
                "Carowinds.Passdown.Desktop/ViewModels/PersonalSyncSettingsViewModel.cs",
                "Carowinds.Passdown.Desktop/ViewModels/PlacementCombineViewModel.cs",
                "Carowinds.Passdown.Desktop/ViewModels/PlacementSyncNoticeViewModel.cs",
                "Carowinds.Passdown.Desktop/ViewModels/PlacementSyncReviewViewModel.cs",
                "Carowinds.Passdown.Desktop/ViewModels/PlacementSyncSettingsViewModel.cs",
                "Carowinds.Passdown.Desktop/ViewModels/PlacementSyncViewModel.Locations.cs",
                "Carowinds.Passdown.Desktop/ViewModels/PlacementSyncViewModel.cs",
                "Carowinds.Passdown.Desktop/ViewModels/PlacementViewModel.Sync.cs",
                "Carowinds.Passdown.Desktop/Views/MainWindow.axaml",
                "Carowinds.Passdown.Desktop/Views/PersonalSyncSettingsView.axaml",
                "Carowinds.Passdown.Desktop/Views/PlacementSyncReviewView.axaml",
                "Carowinds.Passdown.Desktop/Views/PlacementSyncReviewView.axaml.cs",
                "Carowinds.Passdown.Desktop/Views/PlacementSyncView.axaml",
                "Carowinds.Passdown.Desktop/Views/PlacementSyncView.axaml.cs",
                "Carowinds.Passdown.Desktop/Views/PlacementView.axaml",
                "Carowinds.Passdown.Infrastructure/Placement/FileAdmissionsRosterStore.cs", // 43D4A: whose eligibility is open; reads only
                "Carowinds.Passdown.Infrastructure/Placement/FilePlacementBackupStore.cs",
                "Carowinds.Passdown.Infrastructure/Placement/FilePlacementSyncSettingsStore.cs",
                "Carowinds.Passdown.Infrastructure/Placement/PlacementRestoreRecovery.cs",
                "Carowinds.Passdown.Infrastructure/Placement/PlacementSyncDateIssueReader.cs", // 43D4A: reads only
                "Carowinds.Passdown.Infrastructure/Placement/PlacementSyncDestinations.cs",
                "Carowinds.Passdown.Infrastructure/Placement/PlacementSyncEngine.cs",
                "Carowinds.Passdown.Infrastructure/Placement/PlacementSyncRecordReader.cs", // 43D4A: reads only
                "Carowinds.Passdown.Infrastructure/Placement/PlacementSyncWorkflow.cs",
            ],
            users.Order(StringComparer.Ordinal));
        var recovery = File.ReadAllText(Path.Combine(root, "src/Carowinds.Passdown.Infrastructure/Placement/PlacementRestoreRecovery.cs"));
        foreach (var start in new[] { "CompareAsync", "ConfirmAsync", "FinishAsync(folder", "SyncAsync", "JoinAsync", "CombineAsync", "DecideAsync" })
        {
            Assert.DoesNotContain(start, recovery, StringComparison.Ordinal);
        }
    }

    private sealed class ListLogger(List<string> log) : ILogger<PlacementSyncEngine>
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            log.Add(formatter(state, exception) + exception);
    }
}
