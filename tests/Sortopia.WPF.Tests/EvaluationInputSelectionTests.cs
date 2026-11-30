using Microsoft.FSharp.Core;
using Sortopia.Evaluation;
using Sortopia.Evaluation.Sgd;
using Sortopia.Functions;
using Sortopia.Models.Sorting;
using Sortopia.Runs;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed class EvaluationInputSelectionTests
{
    public static IEnumerable<object[]> Functions => SetupFunctionCatalog.functions.Keys
        .Where(name => name.StartsWith("sorter-eval-inputs.", StringComparison.Ordinal))
        .Select(name => new object[] { true, name })
        .Concat(ResultsFunctionCatalog.functions.Keys.Where(name => name.StartsWith("sorter-sgd-gen_inputs.", StringComparison.Ordinal))
            .Select(name => new object[] { false, name }));

    private static parameterSet Defaults(bool setup, string name)
    {
        var support = setup ? SetupFunctionCatalog.require(name).ParameterSupport : ResultsFunctionCatalog.require(name).ParameterSupport;
        var required = setup ? SetupFunctionCatalog.require(name).RequiredParameters : ResultsFunctionCatalog.require(name).RequiredParameters;
        return parameterSet.fromBindings(support.Defaults.Invoke(new([], [], required)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Best_selection_enforces_eligibility_and_distinct_network_counts(bool setup)
    {
        var name = setup ? SetupFunctionNames.evaluationStandardMssiSimpleR : ResultsFunctionNames.standardMssiSimpleREvaluationInputs;
        // AInitial=0 disables every comparator, producing identical unsorted networks.
        var parameters = Defaults(setup, name).WithBinding(ParameterBinding.create(ParamKeys.sorterCountKey, 4))
            .WithBinding(ParameterBinding.create(ParamKeys.initialSorterModelCountKey, 2))
            .WithBinding(ParameterBinding.create(ParamKeys.initialSorterSelectionKey, initialSorterSelection.NewBest(SorterEvalMeasure.stageBiasedFilterUnsorted, false)));
        Assert.Contains("only 0 remain", Assert.Throws<ArgumentException>(() => CatalogTestHost.Invoke(setup, name, parameters)).Message);
        parameters = parameters.WithBinding(ParameterBinding.create(ParamKeys.initialSorterSelectionKey,
            initialSorterSelection.NewBest(SorterEvalMeasure.fromCompactString("CeLen(fUnsorted=false, fRefl=false)"), true)));
        Assert.Contains("only 1 remain", Assert.Throws<ArgumentException>(() => CatalogTestHost.Invoke(setup, name, parameters)).Message);
        var one = parameters.WithBinding(ParameterBinding.create(ParamKeys.initialSorterModelCountKey, 1));
        Assert.Equal(1, Assert.Single(CatalogTestHost.Invoke(setup, name, one).OfType<sortopiaStorageData.SorterModelSet>()).Item.Count);
    }

    [Theory]
    [MemberData(nameof(Functions))]
    public void Every_input_generator_selects_the_requested_candidates_and_best_measure(bool setup, string name)
    {
        var parameters = Defaults(setup, name).WithBinding(ParameterBinding.create(ParamKeys.sorterCountKey, 12))
            .WithBinding(ParameterBinding.create(ParamKeys.initialSorterModelCountKey, 5));
        var sourceName = name.Replace(setup ? "sorter-eval-inputs.standard" : "sorter-sgd-gen_inputs.standard", "sorter-model-set.uniform");
        var sourceKeys = SetupFunctionCatalog.require(sourceName).RequiredParameters.Select(key => key.Name).ToHashSet();
        var sourceParameters = parameterSet.fromBindings(parameters.ParamMap.Values.Where(binding => sourceKeys.Contains(binding.KeyName)));
        var source = Assert.Single(CatalogTestHost.Invoke(setup, sourceName, sourceParameters).OfType<sortopiaStorageData.SorterModelSet>()).Item;
        var random = Assert.Single(CatalogTestHost.Invoke(setup, name, parameters).OfType<sortopiaStorageData.SorterModelSet>()).Item;
        Assert.Equal(5, random.Count);
        Assert.All(random.SorterModels, model => Assert.Contains(model, source.SorterModels));
        Assert.Equal(5, random.SorterModels.Select(SorterModel.getId).Distinct().Count());
        var repeated = Assert.Single(CatalogTestHost.Invoke(setup, name, parameters).OfType<sortopiaStorageData.SorterModelSet>()).Item;
        Assert.Equal(random.SorterModels, repeated.SorterModels);

        foreach (var measureText in new[] { "CeLen(fUnsorted=false, fRefl=false)", "CeStUc(stW=0, ucW=100, fRefl=false)" })
        {
            var bestParameters = parameters.WithBinding(ParameterBinding.create(ParamKeys.initialSorterSelectionKey,
                initialSorterSelection.NewBest(SorterEvalMeasure.fromCompactString(measureText), false)));
            var output = CatalogTestHost.Invoke(setup, name, bestParameters);
            var selected = Assert.Single(output.OfType<sortopiaStorageData.SorterModelSet>()).Item;
            var tests = Assert.Single(output.OfType<sortopiaStorageData.SortableTests>()).Item;
            var evaluations = SorterSetEval.makeSorterModelEvalsWithOptions(new ParallelOptions { MaxDegreeOfParallelism = 2 },
                source.SorterModels, FSharpOption<int>.Some((int)(source.RawCeLength * 1.1)), tests, sorterEvalType.V1, false);
            var score = SorterEvalFunctions.getFunctionForMeasure(SorterEvalFunctions.fromCompactString(measureText));
            var expected = source.SorterModels.Zip(evaluations)
                .OrderBy(pair => score.Invoke(pair.Second)).ThenBy(pair => SorterModel.getId(pair.First))
                .Take(5).Select(pair => SorterModel.getId(pair.First)).Order();
            Assert.Equal(expected, selected.SorterModels.Select(SorterModel.getId).Order());
            Assert.Equal(source.RawCeLength, selected.RawCeLength);
            Assert.Equal(selected.SorterModels, Assert.Single(CatalogTestHost.Invoke(setup, name, bestParameters)
                .OfType<sortopiaStorageData.SorterModelSet>()).Item.SorterModels);
        }
    }

    [Theory]
    [MemberData(nameof(Functions))]
    public void Initial_count_defaults_to_candidates_and_checks_every_span_combination(bool setup, string name)
    {
        var defaults = Defaults(setup, name);
        Assert.Equal(defaults.TryFind(ParamKeys.sorterCountKey), defaults.TryFind(ParamKeys.initialSorterModelCountKey));
        var support = setup ? SetupFunctionCatalog.require(name).ParameterSupport : ResultsFunctionCatalog.require(name).ParameterSupport;
        var suggested = support.Defaults.Invoke(new([ParameterBinding.create(ParamKeys.sorterCountKey, 7)], [], [ParamKey.describe(ParamKeys.initialSorterModelCountKey)]));
        Assert.Equal("7", Assert.Single(suggested).FormattedValue);
        Assert.Contains("InitialSorterModelCount", support.CombinationError.Invoke([]).Invoke(
            [ParameterSpan.create(ParamKeys.sorterCountKey, [4, 8]), ParameterSpan.create(ParamKeys.initialSorterModelCountKey, [1, 5])]));
        Assert.Empty(support.CombinationError.Invoke([]).Invoke(
            [ParameterSpan.create(ParamKeys.sorterCountKey, [4, 8]), ParameterSpan.create(ParamKeys.initialSorterModelCountKey, [1, 4])]));
        void Validate(parameterSet parameters)
        {
            if (setup) FunctionValidation.validate(SetupFunctionCatalog.require(name), parameters);
            else FunctionValidation.validate(ResultsFunctionCatalog.require(name), parameters);
        }
        Assert.Contains("InitialSorterModelCount", Assert.Throws<ArgumentException>(() => Validate(
            defaults.WithBinding(ParameterBinding.create(ParamKeys.initialSorterModelCountKey, 0)))).Message);
        Assert.Contains("InitialSorterModelCount", Assert.Throws<ArgumentException>(() => Validate(
            defaults.WithBinding(ParameterBinding.create(ParamKeys.initialSorterModelCountKey, 101)))).Message);
    }
}
