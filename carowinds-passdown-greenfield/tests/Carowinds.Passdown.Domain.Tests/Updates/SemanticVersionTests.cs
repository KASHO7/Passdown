using Carowinds.Passdown.Domain.Updates;

namespace Carowinds.Passdown.Domain.Tests.Updates;

/// <summary>Phase 23D: SemVer 2.0.0 parsing and precedence — never alphabetical order.</summary>
public class SemanticVersionTests
{
    [Theory]
    [InlineData("0.1.0-rc.7", 0, 1, 0, true)]
    [InlineData("0.1.0", 0, 1, 0, false)]
    [InlineData("10.20.30", 10, 20, 30, false)]
    [InlineData("1.0.0-alpha.beta.1", 1, 0, 0, true)]
    [InlineData("1.0.0+build.5", 1, 0, 0, false)]
    public void Parse_AcceptsValidVersions(string text, int major, int minor, int patch, bool prerelease)
    {
        Assert.True(SemanticVersion.TryParse(text, out var version));
        Assert.Equal((major, minor, patch, prerelease), (version.Major, version.Minor, version.Patch, version.IsPrerelease));
    }

    [Theory]
    [InlineData("")]
    [InlineData("v0.1.0")]
    [InlineData("0.1")]
    [InlineData("0.1.0.7")]
    [InlineData("01.1.0")]
    [InlineData("0.1.0-rc.07")]
    [InlineData("0.1.0-")]
    [InlineData("0.1.0-rc..7")]
    [InlineData(" 0.1.0")]
    [InlineData("0.1.0-rc 7")]
    [InlineData("0.1.0+")]
    [InlineData("99999999999.0.0")]
    public void Parse_RejectsInvalidVersions(string text) => Assert.False(SemanticVersion.TryParse(text, out _));

    [Fact]
    public void Parse_RejectsOverlongInput() => Assert.False(SemanticVersion.TryParse("1.0.0-" + new string('a', 200), out _));

    [Theory]
    [InlineData("0.1.0-rc.9", "0.1.0-rc.10")]
    [InlineData("0.1.0-rc.13", "0.1.0-rc.14")] // RC.14 release preparation: the published RC.13 sees RC.14 as newer
    [InlineData("0.1.0-rc.14", "0.1.0-rc.14-LOCALTEST.phase35g")] // a local test identity sorts above its release, so it is never offered over
    [InlineData("0.1.0-rc.14", "0.1.0-rc.15")] // RC.15 release preparation: the published RC.14 sees RC.15 as newer
    [InlineData("0.1.0-rc.15", "0.1.0-rc.15-LOCALTEST.phase37e2")] // the accepted Phase 37E2 test identity sorts above RC.15, so the updater test must start from a real RC.14
    [InlineData("0.1.0-rc.15", "0.1.0-rc.16")] // RC.16 release preparation: the published RC.15 sees RC.16 as newer
    [InlineData("0.1.0-rc.16", "0.1.0-rc.16-LOCALTEST.phase42a1")] // the accepted Phase 42A1 test identity sorts above RC.16, so the updater test must start from a real RC.15
    [InlineData("0.1.0-rc.16", "0.1.0-rc.17")] // RC.17 release preparation: the published RC.16 sees RC.17 as newer
    [InlineData("0.1.0-rc.17", "0.1.0-rc.16-LOCALTEST.pr22")] // even a test identity of RC.16 sorts above RC.17, so it is never offered it
    [InlineData("0.1.0-rc.16", "0.1.0-rc.17-LOCALTEST.phase43a1")] // Phase 43A: the RC.17 test identity sorts above the published RC.16, so RC.16 is never offered over it
    [InlineData("0.1.0-rc.17", "0.1.0-rc.17-LOCALTEST.phase43a1")] // … and above the future RC.17 itself, like every earlier test identity
    [InlineData("0.1.0-rc.17", "0.1.0-rc.18")] // RC.18 release preparation: the published RC.17 sees RC.18 as newer
    [InlineData("0.1.0-rc.18", "0.1.0-rc.18-LOCALTEST.validation")] // the validated RC.18 test identity sorts above RC.18, so it is never offered it
    [InlineData("0.1.0-rc.18", "0.1.0-rc.19")] // RC.19 release preparation: the published RC.18 sees RC.19 as newer
    [InlineData("0.1.0-rc.19", "0.1.0-rc.19-LOCALTEST.stage9d")] // the validated RC.19 test identity sorts above RC.19, so it is never offered it
    [InlineData("0.1.0-rc.7", "0.1.0-rc.8")]
    [InlineData("0.1.0-rc.99", "0.1.0")]
    [InlineData("0.1.0", "0.1.1-rc.1")]
    [InlineData("0.1.0", "0.2.0")]
    [InlineData("0.9.0", "0.10.0")]
    [InlineData("1.0.0-alpha", "1.0.0-alpha.1")]
    [InlineData("1.0.0-alpha.1", "1.0.0-alpha.beta")]
    [InlineData("1.0.0-alpha.beta", "1.0.0-beta")]
    [InlineData("1.0.0-beta.2", "1.0.0-beta.11")]
    [InlineData("1.0.0-rc.1", "1.0.0")]
    public void Precedence_FollowsSemVer(string lower, string higher)
    {
        var a = SemanticVersion.Parse(lower);
        var b = SemanticVersion.Parse(higher);
        Assert.True(a < b);
        Assert.True(b > a);
        Assert.Equal(-1, a.CompareTo(b));
    }

    [Fact]
    public void Precedence_IsNotAlphabetical()
    {
        var versions = new[] { "0.1.0-rc.10", "0.1.0-rc.9", "0.1.0", "0.1.0-rc.2" }.Select(SemanticVersion.Parse).OrderBy(v => v).Select(v => v.ToString());
        Assert.Equal(["0.1.0-rc.2", "0.1.0-rc.9", "0.1.0-rc.10", "0.1.0"], versions);
    }

    [Fact]
    public void BuildMetadata_IsIgnoredForEqualityButKeptForDisplay()
    {
        var a = SemanticVersion.Parse("0.1.0-rc.7+abc");
        var b = SemanticVersion.Parse("0.1.0-rc.7");
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.Equal("0.1.0-rc.7", a.Normalized);
        Assert.Equal("0.1.0-rc.7+abc", a.ToString());
    }
}
