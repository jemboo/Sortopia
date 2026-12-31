using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.FSharp.Core;
using Sortopia.Core;
using Sortopia.Evaluation;
using Sortopia.Evaluation.Sgd;
using Sortopia.FileDb;
using Sortopia.Functions;
using Sortopia.Models.Sorting;
using Sortopia.Models.Sorting.Simple;
using Sortopia.Runs;
using Sortopia.Sorting.Catalog;
using Sortopia.Sorting.Networks;
using Sortopia.WPF.ViewModels.Pages.FileInspector;
using Sortopia.WPF.Views.Pages.FileInspector;
using Sortopia.WPF.Views.Shared.Controls;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed partial class ToroidalLatticeTests
{
    private static parameterSet AnalysisSettings() => parameterSet.fromBindings([
        ParameterBinding.create(ParamKeys.rngTypeKey, "SplitMix64"),
        ParameterBinding.create(ParamKeys.mutatorVariantKey, "V1"),
        ParameterBinding.create(ParamKeys.modificationRateKey, 0.15),
        ParameterBinding.create(ParamKeys.orthoRateKey, 2.5),
        ParameterBinding.create(ParamKeys.paraRateKey, 0.03),
        ParameterBinding.create(ParamKeys.selfSymRateKey, 0.0),
        ParameterBinding.create(ParamKeys.sorterEvalMeasureKey, SorterEvalMeasure.toCompactString(SorterEvalMeasure.stageBiased_UnsortedCount)),
        ParameterBinding.create(ParamKeys.sorterChildCountKey, 3)]);

    [Theory]
    [InlineData("SGD cutoff", 0, false)]
    [InlineData("Full length", 0, false)]
    [InlineData("Full length", 0, true)]
    [InlineData("Custom CE limit", 1, false)]
    [InlineData("Custom CE limit", 10, true)]
    [InlineData("Custom CE limit", 10, false)]
    public void Regional_mutation_matches_independent_parent_and_mutant_evaluations_across_batches(string mode, int custom, bool prefixed)
    {
        var settings = AnalysisSettings();
        var fixture = NetworkFixture(prefixed, settings);
        var tests = FileInspection.loadPoolTests(fixture.Snapshots[0], fixture.Population, Token);
        var mutator = SgdFunctions.snapshotMutator(settings, fixture.Population);
        var length = mode switch
        {
            "SGD cutoff" => mutationEvaluationLength.SgdCutoff,
            "Full length" => mutationEvaluationLength.FullLength,
            _ => mutationEvaluationLength.NewCustomCeLimit(custom)
        };
        // Deliberately stale snapshot evaluations must never determine matches or parent totals.
        var stale = fixture.Population.Pools[0].Members[0].Evaluation;
        var pools = fixture.Population.Pools.Select((pool, i) => new sorterPool(pool.Id, i == 1 ? 3 : 100,
            pool.Members.Select(parent => new sorterPoolMember(parent.Id, parent.Model, 7 + i, 17 + i, parent.Birthday,
                0, null, stale, parent.History)).ToArray(), null)).ToArray();
        var snapshot = new sorterPoolSet(0, fixture.Population.TestsId, pools, fixture.Population.Lattice);
        var ids = new HashSet<Guid> { PoolId(0), PoolId(1), PoolId(3) };
        var parents = PoolMutationAnalysis.merge(snapshot, ids, Token);
        Assert.Equal(8, parents.Pool.Members.Length);
        Assert.Equal(pools[0].Members.Concat(pools[1].Members).Select(m => m.Id), parents.Pool.Members.Select(m => m.Id));
        var parentResults = new List<(int Hash, bool Sorted, double Score, sorterEval? Winner)>();
        const int count = 35;
        var measure = SorterEvalMeasure.stageBiased_UnsortedCount;
        var score = SorterEvalFunctions.getFunctionForMeasure(measure);
        var children = new List<(int Hash, int Parent, bool Sorted, bool ParentSorted, bool Improved, Point Bin)>();
        var options = new ParallelOptions { MaxDegreeOfParallelism = 1, CancellationToken = Token };
        foreach (var pool in pools.Take(2))
        foreach (var parent in pool.Members)
        {
            var models = Enumerable.Range(parent.MutationIndex, count).Select(index =>
                SorterModelMutator.makeMutantSorterModelFromIndexAndMod(mutator, parent.Model, index, parent.MutationMod)).ToArray();
            var inputs = models.Prepend(parent.Model).ToArray();
            var evaluations = length.IsSgdCutoff
                ? StandardSgd.evaluateModels(options, tests, pool.RawCeLength, inputs)
                : SorterSetEval.makeSorterModelEvalsWithOptions(options, inputs,
                    length.IsFullLength ? null : FSharpOption<int>.Some(custom), tests, sorterEvalType.V1, false);
            var parentHash = SorterEval.getSequenceHash(evaluations[0]);
            var parentSorted = SorterEval.getIsSorted(evaluations[0]);
            var parentScore = score.Invoke(evaluations[0]);
            var best = evaluations.Skip(1).Where(SorterEval.getIsSorted).MinBy(score.Invoke);
            parentResults.Add((parentHash, parentSorted, parentScore, best));
            foreach (var evaluation in evaluations.Skip(1))
                children.Add((SorterEval.getSequenceHash(evaluation), parentHash, SorterEval.getIsSorted(evaluation), parentSorted,
                    score.Invoke(evaluation) < parentScore, new Point(SorterEval.getStageLength(evaluation), SorterEval.getCeLength(evaluation))));
        }
        options.MaxDegreeOfParallelism = 3;
        var results = PoolMutationAnalysis.evaluateProfilesWithMeasure(options, tests, mutator, parents, length,
            FSharpOption<sorterEvalMeasure>.Some(measure), count, new Progress<long>());
        Assert.Equal(parents.Pool.Members.Length, results.ByParent.Length);
        if (prefixed) Assert.Contains(parentResults, p => p.Winner is not null);
        for (var index = 0; index < results.ByParent.Length; index++)
        {
            var row = new ParentMutationRow(results.ByParent[index], false);
            if (parentResults[index].Winner is not { } winner)
            {
                Assert.Null(row.BestSuccessfulScore);
                Assert.Null(row.BestMutant);
                continue;
            }
            Assert.Equal(score.Invoke(winner), row.BestSuccessfulScore);
            // Repack the exported stages and hash every retained CE, including the prefix.
            var ces = NetworkText.parse(row.BestMutant!).SelectMany(stage => stage).ToArray();
            Assert.Equal(SorterEval.getCeLength(winner), ces.Length);
            var block = ceBlock.create(Guid.NewGuid(), SorterEval.getChannelCount(winner), ces);
            var used = ceUseCounts.CreateFromArray(Enumerable.Repeat(1, ces.Length).ToArray());
            var replay = SorterEval.createV1(Guid.NewGuid(), ceBlockEval.create(block, used, 0, null));
            Assert.Equal(SorterEval.getSequenceHash(winner), SorterEval.getSequenceHash(replay));
            Assert.Equal(NetworkText.format(StageBuilderSequence.toStageSequence(block.ChannelCount, ces)), row.BestMutant);
        }
        foreach (var (profile, onlySuccessful) in new[] { (results.All, false), (results.SuccessfulOnly, true) })
        {
            var hashes = parentResults.Where(p => !onlySuccessful || p.Sorted).Select(p => p.Hash).ToHashSet();
            var expected = children.Where(c => !onlySuccessful || c.Sorted).ToList();
            Assert.Equal(hashes.Count, profile.DistinctParents);
            Assert.Equal(parentResults.Count(p => p.Sorted), profile.SuccessfulParents);
            var groups = expected.GroupBy(x => x.Hash).ToArray();
            Assert.Equal(expected.Count, profile.Mutants);
            Assert.Equal(expected.Count(x => x.Sorted), profile.Successful);
            Assert.Equal(expected.Count(x => x.Hash == x.Parent && (!onlySuccessful || x.ParentSorted)), profile.OwnParentMatches);
            Assert.Equal(expected.Count(x => (x.Hash != x.Parent || onlySuccessful && !x.ParentSorted) && hashes.Contains(x.Hash)), profile.OtherParentMatches);
            Assert.Equal(expected.Count(x => !hashes.Contains(x.Hash)), profile.NovelMutants);
            Assert.Equal(groups.Length, profile.DistinctHashes);
            Assert.Equal(groups.Count(g => hashes.Contains(g.Key)), profile.SharedHashes);
            Assert.Equal(groups.Count(g => !hashes.Contains(g.Key)), profile.NovelHashes);
            Assert.Equal(expected.Count - groups.Length, profile.Duplicates);
            // 35 per parent splits the fourth parent's children across two 128-model batches.
            for (var index = 0; index < results.ByParent.Length; index++)
            {
                var row = results.ByParent[index];
                Assert.Equal(index / 4, row.Origin.PoolIndex);
                Assert.Equal(parents.Pool.Members[index].Id, row.Origin.MemberId);
                Assert.Equal(parentResults[index].Sorted, row.ParentSuccessful);
                Assert.Equal(parentResults[index].Score, row.ParentScore.Value);
                Assert.Equal(new[] { index / 4, 0 }, row.Origin.Position.Value.Coords);
                var metrics = onlySuccessful ? row.SuccessfulOnly : row.All;
                var siblings = children.Skip(index * count).Take(count).Where(c => !onlySuccessful || c.Sorted).ToArray();
                var bins = new ParentMutationRow(row, onlySuccessful).MutantDistribution().Counts;
                var expectedBins = siblings.GroupBy(child => child.Bin).ToDictionary(group => group.Key, group => group.LongCount());
                Assert.Equal(expectedBins.Count, bins.Count);
                foreach (var (position, frequency) in expectedBins) Assert.Equal(frequency, bins[position]);
                var distinct = siblings.Select(c => c.Hash).Distinct().ToArray();
                Assert.Equal(siblings.Length, metrics.Mutants);
                Assert.Equal(distinct.Length, metrics.DistinctHashes);
                Assert.Equal(distinct.Count(hash => !hashes.Contains(hash)), metrics.NovelHashes);
                if (onlySuccessful)
                    Assert.Equal(siblings.Where(c => c.Improved && !hashes.Contains(c.Hash)).Select(c => c.Hash).Distinct().Count(),
                        row.ImprovedSuccessful.Value);
                Assert.Equal(siblings.Length - distinct.Length, metrics.Duplicates);
                Assert.Equal(siblings.Count(c => c.Hash == c.Parent && (!onlySuccessful || c.ParentSorted)), metrics.OwnParentMatches);
                Assert.Equal(siblings.Count(c => (c.Hash != c.Parent || onlySuccessful && !c.ParentSorted) && hashes.Contains(c.Hash)), metrics.OtherParentMatches);
                Assert.Equal(siblings.Count(c => !hashes.Contains(c.Hash)), metrics.NovelMutants);
            }
        }
        Assert.All(pools[1].Members, m => Assert.Equal(8, m.MutationIndex));
        Assert.Throws<ArgumentException>(() => PoolMutationAnalysis.evaluate(options, tests, mutator, parents, length, int.MaxValue, new Progress<long>()));
        Assert.Throws<ArgumentException>(() => PoolMutationAnalysis.evaluate(options, tests, mutator, parents,
            mutationEvaluationLength.NewCustomCeLimit(0), count, new Progress<long>()));
        Assert.Throws<InvalidOperationException>(() => PoolMutationAnalysis.merge(snapshot, new HashSet<Guid> { PoolId(3) }, Token));
    }

    [Fact]
    public void Regional_mutation_scores_children_and_parents_on_their_original_grid_side()
    {
        var fixture = NetworkFixture();
        var source = fixture.Population;
        var tests = FileInspection.loadPoolTests(fixture.Snapshots[0], source, Token);
        var mutator = SgdFunctions.snapshotMutator(AnalysisSettings(), source);
        var parents = PoolMutationAnalysis.merge(source, new HashSet<Guid> { PoolId(0), PoolId(1) }, Token);
        var measures = new poolSelectionMeasures(sorterEvalMeasure.NewCeLength(ceLengthMeasure.create(true, false)),
            sorterEvalMeasure.NewStageLength(stageLengthMeasure.create(true, false)));
        var rows = PoolMutationAnalysis.evaluateProfilesWithMeasures(new ParallelOptions { CancellationToken = Token },
            tests, mutator, parents, mutationEvaluationLength.FullLength, FSharpOption<poolSelectionMeasures>.Some(measures),
            260, new Progress<long>()).ByParent;
        // The same second parent occurs once on each side. Its best child only improves CE length.
        Assert.Equal(6.0, rows[1].ParentScore.Value);
        Assert.Equal(5.0, rows[1].BestSuccessfulScore.Value);
        Assert.Equal(1, rows[1].ImprovedSuccessful.Value);
        Assert.Equal(3.0, rows[5].ParentScore.Value);
        Assert.Equal(3.0, rows[5].BestSuccessfulScore.Value);
        Assert.Equal(0, rows[5].ImprovedSuccessful.Value);
    }

    [Fact]
    public void Beat_parent_counts_each_new_passing_hash_once_using_the_source_measure()
    {
        var fixture = NetworkFixture();
        var source = fixture.Population;
        var tests = FileInspection.loadPoolTests(fixture.Snapshots[0], source, Token);
        var mutator = SgdFunctions.snapshotMutator(AnalysisSettings(), source);
        var parents = PoolMutationAnalysis.merge(source, new HashSet<Guid> { PoolId(0) }, Token);
        parentMutationProfile[] Analyze(sorterEvalMeasure measure) =>
            PoolMutationAnalysis.evaluateProfilesWithMeasure(new ParallelOptions { CancellationToken = Token },
                tests, mutator, parents, mutationEvaluationLength.FullLength, FSharpOption<sorterEvalMeasure>.Some(measure),
                260, new Progress<long>()).ByParent;

        // Both successful parents produce the same new 5-CE, 3-stage hash repeatedly.
        // It ties the first parent and beats the second (6 CEs, 3 stages) on CE count only.
        var byCe = Analyze(sorterEvalMeasure.NewCeLength(ceLengthMeasure.create(true, false)));
        var byStage = Analyze(sorterEvalMeasure.NewStageLength(stageLengthMeasure.create(true, false)));
        Assert.All(byCe.Take(2), row =>
        {
            Assert.True(row.SuccessfulOnly.NovelMutants > 1);
            Assert.Equal(1, row.SuccessfulOnly.NovelHashes);
        });
        Assert.Equal(0, byCe[0].ImprovedSuccessful.Value);
        Assert.Equal(1, byCe[1].ImprovedSuccessful.Value);
        Assert.Equal(5.0, byCe[0].ParentScore.Value);
        Assert.Equal(6.0, byCe[1].ParentScore.Value);
        Assert.All(byCe.Take(2), row => Assert.Equal(5.0, row.BestSuccessfulScore.Value));
        Assert.All(byStage, row => Assert.Equal(0, row.ImprovedSuccessful.Value));
        Assert.All(byStage.Take(2), row => Assert.Equal(3.0, row.ParentScore.Value));
        Assert.All(byStage.Take(2), row => Assert.Equal(3.0, row.BestSuccessfulScore.Value));

        // The stage measure ties for this family. The first passing mutation must
        // win even after later batches introduce different three-stage networks.
        var parent = parents.Pool.Members[1];
        var models = Enumerable.Range(parent.MutationIndex, 260).Select(index =>
            SorterModelMutator.makeMutantSorterModelFromIndexAndMod(mutator, parent.Model, index, parent.MutationMod)).ToArray();
        var passing = SorterSetEval.makeSorterModelEvalsWithOptions(new ParallelOptions { CancellationToken = Token },
            models, null, tests, sorterEvalType.V2, false).Where(SorterEval.getIsSorted).ToArray();
        var tied = passing.Where(e => SorterEval.getStageLength(e) == 3).ToArray();
        Assert.True(tied.Select(SorterEval.getSequenceHash).Distinct().Count() > 1);
        var first = SorterEval.getCeUseArray(tied.First()).Select(use => use.Ce).ToArray();
        Assert.Equal(StageBuilderSequence.toStageSequence(4, first), byStage[1].BestMutant.Value);
    }

    [Fact]
    public void Migrant_copies_both_participate_without_inheriting_the_original_pools_genealogy()
    {
        var fixture = NetworkFixture();
        var source = fixture.Population;
        var original = source.Pools[0];
        var mutator = SgdFunctions.snapshotMutator(AnalysisSettings(), source);
        var tracked = SorterPoolGenealogy.start(0, source.TestsId, mutator, 17, original);
        var migrant = new sorterPool(source.Pools[1].Id, 100, [original.Members[0]], null);
        var snapshot = new sorterPoolSet(0, source.TestsId, [tracked, migrant], null);
        var merged = PoolMutationAnalysis.merge(snapshot, new HashSet<Guid> { original.Id, migrant.Id }, Token);
        SorterPoolSet.validate(new sorterPoolSet(0, source.TestsId, [merged.Pool], null));
        Assert.Equal(5, merged.Pool.Members.Length);
        var copy = merged.Pool.Members.Last();
        Assert.Same(original.Members[0].Model, copy.Model);
        Assert.Equal(original.Members[0].MutationIndex, copy.MutationIndex);
        Assert.NotEqual(original.Members[0].Id, copy.Id);
        Assert.Equal(original.Members[0].Id, tracked.Members[0].History.RootId);
        Assert.Equal(original.Members[0].Id, migrant.Members[0].Id);
        var tests = FileInspection.loadPoolTests(fixture.Snapshots[0], source, Token);
        var result = PoolMutationAnalysis.evaluateProfiles(new ParallelOptions { CancellationToken = Token },
            tests, mutator, merged, mutationEvaluationLength.FullLength, 3, new Progress<long>());
        var copies = result.ByParent.Where(p => p.Origin.MemberId == original.Members[0].Id).ToArray();
        Assert.Equal(new[] { 0, 1 }, copies.Select(c => c.Origin.PoolIndex));
        Assert.Equal(copies[0].SuccessfulOnly, copies[1].SuccessfulOnly);
        Assert.All(result.ByParent, row =>
        {
            Assert.Null(row.ImprovedSuccessful);
            Assert.Null(row.ParentScore);
            Assert.Null(row.BestSuccessfulScore);
            Assert.Null(row.BestMutant);
        });
        Assert.Equal(copies[0].All, copies[1].All);
    }

    [Fact]
    public void Analysis_requires_matching_snapshot_settings_and_tests_and_keeps_the_grid_available() => GridDispatcher(async () =>
    {
        var fixture = NetworkFixture();
        using var model = new FileInspectorPageViewModel(() => { }, _ => null);
        await model.OpenFileAsync(temporary.FullName, fixture.SummaryPath);
        var map = model.Lattice!;
        map.SelectedGeneration = 2;
        map.SelectRegion(new Int32Rect(0, 0, 1, 1));
        model.AnalyzeRegionCommand.Execute(null);
        var page = Assert.IsType<PoolAnalysisPageViewModel>(model.PoolAnalysis);
        await page.Pending;
        Assert.NotEmpty(page.Error);
        Assert.False(page.RunCommand.CanExecute(null));
        page.BackCommand.Execute(null);
        Assert.True(model.AnalyzeRegionCommand.CanExecute(null));
        var info = new FileInfo(fixture.Snapshots[2]);
        var file = new GridSnapshotFile(2, info.FullName, info.Length, info.LastWriteTimeUtc);
        Assert.Throws<InvalidOperationException>(() => RegionMutationSource.Read(temporary.FullName, file, Guid.NewGuid(), map.RegionPoolIds!, null, Token));
        Assert.Throws<InvalidOperationException>(() => RegionMutationSource.Read(temporary.FullName, file with { Generation = 4 },
            fixture.Population.TestsId, map.RegionPoolIds!, null, Token));
    });

    [Fact]
    public void MaxPaths_analysis_uses_the_runs_threshold_for_children_and_inherits_for_old_snapshots()
    {
        var generator = SorterEncodingGen.makeUniform(rngFactory.SmxFactory, 20, [], 24, sorterEncoding.MsufK, true);
        var parent = sorterModelGen.createWithMinPathCount(generator, 76).MakeSorterModelFromIndex(0);
        var settings = AnalysisSettings().WithBinding(ParameterBinding.create(ParamKeys.seedModificationRateKey, 0.1));
        var groups = PoolMutationRateGroup.Create(parent, settings, () => { });
        Assert.Equal(new[] { "MSRS seed", "Unfolding" }, groups.Select(row => row.Label));
        var mutator = SgdFunctions.modelMutator(settings, parent);
        var child = SorterModelMutator.makeMutantSorterModelFromIndexAndMod(mutator, parent, 0, 0);
        var activated = child;
        Assert.Equal(76, activated.MinPathCount.Value);
        Assert.Equal(sorterModel.createWithMinPathCount(activated.Encoding, 76).ActiveMask, activated.ActiveMask);
        var edited = settings.WithBinding(ParameterBinding.create(ParamKeys.minPathCountKey, 80));
        var configured = SgdFunctions.modelMutator(edited, parent);
        var mutant = SorterModelMutator.makeMutantSorterModelFromIndexAndMod(configured, parent, 0, 0);
        var selected = mutant;
        Assert.Equal(80, selected.MinPathCount.Value);
        Assert.Equal(sorterModel.createWithMaxPaths(selected.Encoding).ActiveMask, selected.ActiveMask);
        Assert.Equal(76, parent.MinPathCount.Value);
        Assert.Throws<ArgumentException>(() => SgdFunctions.modelMutator(
            settings.WithBinding(ParameterBinding.create(ParamKeys.minPathCountKey, 81)), parent));
        var independent = sorterModelGen.independent(generator, 0.5).MakeSorterModelFromIndex(0);
        Assert.Throws<ArgumentException>(() => SgdFunctions.modelMutator(settings, independent));
    }

    [Fact]
    public void Unfolding_editors_keep_seed_weights_and_source_rates_independent()
    {
        foreach (var family in new[] { sorterEncoding.Msuf4, sorterEncoding.MsufK })
        {
            var generator = SorterEncodingGen.makeUniform(rngFactory.SmxFactory, family.IsMsuf4 ? 16 : 20, [], 12, family, true);
            var parent = sorterModel.allActive(SorterEncodingGen.makeSorterModelsFromIndexSpan(0, 1, generator).First());
            var source = AnalysisSettings().WithBinding(ParameterBinding.create(ParamKeys.seedModificationRateKey, 0.27));
            var legacy = PoolMutationRateGroup.Create(parent, source, () => { });
            if (family.IsMsufK)
            {
                Assert.Equal("2.5", legacy[0].Fields[1].Text);
                source = source.WithBinding(ParameterBinding.create(ParamKeys.seedOrthoRateKey, 4.5))
                    .WithBinding(ParameterBinding.create(ParamKeys.seedParaRateKey, 1.0))
                    .WithBinding(ParameterBinding.create(ParamKeys.seedSelfSymRateKey, 0.2));
            }
            var rows = PoolMutationRateGroup.Create(parent, source, () => { });
            Assert.Equal(family.IsMsuf4 ? 1 : 4, rows[0].Fields.Length);
            Assert.Equal("0.27", rows[0].Fields[0].Text);
            Assert.Equal(4, rows[1].Fields.Length);
            if (family.IsMsufK) Assert.Equal("4.5", rows[0].Fields[1].Text);
            rows[1].Fields[1].Text = "0";
            var changed = rows.Aggregate(source, (settings, row) => row.Apply(settings));
            Assert.Equal(2.5, source.TryFind(ParamKeys.orthoRateKey).Value);
            Assert.Equal(0, changed.TryFind(ParamKeys.orthoRateKey).Value);
            if (family.IsMsufK) Assert.Equal(4.5, changed.TryFind(ParamKeys.seedOrthoRateKey).Value);
            Assert.NotEqual(SgdFunctions.modelMutator(source, parent), SgdFunctions.modelMutator(changed, parent));
        }
    }

    [Fact]
    public void Parent_csv_includes_unrealized_rows_and_ungrouped_numeric_cells() => GridDispatcher(() =>
    {
        var view = new PoolAnalysisPage();
        var table = (DataGrid)view.FindName("ParentTable");
        var counts = new parentMutationCounts(12345, 3000, 2000, 4000, 2345);
        var rows = Enumerable.Range(0, 64).Select(index =>
        {
            var origin = new mutationParentOrigin(index, null, Guid.NewGuid());
            return new ParentMutationRow(new parentMutationProfile(origin, true,
                index == 0 ? null : FSharpOption<double>.Some(1234.567890123),
                index == 0 ? null : FSharpOption<double>.Some(1230.456789012), null, counts, counts,
                FSharpOption<int>.Some(1000), []), false);
        }).ToArray();
        table.ItemsSource = rows;
        Assert.Null(table.ItemContainerGenerator.ContainerFromIndex(rows.Length - 1));
        var data = ParentTableClipboard.Create(table);
        var lines = data.GetText().Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(rows.Length + 1, lines.Length);
        Assert.StartsWith($"0,—,{rows[0].MemberId},Pass,—,—,", lines[1]);
        Assert.Equal($"63,—,{rows[^1].MemberId},Pass,1234.567890123,1230.456789012,12345,3000,2000,1000,4000,2345,—", lines[^1]);
        Assert.Equal(rows.Length + 1, ClipboardTableRows(data).Length);
        return Task.CompletedTask;
    });

    private static System.Xml.Linq.XElement[] ClipboardTableRows(DataObject clipboard)
    {
        var html = clipboard.GetText(TextDataFormat.Html);
        var bytes = System.Text.Encoding.UTF8.GetBytes(html);
        int Offset(string field) => int.Parse(html.Split(field + ":")[1][..10]);
        var start = Offset("StartFragment");
        var fragment = System.Text.Encoding.UTF8.GetString(bytes, start, Offset("EndFragment") - start);
        return System.Xml.Linq.XElement.Parse(fragment).Elements("tr").ToArray();
    }

    private static void CheckHeaderHelp(DataGrid table)
    {
        var headers = Descendants(table).OfType<DataGridColumnHeader>().ToArray();
        var descriptions = new HashSet<string>();
        foreach (var column in table.Columns.Where(c => c.Visibility == Visibility.Visible))
        {
            var header = Assert.Single(headers, h => h.Column == column);
            var description = Assert.IsType<string>(header.ToolTip);
            Assert.False(string.IsNullOrWhiteSpace(description));
            Assert.True(descriptions.Add(description), $"Repeated help for {column.Header}");
            Assert.Equal(AutomationProperties.GetHelpText(column), description);
            Assert.Equal(description, AutomationProperties.GetHelpText(header));
            Assert.True(ToolTipService.GetIsEnabled(header));
        }
    }

    private static void CheckBestMutantClick(PoolAnalysisPage view, DataGrid table)
    {
        table.UpdateLayout();
        var status = (TextBlock)view.FindName("CopyParentsStatus");
        var cells = Descendants(table).OfType<DataGridCell>().Where(c => c.Column.SortMemberPath == nameof(ParentMutationRow.BestMutant)).ToArray();
        var populated = cells.First(c => c.DataContext is ParentMutationRow { BestMutant: not null });
        var row = (ParentMutationRow)populated.DataContext;
        var empty = cells.First(c => c.DataContext is ParentMutationRow { BestMutant: null });
        var other = Descendants(table).OfType<DataGridCell>().First(c => c.Column.SortMemberPath == nameof(ParentMutationRow.ParentScore));
        static void Click(UIElement target, MouseButton button = MouseButton.Left) =>
            target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, button) { RoutedEvent = Mouse.PreviewMouseDownEvent });

        var writes = new List<DataObject>();
        view.WriteClipboard = writes.Add;
        Click(empty);
        Click(other);
        Click(populated, MouseButton.Right);
        Assert.Empty(writes);

        view.WriteClipboard = _ => throw new System.Runtime.InteropServices.COMException();
        Click(populated);
        Assert.Contains("unavailable", status.Text);
        view.WriteClipboard = writes.Add;
        Click(Assert.IsType<TextBlock>(populated.Content));
        var data = Assert.Single(writes);
        Assert.Equal(row.BestMutant, data.GetText());
        Assert.Contains(Environment.NewLine, data.GetText());
        Assert.False(data.GetDataPresent(DataFormats.CommaSeparatedValue));
        Assert.Contains(row.ShortId, status.Text);
        Click(empty);
        Assert.Single(writes);
    }

    private static void CheckParentClipboard(PoolAnalysisPage view, DataGrid table)
    {
        var button = (Button)view.FindName("CopyParentsButton");
        var status = (TextBlock)view.FindName("CopyParentsStatus");
        Assert.True(button.IsEnabled);
        Assert.Empty(status.Text);
        view.WriteClipboard = _ => throw new System.Runtime.InteropServices.COMException();
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Contains("unavailable", status.Text);

        DataObject? clipboard = null;
        view.WriteClipboard = data => clipboard = data;
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("Copied 8 rows", status.Text);
        Assert.NotNull(clipboard);
        var csv = clipboard.GetText(TextDataFormat.CommaSeparatedValue);
        Assert.Equal(csv, clipboard.GetText());
        const string header = "Pool,Cell,Member ID,Parent,Parent score,Best successful score,Successful mutants,Distinct successful,New successful,Beat parent,Own parent,Other parent,Best mutant";
        var expected = new System.Text.StringBuilder(header + "\r\n");
        for (var i = 0; i < table.Items.Count; i++)
        {
            var row = (ParentMutationRow)table.Items[i];
            var metrics = row.Included;
            var score = row.ParentScore?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "—";
            var best = row.BestSuccessfulScore?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "—";
            var network = row.BestMutant is { } text ? $"\"{text}\"" : "—";
            expected.Append($"{row.PoolIndex},\"{row.Cell}\",{row.MemberId},{row.ParentStatus},{score},{best},{row.Successful}," +
                $"{row.DistinctSuccessful},{row.NewSuccessful},{row.ImprovedSuccessful}," +
                $"{metrics.OwnParentMatches},{metrics.OtherParentMatches},{network}\r\n");
        }
        Assert.Equal(expected.ToString(), csv);

        var rows = ClipboardTableRows(clipboard);
        Assert.Equal(table.Items.Count + 1, rows.Length);
        Assert.Equal(header.Split(','), rows[0].Elements("th").Select(cell => cell.Value));
        Assert.Equal(table.Items.Cast<ParentMutationRow>().Select(row => row.Cell),
            rows.Skip(1).Select(row => row.Elements("td").ElementAt(1).Value));
        Assert.Equal(table.Items.Cast<ParentMutationRow>().Select(row => row.BestMutant ?? "—"),
            rows.Skip(1).Select(row => string.Concat(row.Elements("td").Last().Nodes().Select(node =>
                node is System.Xml.Linq.XElement { Name.LocalName: "br" } ? Environment.NewLine : node.ToString()))));
    }

    [Fact]
    public void Grid_opens_analysis_for_the_exact_saved_region_and_restores_it_on_return() => GridDispatcher(async () =>
    {
        var fixture = NetworkFixture(mutationSettings: AnalysisSettings());
        var saved = File.ReadAllBytes(fixture.Snapshots[2]);
        using var model = new FileInspectorPageViewModel(() => { }, _ => null);
        await model.OpenFileAsync(Path.GetDirectoryName(fixture.SummaryPath)!, fixture.SummaryPath);
        var grid = new SorterPoolSetGridPage { DataContext = model };
        var window = new Window { Content = grid, Width = 1100, Height = 780, Left = -10000, Top = -10000,
            ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize };
        var errors = new BindingErrors();
        PresentationTraceSources.DataBindingSource.Listeners.Add(errors);
        try
        {
            window.Show();
            window.UpdateLayout();
            var open = Assert.Single(Descendants(grid).OfType<Button>(), b => Equals(b.Content, "Analyze region"));
            Assert.False(open.IsEnabled);
            var map = model.Lattice!;
            var region = new Int32Rect(0, 0, 2, 1);
            map.SelectRegion(region);
            map.SelectedGeneration = 1;
            Assert.False(open.IsEnabled);
            map.SelectedGeneration = 2;
            Assert.True(open.IsEnabled);
            open.Command.Execute(null);
            var page = Assert.IsType<PoolAnalysisPageViewModel>(model.PoolAnalysis);
            var view = new PoolAnalysisPage { DataContext = page };
            window.Content = view;
            await page.Pending;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            Assert.True(page.CanEdit, page.Error);
            Assert.Contains("8 parents", page.ParentSummary);
            Assert.Contains("Generation 2", page.Region);
            var fields = Assert.Single(page.Rates).Fields;
            Assert.Equal(new[] { "0.15", "2.5", "0.03", "0" }, fields.Select(f => f.Text));
            var count = (TextBox)view.FindName("ChildCount");
            Assert.Equal("3", count.Text);
            var run = (Button)view.FindName("RunButton");
            var lengths = (ComboBox)view.FindName("LengthSelector");
            var custom = (TextBox)view.FindName("CustomLimit");
            Assert.Equal(new[] { "SGD cutoff", "Full length", "Custom CE limit" }, lengths.Items.Cast<string>());
            Assert.Equal("SGD cutoff", lengths.SelectedItem);
            Assert.Equal(Visibility.Collapsed, custom.Visibility);
            count.Text = "0";
            Assert.False(run.IsEnabled);
            const int attempts = 260, total = 8 * attempts;
            count.Text = attempts.ToString();
            fields[0].Text = "NaN";
            Assert.False(run.IsEnabled);
            fields[0].Text = "1";
            fields[1].Text = fields[2].Text = "0";
            Assert.False(run.IsEnabled);
            page.RestoreCommand.Execute(null);
            Assert.Equal("0.15", fields[0].Text);
            Assert.Equal(attempts.ToString(), count.Text);
            Assert.True(run.IsEnabled);
            run.Command.Execute(null);
            await page.Pending;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            Assert.True(page.HasProfile, page.Error);
            Assert.Equal(total, page.Profile!.Mutants);
            var byParent = (DataGrid)view.FindName("ParentTable");
            Assert.Same(byParent, Assert.Single(Descendants(view).OfType<DataGrid>()));
            Assert.Equal(8, byParent.Items.Count);
            CheckHeaderHelp(byParent);
            Assert.Equal(System.ComponentModel.ListSortDirection.Descending,
                ((DataGridColumn)view.FindName("DistinctSuccessfulColumn")).SortDirection);
            Assert.All(byParent.Columns, column => Assert.True(column.CanUserSort));
            var beatParent = Assert.Single(byParent.Columns, c => c.SortMemberPath == nameof(ParentMutationRow.ImprovedSuccessful));
            Assert.Equal(Visibility.Visible, beatParent.Visibility);
            var parentScore = Assert.Single(byParent.Columns, c => c.SortMemberPath == nameof(ParentMutationRow.ParentScore));
            Assert.Equal(Visibility.Visible, parentScore.Visibility);
            var bestScore = Assert.Single(byParent.Columns, c => c.SortMemberPath == nameof(ParentMutationRow.BestSuccessfulScore));
            Assert.Equal(Visibility.Visible, bestScore.Visibility);
            var rows = byParent.Items.Cast<ParentMutationRow>().ToArray();
            Assert.All(rows, row => Assert.NotNull(row.ParentScore));
            Assert.All(rows, row => Assert.Equal(row.Successful > 0, row.BestSuccessfulScore.HasValue));
            Assert.All(rows, row => Assert.Equal(row.Successful > 0, row.BestMutant is not null));
            Assert.Contains(rows, row => row.BestMutant?.Contains(Environment.NewLine) == true);
            Assert.All(rows, row => Assert.Equal(row.BestMutant?.ReplaceLineEndings(" "), row.BestMutantPreview));
            Assert.Contains(rows, row => row.BestSuccessfulScore < row.ParentScore);
            Assert.DoesNotContain(Descendants(view).OfType<TextBlock>(), text =>
                text.Text is "Within the mutant pool" or "Compared with the parent pool" or "Mutants by parent");
            var plot = (EvolutionPlot)view.FindName("MutantHistogram");
            var legend = (GradientLegend)view.FindName("MutantLegend");
            Assert.True(plot.ActualWidth > 200 && plot.ActualHeight > 100);
            Assert.True(byParent.TranslatePoint(new Point(byParent.ActualWidth, 0), view).X < plot.TranslatePoint(new Point(), view).X);
            Assert.Same(rows[0], byParent.SelectedItem);
            Assert.Equal(attempts, plot.Visits.Counts.Values.Sum());
            Assert.Equal("Stage count", plot.XAxisTitle);
            Assert.Equal("CE count", plot.YAxisTitle);
            Assert.Equal(plot.Visits.Minimum.ToString("N0"), legend.MinimumLabel);
            Assert.Equal(plot.Visits.Maximum.ToString("N0"), legend.MaximumLabel);
            Assert.All(rows, row => Assert.InRange(row.ImprovedSuccessful ?? -1, 0, row.NewSuccessful));
            Assert.Contains(rows, row => row.ImprovedSuccessful == 1);
            Assert.Contains(rows, row => row.NewSuccessful > 0 && row.ImprovedSuccessful == 0);
            Assert.Equal(rows.OrderByDescending(r => r.DistinctSuccessful).ThenByDescending(r => r.NewSuccessful)
                .ThenBy(r => r.PoolIndex).ThenBy(r => r.MemberId), rows);
            Assert.True(rows[0].DistinctSuccessful > rows[^1].DistinctSuccessful);
            Assert.Equal(total, rows.Sum(r => r.Included.Mutants));
            Assert.Equal(page.Profile.Successful, rows.Sum(r => r.Successful));
            Assert.All(rows, r => Assert.Equal($"({r.PoolIndex}, 0)", r.Cell));
            Assert.Equal(fixture.Population.Pools.Take(2).SelectMany(p => p.Members).Select(m => m.Id).Order(),
                rows.Select(r => r.MemberId).Order());
            var filter = (CheckBox)view.FindName("SuccessfulOnlyFilter");
            Assert.False(filter.IsChecked);
            byParent.Items.SortDescriptions.Add(new(parentScore.SortMemberPath, System.ComponentModel.ListSortDirection.Ascending));
            Assert.Equal(rows.Select(row => row.ParentScore).Order(), byParent.Items.Cast<ParentMutationRow>().Select(row => row.ParentScore));
            byParent.Items.SortDescriptions.Clear();
            byParent.Items.SortDescriptions.Add(new(bestScore.SortMemberPath, System.ComponentModel.ListSortDirection.Ascending));
            Assert.Equal(rows.Select(row => row.BestSuccessfulScore).Order(), byParent.Items.Cast<ParentMutationRow>().Select(row => row.BestSuccessfulScore));
            CheckParentClipboard(view, byParent);
            CheckBestMutantClick(view, byParent);
            byParent.Items.SortDescriptions.Clear();
            var selected = rows.Last(row => row.Successful == 0);
            Assert.NotSame(rows[0], selected);
            byParent.SelectedItem = selected;
            window.UpdateLayout();
            Assert.Same(selected, page.SelectedParent);
            Assert.Equal(selected.MutantDistribution().Counts, plot.Visits.Counts);
            Assert.Equal(attempts, plot.Visits.Counts.Values.Sum());
            var original = page.Profile;
            var completed = page.Pending;
            filter.IsChecked = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            Assert.True(page.SuccessfulOnly);
            Assert.Equal(original.Successful, page.Profile!.Mutants);
            Assert.InRange(page.Profile.Mutants, 1, original.Mutants - 1);
            Assert.Contains($"{original.SuccessfulParents} of 8 parents successful", page.ParentSummary);
            var selectedFiltered = Assert.IsType<ParentMutationRow>(byParent.SelectedItem);
            Assert.Equal(selected.MemberId, selectedFiltered.MemberId);
            Assert.Equal(selected.PoolIndex, selectedFiltered.PoolIndex);
            Assert.Equal(selected.Successful, plot.Visits.Counts.Values.Sum());
            Assert.Equal(selectedFiltered.MutantDistribution().Counts, plot.Visits.Counts);
            var filtered = byParent.Items.Cast<ParentMutationRow>().ToArray();
            byParent.SelectedItem = filtered[0];
            window.UpdateLayout();
            Assert.Equal(filtered[0].Successful, plot.Visits.Counts.Values.Sum());
            Assert.NotEmpty(plot.Visits.Counts);
            Assert.Equal(Visibility.Visible, legend.Visibility);
            Assert.Equal(rows.Select(r => r.BestMutant), filtered.Select(r => r.BestMutant));
            Assert.Equal(rows.Select(r => r.MemberId), filtered.Select(r => r.MemberId));
            Assert.Equal(rows.Select(r => r.DistinctSuccessful), filtered.Select(r => r.Included.DistinctHashes));
            Assert.Equal(rows.Select(r => r.NewSuccessful), filtered.Select(r => r.Included.NovelHashes));
            Assert.Equal(Visibility.Visible, beatParent.Visibility);
            Assert.Equal(rows.Select(r => r.ImprovedSuccessful), filtered.Select(r => r.ImprovedSuccessful));
            Assert.Equal(Visibility.Visible, parentScore.Visibility);
            Assert.Equal(rows.Select(row => row.ParentScore), filtered.Select(row => row.ParentScore));
            Assert.Equal(Visibility.Visible, bestScore.Visibility);
            Assert.Equal(rows.Select(row => row.BestSuccessfulScore), filtered.Select(row => row.BestSuccessfulScore));
            Assert.Equal(page.Profile.Mutants, filtered.Sum(r => (long)r.Included.Mutants));
            Assert.Equal(page.Profile.OwnParentMatches, filtered.Sum(r => (long)r.Included.OwnParentMatches));
            Assert.Equal(page.Profile.OtherParentMatches, filtered.Sum(r => (long)r.Included.OtherParentMatches));
            Assert.Equal(0, ((ScrollViewer)view.FindName("Body")).ScrollableWidth);
            if (Environment.GetEnvironmentVariable("SORTOPIA_ANALYSIS_SCREENSHOT") is { Length: > 0 } path)
            {
                ((ScrollViewer)view.FindName("Body")).ScrollToVerticalOffset(332);
                window.UpdateLayout();
                var bitmap = new RenderTargetBitmap(1100, 780, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(view);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var file = File.Create(path); encoder.Save(file);
            }
            CheckParentClipboard(view, byParent);
            CheckBestMutantClick(view, byParent);
            byParent.Columns[1].DisplayIndex = 0;
            window.UpdateLayout();
            CheckHeaderHelp(byParent);
            Assert.StartsWith("Cell,Pool,Member ID,", ParentTableClipboard.Create(byParent).GetText());
            filter.IsChecked = false;
            Assert.Same(original, page.Profile);
            Assert.Same(completed, page.Pending);
            fields[0].Text = "0";
            Assert.False(page.HasProfile);
            Assert.Empty(page.ParentRows);
            Assert.Null(page.SelectedParent);
            Assert.Empty(page.MutantBins.Counts);
            run.Command.Execute(null);
            await page.Pending;
            Assert.Equal(total, page.Profile!.OwnParentMatches);
            Assert.Equal(0, page.Profile.NovelHashes);
            Assert.All(page.ParentRows.Where(row => row.Successful > 0), row => Assert.Equal(row.ParentScore, row.BestSuccessfulScore));
            Assert.All(page.ParentRows, row => Assert.Equal(0, row.ImprovedSuccessful));
            Assert.True(page.Profile.SuccessfulParents > 0);
            lengths.SelectedItem = "Custom CE limit";
            Assert.False(page.HasProfile);
            Assert.Equal(Visibility.Visible, custom.Visibility);
            foreach (var invalid in new[] { "", "0", "-1", "3.5", "2147483648" })
            {
                custom.Text = invalid;
                Assert.False(run.IsEnabled);
            }
            custom.Text = "1";
            Assert.True(run.IsEnabled);
            run.Command.Execute(null);
            await page.Pending;
            Assert.Equal(0, page.Profile!.SuccessfulParents);
            Assert.Equal(0, page.Profile.Successful);
            Assert.Equal(total, page.Profile.OwnParentMatches);
            Assert.Contains("0 successful", page.ParentSummary);
            filter.IsChecked = true;
            Assert.Equal(0, page.Profile!.Mutants);
            Assert.Equal(8, page.ParentRows.Length);
            Assert.All(page.ParentRows, row => Assert.Equal(0, row.DistinctSuccessful));
            Assert.All(page.ParentRows, row => Assert.Null(row.BestSuccessfulScore));
            Assert.All(page.ParentRows, row => Assert.Null(row.BestMutant));
            Assert.All(page.ParentRows, row => Assert.Equal(0, row.ImprovedSuccessful));
            Assert.Contains("No mutants passed", page.DuplicateScope);
            window.UpdateLayout();
            Assert.Empty(plot.Visits.Counts);
            Assert.Equal("No successful mutants.", plot.EmptyMessage);
            Assert.Equal(Visibility.Hidden, legend.Visibility);
            lengths.SelectedItem = "Full length";
            Assert.False(page.HasProfile);
            Assert.Equal(Visibility.Collapsed, custom.Visibility);
            run.Command.Execute(null);
            await page.Pending;
            Assert.True(page.Profile!.SuccessfulParents > 0);
            Assert.Equal(page.Profile.SuccessfulParents * attempts, page.Profile.Successful);
            Assert.Equal(page.Profile.Successful, page.Profile.OwnParentMatches);
            filter.IsChecked = false;
            Assert.Equal(total, page.Profile.OwnParentMatches);
            lengths.SelectedItem = "Custom CE limit";
            Assert.Equal("1", custom.Text);
            lengths.SelectedItem = "SGD cutoff";
            count.Text = "1000000";
            run.Command.Execute(null);
            Assert.True(page.IsBusy);
            Assert.False(lengths.IsEnabled);
            page.CancelCommand.Execute(null);
            await page.Pending;
            Assert.False(page.IsBusy);
            Assert.False(page.HasProfile);
            Assert.Contains("cancelled", page.Status);
            page.BackCommand.Execute(null);
            window.Content = new SorterPoolSetGridPage { DataContext = model };
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Null(model.PoolAnalysis);
            Assert.Equal(2, map.SelectedGeneration);
            Assert.Equal(region, map.SelectedRegion);
            Assert.Equal(4, map.Cells.Count);
            Assert.Equal(saved, File.ReadAllBytes(fixture.Snapshots[2]));
            Assert.Empty(errors.Messages);
        }
        finally { PresentationTraceSources.DataBindingSource.Listeners.Remove(errors); window.Close(); }
    });
}
