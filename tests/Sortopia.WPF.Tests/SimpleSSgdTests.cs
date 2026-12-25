using Sortopia.Core;
using Sortopia.Models.Sorting;
using Sortopia.Models.Sorting.Simple;
using Sortopia.Models.Sorting.Simple.Ce;
using Sortopia.Sorting.Networks;
using Sortopia.WPF.Models;
using Sortopia.WPF.Rendering;
using Sortopia.WPF.ViewModels.Pages.Sgd;
using Sortopia.WPF.ViewModels.Pages.Sgd.SubPages;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed class SimpleSSgdTests
{
    [Fact]
    public void Activation_fields_validate_only_the_selected_rule_and_keep_custom_values()
    {
        var page = new SgdPageViewModel(() => { }, simpleS: true);
        var setup = page.Setup;
        setup.Generator.Method = "msuf_k";
        setup.Generator.ChannelCount = 20;
        Assert.True(setup.UsesPaths);
        Assert.Equal("80", setup.MinPathCountText);
        setup.MinPathCountText = "81";
        Assert.False(setup.ContinueCommand.CanExecute(null));
        Assert.False(page.Sampling.GenerateCommand.CanExecute(null));
        setup.ActivationMode = SgdActivationMode.Probability;
        Assert.True(setup.IsValid);
        setup.ActivationProbabilityText = "NaN";
        Assert.False(setup.IsValid);
        setup.ActivationProbabilityText = "0.7";
        setup.ActivationMode = SgdActivationMode.MaxPaths;
        Assert.Equal("81", setup.MinPathCountText);
        Assert.False(setup.IsValid);
        setup.MinPathCountText = "76";
        Assert.True(setup.IsValid);
        Assert.Equal("0.7", setup.ActivationProbabilityText);
    }

    [Theory]
    [InlineData("msce", 8, 16)]
    [InlineData("mssi", 9, 29)]
    [InlineData("msrs", 8, 28)]
    [InlineData("msuf4", 16, 64)]
    [InlineData("msuf6", 12, 44)]
    [InlineData("msuf_k", 20, 76)]
    public async Task Scores_and_copies_use_only_active_comparisons_before_and_after_mutation(string method, int width, int minimum)
    {
        var token = TestContext.Current.CancellationToken;
        var inputs = new NetworkCheck(width, 513, false, token);
        var prefix = Enumerable.Range(0, width / 2).Select(i => ce.create(2 * i, 2 * i + 1)).ToArray();
        var generator = SimpleSorterModelGen.makeUniform(rngFactory.SmxFactory, width, prefix, 24,
            SimpleSorterModelType.fromString(method), true);
        var initial = simpleSorterModelSGen.createWithMinPathCount(generator, minimum).MakeSorterModelFromIndex(3);
        var parent = NetworkSearch.Prepare(method, initial, 513, token, inputs);
        var candidates = new List<SearchCandidate> { parent };
        await NetworkSearch.NextGenerationAsync(parent, RandomNetwork.createMutator(parent.Model, 0.5), 1, 3, token,
            inputs: inputs, candidateEvaluated: (child, _) => { candidates.Add(child); return Task.CompletedTask; },
            activatorMutationRate: 1);
        Assert.Equal(4, candidates.Count);
        foreach (var candidate in candidates)
        {
            var selected = Assert.IsType<simpleSorterModelS>(candidate.ActivatedModel);
            Assert.Equal(minimum, selected.MinPathCount.Value);
            Assert.Equal(simpleSorterModelS.createWithMinPathCount(candidate.Model, minimum).Activators, selected.Activators);
            var sorter = selected.MakeSorter(null!);
            var expected = inputs.Evaluate(sorter, token);
            Assert.Equal(expected.Failed, candidate.Score.Failures);
            Assert.Equal(expected.CeUses.Sum(), candidate.RawUsage.CeUses.Where(n => n >= 0).Sum());
            var raw = candidate.RawNetwork;
            var usage = candidate.RawUsage;
            Assert.Equal(sorter.Ces.Length, usage.CeUses.Count(n => n >= 0));
            Assert.Equal(SimpleSorterModel.makeSorter(null!, candidate.Model).Ces.Length, raw.ComparatorCount);
            Assert.True(usage.IsFixedCe(0));
            var active = raw.Comparators.Where((_, i) => !usage.IsInactiveCe(i)).ToArray();
            var checkedAgain = inputs.Evaluate(Sortopia.Sorting.Networks.sorter.create(Guid.NewGuid(), width, active), token);
            Assert.Equal(checkedAgain.CeUses, usage.CeUses.Where(n => n >= 0));
            var packed = StageBuilderSequence.toStageSequence(width, sorter.Ces.Where((_, i) => i < prefix.Length || expected.CeUses[i] > 0).ToArray());
            Assert.Equal(packed, NetworkTransforms.CompactUsed(raw, usage, true));
            Assert.Equal(packed, candidate.Network.Sequence);
            Assert.Equal(SorterFingerprint.FromPacked(packed), candidate.Fingerprint);
            var all = new NetworkLayout(raw, usage, 0);
            Assert.False(all.Bands[0].IsInactive);
            Assert.DoesNotContain(all.Bands, band => band.IsMixed);
            if (!candidate.Model.IsMsce)
                Assert.Equal(selected.Activators, all.Bands.Skip(1).Select(band => !band.IsInactive));
            for (int mode = 1; mode <= 3; mode++)
                Assert.DoesNotContain(new NetworkLayout(raw, usage, mode).Comparators, pos => usage.IsInactiveCe(pos.Index));
        }
    }

    [Fact]
    public void Adding_and_removing_a_prefix_updates_the_first_suffix_band_and_tested_comparisons()
    {
        var token = TestContext.Current.CancellationToken;
        var inputs = new NetworkCheck(4, null, false, token);
        ce[] a = [ce.create(0, 1), ce.create(2, 3)];
        ce[] b = [ce.create(0, 2), ce.create(1, 3)];
        var model = simpleSorterModel.NewMsce(msce.create(Guid.NewGuid(), 4, [], a.Concat(b).Select(Ce.toIndex).ToArray()));
        var initial = NetworkSearch.Prepare("original", simpleSorterModelS.createWithMaxPaths(model), null, token, inputs);
        Assert.All(initial.ActivatedModel!.Activators, Assert.True);

        var prefixed = initial.Retest("prefixed", null, token, inputs, [.. b, .. a]);
        Assert.Equal(new[] { false, false, true, true }, prefixed.ActivatedModel!.Activators);
        Assert.Equal(b.Concat(a).Concat(b), prefixed.ActivatedModel.MakeSorter(null!).Ces);
        var layout = new NetworkLayout(prefixed.RawNetwork, prefixed.RawUsage, 0);
        Assert.Equal(new[] { false, false, true, false }, layout.Bands.Select(band => band.IsInactive));

        var restored = prefixed.Retest("restored", null, token, inputs, []);
        Assert.Equal(initial.ActivatedModel.Activators, restored.ActivatedModel!.Activators);
        Assert.Equal(initial.Score, restored.Score);
    }

    [Fact]
    public void Repeated_MSCE_pairs_keep_their_own_flags_when_the_display_sorts_each_stage()
    {
        ce[] source = [ce.create(2, 3), ce.create(0, 1), ce.create(0, 1), ce.create(2, 3), ce.create(0, 1), ce.create(2, 3)];
        var model = simpleSorterModel.NewMsce(msce.create(Guid.NewGuid(), 4, [], source.Select(Ce.toIndex).ToArray()));
        var activated = simpleSorterModelS.create(model, [false, true, false, false, true, true]);
        var candidate = NetworkSearch.Prepare("mixed", activated, null, TestContext.Current.CancellationToken);
        var raw = candidate.RawNetwork;
        var usage = candidate.RawUsage;
        Assert.Equal(new[] { 4, -2, -2, -2, 0, 4 }, usage.CeUses);
        var layout = new NetworkLayout(raw, usage, 0);
        Assert.True(layout.Bands[0].IsMixed);
        Assert.True(layout.Bands[1].IsInactive);
        Assert.False(layout.Bands[2].IsInactive);
        Assert.False(layout.Bands[2].IsMixed);
        Assert.Equal(2, new NetworkLayout(raw, usage, 1).Bands.Count);
        Assert.Equal(2, new NetworkLayout(raw, usage, 2).Comparators.Count);
        Assert.Single(new NetworkLayout(raw, usage, 3).Bands);
    }

    [Fact]
    public async Task Probability_zero_leaves_an_empty_tested_network_and_a_full_deactivated_diagram()
    {
        var token = TestContext.Current.CancellationToken;
        var model = RandomNetwork.generateModel("msrs", 8, 12, Guid.NewGuid());
        var parent = NetworkSearch.Prepare("off", simpleSorterModelS.create(model, new bool[12]), null, token);
        Assert.Equal(256 - 9, parent.Usage.Failed);
        Assert.Equal(0, parent.Score.ComparatorCount);
        Assert.Equal(0, parent.Score.StageCount);
        Assert.All(new NetworkLayout(parent.RawNetwork, parent.RawUsage, 0).Bands, band => Assert.True(band.IsInactive));
        var child = await NetworkSearch.NextGenerationAsync(parent, RandomNetwork.createMutator(model, 0.1), 1, 1, token, activatorMutationRate: 1);
        Assert.All(child.ActivatedModel!.Activators, flag => Assert.True(flag));
    }
}
