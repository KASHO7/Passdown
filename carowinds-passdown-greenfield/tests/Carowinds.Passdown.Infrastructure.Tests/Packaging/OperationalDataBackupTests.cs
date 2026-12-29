using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Carowinds.Passdown.Infrastructure.Storage;
using Carowinds.Passdown.Infrastructure.Tests.PersonalSync;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Carowinds.Passdown.Infrastructure.Tests.Packaging;

/// <summary>The two Windows helpers for the operational data (packaging/windows/OperationalDataBackup.ps1), with made-up data and the app's real database.</summary>
public sealed class OperationalDataBackupTests : IDisposable
{
    private const string Device = "aaaaaaaa-0000-4000-8000-000000000001";
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"passdown-backup-é %23 {Guid.NewGuid():N}");
    private readonly string _live;
    private readonly string _drive;

    public OperationalDataBackupTests()
    {
        _live = Path.Combine(_root, "Local", "Carowinds Passdown");
        _drive = Path.Combine(_root, "drive", "Carowinds Operations Backups");
        Directory.CreateDirectory(Path.Combine(_root, "drive"));
        var db = new SqliteConnectionFactory(Path.Combine(_live, "carowinds-passdown.db"));
        new MigrationRunner(db, FinalizedVersionPreservationTests.AllMigrations(), NullLogger<MigrationRunner>.Instance).Run();
        SqliteConnection.ClearAllPools();
        Put("device-id.txt", Device);
        Put("sync-config.json", """{ "PersonalSyncEnabled": true, "SyncRootPath": "SHARED", "LastKnownSyncSpaceId": null }""".Replace("SHARED", Path.Combine(_root, "drive", "shared").Replace("\\", "\\\\", StringComparison.Ordinal), StringComparison.Ordinal));
        foreach (var name in Kept)
        {
            Put(name, $"made-up content of {name}");
        }
    }

    /// <summary>One of each kind the app keeps today, of the coming Placement Sync, and one nobody has heard of.</summary>
    private static readonly string[] Kept =
    [
        "admissions-placement.json", "admissions-placement-rules.json", "admissions-roster.json", "morning-message-v2.json", "associate-passdown-template.json", "appearance.json", "updates.json",
        "history-folder-check.json", "damaged-sync-manifest-1.json", "kept-history-files/2026-11-16-é.pdf", "placement-sync-state/computer.json", "placement-backups/one/admissions-roster.json", "something-new/a.bin",
        "kept-history-files/not-a.lock",
    ];

    private static readonly string[] NotNeeded = ["logs/app.log", "backups/carowinds-passdown-old.db", "weather-cache.json", "scheduled-refresh.lock", "sync-config.json.lock"];

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [PowerShellFact]
    public async Task ABackup_HoldsEverythingTheAppKeeps_AndLeavesTheDataAndEarlierBackupsAlone()
    {
        foreach (var name in NotNeeded)
        {
            Put(name, "not needed");
        }

        var before = Files(_live);
        var first = await BackUpAsync();
        var earlier = Files(first);
        var second = await BackUpAsync();

        Assert.NotEqual(first, second);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2} \d{6} ", Path.GetFileName(second));
        Assert.Equal(before.Keys.Except(NotNeeded).Order(StringComparer.Ordinal), Files(Path.Combine(second, "Data")).Keys);
        Assert.All(Files(Path.Combine(second, "Data")), file => Assert.Equal(before[file.Key], file.Value));
        Assert.Equal(before, Files(_live).Where(file => file.Key != "personal-sync.lock").ToDictionary());
        Assert.Equal(earlier, Files(first));
        Assert.Equal(Device, await RunAsync($"(Read-Backup '{second}').DeviceId"));
    }

    [PowerShellFact]
    public async Task ABackup_IsRefused_WhenItCouldNotBeReliedOn()
    {
        Assert.Contains("is running", await RunAsync("function Get-AppProcess { return @(1) }; New-Backup $live $drive"), StringComparison.Ordinal);
        foreach (var place in new[] { _live, Path.Combine(_live, "sub"), Path.Combine(_root, "Local"), Path.Combine(_root, "drive", "shared", "b") })
        {
            Assert.Contains("This place can't be used", await RunAsync($"New-Backup $live '{place}'"), StringComparison.Ordinal);
        }

        Assert.Contains("another drive", await RunAsync($"New-Backup $live '{Path.Combine(_root, "elsewhere")}'"), StringComparison.Ordinal);
        using (File.Open(Path.Combine(_live, "personal-sync.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Contains("in use", await RunAsync("New-Backup $live $drive"), StringComparison.Ordinal);
        }

        Put("carowinds-passdown.db-journal", "left by a crash");
        Assert.Contains("did not end normally", await RunAsync("New-Backup $live $drive"), StringComparison.Ordinal);
        Assert.Empty(Directory.Exists(_drive) ? Directory.GetFileSystemEntries(_drive) : []);
    }

    [PowerShellFact]
    public async Task WhileABackupRuns_TheAppsLocksAreHeld_AndFreeAfterwards()
    {
        const string look = "foreach ($n in 'scheduled-refresh.lock', 'personal-sync.lock') { try { [IO.File]::Open((Join-Path $live $n), 'OpenOrCreate', 'ReadWrite', 'None').Dispose(); 'free' } catch { 'held' } }";
        var seen = await RunAsync($$"""function Assert-Space { $script:seen = @({{look}}) -join ' ' }; [void](New-Backup $live $drive); $script:seen; @({{look}}) -join ' '""");
        Assert.Equal(["held held", "free free"], seen.Split('\n', StringSplitOptions.TrimEntries));
    }

    [PowerShellFact]
    public async Task ABackupThatDidNotFinish_KeepsANameThatSaysSo()
    {
        Assert.Contains("unplugged", await RunAsync("$script:n = 0; $copy = ${function:Copy-One}; function Copy-One($a, $b) { if (++$script:n -gt 3) { throw 'unplugged' }; & $copy $a $b }; New-Backup $live $drive"), StringComparison.Ordinal);
        Assert.Contains("changed while it was copied", await RunAsync("$check = ${function:Get-Total}; function Get-Total($f) { [IO.File]::AppendAllText((Join-Path $live 'appearance.json'), 'x'); & $check $f }; New-Backup $live $drive"), StringComparison.Ordinal);
        Damage(Path.Combine(_live, "carowinds-passdown.db"), 4096); // the head of a page; damage in unused space is no damage
        Assert.Contains("database check failed", await RunAsync("New-Backup $live $drive"), StringComparison.Ordinal);

        var left = Directory.GetDirectories(_drive);
        Assert.Equal(3, left.Length);
        Assert.All(left, folder => Assert.StartsWith("INCOMPLETE ", Path.GetFileName(folder), StringComparison.Ordinal));
        Assert.Contains("not finished", await RunAsync($"Read-Backup '{left.Order().First()}'"), StringComparison.Ordinal);
    }

    [PowerShellFact]
    public async Task ADamagedBackup_IsNoticed_AndNothingIsRestoredFromIt()
    {
        var backup = await BackUpAsync();
        var before = Files(_live);
        var data = Path.Combine(backup, "Data");
        await ExpectAsync("A file is damaged", Path.Combine(data, "admissions-roster.json"), file => Damage(file, 3));
        await ExpectAsync("A file is damaged", Path.Combine(data, "carowinds-passdown.db"), file => Damage(file, 5000));
        await ExpectAsync("A file is missing", Path.Combine(data, "kept-history-files", "2026-11-16-é.pdf"), File.Delete);
        await ExpectAsync("doesn't belong here", Path.Combine(data, "added.txt"), file => File.WriteAllText(file, "x"));
        await ExpectAsync("description of this backup is damaged", Path.Combine(backup, "backup-info.json"), file => Damage(file, 40));
        await ExpectAsync("was not finished", Path.Combine(backup, "backup-info.sha256"), File.Delete);

        Assert.Equal(before, Files(_live));
        Assert.Equal([_live], Directory.GetDirectories(Path.Combine(_root, "Local")));

        async Task ExpectAsync(string text, string file, Action<string> change)
        {
            var bytes = File.Exists(file) ? await File.ReadAllBytesAsync(file) : null;
            change(file);
            Assert.Contains(text, await RunAsync($"Restore-Data '{backup}' $live"), StringComparison.Ordinal);
            File.Delete(file);
            if (bytes is not null)
            {
                await File.WriteAllBytesAsync(file, bytes);
            }
        }
    }

    [PowerShellFact]
    public async Task ARestore_BringsEverythingBack_KeepsTheIdentity_AndSetsThePresentDataAside()
    {
        var backup = await BackUpAsync();
        var saved = Files(Path.Combine(backup, "Data"));
        Put("admissions-roster.json", "newer");
        Put("made-later.json", "newer");
        var present = Files(_live);

        var aside = (await RunAsync($"(Restore-Data '{backup}' $live).Aside")).Trim();

        Assert.Equal(present, Files(aside));
        var restored = Files(_live);
        Assert.Equal(saved.Keys, restored.Keys);
        Assert.Equal(["sync-config.json"], restored.Where(file => file.Value != saved[file.Key]).Select(file => file.Key));
        Assert.Equal(Device, await File.ReadAllTextAsync(Path.Combine(_live, "device-id.txt")));
        Assert.Equal(saved, Files(Path.Combine(backup, "Data")));

        // And back again: what was restored is set aside in turn.
        await RunAsync($"[void](Restore-SetAside '{aside}' $live)");
        Assert.Equal("newer", await File.ReadAllTextAsync(Path.Combine(_live, "made-later.json")));
        Assert.Equal(present.Keys, Files(_live).Keys);
        Assert.Equal(restored, Files(Assert.Single(Directory.GetDirectories(Path.Combine(_root, "Local"), "* before restore *"))).Where(file => !file.Key.EndsWith(".lock", StringComparison.Ordinal) || saved.ContainsKey(file.Key)).ToDictionary());
    }

    [PowerShellFact]
    public async Task ARestoreThatFails_LeavesThePresentDataInPlace_OrCompleteAndEasyToPutBack()
    {
        var backup = await BackUpAsync();
        var before = Files(_live);
        const string failing = "$script:n = 0; function Move-Folder($a, $b) { if (++$script:n -in ({0})) {{ throw 'in use' }}; [IO.Directory]::Move($a, $b) }";
        string Fail(string at) => failing.Replace("{0}", at, StringComparison.Ordinal).Replace("{{", "{", StringComparison.Ordinal).Replace("}}", "}", StringComparison.Ordinal);

        Assert.Contains("nothing was changed", await RunAsync($"{Fail("1")}; Restore-Data '{backup}' $live"), StringComparison.Ordinal);
        Assert.Equal(before, Files(_live));
        Assert.Contains("back in its place, unchanged", await RunAsync($"{Fail("2")}; Restore-Data '{backup}' $live"), StringComparison.Ordinal);
        Assert.Equal(before, Files(_live));
        Assert.Contains("complete in this folder", await RunAsync($"{Fail("2, 3")}; Restore-Data '{backup}' $live"), StringComparison.Ordinal);
        Assert.False(Directory.Exists(_live));
        Assert.Equal(before, Files(Assert.Single(Directory.GetDirectories(Path.Combine(_root, "Local"), "* before restore *"))));

        Assert.Contains("A restore was interrupted", await RunAsync("Start-Backup"), StringComparison.Ordinal);
        await RunAsync("[void](Restore-SetAside @(Get-SetAside $live)[0] $live)");
        Assert.Equal(before.Keys, Files(_live).Keys);
        Assert.Equal(["sync-config.json"], Files(_live).Where(file => file.Value != before[file.Key]).Select(file => file.Key));
    }

    [PowerShellFact]
    public async Task ADatabaseOfANewerVersion_IsNotRestored()
    {
        using (var connection = new SqliteConnection($"Data Source={Path.Combine(_live, "carowinds-passdown.db")};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version = 20;";
            command.ExecuteNonQuery();
        }

        var backup = await BackUpAsync(); // keeping it is always right
        var before = Files(_live);
        Assert.Contains("newer version of the app", await RunAsync($"Restore-Data '{backup}' $live"), StringComparison.Ordinal);
        Assert.Equal(before, Files(_live));
    }

    [PowerShellFact]
    public async Task ATestRestore_TouchesNothingButItsOwnFolder()
    {
        var backup = await BackUpAsync();
        var (before, target) = (Files(_live), Path.Combine(_root, "test restore"));
        await RunAsync($"[void](Restore-Test '{backup}' '{target}' $live)");

        Assert.Equal(Files(Path.Combine(backup, "Data")), Files(target));
        Assert.Equal(before, Files(_live));
        Assert.Contains("exists already", await RunAsync($"Restore-Test '{backup}' '{target}' $live"), StringComparison.Ordinal);
        Assert.Contains("This place can't be used", await RunAsync($"Restore-Test '{backup}' '{Path.Combine(_live, "x")}' $live"), StringComparison.Ordinal);
    }

    [PowerShellFact]
    public async Task TheMark_ChangesOnlyItsOwnEntry()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "mark")).FullName;
        var file = Path.Combine(folder, "sync-config.json");
        const string time = @"""RecoverUntilUtc"": ""\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{7}Z""";
        Assert.Equal("off", await RunAsync($"Set-RecoveryMark '{folder}'"));
        foreach (var (text, sync, expected) in new[]
        {
            ("{\n  \"PersonalSyncEnabled\": true,\n  \"RecoverUntilUtc\": null,\n  \"NewestHistoryStateUtc\": \"2026-12-27T22:30:04.481062+00:00\"\n}", "on", "{\n  \"PersonalSyncEnabled\": true,\n  MARK,\n  \"NewestHistoryStateUtc\": \"2026-12-27T22:30:04.481062+00:00\"\n}"),
            ("{ \"PersonalSyncEnabled\": true }", "on", "{ MARK, \"PersonalSyncEnabled\": true }"), // RC.17
            ("{ \"PersonalSyncEnabled\": false, \"RecoverUntilUtc\": \"2026-01-01T00:00:00Z\" }", "off", "{ \"PersonalSyncEnabled\": false, MARK }"),
            ("{}", "off", "{ MARK }"),
            ("not json", "unreadable", "not json"),
        })
        {
            await File.WriteAllTextAsync(file, text);
            Assert.Equal(sync, await RunAsync($"Set-RecoveryMark '{folder}'"));
            Assert.Matches("^" + Regex.Escape(expected).Replace("MARK", time, StringComparison.Ordinal) + "$", await File.ReadAllTextAsync(file));
            Assert.Equal([file], Directory.GetFiles(folder));
        }
    }

    [PowerShellFact]
    public async Task TheRestoreWindow_ChangesNothing_UntilTheRightCaseIsChosenAndConfirmed()
    {
        var backup = await BackUpAsync();
        var before = Files(_live);

        Assert.Contains("Don't restore on an additional computer", await WindowAsync("", "2", "1", "3"), StringComparison.Ordinal);
        Assert.Contains("Not confirmed", await WindowAsync("", "2", "1", "1", "restore"), StringComparison.Ordinal);
        Assert.Contains("Not confirmed", await WindowAsync("", "2", "1", "2", "no"), StringComparison.Ordinal);
        Assert.Contains("Nothing was chosen", await WindowAsync("", "2", ""), StringComparison.Ordinal);
        Put("device-id.txt", "bbbbbbbb-0000-4000-8000-000000000001");
        Assert.Contains("made on another computer", await WindowAsync("", "2", "1", "1"), StringComparison.Ordinal);
        Put("device-id.txt", Device);
        Assert.Equal(before, Files(_live));
        Assert.Equal([_live], Directory.GetDirectories(Path.Combine(_root, "Local")));

        var said = await WindowAsync("", "2", "1", "1", "RESTORE");
        Assert.Contains("RESULT: OK", said, StringComparison.Ordinal);
        Assert.Contains("version 19: needs 0.1.0-rc.18", said, StringComparison.Ordinal);
        Assert.Contains("WARNING: everything changed after", said, StringComparison.Ordinal);
        Assert.Contains("Sync Now", said, StringComparison.Ordinal);

    }

    [PowerShellFact]
    public async Task AComputerWithoutAnIdentity_IsTheSameOne_OnlyIfItHasTheSameName()
    {
        var backup = await BackUpAsync();
        Directory.Move(_live, Path.Combine(_root, "gone"));

        Assert.Contains("made on another computer", await WindowAsync("function Get-ComputerName { 'NEW-PC' }", "2", "1", "1"), StringComparison.Ordinal);
        Assert.False(Directory.Exists(_live));
        Assert.Contains("RESULT: OK", await WindowAsync("function Get-ComputerName { 'NEW-PC' }", "2", "1", "2", "REPLACE", "RESTORE"), StringComparison.Ordinal);
        Assert.Equal(Device, await File.ReadAllTextAsync(Path.Combine(_live, "device-id.txt")));
        Assert.True(Directory.Exists(backup));
    }

    [PowerShellFact]
    public async Task AnEmptyDatabaseAfterAnInterruptedRestore_IsNotBackedUp_AndTheEarlierDataIsOffered()
    {
        var earlier = _live + " before restore 2026-12-28 120000";
        CopyFolder(_live, earlier); // the app was opened: its new database has no records

        Assert.Contains("A restore was interrupted", await RunAsync("Start-Backup"), StringComparison.Ordinal);
        Assert.Contains("A restore was interrupted", await WindowAsync("", ""), StringComparison.Ordinal);
        AddRecord();
        Assert.DoesNotContain("A restore was interrupted", await WindowAsync("", ""), StringComparison.Ordinal);
        var said = await WindowAsync("", "3", "1", "RESTORE");
        Assert.Contains("everything changed since then is missing", said, StringComparison.Ordinal);
        Assert.Contains("RESULT: OK - put back", said, StringComparison.Ordinal);
    }

    [PowerShellFact]
    public async Task ABackupWithSyncOff_SaysBeforeTheConfirmation_ThatNothingWillWait()
    {
        const string warning = "Personal Sync is OFF in this data";
        var on = await File.ReadAllTextAsync(Path.Combine(_live, "sync-config.json"));
        await BackUpAsync();
        Assert.DoesNotContain(warning, await WindowAsync("", "2", "1", "1", "no"), StringComparison.Ordinal);
        Put("sync-config.json", on.Replace("true", "false", StringComparison.Ordinal));
        await BackUpAsync();
        Put("sync-config.json", on);

        var said = await WindowAsync("", "2", "1", "1", "no");
        Assert.Contains(warning, said, StringComparison.Ordinal);
        Assert.Contains("Personal Sync is ON now", said, StringComparison.Ordinal);
        Assert.Contains("do not open it with RC.17", said, StringComparison.Ordinal);
        Assert.Contains("Not confirmed", said, StringComparison.Ordinal);
    }

    [PowerShellFact]
    public async Task AnAppOpenedDuringTheBackup_LeavesItUnfinished()
    {
        Assert.Contains("is running", await RunAsync("$script:n = 0; function Get-AppProcess { if (++$script:n -gt 1) { return @(1) }; return @() }; New-Backup $live $drive"), StringComparison.Ordinal);
        Assert.StartsWith("INCOMPLETE ", Path.GetFileName(Assert.Single(Directory.GetDirectories(_drive))), StringComparison.Ordinal);
    }

    private void AddRecord()
    {
        using var connection = new SqliteConnection($"Data Source={Path.Combine(_live, "carowinds-passdown.db")};Pooling=False;Foreign Keys=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name, type, \"notnull\", dflt_value FROM pragma_table_info('operational_notes');";
        var columns = new List<string>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                if (reader.GetInt64(2) == 1 && reader.IsDBNull(3))
                {
                    columns.Add(reader.GetString(0));
                }
            }
        }

        command.CommandText = $"INSERT INTO operational_notes ({string.Join(", ", columns)}) VALUES ({string.Join(", ", columns.Select(_ => "1"))});";
        command.ExecuteNonQuery();
    }

    private static void CopyFolder(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    /// <summary>The restore window with these answers, one after the other.</summary>
    private Task<string> WindowAsync(string setup, params string[] answers) => RunAsync($$"""
            {{setup}}
            function Write-Host($t) { "$t" }
            $script:answers = New-Object Collections.Queue; foreach ($a in @({{string.Join(", ", answers.Select(answer => $"'{answer}'"))}})) { $script:answers.Enqueue($a) }
            function Read-Host($t) { return $script:answers.Dequeue() }
            function Select-Drive { return [pscustomobject]@{ Root = $drive; Encrypted = 'yes' } }
            function Select-One($Text, $Names) { $n = Ask $Text; if ($n) { return [int]$n - 1 }; Stop-Here 'Nothing was chosen. Nothing was changed.' }
            Start-Restore
            """);

    [Fact]
    public void TheScripts_KnowTheAppsDatabase_WorkInWindowsPowerShell_AndDeleteNothing()
    {
        var script = File.ReadAllText(BackupHelper.ScriptPath);
        Assert.Contains($"$KnownDatabaseVersion = {FinalizedVersionPreservationTests.AllMigrations().Max(migration => migration.Version)} ", script, StringComparison.Ordinal);
        Assert.Contains($"if ($Version -eq {FinalizedVersionPreservationTests.AllMigrations().Max(migration => migration.Version)})", script, StringComparison.Ordinal);
        Assert.DoesNotContain(script, character => character > 127); // Windows PowerShell 5.1 reads a file without a mark as ANSI
        foreach (var word in new[] { "Remove-Item", "::Delete", ".Delete(", "Clear-Content", "rmdir" })
        {
            Assert.DoesNotContain(word, script, StringComparison.OrdinalIgnoreCase);
        }

        foreach (var (name, action) in new[] { ("Back Up Operational Data.cmd", "Backup"), ("Restore Operational Data.cmd", "Restore") })
        {
            var text = File.ReadAllText(Path.Combine(Path.GetDirectoryName(BackupHelper.ScriptPath)!, name));
            Assert.Contains($"-File \"%SCRIPT%\" -Action {action}", text, StringComparison.Ordinal);
            Assert.DoesNotContain("del ", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    private async Task<string> BackUpAsync()
    {
        var made = await RunAsync("New-Backup $live $drive");
        Assert.True(Directory.Exists(made), made);
        return made;
    }

    private Task<string> RunAsync(string lines) => BackupHelper.RunAsync(_root, _live, _drive, lines);

    private void Put(string name, string text)
    {
        var path = Path.Combine(_live, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static void Damage(string file, int at)
    {
        var bytes = File.ReadAllBytes(file);
        for (var i = at; i < Math.Min(at + 200, bytes.Length); i++)
        {
            bytes[i] ^= 0xFF;
        }

        File.WriteAllBytes(file, bytes);
    }

    private static Dictionary<string, string> Files(string folder) => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
        .ToDictionary(path => Path.GetRelativePath(folder, path).Replace('\\', '/'), path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))).OrderBy(file => file.Key, StringComparer.Ordinal).ToDictionary();
}
