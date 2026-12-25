using System.Text.RegularExpressions;
using System.Xml.Linq;
using Carowinds.Passdown.Infrastructure.Tests.TestSupport;

namespace Carowinds.Passdown.Infrastructure.Tests.RepositoryGuards;

/// <summary>
/// Repository guard: <c>tools/run-tests.sh changed</c> may leave out a partition only when no test in it can see the
/// edited project. Its <c>src/</c> lines are compared with the real project references, so a new reference or project
/// cannot silently make the selection too small. The script must also run the same run-alone classes as the guide.
/// </summary>
public partial class TestRunnerSelectionTests
{
    private const string Script = "tools/run-tests.sh";
    private static readonly string[] Partitions = ["Domain", "Application", "Infrastructure", "Documents", "Ui"];

    [Fact]
    public void EveryProductionProject_SelectsEveryTestProjectThatReferencesIt()
    {
        var selection = SourceSelection().Matches(RepositoryFiles.ReadText(Script))
            .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        var projects = Directory.GetDirectories(RepositoryFiles.PathOf("src")).Select(d => Path.GetFileName(d)!)
            .Where(name => File.Exists(RepositoryFiles.PathOf($"src/{name}/{name}.csproj"))).ToArray();
        Assert.NotEmpty(projects);

        foreach (var project in projects)
        {
            Assert.True(selection.ContainsKey(project), $"{Script} has no line for src/{project}.");
            // Infrastructure tests scan all of src as text, so they belong to every production change.
            Assert.Contains("infrastructure", selection[project]);
            foreach (var partition in Partitions)
            {
                var testProject = $"tests/Carowinds.Passdown.{partition}.Tests/Carowinds.Passdown.{partition}.Tests.csproj";
                if (ReferencedProjects(testProject).Contains(project))
                {
                    Assert.True(
                        selection[project].Contains(partition.ToLowerInvariant()),
                        $"{partition}.Tests references {project}, but {Script} does not select it for src/{project}.");
                }
            }
        }
    }

    [Fact]
    public void UnknownPaths_SelectEveryPartition()
    {
        var fallback = FallbackSelection().Match(RepositoryFiles.ReadText(Script));

        Assert.True(fallback.Success);
        Assert.All(Partitions, p => Assert.Contains(p.ToLowerInvariant(), fallback.Groups[1].Value.Split(' ')));
    }

    [Fact]
    public void Runner_RunsTheSameRunAloneClassesAsTheGuide()
    {
        var listed = RunAloneList().Match(RepositoryFiles.ReadText(Script)).Groups[1].Value.Split(' ');

        Assert.Equal(RealWindowPartitionGuardTests.RunAloneClasses, listed);
    }

    private static HashSet<string> ReferencedProjects(string projectFile)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        Visit(RepositoryFiles.PathOf(projectFile));
        return found;

        void Visit(string path)
        {
            foreach (var include in XDocument.Load(path).Descendants("ProjectReference").Select(r => r.Attribute("Include")!.Value))
            {
                var target = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, include.Replace('\\', Path.DirectorySeparatorChar)));
                if (found.Add(Path.GetFileNameWithoutExtension(target)))
                {
                    Visit(target);
                }
            }
        }
    }

    [GeneratedRegex(@"^\s*src/([A-Za-z.]+)/\*\)\s*echo ""([^""]*)""", RegexOptions.Multiline)]
    private static partial Regex SourceSelection();

    [GeneratedRegex(@"^\s*\*\)\s*echo ""([^""]*)""", RegexOptions.Multiline)]
    private static partial Regex FallbackSelection();

    [GeneratedRegex(@"^ui_alone=""([^""]*)""", RegexOptions.Multiline)]
    private static partial Regex RunAloneList();
}
