namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// The UI test host must keep its memory limit (set in this project's .csproj): two runaways of the headless text layout
/// reached 82 GB and 63 GB on a 16 GB computer before anyone noticed. With the limit such a test fails with an
/// <see cref="OutOfMemoryException"/> within seconds.
/// </summary>
public class TestHostMemoryLimitTests
{
    private const long LimitBytes = 2L * 1024 * 1024 * 1024;

    [Fact]
    public void ManagedMemory_IsLimited_InTheRunningTestHost()
    {
        Assert.Equal(LimitBytes, GC.GetGCMemoryInfo(GCKind.Any).TotalAvailableMemoryBytes);
    }
}
