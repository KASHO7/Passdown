using System.Diagnostics;
using Avalonia.Threading;

namespace Carowinds.Passdown.Ui.Tests.TestSupport;

/// <summary>
/// Runs a view-model operation the way the app's UI thread would: when the test thread is Avalonia's UI thread,
/// it drains the dispatcher queue until the operation completes.
/// </summary>
/// <remarks>
/// This assembly has no running Avalonia main loop (see <see cref="HeadlessTestSetup"/>). When the module initializer
/// runs on the xUnit thread that then runs the test (typical when one test runs alone), that thread carries
/// <see cref="AvaloniaSynchronizationContext"/> and xUnit's <c>AsyncTestSyncContext</c> wraps it. A view-model
/// <c>await Task.Run(...).ConfigureAwait(true)</c> that really goes to the thread pool (for example the real QuestPDF
/// placement render) then posts its continuation to the dispatcher queue, which nothing drains, and the test waits
/// forever. In the app, the dispatcher loop drains that queue. Fast fakes hide this because their task has
/// already finished when it is awaited. When the test thread is not the UI thread, this just awaits.
/// </remarks>
internal static class UiThreadPump
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public static async Task RunAsync(Func<Task> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var task = operation();
        if (Dispatcher.UIThread.CheckAccess())
        {
            var clock = Stopwatch.StartNew();
            while (!task.IsCompleted)
            {
                Dispatcher.UIThread.RunJobs();
                if (task.IsCompleted)
                {
                    break;
                }

                if (clock.Elapsed > Timeout)
                {
                    throw new TimeoutException($"The UI-thread operation did not complete within {Timeout.TotalSeconds:0} s.");
                }

                Thread.Sleep(1);
            }
        }

        await task;
    }
}
