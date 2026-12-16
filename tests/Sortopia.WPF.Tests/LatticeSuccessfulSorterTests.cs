using System.IO;
using Microsoft.FSharp.Core;
using Sortopia.Evaluation.Sgd;
using Sortopia.FileDb;
using Sortopia.WPF.Models;
using Sortopia.WPF.ViewModels.Pages.FileInspector;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed partial class ToroidalLatticeTests
{
    private static void MakeMixed(sgdPoolStatistics row)
    {
        row.MemberCount = 4; row.SuccessfulCount = 3; row.SuccessFraction = .75;
        row.SuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some([new(9, 6, 2), new(12, 3, 1)]);
        row.UnsuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some([new(3, 1, 1)]);
        row.MinimumCeLength = 3; row.MeanCeLength = 8.25;
        row.MinimumStageLength = 1; row.MeanStageLength = 4;
        row.MinimumScore = 5; row.MeanScore = 17;
        row.SuccessfulScores = FSharpOption<successfulPoolScores>.Some(new(19, 21));
    }

    [Fact]
    public void Grid_and_legends_use_only_successful_members_for_every_metric_and_scale()
    {
        var summary = Summary(0, 5);
        MakeMixed(summary.Rows[0]);
        foreach (var row in summary.Rows.Skip(1))
        {
            row.SuccessfulCount = 0; row.SuccessFraction = 0;
            row.SuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some([]);
            row.UnsuccessfulLengthHistogram = FSharpOption<sorterLengthHistogramBin[]>.Some([new(150, 30, row.MemberCount)]);
        }
        var history = PoolSummaryFrames.Create(summary, Token);
        using var grid = ToroidalLatticeViewModel.FromHistory(history);
        double[] expected = [9, 10, 3, 5, 19, 21];
        foreach (var scale in grid.ColorScales)
        {
            grid.SelectedColorScale = scale;
            for (var i = 0; i < expected.Length; i++)
            {
                grid.SelectedMetric = grid.Metrics[i];
                Assert.Equal(expected[i], grid.At(0, 0)!.Value);
                Assert.Equal(expected[i], grid.Minimum);
                Assert.Equal(expected[i], grid.Maximum);
                Assert.Equal(expected[i], Assert.Single(grid.LegendSteps).Value);
                Assert.Null(grid.At(3, 0)!.Value);
            }
        }
        Assert.Equal(3, grid.At(0, 0)!.Members);
        Assert.Contains("3 of 4 successful", grid.At(0, 0)!.Details);
        Assert.Equal(0, grid.At(3, 0)!.Members);
        Assert.Contains("No successful sorters", grid.At(3, 0)!.Details);
        grid.SelectedGeneration = 5;
        Assert.All(grid.Cells, cell => Assert.Null(cell.Value));
        Assert.Empty(grid.LegendSteps);
        Assert.Equal(3, history.Frames[0].Successful.Members);
        Assert.Equal(65, history.Frames[0].Unsuccessful.Members);
        Assert.Equal(8.25, summary.Rows[0].MeanCeLength);
    }

    [Fact]
    public void Backfilled_pools_filter_unsorted_members_before_combining_fixed_and_frame_ranges()
    {
        var summary = Summary(0);
        MakeMixed(summary.Rows[1]);
        summary.Rows[2].SuccessfulCount = 0;
        summary.Rows[2].SuccessFraction = 0;
        var first = PoolSummaryFrames.Create(new(TestsId, [summary.Rows[0]], summary.Lattice), Token);
        using var grid = ToroidalLatticeViewModel.FromHistory(first);
        Assert.Contains("No saved sample", grid.At(3, 0)!.Details);
        grid.UpdateHistory(PoolSummaryFrames.Merge(first, PoolSummaryFrames.Create(summary, Token), Token));
        Assert.Equal(new double[] { 9, 10 }, grid.LegendSteps.Select(step => step.Value));
        grid.SelectedColorScale = "All generations (fixed)";
        Assert.Equal(9, grid.Minimum); Assert.Equal(10, grid.Maximum);
        grid.SelectedMetric = grid.Metrics[5];
        Assert.Equal(21, grid.Minimum); Assert.Equal(31, grid.Maximum);
    }

    [Theory]
    [InlineData("CeSt(stW=2, fUnsorted=false, fRefl=false, stcXW=0)", 18d, 20d)]
    [InlineData("CeStUc(stW=2, ucW=5.25, fRefl=false)", 18d, 20d)]
    [InlineData("CeLen(fUnsorted=false, fRefl=false)", 9d, 10d)]
    [InlineData("StgLen(fUnsorted=false, fRefl=false)", 3d, 5d)]
    [InlineData("UnsortedCnt(fRefl=false)", 0d, 0d)]
    [InlineData("CeSt(stW=2, fUnsorted=false, fRefl=false, stcXW=1)", null, null)]
    [InlineData(null, null, null)]
    public void Legacy_mixed_scores_require_sufficient_saved_data(string? measure, double? min, double? mean)
    {
        var summary = Summary(0);
        var row = summary.Rows[0];
        MakeMixed(row);
        row.SuccessfulScores = null;
        var path = Path.Combine(temporary.FullName, "legacy.msgpack");
        File.WriteAllText(path, "legacy");
        var batch = new poolSummaryFile(path, FuncConvert.FromFunc<CancellationToken, sorterPoolSummarySet>(_ => summary));
        var history = new GridHistoryCache(measure).Read(batch, Token)!;
        using var grid = ToroidalLatticeViewModel.FromHistory(history);
        Assert.Equal(9, grid.At(0, 0)!.Value);
        grid.SelectedMetric = grid.Metrics[4];
        Assert.Equal(min, grid.At(0, 0)!.Value);
        Assert.Equal(min ?? 60, grid.Minimum);
        grid.SelectedMetric = grid.Metrics[5];
        Assert.Equal(mean, grid.At(0, 0)!.Value);
        Assert.Equal(mean ?? 61, grid.Minimum);
        Assert.Null(row.SuccessfulScores);
        row.SuccessfulLengthHistogram = row.UnsuccessfulLengthHistogram = null;
        grid.UpdateSummary(summary);
        grid.SelectedMetric = grid.Metrics[0];
        Assert.Null(grid.At(0, 0)!.Value);
        Assert.Contains("unavailable", grid.At(0, 0)!.Details);
        Assert.Equal(20, grid.Minimum);
    }
}
