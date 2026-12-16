using System.Runtime.ExceptionServices;
using System.Windows.Threading;

namespace Sortopia.WPF.Tests;

internal static class WpfTestThread
{
    // Keep pumping the owning dispatcher until the test and its UI continuations finish.
    internal static void RunWithDispatcher(Func<Task> test) => Run(() =>
    {
        var frame = new DispatcherFrame();
        var operation = Dispatcher.CurrentDispatcher.InvokeAsync<Task>(async () =>
        {
            try { await test(); }
            finally { frame.Continue = false; }
        });
        Dispatcher.PushFrame(frame);
        operation.Task.Unwrap().GetAwaiter().GetResult();
    });

    internal static void Run(Action test)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                try { test(); }
                finally
                {
                    // WPF's weak-event cleanup needs a live owner thread. Otherwise it
                    // waits for each abandoned dispatcher during process shutdown.
                    if (Dispatcher.FromThread(Thread.CurrentThread) is { HasShutdownStarted: false } dispatcher)
                        dispatcher.InvokeShutdown();
                }
            }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }
}
