using Sortopia.GridHistory;
using Xunit;

namespace Sortopia.FileDb.Tests;

public sealed partial class PreparedExecutionTests
{
    [Theory]
    [InlineData("Standard", false, false)]
    [InlineData("Scan", true, false)]
    [InlineData("Diffuse", false, true)]
    public void Newly_published_summaries_have_matching_indexes_before_any_viewer_opens(string mode, bool msrs, bool msufK)
    {
        var branch = ToroidalBranch(msrs, mode == "Scan", mode == "Diffuse", unified: true, msufK: msufK);
        var item = RunParameterFiles.loadFile(branch.Path);
        var measure = item.Parameters.ParamMap.Select(pair => pair.Value).Single(binding => binding.KeyName == "SorterEvalMeasure").FormattedValue;
        var index = new GridHistoryIndex(null, measure, GridHistoryStorage.summaryChecksum);
        Completed(RunParameterExecution.executeFile(branch.Path, null!, Token));
        var files = RunOutputFiles.summaryFiles(branch.Folder, item, Token).ToArray();
        Assert.True(files.Length > 1);
        foreach (var file in files)
        {
            var saved = index.TryRead(file.Path, SummaryStamp.Read(file.Path), Token);
            Assert.NotNull(saved);
            var summary = file.Read.Invoke(Token);
            Assert.Equal(summary.TestsId, saved.Batch.TestsId);
            Assert.Equal(summary.Lattice, saved.Lattice);
            Assert.Equal(summary.Rows.Select(row => row.Generation).Distinct(), saved.Batch.Frames.Select(frame => frame.Generation));
            foreach (var frame in saved.Batch.Frames)
            {
                var rows = summary.Rows.Where(row => row.Generation == frame.Generation).ToArray();
                Assert.Equal(rows.Length, frame.Successful.Pools);
                Assert.Equal(rows.Sum(row => row.SuccessfulCount), frame.Successful.Members);
                Assert.Equal(rows.Sum(row => row.MemberCount - row.SuccessfulCount), frame.Unsuccessful.Members);
            }
        }
        Assert.Equal(files.Length, index.Hits);
        SetTarget(branch.Folder, item.RunId, 2, 3);
        Completed(RunParameterExecution.executeFile(branch.Path, null!, Token));
        var extended = RunOutputFiles.summaryFiles(branch.Folder, RunParameterFiles.loadFile(branch.Path), Token).ToArray();
        Assert.True(extended.Length > files.Length);
        foreach (var file in extended)
            Assert.NotNull(index.TryRead(file.Path, SummaryStamp.Read(file.Path), Token));
    }
}
