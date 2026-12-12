using Microsoft.FSharp.Collections;
using Sortopia.Core.Serialization;
using Sortopia.Evaluation.Sgd;
using Sortopia.Runs;
using Sortopia.Workspaces.Serialization;
using Xunit;

namespace Sortopia.FileDb.Tests;

public sealed class ToroidalModeParametersTests
{
    [Theory]
    [InlineData("Standard(migrationInterval=0, migrationCount=0)")]
    [InlineData("Standard(migrationInterval=13, migrationCount=2)")]
    [InlineData("Scan(dwellTime=17)")]
    [InlineData("Diffuse(gridDiffusionSeed=177)")]
    public void Concrete_case_round_trips_as_one_typed_binding(string text)
    {
        var mode = ToroidalMode.fromString(text);
        var binding = ParameterBinding.create(ParamKeys.toroidalModeKey, mode);
        Assert.Equal(text, binding.FormattedValue);
        Assert.Equal(mode, ParameterValue.tryGet<toroidalMode>(binding.Value).Value);
        Assert.Equal(binding, ParameterBinding.fromText("ToroidalMode", parameterValueType.ToroidalMode, text.ToLowerInvariant()));
        var dto = ParameterBindingDto.fromDomain(binding);
        Assert.Equal(binding, ParameterBindingDto.toDomain(MessagePackSetup.deserialize<parameterBindingDto>(MessagePackSetup.serialize(dto))));
        var parameters = parameterSet.fromBindings([binding]);
        Assert.Single(parameters.ParamMap);
        Assert.Equal(mode, ToroidalModeParameters.read(parameters));
        Assert.Equal(parameters, ToroidalModeParameters.write(mode, parameters));
        foreach (var key in new[] { "MigrationInterval", "MigrationCount", "DwellTime", "GridDiffusionSeed" }) Assert.Null(ParamKeys.tryFind(key));
    }

    [Fact]
    public void Only_the_execution_value_ignores_the_count_at_zero_interval()
    {
        var entered = toroidalMode.NewStandard(new(0, 7));
        var binding = ParameterBinding.create(ParamKeys.toroidalModeKey, entered);
        var dto = ParameterBindingDto.fromDomain(binding);
        Assert.Equal(binding, ParameterBindingDto.toDomain(MessagePackSetup.deserialize<parameterBindingDto>(MessagePackSetup.serialize(dto))));
        Assert.Equal("Standard(migrationInterval=0, migrationCount=7)", binding.FormattedValue);
        var disabled = toroidalMode.NewStandard(new(0, 0));
        var expected = parameterSet.fromBindings([ParameterBinding.create(ParamKeys.toroidalModeKey, disabled)]);
        Assert.Equal(expected, Assert.Single(ParameterSets.create([binding], [])));
        Assert.Equal(expected, ToroidalModeParameters.write(entered, parameterSet.fromBindings([])));
        Assert.Equal(expected, parameterSet.create(parameterSet.fromExactBindings([binding]).ParamMap));
        var span = ParameterSpan.fromTexts("ToroidalMode", parameterValueType.ToroidalMode,
            ["""{"Mode":"Standard","Settings":{"MigrationInterval":"0","MigrationCount":"5"}}"""]);
        Assert.Equal(expected, Assert.Single(ParameterSets.preview(1, [], [span])));
        Assert.Equal(expected, Assert.Single(ParameterSets.create([], [span])));
        Assert.NotEqual(expected, ToroidalModeParameters.write(toroidalMode.NewStandard(new(1, 0)), expected));
    }

    [Fact]
    public void Zero_interval_duplicates_are_rejected_before_expanding_the_product()
    {
        var span = ParameterSpan.fromTexts("ToroidalMode", parameterValueType.ToroidalMode,
            ["Standard(migrationInterval=0, migrationCount=1)", "Scan(dwellTime=1)", "Standard(migrationInterval=0, migrationCount=5)"]);
        Assert.Contains("MigrationCount is ignored", Assert.Throws<ArgumentException>(() => ParameterSets.create([], [span])).Message);
        Assert.Contains("MigrationCount is ignored", Assert.Throws<ArgumentException>(() => ParameterSets.preview(1, [], [span])).Message);
        var valid = ParameterSpan.fromTexts("ToroidalMode", parameterValueType.ToroidalMode,
            ["Standard(migrationInterval=0, migrationCount=1)", "Standard(migrationInterval=1, migrationCount=1)", "Standard(migrationInterval=1, migrationCount=5)"]);
        Assert.Equal(6, ParameterSets.create([], [valid, ParameterSpan.create(ParamKeys.mutationModKey, [0, 1])]).Distinct().Count());
    }

    [Fact]
    public void Complete_mode_sweeps_combine_with_other_spans_without_unrelated_case_products()
    {
        var modes = new[] { toroidalMode.NewScan(new(5)), toroidalMode.NewScan(new(20)), toroidalMode.NewDiffuse(7), toroidalMode.NewDiffuse(9) };
        var sets = ParameterSets.create([], [ParameterSpan.create(ParamKeys.toroidalModeKey, ListModule.OfArray(modes)),
            ParameterSpan.create(ParamKeys.mutationModKey, [0, 1])]);
        Assert.Equal(8, sets.Length);
        foreach (var expected in modes) Assert.Equal(2, sets.Count(set => ToroidalModeParameters.read(set).Equals(expected)));
        Assert.All(sets, set => Assert.Equal(2, set.ParamMap.Count));
    }

    [Theory]
    [InlineData("Standard(migrationInterval=-1, migrationCount=1)")]
    [InlineData("Standard(migrationInterval=1, migrationCount=-1)")]
    [InlineData("Scan(dwellTime=0)")]
    [InlineData("Diffuse(gridDiffusionSeed=-1)")]
    [InlineData("Diffuse")]
    public void Invalid_or_incomplete_compound_values_are_rejected(string text)
        => Assert.Throws<ArgumentException>(() => ParameterValue.parse(parameterValueType.ToroidalMode, text));

    [Fact]
    public void Inactive_editor_drafts_do_not_affect_the_execution_value_or_canonical_identity()
    {
        var draft = """{"Mode":"Diffuse","Settings":{"GridDiffusionSeed":"19"},"Drafts":{"Scan":{"DwellTime":"unfinished"}}}""";
        var binding = ParameterBinding.fromText("ToroidalMode", parameterValueType.ToroidalMode, draft);
        Assert.Equal(toroidalMode.NewDiffuse(19), ParameterValue.tryGet<toroidalMode>(binding.Value).Value);
        Assert.Equal("Diffuse(gridDiffusionSeed=19)", binding.FormattedValue);
        Assert.Equal(ParameterBinding.create(ParamKeys.toroidalModeKey, toroidalMode.NewDiffuse(19)), binding);
    }
}
