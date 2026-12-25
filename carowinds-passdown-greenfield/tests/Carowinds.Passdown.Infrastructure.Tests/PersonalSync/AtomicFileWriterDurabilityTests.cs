using System.Text.RegularExpressions;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Carowinds.Passdown.Infrastructure.Tests.TestSupport;

namespace Carowinds.Passdown.Infrastructure.Tests.PersonalSync;

/// <summary>The forced disk flush (Phase 18B REL-003) is off in this test process only; the application must always use it.</summary>
public partial class AtomicFileWriterDurabilityTests
{
    private const string WriterPath = "src/Carowinds.Passdown.Infrastructure/PersonalSync/AtomicFileWriter.cs";

    [Fact]
    public void TheApplicationsDefault_IsToFlushToDisk_BeforeTheRename()
    {
        var source = RepositoryFiles.ReadText(WriterPath);

        Assert.Contains("internal static bool FlushToDisk { get; set; } = true;", source, StringComparison.Ordinal);
        var flush = source.IndexOf("stream.Flush(flushToDisk: true);", StringComparison.Ordinal);
        Assert.InRange(flush, 0, source.IndexOf("File.Move(tempPath, path, overwrite: true);", StringComparison.Ordinal));
    }

    [Fact]
    public void NoApplicationCode_SetsTheFlush()
    {
        var assignments = Directory.EnumerateFiles(RepositoryFiles.PathOf("src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(path => Assignment().IsMatch(File.ReadAllText(path)))
            .Select(RepositoryFiles.RelativeOf);

        Assert.Empty(assignments);
    }

    [Fact]
    public void TheWritersOwnTests_CanUseTheRealFlush()
    {
        Assert.False(AtomicFileWriter.FlushToDisk);
        using (TestDiskFlush.Real())
        {
            Assert.True(AtomicFileWriter.FlushToDisk);
        }

        Assert.False(AtomicFileWriter.FlushToDisk);
    }

    [GeneratedRegex(@"\bFlushToDisk\s*=(?!=)")]
    private static partial Regex Assignment();
}
