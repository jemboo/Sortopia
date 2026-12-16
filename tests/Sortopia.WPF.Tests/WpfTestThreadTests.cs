using System.Windows.Threading;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed class WpfTestThreadTests
{
    [Fact]
    public void Async_failures_reach_the_runner_after_the_dispatcher_finishes()
    {
        Dispatcher? owner = null;
        var failure = new InvalidOperationException("Async test failure");
        var error = Record.Exception(() => WpfTestThread.RunWithDispatcher(async () =>
        {
            owner = Dispatcher.CurrentDispatcher;
            await Task.Yield();
            Assert.True(owner.CheckAccess());
            throw failure;
        }));

        Assert.Same(failure, error);
        Assert.NotNull(owner);
        Assert.True(owner.HasShutdownFinished);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dispatcher_shuts_down_on_its_owner_thread_before_returning_or_rethrowing(bool fail)
    {
        Dispatcher? dispatcher = null;
        Thread? shutdownThread = null;
        var failure = new InvalidOperationException("Test failure");
        var error = Record.Exception(() => WpfTestThread.Run(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.ShutdownFinished += (_, _) => shutdownThread = Thread.CurrentThread;
            if (fail) throw failure;
        }));

        Assert.Same(fail ? failure : null, error);
        Assert.NotNull(dispatcher);
        Assert.True(dispatcher.HasShutdownFinished);
        Assert.Same(dispatcher.Thread, shutdownThread);
        Assert.False(dispatcher.Thread.IsAlive);
    }
}
