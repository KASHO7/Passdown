using System.Reflection;
using System.Text.RegularExpressions;
using Carowinds.Passdown.Infrastructure.Logging;
using Carowinds.Passdown.Infrastructure.Updates;

namespace Carowinds.Passdown.Infrastructure.Tests.TestSupport;

public class TestStorageTests
{
    /// <summary>Every place the app keeps something by default lies in the folder of the tests, so no test can reach the user's own data unnoticed.</summary>
    [Fact]
    public void EveryDefaultPath_LiesInTheFolderOfTheTests()
    {
        var paths = new[] { typeof(AppPaths).Assembly }.SelectMany(assembly => assembly.GetTypes())
            .SelectMany(type => type.GetProperties(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            .Where(property => property.PropertyType == typeof(string) && property.Name is "DefaultPath" or "DefaultRoot" or "DefaultDirectory" or "LocalApplicationDataDirectory")
            .Select(property => (Name: $"{property.DeclaringType!.Name}.{property.Name}", Path: (string)property.GetValue(null)!))
            .Append((Name: "log files", Path: new FileLoggerOptions().LogDirectory))
            .Append((Name: "updates", Path: UpdatePaths.Default.Root))
            .ToList();

        Assert.True(paths.Count >= 20, $"only {paths.Count} found");
        Assert.All(paths, path => Assert.True(path.Path.StartsWith(TestStorage.Root + Path.DirectorySeparatorChar, StringComparison.Ordinal), path.Name));
    }

    /// <summary>Asking for a replacement after the paths were used, or twice, is an error instead of a silent return to the real folder.</summary>
    [Fact]
    public void TheFolderCannotBeReplacedAgain()
    {
        Assert.StartsWith(TestStorage.Root, AppPaths.LocalApplicationDataDirectory, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => AppPaths.UseForTests(Path.GetTempPath()));
    }

    /// <summary>A new test project that can reach the storage locations has to replace them too, and the app itself never does.</summary>
    [Fact]
    public void EveryTestProjectThatReachesTheStorage_ReplacesIt_AndTheAppNever()
    {
        var root = RepositoryRoot();
        var projects = Directory.GetFiles(Path.Combine(root, "tests"), "*.csproj", SearchOption.AllDirectories)
            .Where(project => Regex.IsMatch(File.ReadAllText(project), @"Passdown\.(Infrastructure|Desktop|Updater)\.csproj")).ToList();
        Assert.True(projects.Count >= 2);
        Assert.All(projects, project => Assert.Contains(Sources(Path.GetDirectoryName(project)!), file => File.ReadAllText(file).Contains("AppPaths.UseForTests(Root)", StringComparison.Ordinal)));

        var app = Sources(Path.Combine(root, "src")).Select(file => (Name: Path.GetFileName(file), Text: File.ReadAllText(file))).ToList();
        Assert.Equal(["AppPaths.cs"], app.Where(file => file.Text.Contains("UseForTests(", StringComparison.Ordinal)).Select(file => file.Name));
        // The second one only replaces the folder's name in exported logs; it opens nothing.
        Assert.Equal(
            ["AppPaths.cs", "FileScheduledRefreshLogProvider.cs"],
            app.Where(file => file.Text.Contains("SpecialFolder.LocalApplicationData", StringComparison.Ordinal)).Select(file => file.Name).Order(StringComparer.Ordinal));
    }

    private static IEnumerable<string> Sources(string folder) => Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories)
        .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    private static string RepositoryRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "CarowindsPassdown.slnx")))
        {
            folder = folder.Parent;
        }

        return folder.FullName;
    }
}
