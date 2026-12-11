using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Infrastructure.Placement;

namespace Carowinds.Passdown.Infrastructure.Tests.Placement;

/// <summary>Phase 40C (spec §24A.13): the Day view's picture preview choice, remembered in a small local file.</summary>
public sealed class PlacementDisplayPreferenceStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"carowinds-placement-display-tests-{Guid.NewGuid():N}");

    public PlacementDisplayPreferenceStoreTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private string FilePath => Path.Combine(_directory, "placement-display.json");

    [Fact]
    public async Task MissingFile_MeansThePreviewIsHidden()
    {
        var loaded = await new FilePlacementDisplayPreferenceStore(FilePath).LoadAsync();

        Assert.False(loaded.IsPreviewVisible);
        Assert.Equal(PlacementDisplayPreferences.BuiltIn, loaded);
    }

    [Fact]
    public async Task ShownPreview_RoundTrips()
    {
        var store = new FilePlacementDisplayPreferenceStore(FilePath);
        await store.SaveAsync(new PlacementDisplayPreferences(IsPreviewVisible: true));

        Assert.True((await new FilePlacementDisplayPreferenceStore(FilePath).LoadAsync()).IsPreviewVisible);
    }

    [Fact]
    public async Task UnreadableFile_FallsBackToHidden()
    {
        await File.WriteAllTextAsync(FilePath, "{ not json");

        Assert.False((await new FilePlacementDisplayPreferenceStore(FilePath).LoadAsync()).IsPreviewVisible);
    }

    [Fact]
    public void DefaultPath_IsTheLocalApplicationDataFolder()
    {
        Assert.Equal("placement-display.json", Path.GetFileName(FilePlacementDisplayPreferenceStore.DefaultPath));
        Assert.Equal(Carowinds.Passdown.Infrastructure.AppPaths.LocalApplicationDataDirectory, Path.GetDirectoryName(FilePlacementDisplayPreferenceStore.DefaultPath));
    }
}
