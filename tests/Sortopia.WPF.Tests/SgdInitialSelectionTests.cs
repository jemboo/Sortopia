using Sortopia.Functions;
using Sortopia.Runs;
using Sortopia.Workspaces;
using Sortopia.WPF.ViewModels.Pages.Workspace;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed class SgdInitialSelectionTests
{
    public static IEnumerable<object[]> SgdFunctions => ResultsFunctionCatalog.functions
        .Where(entry => entry.Key.StartsWith("sorter-sgd.", StringComparison.Ordinal))
        .Select(entry => new object[] { entry.Key });

    [Theory]
    [MemberData(nameof(SgdFunctions))]
    public void Sgd_defaults_offer_random_and_best_selection_and_validate_the_seed(string function)
    {
        var node = new WorkspaceTreeNode(WorkspaceEntityKind.Module, "Sgd", family: hierarchyKind.Branch);
        var editor = node.Editor!;
        editor.ResultsFunctionName = function;
        Assert.Equal("SorterPoolSet", Assert.Single(editor.ResultsOutputContracts).Kind);
        editor.AddRequiredResultsDefaultsCommand.Execute(null);
        var initialCount = Assert.Single(editor.ResultsParameterDefaults, row => row.Key == "InitialSorterModelCount");
        Assert.Equal(parameterValueType.Integer, ParamKeys.valueType(initialCount.Key));
        Assert.Equal("1", initialCount.Value.Text);
        Assert.Empty(initialCount.Value.Choices);
        var parentFraction = Assert.Single(editor.ResultsParameterDefaults, row => row.Key == "ParentSorterFraction");
        Assert.Equal(parameterValueType.Floating, parentFraction.Value.ValueType);
        Assert.Equal("1", parentFraction.Value.Text);
        parentFraction.Value.Text = "0.5";
        Assert.Empty(editor.ResultsParameterDefaultsError);
        parentFraction.Value.Text = "0";
        Assert.Empty(editor.ResultsParameterDefaultsError);
        var tracking = Assert.Single(editor.ResultsParameterDefaults, row => row.Key == "TrackGenealogy");
        Assert.Equal(new[] { "True", "False" }, tracking.Value.Choices);
        Assert.Equal("True", tracking.Value.Text);
        tracking.Value.Text = "False";
        Assert.Empty(tracking.Error);
        var selection = Assert.Single(editor.ResultsParameterDefaults, row => row.Key == "InitialSorterSelection");
        Assert.True(selection.Value.IsInitialSelection);
        Assert.Equal(new[] { "Random", "Best" }, selection.Value.Selection.Modes);
        Assert.Equal("Random", selection.Value.Selection.Mode);
        selection.Value.Selection.Mode = "Best";
        Assert.Empty(selection.Error);
        var initialMeasure = selection.Value.Selection.MeasureValue;
        var evolutionMeasure = Assert.Single(editor.ResultsParameterDefaults, row => row.Key == "SorterEvalMeasure");
        Assert.True(initialMeasure.IsMeasure);
        Assert.True(evolutionMeasure.Value.IsMeasure);
        Assert.Equal(evolutionMeasure.Value.Text, initialMeasure.Text);
        var previousEvolution = evolutionMeasure.Value.Text;
        initialMeasure.Text = "CeLen(fUnsorted=true, fRefl=false)";
        Assert.Empty(initialMeasure.Error);
        Assert.Equal(previousEvolution, evolutionMeasure.Value.Text);
        Assert.DoesNotContain(editor.ResultsParameterDefaults, row => row.Key is "InitialPoolSeed" or "InitialSorterEvalMeasure");
        selection.Value.Selection.Mode = "Random";
        Assert.Equal("0", selection.Value.Selection.Seed);
        selection.Value.Selection.Seed = "-1";
        Assert.NotEmpty(selection.Error);
    }

    [Theory]
    [MemberData(nameof(SgdFunctions))]
    public void Initial_count_defaults_to_capacity_and_validates_every_pool_combination(string function)
    {
        var definition = ResultsFunctionCatalog.require(function);
        var context = new parameterDefaultContext(
            [ParameterBinding.create(ParamKeys.sorterPoolCountKey, 3), ParameterBinding.create(ParamKeys.sorterCountPerPoolKey, 4)],
            [], [ParamKey.describe(ParamKeys.initialSorterModelCountKey)]);
        Assert.Equal("12", Assert.Single(definition.ParameterSupport.Defaults.Invoke(context)).FormattedValue);
        foreach (var count in new[] { 2, 3, 5, 12, 13 })
        {
            var error = definition.InputError.Invoke(context.Current).Invoke(
                [ParameterSpan.create(ParamKeys.initialSorterModelCountKey, [count])]);
            if (count is >= 3 and <= 12) Assert.Empty(error);
            else Assert.Contains("InitialSorterModelCount", error);
        }
        var size = ParameterBinding.create(ParamKeys.sorterCountPerPoolKey, 4);
        var pools = ParameterSpan.create(ParamKeys.sorterPoolCountKey, [2, 3]);
        Assert.Empty(definition.InputError.Invoke([size]).Invoke(
            [pools, ParameterSpan.create(ParamKeys.initialSorterModelCountKey, [3, 8])]));
        Assert.Contains("InitialSorterModelCount", definition.InputError.Invoke([size]).Invoke(
            [pools, ParameterSpan.create(ParamKeys.initialSorterModelCountKey, [3, 9])]));
        Assert.Contains("InitialSorterModelCount", definition.InputError.Invoke([size]).Invoke(
            [pools, ParameterSpan.create(ParamKeys.initialSorterModelCountKey, [2, 8])]));
    }
}
