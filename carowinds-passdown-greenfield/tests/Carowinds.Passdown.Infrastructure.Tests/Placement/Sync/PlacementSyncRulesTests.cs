using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;

namespace Carowinds.Passdown.Infrastructure.Tests.Placement.Sync;

/// <summary>Phase 43D2B: the merge rule and the file format alone, with generated histories (fixed seeds, so a failure repeats).</summary>
public sealed class PlacementSyncRulesTests
{
    private const string A = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string B = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private const string C = "cccccccccccccccccccccccccccccccc";
    private const string Key = "day/2026-10-17/guest-services/open";

    private static PlacementSyncValue Value(string text, params (string, long)[] seen) => new(text, PlacementSyncVersion.From(seen.Select(s => KeyValuePair.Create(s.Item1, s.Item2))));

    private static PlacementSyncField Merge(params PlacementSyncValue[] values) => values.Aggregate(PlacementSyncField.Empty, (f, v) => f.Merge([v]));

    [Fact]
    public void Each_comparison_of_two_versions_has_its_approved_result()
    {
        var first = Value("X", (A, 1));
        Assert.Equal("Y", Merge(first, Value("Y", (A, 1), (B, 1))).Values.Single().Value); // made knowing the first
        Assert.Equal("Y", Merge(Value("Y", (A, 2)), first).Values.Single().Value); // an older one arriving late
        Assert.Equal(PlacementSyncVersion.From([KeyValuePair.Create(A, 1L), KeyValuePair.Create(B, 4L)]), Merge(first, Value("X", (B, 4))).Values.Single().Seen); // the same choice
        Assert.True(Merge(first, Value("Y", (B, 1))).IsConflict);
        Assert.True(Merge(first, Value("", (B, 1))).IsConflict); // a clear is a choice
        Assert.True(Merge(first, Value("Y", (A, 1))).IsConflict); // two writers with one number: never a silent winner
        var known = Merge(first);
        Assert.Same(known, known.Merge([first])); // a repeated file changes nothing
        Assert.Equal("Y", Merge(Value("shipped"), Value("Y", (B, 1))).Values.Single().Value); // a value nobody chose gives way
    }

    [Fact]
    public void A_choice_that_knows_all_competing_ones_settles_them_for_good()
    {
        var x = Value("X", (A, 1));
        var y = Value("Y", (B, 1));
        var z = Value("Z", (C, 1));
        var settled = Value("Y", (A, 2), (B, 1), (C, 1));
        foreach (var order in Permutations([x, y, z, settled, x, y]))
        {
            Assert.Equal("Y", Merge(order).Values.Single().Value);
        }

        Assert.Equal(3, Merge(x, y, z).Values.Count);
    }

    /// <summary>
    /// Random edits, deliveries (late, repeated, out of order) and decisions on 2 to 4 computers. Nothing typed may disappear without
    /// someone having replaced it knowingly, and after everyone has everything all computers agree.
    /// </summary>
    [Fact]
    public void Any_order_and_repetition_converges_and_no_choice_is_lost_unseen()
    {
        for (var seed = 0; seed < 400; seed++)
        {
            var random = new Random(seed);
            var computers = new[] { A, B, C, "dddddddddddddddddddddddddddddddd" }.Take(2 + (seed % 3)).ToArray();
            var records = computers.ToDictionary(c => c, _ => new PlacementSyncRecords());
            var local = computers.ToDictionary(c => c, _ => new Dictionary<string, string>(StringComparer.Ordinal));
            var number = computers.ToDictionary(c => c, _ => 0L);
            var sent = new List<Dictionary<string, IReadOnlyList<PlacementSyncValue>>>();
            var choices = new List<PlacementSyncValue>();
            var keys = new[] { Key, "day/2026-10-17/guest-services/close", "day/2026-10-17/guest-services/closed", "rule/sales" };
            var none = new HashSet<string>();

            void Pass(string computer)
            {
                var r = records[computer];
                if (r.Capture(local[computer], none, computer, number[computer] + 1) is { Edits.Count: > 0 } capture)
                {
                    number[computer]++;
                    choices.AddRange(capture.Edits.Where(k => k == Key).Select(k => r.Fields[k].Shown!));
                }

                Write(computer);
                sent.Add(r.Fields.ToDictionary(f => f.Key, f => f.Value.Values));
            }

            void Write(string computer)
            {
                // The place exists everywhere, so nothing waits.
                local[computer]["place/guest-services/name"] = "G";
                local[computer]["place/sales/name"] = "S";
                var changes = records[computer].Plan(local[computer], none).Changes;
                foreach (var change in changes)
                {
                    local[computer][change.Key] = change.Value;
                }

                records[computer].MarkWritten(changes);
            }

            for (var step = 0; step < 60; step++)
            {
                var computer = computers[random.Next(computers.Length)];
                switch (random.Next(5))
                {
                    case 0 or 1:
                        var key = keys[random.Next(keys.Length)];
                        local[computer][key] = key.EndsWith("closed", StringComparison.Ordinal) ? (random.Next(2) == 0 ? "" : "Closed")
                            : key == "rule/sales" ? PlacementSyncText.Rule([new PlacementRuleVersion(new DateOnly(2026, 1, 1 + random.Next(9)), PlacementLocationRule.FollowsPark)])
                            : random.Next(4) == 0 ? "" : $"Synthetic {random.Next(6)}";
                        break;
                    case 2:
                        Pass(computer);
                        break;
                    case 3 when sent.Count > 0:
                        records[computer].Merge(sent[random.Next(sent.Count)]);
                        break;
                    case 4 when records[computer].Conflicts() is [var conflict, ..]:
                        number[computer]++;
                        var decision = conflict.Kind == PlacementSyncConflictKind.Values
                            ? new PlacementSyncDecision(PlacementSyncDecisionKind.Use, conflict.Candidates[random.Next(conflict.Candidates.Count)].Value)
                            : new PlacementSyncDecision((PlacementSyncDecisionKind)(1 + random.Next(3)));
                        records[computer].Decide(conflict.Id, conflict.Token, decision, computer, number[computer]);
                        break;
                }
            }

            foreach (var computer in computers)
            {
                Pass(computer);
            }

            for (var round = 0; round < 3; round++)
            {
                foreach (var computer in computers.OrderBy(_ => random.Next()))
                {
                    foreach (var file in sent.OrderBy(_ => random.Next()).ToArray())
                    {
                        records[computer].Merge(file);
                    }

                    Pass(computer);
                }
            }

            var reference = records[computers[0]];
            foreach (var computer in computers)
            {
                Assert.Equal(reference.Fields.Count, records[computer].Fields.Count);
                Assert.All(reference.Fields, f => Assert.True(PlacementSyncField.SameValues(f.Value.Values, records[computer].Fields[f.Key].Values), $"seed {seed}: {f.Key}"));
                Assert.Equal(reference.Conflicts().Select(c => c.Token), records[computer].Conflicts().Select(c => c.Token));
                foreach (var (key, field) in reference.Fields.Where(f => f.Value.Values.Count == 1 && PlacementSyncKeys.CanBeEmpty(f.Key) && reference.Conflicts().Count == 0))
                {
                    Assert.Equal(field.Values[0].Value, local[computer].GetValueOrDefault(key, ""));
                }
            }

            // Every choice ever made is there still, or was replaced by one that knew it.
            if (reference.Fields.TryGetValue(Key, out var final))
            {
                Assert.All(choices, c => Assert.True(final.Values.Any(v => v.Seen.Includes(c.Seen)), $"seed {seed}: a choice was lost"));
            }
        }
    }

    [Fact]
    public void Orders_changed_on_three_computers_come_out_the_same_and_keep_every_place()
    {
        for (var seed = 0; seed < 200; seed++)
        {
            var random = new Random(seed);
            var ids = new[] { "p1", "p2", "p3", "p4", "p5" };
            string Names(Dictionary<string, string> local) => local["order"];
            var locals = new[] { A, B, C }.Select((c, i) =>
            {
                var own = ids.Append($"own{i}").OrderBy(_ => random.Next()).ToArray();
                var local = own.ToDictionary(id => $"place/{id}/name", id => id, StringComparer.Ordinal);
                local["order"] = string.Join(' ', own);
                var records = new PlacementSyncRecords();
                records.Capture(local, new HashSet<string>(), c, 1);
                return (local, records);
            }).ToArray();
            var files = locals.Select(l => l.records.Fields.ToDictionary(f => f.Key, f => f.Value.Values)).ToArray();
            foreach (var (local, records) in locals)
            {
                foreach (var file in files.OrderBy(_ => random.Next()))
                {
                    records.Merge(file);
                }

                foreach (var change in records.Plan(local, new HashSet<string>()).Changes)
                {
                    local[change.Key] = change.Value;
                }
            }

            Assert.Equal(Names(locals[0].local), Names(locals[1].local));
            Assert.Equal(Names(locals[0].local), Names(locals[2].local));
            Assert.Equal(8, Names(locals[0].local).Split(' ').Distinct().Count());
        }
    }

    // ---- File format ----

    private static PlacementSyncFile Sample(string part = "2026-10") => PlacementSyncFileFormat.Create(A, part, new Dictionary<string, IReadOnlyList<PlacementSyncValue>>
    {
        [Key] = [Value("Synthetic Ünï \"One\"", (A, 4), (B, 2))],
        ["day/2026-10-17/guest-services/close"] = [Value("", (A, 3)), Value("Synthetic Two", (B, 9))],
        ["day/2026-10-17/guest-services/closed"] = [new PlacementSyncValue("Closed", PlacementSyncVersion.From([KeyValuePair.Create(A, 4L)]), new Dictionary<string, IReadOnlyList<string>> { ["open"] = ["Synthetic Old"] })],
        ["day/2026-10-18/guest-services/note"] = [Value("from a later version", (B, 1))],
    });

    [Fact]
    public void The_same_contents_are_the_same_text_and_come_back_whole()
    {
        var text = PlacementSyncFileFormat.Write(Sample());
        Assert.Equal(text, PlacementSyncFileFormat.Write(Sample() with { Fields = Sample().Fields.Reverse().ToDictionary() }));
        var (status, file) = PlacementSyncFileFormat.Read(text, A);
        Assert.Equal(PlacementSyncFileStatus.Valid, status);
        Assert.Equal(4, file!.Edits);
        Assert.Equal(text, PlacementSyncFileFormat.Write(file)); // also the field this version doesn't know
        Assert.NotNull(PlacementSyncFileFormat.PublicationOf(text));
        Assert.Contains("\"Format\": \"carowinds-admissions-placement\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', text);
    }

    /// <summary>The content is changed and the publication recalculated, so each case reaches its own check.</summary>
    private static PlacementSyncFileStatus ReadChanged(string old, string with, string computer = A)
    {
        var text = PlacementSyncFileFormat.Write(Sample());
        Assert.Contains(old, text, StringComparison.Ordinal);
        var at = text.IndexOf(old, StringComparison.Ordinal);
        text = text[..at] + with + text[(at + old.Length)..];
        var publication = PlacementSyncFileFormat.Write(Sample())[19..83];
        var blank = text.Replace(publication, new string('0', 64), StringComparison.Ordinal);
        return PlacementSyncFileFormat.Read(blank.Replace(new string('0', 64), Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(blank))), StringComparison.Ordinal), computer).Status;
    }

    [Fact]
    public void Every_kind_of_bad_file_is_recognized()
    {
        var text = PlacementSyncFileFormat.Write(Sample());
        Assert.Equal(PlacementSyncFileStatus.Valid, ReadChanged("Synthetic Two", "Synthetic Three"));
        for (var length = 0; length < text.Length - 1; length += 7)
        {
            Assert.NotEqual(PlacementSyncFileStatus.Valid, PlacementSyncFileFormat.Read(text[..length], A).Status);
        }

        Assert.Equal(PlacementSyncFileStatus.Incomplete, PlacementSyncFileFormat.Read("", A).Status);
        Assert.Equal(PlacementSyncFileStatus.Incomplete, PlacementSyncFileFormat.Read(text[..(text.Length / 2)] + "\"", A).Status);
        Assert.Equal(PlacementSyncFileStatus.Malformed, PlacementSyncFileFormat.Read(text.Replace("Synthetic Two", "Synthetic Twa", StringComparison.Ordinal), A).Status);
        Assert.Equal(PlacementSyncFileStatus.Malformed, PlacementSyncFileFormat.Read("{}", A).Status);
        Assert.Equal(PlacementSyncFileStatus.Malformed, PlacementSyncFileFormat.Read("[{}", A).Status);
        Assert.Equal(PlacementSyncFileStatus.UnsupportedVersion, ReadChanged("\"FormatVersion\": 1", "\"FormatVersion\": 2"));
        Assert.Equal(PlacementSyncFileStatus.Malformed, ReadChanged("\"FormatVersion\": 1", "\"FormatVersion\": 0"));
        Assert.Equal(PlacementSyncFileStatus.InvalidComputer, ReadChanged("\"Computer\": \"a", "\"Computer\": \"../a"));
        Assert.Equal(PlacementSyncFileStatus.InvalidComputer, ReadChanged("Format", "Format", B));
        Assert.Equal(PlacementSyncFileStatus.InvalidVersion, ReadChanged($"\"{A}\": 4", $"\"{A}\": 5")); // later than its own latest edit
        Assert.Equal(PlacementSyncFileStatus.InvalidVersion, ReadChanged($"\"{B}\": 2", $"\"{B}\": -2"));
        Assert.Equal(PlacementSyncFileStatus.InvalidVersion, ReadChanged($"\"{B}\": 2", "\"office\": 2"));
        Assert.Equal(PlacementSyncFileStatus.InvalidVersion, ReadChanged($"\"{B}\": 2", $"\"{A}\": 2"));
        Assert.Equal(PlacementSyncFileStatus.DuplicateField, ReadChanged("guest-services/open\"", "guest-services/close\""));
        Assert.Equal(PlacementSyncFileStatus.DuplicateField, ReadChanged("2026-10-18", "2026-10-17"));
        Assert.Equal(PlacementSyncFileStatus.DuplicateField, ReadChanged("\"Value\": \"\"", "\"Value\": \"Synthetic Two\""));
        Assert.Equal(PlacementSyncFileStatus.InvalidValue, ReadChanged("\"Value\": \"Closed\"", "\"Value\": \"Shut\""));
        Assert.Equal(PlacementSyncFileStatus.InvalidValue, ReadChanged("2026-10-18", "2026-11-18")); // in the wrong month's file
        Assert.Equal(PlacementSyncFileStatus.InvalidValue, ReadChanged("2026-10-18", "2026-10-99"));
        Assert.Equal(PlacementSyncFileStatus.InvalidValue, ReadChanged("guest-services/open", "custom-1/open")); // means something else on each computer
        Assert.Equal(PlacementSyncFileStatus.InvalidValue, ReadChanged("\"Synthetic Two\"", "null"));
    }

    [Theory]
    [InlineData("place/sales/name", "")]
    [InlineData("place/sales/visible", "Maybe")]
    [InlineData("place/sales/color", "red")]
    [InlineData("person/p1/role", "Owner")]
    [InlineData("person/p1/role", "7")]
    [InlineData("person/p1/active", "")]
    [InlineData("person/p1/same-as", "p2")]
    [InlineData("order", "a b a")]
    [InlineData("rule/sales", "[]")]
    [InlineData("rule/sales", "[{\"From\":null,\"Kind\":\"9\",\"Weekdays\":[],\"Seasons\":[],\"Park\":true}]")]
    [InlineData("choice/sales/2026-10-17", "Sometimes")]
    [InlineData("range/x-1", "{\"Place\":\"sales\",\"From\":\"2026-10-17\",\"To\":\"2026-10-01\",\"State\":\"Open\",\"Created\":\"2026-01-01T00:00:00.0000000Z\"}")]
    [InlineData("day/2026-10-17/breaker/4", "Synthetic")]
    [InlineData("day/../../x", "Synthetic")]
    public void Impossible_values_are_refused(string key, string value) => Assert.False(PlacementSyncKeys.IsValid(key, value));

    private static IEnumerable<PlacementSyncValue[]> Permutations(PlacementSyncValue[] items) => items.Length <= 1
        ? [items]
        : items.SelectMany((item, i) => Permutations([.. items.Where((_, j) => j != i)]).Select(rest => rest.Prepend(item).ToArray()));
}
