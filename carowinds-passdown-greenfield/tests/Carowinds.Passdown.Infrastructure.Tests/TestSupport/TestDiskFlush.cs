using System.Runtime.CompilerServices;
using Carowinds.Passdown.Infrastructure.PersonalSync;

namespace Carowinds.Passdown.Infrastructure.Tests.TestSupport;

/// <summary>
/// Turns off the forced disk flush of <see cref="AtomicFileWriter"/> in this test process (it protects against power
/// loss, which no test here covers). The writer's own tests turn it back on with <see cref="Real"/>.
/// </summary>
internal sealed class TestDiskFlush : IDisposable
{
    private TestDiskFlush() => AtomicFileWriter.FlushToDisk = true;

    [ModuleInitializer]
    internal static void TurnOff() => AtomicFileWriter.FlushToDisk = false;

    /// <summary>Uses the application's real flush until disposed. Test classes in this project run one at a time.</summary>
    public static TestDiskFlush Real() => new();

    public void Dispose() => TurnOff();
}
