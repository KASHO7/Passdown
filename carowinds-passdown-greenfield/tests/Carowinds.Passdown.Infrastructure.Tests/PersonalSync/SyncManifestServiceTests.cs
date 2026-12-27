using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Infrastructure.PersonalSync;

namespace Carowinds.Passdown.Infrastructure.Tests.PersonalSync;

/// <summary>Phase 16B §12: reading manifest.json never writes; an identity is written only where there is no valid one.</summary>
public class SyncManifestServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"carowinds-passdown-manifest-tests-{Guid.NewGuid():N}");
    private static readonly DateTimeOffset Now = new(2026, 9, 9, 12, 0, 0, TimeSpan.Zero);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private string ManifestPath => SyncPathService.GetManifestFilePath(_root);

    private static readonly Guid One = Guid.Parse("22222222-0000-4000-8000-000000000001");
    private static readonly Guid Two = Guid.Parse("22222222-0000-4000-8000-000000000002");

    private void Write(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ManifestPath)!);
        File.WriteAllText(ManifestPath, content);
    }

    [Fact]
    public async Task ReadAsync_NoManifest_ReportsMissing_AndWritesNothing()
    {
        Assert.Equal(SyncManifestOutcome.Missing, (await SyncManifestService.ReadAsync(_root)).Outcome);
        Assert.False(Directory.Exists(_root));
    }

    [Fact]
    public async Task WriteIdentityAsync_NoManifest_WritesOne_WithCurrentSchemaVersionAndProductName()
    {
        var written = await SyncManifestService.WriteIdentityAsync(_root, One, Now);

        Assert.Equal(new SyncManifestResult(SyncManifestOutcome.Ready, SyncSpaceId: One), written);
        Assert.Equal(written, await SyncManifestService.ReadAsync(_root));
        var json = await File.ReadAllTextAsync(ManifestPath);
        Assert.Contains($"\"SyncSchemaVersion\": {SyncManifestSerializer.CurrentSyncSchemaVersion}", json);
        Assert.Contains(SyncManifest.ProductName, json);
    }

    [Fact]
    public async Task WriteIdentityAsync_AValidManifestIsThere_ReturnsItsIdentity_AndLeavesTheFileAlone()
    {
        await SyncManifestService.WriteIdentityAsync(_root, One, Now);
        var before = await File.ReadAllTextAsync(ManifestPath);

        var result = await SyncManifestService.WriteIdentityAsync(_root, Two, Now.AddDays(1), _ => throw new InvalidOperationException("nothing is damaged"));

        Assert.Equal((SyncManifestOutcome.Ready, One), (result.Outcome, result.SyncSpaceId));
        Assert.Equal(before, await File.ReadAllTextAsync(ManifestPath));
    }

    [Theory]
    [InlineData("{ not valid json")]
    [InlineData("")]
    [InlineData("{}")]
    public async Task ADamagedManifest_IsNotReplaced_UnlessACopyIsKept(string content)
    {
        Write(content);

        Assert.Equal(SyncManifestOutcome.Malformed, (await SyncManifestService.ReadAsync(_root)).Outcome);
        Assert.Equal(SyncManifestOutcome.Malformed, (await SyncManifestService.WriteIdentityAsync(_root, One, Now)).Outcome);
        Assert.Equal(SyncManifestOutcome.Unavailable, (await SyncManifestService.WriteIdentityAsync(_root, One, Now, _ => throw new IOException("synthetic"))).Outcome);
        Assert.Equal(content, await File.ReadAllTextAsync(ManifestPath));

        string? kept = null;
        var result = await SyncManifestService.WriteIdentityAsync(_root, One, Now, path => { kept = File.ReadAllText(path); return Task.CompletedTask; });
        Assert.Equal((SyncManifestOutcome.Ready, content), (result.Outcome, kept));
    }

    [Fact]
    public async Task WriteIdentityAsync_AValidManifestArrivesAtTheLastMoment_IsNotReplaced()
    {
        Write("{");

        var result = await SyncManifestService.WriteIdentityAsync(_root, One, Now, _ =>
        {
            Write(SyncManifestSerializer.Serialize(new SyncManifest(1, SyncManifest.ProductName, Now, Two)));
            return Task.CompletedTask;
        });

        Assert.Equal((SyncManifestOutcome.Ready, Two), (result.Outcome, result.SyncSpaceId));
        Assert.Equal(Two, (await SyncManifestService.ReadAsync(_root)).SyncSpaceId);
    }

    [Fact]
    public async Task ANewerSchemaVersion_IsReported_AndNeverReplaced()
    {
        var newer = SyncManifestSerializer.Serialize(new SyncManifest(SyncManifestSerializer.CurrentSyncSchemaVersion + 1, SyncManifest.ProductName, Now));
        Write(newer);

        Assert.Equal(SyncManifestOutcome.UnsupportedVersion, (await SyncManifestService.ReadAsync(_root)).Outcome);
        Assert.Equal(SyncManifestOutcome.UnsupportedVersion, (await SyncManifestService.WriteIdentityAsync(_root, One, Now, _ => Task.CompletedTask)).Outcome);
        Assert.Equal(newer, await File.ReadAllTextAsync(ManifestPath));
    }

    [Fact]
    public async Task AManifestFromBeforePhase16F_GetsAnIdentityOnce_AndKeepsCreatedUtc()
    {
        Write(SyncManifestSerializer.Serialize(new SyncManifest(SyncManifestSerializer.CurrentSyncSchemaVersion, SyncManifest.ProductName, Now)));
        Assert.Equal(SyncManifestOutcome.WithoutIdentity, (await SyncManifestService.ReadAsync(_root)).Outcome);

        Assert.Equal(One, (await SyncManifestService.WriteIdentityAsync(_root, One, Now.AddDays(1))).SyncSpaceId);
        Assert.Equal(One, (await SyncManifestService.WriteIdentityAsync(_root, Two, Now.AddDays(2))).SyncSpaceId);

        var stored = System.Text.Json.JsonSerializer.Deserialize<SyncManifest>(await File.ReadAllTextAsync(ManifestPath), SyncManifestSerializer.Options);
        Assert.Equal((Now, One), (stored!.CreatedUtc, stored.SyncSpaceId));
    }

    /// <summary>Data that appears between the judgement and the writing: only a known identity is written beside it.</summary>
    [Fact]
    public async Task WriteIdentityAsync_WithoutIdentity_BesideOtherData_WritesOnlyAKnownIdentity()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ManifestPath)!);
        var content = SyncManifestSerializer.Serialize(new SyncManifest(SyncManifestSerializer.CurrentSyncSchemaVersion, SyncManifest.ProductName, Now));
        File.WriteAllText(ManifestPath, content);
        Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(ManifestPath)!, "drafts"));

        Assert.Equal(SyncManifestOutcome.WithoutIdentity, (await SyncManifestService.WriteIdentityAsync(_root, One, Now)).Outcome);
        Assert.Equal(content, File.ReadAllText(ManifestPath));

        Assert.Equal(Two, (await SyncManifestService.WriteIdentityAsync(_root, Two, Now, _ => Task.CompletedTask)).SyncSpaceId);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(".sync-probe-0123456789abcdef0123456789abcdef.tmp", true)]
    [InlineData("manifest.json.tmp-0123456789abcdef0123456789abcdef", true)]
    [InlineData("desktop.ini", true)]
    [InlineData("manifest-LAPTOP.json", false)]
    [InlineData("drafts/2026-09-09.json", false)]
    [InlineData("of-a-later-version/x", false)]
    public void IsEmptySyncFolder_AnythingOfASync_ShowsThatTheFolderIsInUse(string? file, bool isEmpty)
    {
        var folder = Directory.CreateDirectory(SyncPathService.GetSyncFolderPath(_root)).FullName;
        if (file is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, file))!);
            File.WriteAllText(Path.Combine(folder, file), "x");
        }

        Assert.Equal(isEmpty, SyncManifestService.IsEmptySyncFolder(_root));
    }
}
