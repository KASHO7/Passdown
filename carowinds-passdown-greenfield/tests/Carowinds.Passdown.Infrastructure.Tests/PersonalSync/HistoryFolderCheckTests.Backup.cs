using Carowinds.Passdown.Infrastructure.Tests.Packaging;
using Microsoft.Data.Sqlite;
using static Carowinds.Passdown.Infrastructure.Tests.PersonalSync.FinalizedVersionReviewTests;

namespace Carowinds.Passdown.Infrastructure.Tests.PersonalSync;

/// <summary>A complete older backup is restored with the real Windows helper while the sync folder already has the originals of later days.</summary>
public sealed partial class HistoryFolderCheckTests
{
    [PowerShellFact]
    public async Task AfterRestoringACompleteOlderBackup_NoPastDateIsFinalizedAgain_AndTheOriginalsComeBack()
    {
        var (restored, sent, _) = await RestoreAnOlderBackupAsync();

        Assert.Empty(await FinalizeAsync(restored));
        await SyncAsync(restored);

        Assert.Equal(sent, await AllAsync(restored));
        Assert.Empty(await restored.Versions.ListAsync());
        Assert.Empty(await FinalizeAsync(restored));
        await restored.Config.UpdateAsync(settings => { Assert.Null(settings.RecoverUntilUtc); return settings; });

        // Only that wait is over: a day that begins afterwards is finalized as always.
        await DraftsAsync(restored, 5);
        Pass(restored, TimeSpan.FromDays(5));
        Assert.Equal([Day.AddDays(5)], await FinalizeAsync(restored));
    }

    /// <summary>Why the helper sets the mark: a folder copied back as it was is not noticed, because its database and its settings are equally old.</summary>
    [PowerShellFact]
    public async Task WithoutTheMarkOfTheHelper_TheOlderTextWouldTakeTheOriginalsPlace()
    {
        var (restored, sent, settingsOfTheBackup) = await RestoreAnOlderBackupAsync();
        await File.WriteAllBytesAsync(restored.Config.ConfigFilePath, settingsOfTheBackup);

        Assert.Equal([Day.AddDays(2)], await FinalizeAsync(restored));
        await SyncAsync(restored);

        Assert.NotEqual(sent[2].Id, (await AllAsync(restored))[2].Id);
        Assert.Equal(sent[2].Id, Assert.Single(await restored.Versions.ListAsync()).Identity.RecordId);
    }

    private async Task<(Computer Restored, List<(Guid Id, DateOnly Date, string Content, string? Pdf, DateTimeOffset At)> Sent, byte[] SettingsOfTheBackup)> RestoreAnOlderBackupAsync()
    {
        var (live, drive) = (Path.Combine(_root, "home", "Carowinds Passdown"), Path.Combine(_root, "drive", "Carowinds Operations Backups"));
        Directory.CreateDirectory(live);
        Directory.CreateDirectory(Path.Combine(_root, "drive"));
        var pc = await SentAsync(days: 2);
        await DraftsAsync(pc, 2);
        Store();
        var backup = await BackupHelper.RunAsync(_root, live, drive, "New-Backup $live $drive");
        Assert.True(Directory.Exists(backup), backup);

        await pc.Records.AddAsync(Record(Text(2), 2));
        await SyncAsync(pc);
        var sent = await AllAsync(pc);
        Store();
        Assert.Contains("before restore", await BackupHelper.RunAsync(_root, live, drive, $"(Restore-Data '{backup}' $live).Aside"), StringComparison.Ordinal);

        var copy = Path.Combine(_root, "restored.db");
        File.Copy(Path.Combine(live, "carowinds-passdown.db"), copy);
        File.Copy(Path.Combine(live, "sync-config.json"), pc.Config.ConfigFilePath, overwrite: true);
        var restored = WithoutDatabase(pc, copy);
        Pass(restored, TimeSpan.FromDays(3));
        return (restored, sent, await File.ReadAllBytesAsync(Path.Combine(backup, "Data", "sync-config.json")));

        // The simulated computer keeps its files under other names; this is its data folder as Windows has it.
        void Store()
        {
            SqliteConnection.ClearAllPools();
            File.Copy(pc.Database, Path.Combine(live, "carowinds-passdown.db"), overwrite: true);
            File.Copy(pc.Config.ConfigFilePath, Path.Combine(live, "sync-config.json"), overwrite: true);
            File.WriteAllText(Path.Combine(live, "device-id.txt"), $"{pc.Device}");
        }
    }
}
