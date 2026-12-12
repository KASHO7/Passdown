using System.Text;
using Carowinds.Passdown.Application.MorningMessage;
using Carowinds.Passdown.Infrastructure;
using Carowinds.Passdown.Infrastructure.Clipboard;
using Carowinds.Passdown.Infrastructure.Preferences;

namespace Carowinds.Passdown.Infrastructure.Tests.Preferences;

/// <summary>Phase 39 (spec §24.7): the local, never-synchronized Morning Message store.</summary>
public sealed class FileMorningMessageStoreTests : IDisposable
{
    private static readonly DateOnly Date = new(2026, 12, 5);
    private static readonly MorningMessageContent Sample = new("note", "Admission One: A covered by B", "- Reminder", "- OD note");

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"carowinds-morning-message-tests-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private string FilePath => Path.Combine(_directory, "morning-message-v2.json");

    private FileMorningMessageStore NewStore() => new(FilePath);

    [Fact]
    public async Task MissingFile_ReturnsDefaults_AndNeverWrites()
    {
        var store = NewStore();

        Assert.Equal(MorningMessagePreferences.BuiltIn, await store.LoadPreferencesAsync());
        Assert.Equal(MorningMessageContent.Empty, await store.LoadContentAsync(Date));
        Assert.Null(await store.LoadMostRecentBeforeAsync(Date));
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public async Task ContentAndPreferences_SurviveARestart_PerDate()
    {
        await NewStore().SaveContentAsync(Date, Sample);
        await NewStore().SavePreferencesAsync(new MorningMessagePreferences("Gooood Morning!", IncludeWeather: false, IncludeDapPlacementHeading: false));

        var reloaded = NewStore();
        Assert.Equal(Sample, await reloaded.LoadContentAsync(Date));
        Assert.Equal(MorningMessageContent.Empty, await reloaded.LoadContentAsync(Date.AddDays(1)));
        Assert.Equal(new MorningMessagePreferences("Gooood Morning!", false, false), await reloaded.LoadPreferencesAsync());
    }

    [Fact]
    public async Task IncludePlacement_DefaultsOn_AndSurvivesARestart()
    {
        Assert.True((await NewStore().LoadPreferencesAsync()).IncludePlacement);
        await NewStore().SavePreferencesAsync(MorningMessagePreferences.BuiltIn with { IncludePlacement = false });

        Assert.False((await NewStore().LoadPreferencesAsync()).IncludePlacement);
    }

    [Fact]
    public async Task SavingEmptyContent_RemovesTheDate()
    {
        var store = NewStore();
        await store.SaveContentAsync(Date, Sample);
        await store.SaveContentAsync(Date, MorningMessageContent.Empty);

        Assert.Equal(MorningMessageContent.Empty, await store.LoadContentAsync(Date));
        Assert.DoesNotContain("2026-12-05", await File.ReadAllTextAsync(FilePath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task KeepsOnlyTheMostRecentSixtyDates()
    {
        var store = NewStore();
        for (var day = 0; day < FileMorningMessageStore.RetainedDates + 5; day++)
        {
            await store.SaveContentAsync(Date.AddDays(day), Sample);
        }

        Assert.Equal(MorningMessageContent.Empty, await store.LoadContentAsync(Date.AddDays(4)));
        Assert.Equal(Sample, await store.LoadContentAsync(Date.AddDays(5)));
        Assert.Equal(Sample, await store.LoadContentAsync(Date.AddDays(FileMorningMessageStore.RetainedDates + 4)));
    }

    [Fact]
    public async Task MostRecentBefore_SkipsTheSameAndLaterDates()
    {
        var store = NewStore();
        await store.SaveContentAsync(Date.AddDays(-3), Sample with { Reminders = "- older" });
        await store.SaveContentAsync(Date.AddDays(-1), Sample with { Reminders = "- newest earlier" });
        await store.SaveContentAsync(Date, Sample with { Reminders = "- same day" });
        await store.SaveContentAsync(Date.AddDays(1), Sample with { Reminders = "- later" });

        var found = await store.LoadMostRecentBeforeAsync(Date);

        Assert.Equal(Date.AddDays(-1), found?.OperatingDate);
        Assert.Equal("- newest earlier", found?.Content.Reminders);
    }

    [Fact]
    public async Task MalformedFile_FallsBackToDefaults_AndTheNextSaveRepairsIt()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(FilePath, "{ not json");
        var store = NewStore();

        Assert.Equal(MorningMessagePreferences.BuiltIn, await store.LoadPreferencesAsync());
        Assert.Equal(MorningMessageContent.Empty, await store.LoadContentAsync(Date));

        await store.SaveContentAsync(Date, Sample);
        Assert.Equal(Sample, await NewStore().LoadContentAsync(Date));
    }

    [Fact]
    public async Task ConcurrentSaves_LoseNothing()
    {
        var store = NewStore();
        await Task.WhenAll(Enumerable.Range(0, 20).Select(day => store.SaveContentAsync(Date.AddDays(day), Sample)));

        for (var day = 0; day < 20; day++)
        {
            Assert.Equal(Sample, await store.LoadContentAsync(Date.AddDays(day)));
        }
    }

    /// <summary>The retired Phase 29–30 Builder's files are a different name and are never read, written or deleted.</summary>
    [Fact]
    public async Task RetiredBuilderFiles_AreNeverTouched()
    {
        Directory.CreateDirectory(_directory);
        string[] legacy = ["morning-message.json", "morning-message-content.json", "morning-message-sync-state.json"];
        foreach (var name in legacy)
        {
            await File.WriteAllTextAsync(Path.Combine(_directory, name), "{\"Greeting\":\"legacy\"}");
        }

        var before = legacy.ToDictionary(name => name, name => (File.ReadAllText(Path.Combine(_directory, name)), File.GetLastWriteTimeUtc(Path.Combine(_directory, name))));
        var store = NewStore();
        await store.SaveContentAsync(Date, Sample);
        await store.SavePreferencesAsync(MorningMessagePreferences.BuiltIn);
        Assert.Equal(MorningMessagePreferences.DefaultGreeting, (await store.LoadPreferencesAsync()).Greeting);

        foreach (var name in legacy)
        {
            var path = Path.Combine(_directory, name);
            Assert.Equal(before[name], (File.ReadAllText(path), File.GetLastWriteTimeUtc(path)));
        }

        Assert.DoesNotContain(legacy, name => Path.GetFileName(FileMorningMessageStore.DefaultPath) == name);
    }

    [Fact]
    public void DefaultPath_IsLocalAppData_NotTheSyncFolder()
    {
        Assert.Equal(AppPaths.LocalApplicationDataDirectory, Path.GetDirectoryName(FileMorningMessageStore.DefaultPath));
        Assert.Equal("morning-message-v2.json", Path.GetFileName(FileMorningMessageStore.DefaultPath));
    }
}

/// <summary>Phase 39: the Windows CF_HTML payload (pure; verified on every platform).</summary>
public sealed class CfHtmlPayloadTests
{
    [Fact]
    public void Offsets_PointAtTheExactUtf8Bytes_AndThePayloadEndsWithOneNul()
    {
        const string fragment = "<p><b>Weather:</b> 41–52°F • ok</p>";
        var bytes = CfHtmlPayload.Build(fragment);
        var text = Encoding.UTF8.GetString(bytes);

        int Offset(string name) => int.Parse(text.Split("\r\n").Single(line => line.StartsWith(name + ":", StringComparison.Ordinal))[(name.Length + 1)..], System.Globalization.CultureInfo.InvariantCulture);

        Assert.StartsWith("Version:0.9\r\n", text, StringComparison.Ordinal);
        Assert.Equal(0, bytes[^1]);
        Assert.Equal(1, bytes.Count(b => b == 0));
        Assert.Equal(fragment, Encoding.UTF8.GetString(bytes, Offset("StartFragment"), Offset("EndFragment") - Offset("StartFragment")));
        Assert.Equal("<html><body><!--StartFragment-->", Encoding.UTF8.GetString(bytes, Offset("StartHTML"), Offset("StartFragment") - Offset("StartHTML")));
        Assert.Equal(bytes.Length - 1, Offset("EndHTML"));
        Assert.NotEqual(0xEF, bytes[0]); // no BOM
    }

    [Fact]
    public void Writer_IsUnsupported_OffWindows()
    {
        var writer = new WindowsFormattedClipboardWriter();
        Assert.Equal(OperatingSystem.IsWindows(), writer.IsSupported);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Throws<PlatformNotSupportedException>(() => writer.Write("<p>x</p>", "x"));
        }
    }
}
