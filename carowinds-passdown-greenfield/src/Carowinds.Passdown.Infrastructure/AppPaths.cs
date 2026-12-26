namespace Carowinds.Passdown.Infrastructure;

/// <summary>
/// Local, per-user storage locations (spec §3: data lives under the
/// current Windows user's local application-data directory).
/// </summary>
public static class AppPaths
{
    private static readonly Lock Sync = new();
    private static string? _testRoot;
    private static bool _realPathsUsed;

    public static string LocalApplicationDataDirectory => DataDirectoryIn(LocalApplicationDataRoot);

    internal static string DataDirectoryIn(string root) => Path.Combine(root, "Carowinds Passdown");

    /// <summary>Where the app stores its data for this user. Only the name of the folder; nothing is opened.</summary>
    internal static string RealLocalApplicationDataRoot() => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>The user's local application-data folder itself; the parent of everything the app stores there.</summary>
    internal static string LocalApplicationDataRoot =>
        Resolve("local", RealLocalApplicationDataRoot);

    /// <summary>The user's temporary folder; the parent of PDF copies handed to the viewer.</summary>
    internal static string TemporaryRoot => Resolve("temp", Path.GetTempPath);

    /// <summary>
    /// Automated tests only: everything this class hands out lies below <paramref name="root"/> from now on. A test project calls it before
    /// any other code of the app runs. Too late is an error, because a real path may then already be in use. No application code calls it.
    /// </summary>
    internal static void UseForTests(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        lock (Sync)
        {
            if (_realPathsUsed || _testRoot is not null)
            {
                throw new InvalidOperationException("The storage locations have already been used or replaced in this process.");
            }

            _testRoot = Path.GetFullPath(root);
        }
    }

    private static string Resolve(string testName, Func<string> real)
    {
        lock (Sync)
        {
            if (_testRoot is not null)
            {
                return Path.Combine(_testRoot, testName);
            }

            _realPathsUsed = true;
            return real();
        }
    }
}
