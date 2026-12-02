using Sortopia.Core.Serialization;
using Sortopia.Functions;
using Sortopia.Runs;
using Xunit;

namespace Sortopia.FileDb.Tests;

public sealed class RunExecutionTimingTests : IDisposable
{
    private readonly DirectoryInfo temporary = Directory.CreateTempSubdirectory("Sortopia-timing-");
    private static runParameters Item() => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        new resultsConfig("Results", ResultsFunctionNames.standardMsuf4SimpleSgd, SgdFunctions.standardMsuf4Simple.Version, [], []),
        parameterSet.fromBindings([]), [], 1, null, null, null, null, null);

    [Fact]
    public async Task Timing_is_checkpointed_while_running_and_accumulates_across_resumes()
    {
        var item = Item();
        Assert.Null(RunExecutionTiming.tryRead(temporary.FullName, item));
        using (RunExecutionTiming.start(temporary.FullName, item))
        {
            var initial = RunExecutionTiming.tryRead(temporary.FullName, item).Value;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            while (RunExecutionTiming.tryRead(temporary.FullName, item).Value <= initial)
                await Task.Delay(50, timeout.Token);
        }
        var first = RunExecutionTiming.tryRead(temporary.FullName, item).Value;
        Assert.True(first > TimeSpan.Zero);
        using (RunExecutionTiming.start(temporary.FullName, item)) { }
        var resumed = RunExecutionTiming.tryRead(temporary.FullName, item).Value;
        Assert.True(resumed > first);
        Assert.Equal(resumed, RunExecutionTiming.tryRead(temporary.FullName, item).Value);
    }

    [Fact]
    public void Invalid_timing_is_optional_and_unwritable_metadata_does_not_block_execution()
    {
        var item = Item();
        var path = RunExecutionTiming.path(temporary.FullName, item);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, MessagePackSetup.serialize(new runExecutionTimingDto(1, Guid.NewGuid(), item.Id, 42)));
        Assert.Null(RunExecutionTiming.tryRead(temporary.FullName, item));
        File.WriteAllBytes(path, [1, 2, 3]);
        Assert.Null(RunExecutionTiming.tryRead(temporary.FullName, item));
        File.Delete(path);
        Directory.CreateDirectory(path);
        using (RunExecutionTiming.start(temporary.FullName, item)) { }
        Assert.Null(RunExecutionTiming.tryRead(temporary.FullName, item));
    }

    public void Dispose() => temporary.Delete(true);
}
