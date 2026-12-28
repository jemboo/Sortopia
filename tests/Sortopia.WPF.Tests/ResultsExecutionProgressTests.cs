using Sortopia.FileDb;
using Sortopia.Functions;
using Sortopia.Runs;
using Sortopia.WPF.Settings;
using Sortopia.WPF.ViewModels.Pages.ResultsExecution;
using Sortopia.WPF.ViewModels.Shared;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed class ResultsExecutionProgressTests
{
    [Fact]
    public void Toroidal_columns_follow_the_supplied_model_keys_across_runs()
    {
        var name = ResultsFunctionNames.toroidalSgd;
        var config = new resultsConfig("Results", name, ResultsFunctionCatalog.require(name).Version, [], []);
        WorkItemStatusRow Row(params parameterBinding[] bindings) => new("test.msgpack", new runParameters(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), config, parameterSet.fromBindings(bindings), [],
            1, null, null, null, null, null), null);
        var ranked = Row(ParameterBinding.create(ParamKeys.rankerMutationRateKey, 0.0),
            ParameterBinding.create(ParamKeys.lifespanKey, 0));
        var first = ExecutionParameterColumns.ForRows([ranked]);
        Assert.Contains("RankerMutationRate", first.Names);
        Assert.Contains("Lifespan", first.Names);
        Assert.Empty(first.Varying);
        foreach (var unused in new[] { "ActivatorMutationRate", "DeletionRate", "ExcludeSelfCe", "InsertionRate", "MinPathCount", "MutationRate" })
            Assert.DoesNotContain(unused, first.Names);

        var other = Row(ParameterBinding.create(ParamKeys.deletionRateKey, 0.1),
            ParameterBinding.create(ParamKeys.excludeSelfCeKey, false));
        var all = ExecutionParameterColumns.ForRows([ranked, other, new("unreadable", null, null)]);
        Assert.Contains("RankerMutationRate", all.Names);
        Assert.Contains("DeletionRate", all.Names);
        Assert.Contains("ExcludeSelfCe", all.Names);
        Assert.Empty(all.Varying);
    }

    [Fact]
    public void Variation_distinguishes_same_named_setup_inputs_and_results_and_ignores_missing_values()
    {
        var pools = sortopiaDataType.NewSorterPoolSet("");
        var tests = sortopiaDataType.NewSortableTests("");
        WorkItemStatusRow Row(int repl)
        {
            var row = new WorkItemStatusRow("test.msgpack", SgdItem(10), null);
            row.SetupQueries.Inputs[pools] = [ParameterBinding.create(ParamKeys.replKey, repl)];
            row.SetupQueries.Inputs[tests] = [ParameterBinding.create(ParamKeys.replKey, 5)];
            return row;
        }
        var missing = new WorkItemStatusRow("missing", SgdItem(10), null);
        missing.SetupQueries.Inputs[tests] = null;
        var all = ExecutionParameterColumns.ForRows([Row(0), Row(1), missing]);
        Assert.Equal(new SetupQueryKey(pools, "Repl").ColumnId, Assert.Single(all.Varying));
        var results = ExecutionParameterColumns.ForRows([Row(0), new("other", SgdItem(10, 3), null)]);
        Assert.Equal(ExecutionColumnId.Parameter("Repl"), Assert.Single(results.Varying));
    }

    [Fact]
    public void Elapsed_time_is_unknown_until_recorded_and_keeps_hours_beyond_one_day()
    {
        var row = new WorkItemStatusRow("test.msgpack", null, null);
        Assert.Null(row.ElapsedTime);
        Assert.Equal("—", row.ElapsedTimeText);
        var notifications = new List<string?>();
        row.PropertyChanged += (_, change) => notifications.Add(change.PropertyName);
        row.SetElapsedTime(TimeSpan.FromSeconds(25 * 3600 + 2 * 60 + 3));
        Assert.Equal("25:02:03", row.ElapsedTimeText);
        Assert.Contains(nameof(row.ElapsedTime), notifications);
        Assert.Contains(nameof(row.ElapsedTimeText), notifications);
        row.SetElapsedTime(TimeSpan.Zero);
        Assert.Equal("00:00:00", row.ElapsedTimeText);
    }

    private static runParameters SgdItem(int generations, int repl = 0) => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        new resultsConfig("Results", ResultsFunctionNames.standardMsuf4SimpleSgd, SgdFunctions.standardMsuf4Simple.Version, [], []),
        parameterSet.fromBindings([ParameterBinding.create(ParamKeys.replKey, repl)]), [], 1, null, null, null, null,
        Microsoft.FSharp.Core.FSharpOption<sgdRunConfig>.Some(new(1, generations, null)));

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public void Completed_files_use_saved_snapshot_metadata_without_inferring_a_generation(int total)
    {
        var item = SgdItem(total);
        var row = new WorkItemStatusRow("test.msgpack", item, new(item.Id, item.RunId, new(outputState.Complete, [], 1, "")));
        Assert.Null(row.CompletedGenerations);
        row.SetSnapshotGeneration(total);
        Assert.Equal(total, row.CompletedGenerations);
        Assert.Equal($"{total} / {total}", row.GenerationsText);
        Assert.Equal("—", new WorkItemStatusRow("unreadable.msgpack", null, null).GenerationsText);
    }

    [Fact]
    public void Temporary_snapshot_marks_pending_outputs_partial_and_can_be_removed()
    {
        var item = SgdItem(6);
        var row = new WorkItemStatusRow("test.msgpack", item, new(item.Id, item.RunId, new(outputState.Pending, [], 1, "")));
        Assert.Equal("— / 6", row.GenerationsText);
        Assert.Equal(outputState.Pending, row.State);
        row.SetSnapshotGeneration(0);
        Assert.Equal("0 / 6", row.GenerationsText);
        Assert.Equal(outputState.Partial, row.State);
        row.SetSnapshotGeneration(4);
        Assert.Equal("4 / 6", row.GenerationsText);
        row.SetSnapshotGeneration(null);
        Assert.Equal("— / 6", row.GenerationsText);
        Assert.Equal(outputState.Pending, row.State);
    }

    [Fact]
    public void Changing_the_saved_target_notifies_the_grid_without_changing_completed_generation()
    {
        var row = new WorkItemStatusRow("test.msgpack", SgdItem(6), null);
        row.SetSnapshotGeneration(4);
        var notifications = new List<string?>();
        row.PropertyChanged += (_, change) => notifications.Add(change.PropertyName);
        row.SetSnapshotControls(SgdItem(10));
        Assert.Equal(4, row.CompletedGenerations);
        Assert.Equal("4 / 10", row.GenerationsText);
        Assert.Contains(nameof(row.GenerationsText), notifications);
    }
}
