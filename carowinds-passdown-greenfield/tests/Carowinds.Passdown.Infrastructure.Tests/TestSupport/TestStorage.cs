using System.Runtime.CompilerServices;
using Carowinds.Passdown.Infrastructure;

namespace Carowinds.Passdown.Infrastructure.Tests.TestSupport;

/// <summary>
/// Replaces the user's data, update and temporary folders with an empty folder of this test process, before any code of the app runs and however
/// the tests are started. The folder is this process's own and is removed at its end.
/// </summary>
internal static class TestStorage
{
    public static string Root { get; } = Path.Combine(Path.GetTempPath(), $"carowinds-test-data-{Environment.ProcessId}-{Guid.NewGuid():N}");

    [ModuleInitializer]
    internal static void Use()
    {
        AppPaths.UseForTests(Root);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Never created, or still open: the system clears its temporary folder itself.
            }
        };
    }
}
