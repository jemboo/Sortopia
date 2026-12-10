using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Sortopia.Core.Serialization;
using Sortopia.Functions;
using Sortopia.Runs;
using Sortopia.Workspaces.Persistence;
using Sortopia.Workspaces.Serialization;
using Xunit;

namespace Sortopia.FileDb.Tests;

public sealed partial class PreparedExecutionTests
{
    [Fact]
    public void Linked_size_sweep_round_trips_twelve_pairs_and_keeps_unlinked_cartesian_behavior()
    {
        var branch = PoolBranch(false, "Random(rng=LCG, seed=17)");
        var item = RunParameterFiles.loadFile(branch.Path);
        var original = WorkspaceFileStore.LoadWorkspace(Root).ResolveRun(item.RunId).Run;
        const string key = "SorterCountPerPool";
        var config = original.ProjectConfiguration;
        var setup = config.Setup.Value;
        var results = config.Results;
        var selected = InitialPoolTexts();
        var changed = new projectConfiguration(config.Description,
            new(results.DatabaseName, results.FunctionName, results.FunctionVersion,
                [new(sortopiaDataType.NewSorterPoolSet(""), [key, "InitialPoolSelection"])],
                ListModule.OfSeq(results.ParameterDefaults.Where(b => b.KeyName != key && b.KeyName != "InitialPoolSelection"))),
            FSharpOption<setupConfig>.Some(new(setup.DatabaseName, setup.FunctionName, setup.FunctionVersion,
                ListModule.OfSeq(setup.Outputs.Select(output => output.DataType.IsSorterPoolSet
                    ? new setupDataTypeConfig(output.DataType, output.SourceProjectId, ListModule.OfSeq(output.QueryParameterKeys.Append(key).Distinct()), null) : output)),
                ListModule.OfSeq(setup.ParameterDefaults.Where(b => b.KeyName != key)))));
        var parent = ProjectSnapshot.create(original.ParentProjectId, original.ProjectName, changed);
        var capacities = ParameterSpan.fromTexts(key, parameterValueType.Integer, ["4", "8", "16", "32"]);
        var inputs = new runConfig(original.Id, original.RunName, original.ParentProjectId, null,
            [capacities, ParameterSpan.fromTexts("InitialPoolSelection", parameterValueType.InitialPoolSelection, ListModule.OfArray(selected))],
            FSharpOption<FSharpList<parameterSpan>>.Some(ListModule.OfSeq(original.SetupParameterSpans.Value.Append(capacities))), original.Reporting, original.Sgd);
        var unlinked = Run.create(parent, inputs);
        Assert.Equal(48, RunParameterSets.resultCount(unlinked, RunParameterSets.create(unlinked)));
        var linked = Run.withLinkedParameterKeys([key], unlinked);
        var dto = MessagePackSetup.deserialize<runDto>(MessagePackSetup.serialize(RunDto.fromDomain(linked)));
        Assert.Equal(19, dto.schemaVersion);
        var restored = RunDto.toDomain(parent, dto);
        var sets = RunParameterSets.create(restored);
        Assert.Equal(12, RunParameterSets.resultCount(restored, sets));
        foreach (var source in sets.Setup.Value)
        {
            var matches = RunParameterSets.resultsForSetup(restored, source, sets.Results);
            Assert.Equal(3, matches.Length);
            Assert.All(matches, result => Assert.Equal(source.TryFindText(key), result.TryFindText(key)));
        }
        dto.schemaVersion = 18; dto.linkedParameterKeys = null!;
        var legacy = RunDto.toDomain(parent, dto);
        Assert.Equal(48, RunParameterSets.resultCount(legacy, RunParameterSets.create(legacy)));
        Assert.Throws<ArgumentException>(() => Run.withLinkedParameterKeys(["Missing"], unlinked));
        Assert.Throws<ArgumentException>(() => Run.withLinkedParameterKeys([key, key], unlinked));
        foreach (var values in new[] { new[] { "4", "8" }, new[] { "4", "8", "16", "32", "+004" } })
        {
            var invalidInputs = new runConfig(inputs.Id, inputs.RunName, inputs.ParentProjectId, inputs.DescriptionOverride,
                inputs.ResultsParameterSpans, FSharpOption<FSharpList<parameterSpan>>.Some(
                    ListModule.OfSeq(inputs.SetupParameterSpans.Value.Select(span => span.KeyName == key
                        ? ParameterSpan.fromTexts(key, parameterValueType.Integer, ListModule.OfArray(values)) : span))), inputs.Reporting, inputs.Sgd);
            Assert.Throws<ArgumentException>(() => Run.withLinkedParameterKeys([key], Run.create(parent, invalidInputs)));
        }
    }

    private static string[] InitialPoolTexts() => ["Random(rng=SplitMix64, seed=42)",
        "Best(aggregation=Mean, measure=CeLen(fUnsorted=false, fRefl=false))",
        "Best(aggregation=BestMember, measure=CeLen(fUnsorted=false, fRefl=false))"];
}
