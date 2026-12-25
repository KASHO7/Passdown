using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Avalonia.Threading;

namespace Carowinds.Passdown.Ui.Tests.TestSupport;

/// <summary>
/// Runs a view-model operation the way the app's UI thread does: everything the operation awaits continues on the
/// one thread that started it, one continuation after the other.
/// </summary>
/// <remarks>
/// This assembly has no running Avalonia main loop (see <see cref="HeadlessTestSetup"/>), so without this the
/// continuations depend on the thread xUnit happens to use:
/// <list type="bullet">
/// <item>On Avalonia's UI thread (typical when one test runs alone) they go to the dispatcher queue, which nothing
/// drains, and the test waits forever. That queue is drained here too.</item>
/// <item>On any other thread xUnit runs them on several threads at once. A view model is not made for that: one thread
/// can replace the fields with the next date's while another is saving them, which cannot happen in the app.</item>
/// </list>
/// </remarks>
internal static class UiThreadPump
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public static Task RunAsync(Func<Task> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var previous = SynchronizationContext.Current;
        using var context = new OneThreadContext();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            var isUiThread = Dispatcher.UIThread.CheckAccess();
            var task = operation();
            var clock = Stopwatch.StartNew();
            while (!task.IsCompleted)
            {
                if (isUiThread)
                {
                    Dispatcher.UIThread.RunJobs();
                }

                context.RunNext(TimeSpan.FromMilliseconds(1));
                if (!task.IsCompleted && clock.Elapsed > Timeout)
                {
                    throw new TimeoutException($"The UI-thread operation did not complete within {Timeout.TotalSeconds:0} s.");
                }
            }

            return task;
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private sealed class OneThreadContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = [];
        private readonly int _threadId = Environment.CurrentManagedThreadId;

        public override void Post(SendOrPostCallback d, object? state)
        {
            try
            {
                _queue.Add((d, state));
            }
            catch (ObjectDisposedException)
            {
                // Work left over after the operation ended (a cancelled debounce, for example): the test is over.
            }
        }

        public override void Send(SendOrPostCallback d, object? state)
        {
            if (Environment.CurrentManagedThreadId == _threadId)
            {
                d(state);
                return;
            }

            using var done = new ManualResetEventSlim();
            ExceptionDispatchInfo? failure = null;
            Post(_ =>
            {
                try
                {
                    d(state);
                }
                catch (Exception ex)
                {
                    failure = ExceptionDispatchInfo.Capture(ex);
                }
                finally
                {
                    done.Set();
                }
            }, null);
            if (!done.Wait(Timeout))
            {
                throw new TimeoutException("The operation's thread did not run the sent work.");
            }

            failure?.Throw();
        }

        public override SynchronizationContext CreateCopy() => this;

        /// <summary>Runs the next continuation, waiting at most <paramref name="wait"/> for one.</summary>
        public void RunNext(TimeSpan wait)
        {
            if (_queue.TryTake(out var next, wait))
            {
                next.Callback(next.State);
            }
        }

        public void Dispose() => _queue.Dispose();
    }
}
