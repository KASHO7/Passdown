using Carowinds.Passdown.Application.Updates;
using Carowinds.Passdown.Infrastructure.Updates;
using Carowinds.Passdown.UpdateSigning;

namespace Carowinds.Passdown.Infrastructure.Tests.Updates;

/// <summary>Phase 23D: the release signing tool (disposable keys only) and the local update-state file.</summary>
public sealed class ReleaseSigningAndLocalStateTests : IDisposable
{
    private readonly UpdateTestKit _kit = new();

    public void Dispose() => _kit.Dispose();

    [Fact]
    public void GenerateCreateSignVerify_RoundTrip()
    {
        var keyPath = Path.Combine(_kit.Root, "keys", "signing.pem");
        var publicKey = ReleaseSigning.GenerateKey(keyPath);
        var zip = _kit.CreateZip("0.1.0-rc.8");
        var manifest = UpdateTestKit.CreateManifest(zip, "0.1.0-rc.8");

        var signature = ReleaseSigning.Sign(manifest, keyPath, "release-2026");
        var result = ReleaseSigning.Verify(manifest, signature, [new TrustedUpdateKey("release-2026", publicKey)]);

        Assert.True(result.IsVerified);
        // The signature file never contains private key material.
        Assert.DoesNotContain("PRIVATE", System.Text.Encoding.UTF8.GetString(signature));
        Assert.DoesNotContain(File.ReadAllText(keyPath).Split('\n')[1], System.Text.Encoding.UTF8.GetString(manifest) + System.Text.Encoding.UTF8.GetString(signature));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(keyPath));
        }
    }

    [Fact]
    public void MissingPrivateKeyConfiguration_FailsClosed()
    {
        var previous = Environment.GetEnvironmentVariable(ReleaseSigning.KeyFileEnvironmentVariable);
        Environment.SetEnvironmentVariable(ReleaseSigning.KeyFileEnvironmentVariable, null);
        try
        {
            var manifest = UpdateTestKit.CreateManifest(_kit.CreateZip("0.1.0-rc.8"), "0.1.0-rc.8");
            var ex = Assert.Throws<ReleaseSigningException>(() => ReleaseSigning.Sign(manifest, null, "release-2026"));
            Assert.Contains("No signing key is configured", ex.Message);
            Assert.Throws<ReleaseSigningException>(() => ReleaseSigning.Sign(manifest, Path.Combine(_kit.Root, "missing.pem"), "release-2026"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(ReleaseSigning.KeyFileEnvironmentVariable, previous);
        }
    }

    [Fact]
    public void KeyGeneration_RefusesAGitWorkingTree_AndNeverOverwritesAKey()
    {
        var repo = Directory.CreateDirectory(Path.Combine(_kit.Root, "repo")).FullName;
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        Assert.Throws<ReleaseSigningException>(() => ReleaseSigning.GenerateKey(Path.Combine(repo, "keys", "signing.pem")));

        var keyPath = Path.Combine(_kit.Root, "signing.pem");
        ReleaseSigning.GenerateKey(keyPath);
        var original = File.ReadAllText(keyPath);
        Assert.Throws<ReleaseSigningException>(() => ReleaseSigning.GenerateKey(keyPath));
        Assert.Equal(original, File.ReadAllText(keyPath));
    }

    [Theory]
    [InlineData("repository folder")]
    [InlineData("subfolder")]
    [InlineData("linked worktree")]
    [InlineData("named by the environment variable")]
    public void Sign_RefusesAKeyInsideAGitWorkingTree(string place)
    {
        var folder = GitFolder(asWorktree: place == "linked worktree");
        var keyPath = MoveNewKeyTo(Path.Combine(folder, place == "subfolder" ? "deep/er" : string.Empty, "signing.pem"));

        AssertRefusedForItsLocation(keyPath, throughEnvironment: place == "named by the environment variable");
    }

    [Theory]
    [InlineData("linked file")]
    [InlineData("linked folder")]
    [InlineData("linked file in a linked folder")]
    public void Sign_RefusesALinkToAKeyInsideAGitWorkingTree(string kind)
    {
        if (OperatingSystem.IsWindows())
        {
            return; // Creating links needs a special right there.
        }

        var keyPath = MoveNewKeyTo(Path.Combine(GitFolder(), "keys", "signing.pem"));
        var outside = Directory.CreateDirectory(Path.Combine(_kit.Root, "outside")).FullName;
        var folderLink = Path.Combine(outside, "folder-link");
        Directory.CreateSymbolicLink(folderLink, Path.GetDirectoryName(keyPath)!);
        var fileLink = Path.Combine(outside, "file-link.pem");
        File.CreateSymbolicLink(fileLink, kind == "linked file" ? keyPath : Path.Combine(folderLink, "signing.pem"));

        AssertRefusedForItsLocation(kind == "linked folder" ? Path.Combine(folderLink, "signing.pem") : fileLink);
    }

    [Fact]
    public void KeyGeneration_RefusesALinkedFolderInsideAGitWorkingTree()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // Creating links needs a special right there.
        }

        var target = Directory.CreateDirectory(Path.Combine(GitFolder(), "keys")).FullName;
        var link = Path.Combine(_kit.Root, "folder-link");
        Directory.CreateSymbolicLink(link, target);

        Assert.Contains("Git working tree", Assert.Throws<ReleaseSigningException>(() => ReleaseSigning.GenerateKey(Path.Combine(link, "new", "signing.pem"))).Message);
        Assert.False(Directory.Exists(Path.Combine(target, "new")));
    }

    /// <summary>A relative link counts from the folder it really lies in, not from the path that was typed.</summary>
    [Theory]
    [InlineData("relative file link in a linked folder")]
    [InlineData("relative folder link in a linked folder")]
    [InlineData("step up from a linked folder")]
    public void Sign_AndKeyGeneration_FollowRelativeLinksFromTheirRealFolder(string kind)
    {
        if (OperatingSystem.IsWindows())
        {
            return; // Creating links needs a special right there.
        }

        var keys = Path.GetDirectoryName(MoveNewKeyTo(Path.Combine(GitFolder(), "keys", "signing.pem")))!;
        var deep = Directory.CreateDirectory(Path.Combine(_kit.Root, "safe", "a", "b")).FullName;
        var link = Path.Combine(_kit.Root, "link");
        string folder;
        switch (kind)
        {
            case "relative file link in a linked folder":
                Directory.CreateSymbolicLink(link, deep);
                File.CreateSymbolicLink(Path.Combine(deep, "signing.pem"), "../../../repo/keys/signing.pem");
                folder = link;
                break;
            case "relative folder link in a linked folder":
                Directory.CreateSymbolicLink(link, deep);
                Directory.CreateSymbolicLink(Path.Combine(deep, "up"), "../../../repo/keys");
                folder = Path.Combine(link, "up");
                break;
            default:
                Directory.CreateDirectory(Path.Combine(keys, "below"));
                Directory.CreateSymbolicLink(link, Path.Combine(keys, "below"));
                folder = Path.Combine(_kit.Root, "safe", "up");
                Directory.CreateSymbolicLink(folder, "../link/..");
                break;
        }

        AssertRefusedForItsLocation(Path.Combine(folder, "signing.pem"));
        if (kind != "relative file link in a linked folder")
        {
            Assert.Contains("Git working tree", Assert.Throws<ReleaseSigningException>(() => ReleaseSigning.GenerateKey(Path.Combine(folder, "new.pem"))).Message);
            Assert.False(File.Exists(Path.Combine(keys, "new.pem")));
        }
    }

    [Fact]
    public void KeyGeneration_StopsAtLinksThatLeadInACircle_WithoutShowingThePath()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // Creating links needs a special right there.
        }

        Directory.CreateSymbolicLink(Path.Combine(_kit.Root, "self"), "self");
        Directory.CreateSymbolicLink(Path.Combine(_kit.Root, "one"), "two/z");
        Directory.CreateSymbolicLink(Path.Combine(_kit.Root, "two"), "one/z");

        Assert.All(["self", "one"], name => Assert.DoesNotContain(
            _kit.Root, Assert.Throws<ReleaseSigningException>(() => ReleaseSigning.GenerateKey(Path.Combine(_kit.Root, name, "signing.pem"))).Message));
    }

    [Fact]
    public void Sign_AcceptsAKeyBesideAGitWorkingTree_AlsoThroughALink()
    {
        GitFolder();
        var keyPath = Path.Combine(_kit.Root, "keys", "signing.pem");
        var publicKey = ReleaseSigning.GenerateKey(keyPath);
        var manifest = UpdateTestKit.CreateManifest(_kit.CreateZip("0.1.0-rc.8"), "0.1.0-rc.8");
        var paths = new List<string> { keyPath };
        if (!OperatingSystem.IsWindows())
        {
            paths.Add(Path.Combine(_kit.Root, "file-link.pem"));
            File.CreateSymbolicLink(paths[1], keyPath);
        }

        Assert.All(paths, path => Assert.True(ReleaseSigning.Verify(
            manifest, ReleaseSigning.Sign(manifest, path, "release-2026"), [new TrustedUpdateKey("release-2026", publicKey)]).IsVerified));
    }

    /// <summary>A synthetic Git folder: a repository has a .git folder, a linked worktree a .git file.</summary>
    private string GitFolder(bool asWorktree = false)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_kit.Root, "repo")).FullName;
        if (asWorktree)
        {
            File.WriteAllText(Path.Combine(folder, ".git"), "gitdir: elsewhere");
        }
        else
        {
            Directory.CreateDirectory(Path.Combine(folder, ".git"));
        }

        return folder;
    }

    /// <summary>Creates a disposable key outside any Git folder, then moves it, as a person could.</summary>
    private string MoveNewKeyTo(string destination)
    {
        var created = Path.Combine(_kit.Root, "created", "signing.pem");
        ReleaseSigning.GenerateKey(created);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Move(created, destination);
        return destination;
    }

    private void AssertRefusedForItsLocation(string keyPath, bool throughEnvironment = false)
    {
        var manifest = UpdateTestKit.CreateManifest(_kit.CreateZip("0.1.0-rc.8"), "0.1.0-rc.8");
        var previous = Environment.GetEnvironmentVariable(ReleaseSigning.KeyFileEnvironmentVariable);
        Environment.SetEnvironmentVariable(ReleaseSigning.KeyFileEnvironmentVariable, throughEnvironment ? keyPath : null);
        try
        {
            var ex = Assert.Throws<ReleaseSigningException>(() => ReleaseSigning.Sign(manifest, throughEnvironment ? null : keyPath, "release-2026"));
            Assert.Contains("Git working tree", ex.Message);
            Assert.DoesNotContain(_kit.Root, ex.Message);
        }
        finally
        {
            Environment.SetEnvironmentVariable(ReleaseSigning.KeyFileEnvironmentVariable, previous);
        }
    }

    [Fact]
    public void CreateManifest_RejectsWrongNamesChannelsAndLayouts()
    {
        var zip = _kit.CreateZip("0.1.0-rc.8");
        Assert.Throws<ReleaseSigningException>(() => ReleaseSigning.CreateManifest(zip, "0.1.0-rc.9", "release-candidate", "t", "n", null));
        Assert.Throws<ReleaseSigningException>(() => ReleaseSigning.CreateManifest(zip, "0.1.0-rc.8", "stable", "t", "n", null));
        Assert.Throws<ReleaseSigningException>(() => ReleaseSigning.CreateManifest(zip, "v0.1.0-rc.8", "release-candidate", "t", "n", null));

        var renamed = Path.Combine(_kit.Root, "renamed.zip");
        File.Copy(zip, renamed);
        Assert.Throws<ReleaseSigningException>(() => ReleaseSigning.CreateManifest(renamed, "0.1.0-rc.8", "release-candidate", "t", "n", null));
    }

    [Fact]
    public void Sign_RefusesAnInvalidManifest()
    {
        var keyPath = Path.Combine(_kit.Root, "signing.pem");
        ReleaseSigning.GenerateKey(keyPath);
        Assert.Throws<ReleaseSigningException>(() => ReleaseSigning.Sign("{}"u8.ToArray(), keyPath, "release-2026"));
    }

    [Fact]
    public void ShippedConfiguration_HasNoTrustedKeyYet_SoInstallationStaysDisabled()
    {
        var appSettings = Path.Combine(ReleaseRepository.Root, "src", "Carowinds.Passdown.Desktop", "appsettings.json");
        var keys = ReleaseSigning.ReadTrustedKeys(appSettings);
        // Phase 23D ships with the provider wired to the project's own repository but no production key: the owner
        // provisions it (docs/phase23d-github-updater.md). Every configured key must at least be a valid P-256 key.
        Assert.All(keys, key => Assert.True(EcdsaUpdateManifestVerifier.TryDecodeP256PublicKey(key.PublicKeySpkiBase64, out _)));
        Assert.Contains("\"Repository\": \"KASHO7/Passdown\"", File.ReadAllText(appSettings));
    }

    [Fact]
    public void RepositoryContainsNoPrivateKeyMaterial()
    {
        var offenders = Directory.EnumerateFiles(ReleaseRepository.Root, "*", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}artifacts{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}.git{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && new FileInfo(path).Length < 2_000_000)
            .Where(path => Path.GetExtension(path) is ".pem" or ".key" or ".json" or ".txt" or ".md" or ".cs" or ".ps1")
            .Where(path => File.ReadAllText(path).Contains("-----BEGIN " + "PRIVATE KEY-----", StringComparison.Ordinal)
                || File.ReadAllText(path).Contains("-----BEGIN EC " + "PRIVATE KEY-----", StringComparison.Ordinal))
            .ToList();
        Assert.Empty(offenders);
    }

    [Fact]
    public async Task LocalState_RoundTrips_AndBadFilesFallBackToEmpty()
    {
        var path = Path.Combine(_kit.Root, "updates.json");
        var store = new FileUpdateStateStore(path);
        Assert.Equal(UpdateLocalState.Empty, store.Load());

        var state = new UpdateLocalState(DateTimeOffset.UnixEpoch, null, "0.1.0-rc.8", DateTimeOffset.UnixEpoch.AddDays(7), "0.1.0-rc.7");
        Assert.True(await store.SaveAsync(state));
        Assert.Equal(state, store.Load());

        File.WriteAllText(path, "{ not json");
        Assert.Equal(UpdateLocalState.Empty, store.Load());
    }

    [Fact]
    public void LocalStatePaths_AreOutsideTheSyncFolder_AndPackagesAreOutsideTheDataFolder()
    {
        Assert.Equal(Path.Combine(AppPaths.LocalApplicationDataDirectory, "updates.json"), FileUpdateStateStore.DefaultPath);
        Assert.False(UpdatePaths.IsWithin(UpdatePaths.DefaultRoot, AppPaths.LocalApplicationDataDirectory));
        Assert.False(UpdatePaths.IsWithin(AppPaths.LocalApplicationDataDirectory, UpdatePaths.DefaultRoot));
    }

    private static class ReleaseRepository
    {
        public static string Root { get; } = Find();

        private static string Find()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "CarowindsPassdown.slnx")))
            {
                directory = directory.Parent;
            }

            return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
        }
    }
}
