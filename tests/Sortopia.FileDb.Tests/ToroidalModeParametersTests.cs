using Microsoft.FSharp.Collections;
using Sortopia.Core.Serialization;
using Sortopia.Evaluation.Sgd;
using Sortopia.Functions;
using Sortopia.Runs;
using Sortopia.Workspaces.Serialization;
using Xunit;

namespace Sortopia.FileDb.Tests;

public sealed class ToroidalModeParametersTests
{
    private static parameterSet Defaults(string mode)
    {
        var definition = ResultsFunctionCatalog.require(ResultsFunctionNames.toroidalMsuf4SimpleSgd);
        return parameterSet.fromBindings(definition.ParameterSupport.Defaults.Invoke(new([], [], definition.RequiredParameters)))
            .WithBinding(ParameterBinding.create(ParamKeys.toroidalModeKey, ToroidalModeKind.fromString(mode)));
    }

    [Theory]
    [InlineData("Standard")]
    [InlineData("Scan")]
    [InlineData("Diffuse")]
    public void Concrete_cases_round_trip_flat_parameters_without_losing_inactive_values(string name)
    {
        var parameters = Defaults(name)
            .WithBinding(ParameterBinding.create(ParamKeys.migrationIntervalKey, 13))
            .WithBinding(ParameterBinding.create(ParamKeys.migrationCountKey, 2))
            .WithBinding(ParameterBinding.create(ParamKeys.dwellTimeKey, 17))
            .WithBinding(ParameterBinding.create(ParamKeys.gridDiffusionSeedKey, 177));
        var mode = ToroidalModeParameters.read(parameters);
        var expected = name switch
        {
            "Standard" => toroidalMode.NewStandard(new toroidalMigrationSettings(13, 2)),
            "Scan" => toroidalMode.NewScan(new toroidalScanSettings(17)),
            _ => toroidalMode.NewDiffuse(177)
        };
        Assert.Equal(expected, mode);
        Assert.Equal(ToroidalModeKind.fromString(name), ToroidalMode.kind(mode));
        var restored = ToroidalModeParameters.write(mode, parameters);
        Assert.Equal(parameters, restored);
        byte[] Bytes(parameterSet value) => MessagePackSetup.serialize(value.ParamMap.Values.Select(ParameterBindingDto.fromDomain).ToArray());
        Assert.Equal(Bytes(parameters), Bytes(restored));
        // Legacy aliases have no stored selector and must not gain one.
        var legacy = parameters.WithValue(ParamKeys.toroidalModeKey, null!);
        Assert.Equal(mode, ToroidalModeParameters.fromKind(ToroidalModeKind.fromString(name), legacy));
        Assert.Equal(legacy, ToroidalModeParameters.write(mode, legacy));
    }

    [Fact]
    public void Mixed_mode_sweeps_keep_every_existing_combination_and_resolve_only_the_selected_case()
    {
        var parameters = Defaults("Scan");
        var defaults = ListModule.OfSeq(parameters.ParamMap.Values.Where(value => value.KeyName is not ("ToroidalMode" or "DwellTime" or "GridDiffusionSeed")));
        var sets = ParameterSets.create(defaults, [
            ParameterSpan.fromTexts("ToroidalMode", parameterValueType.ToroidalMode, ["Scan", "Diffuse"]),
            ParameterSpan.fromTexts("DwellTime", parameterValueType.Integer, ["5", "20"]),
            ParameterSpan.fromTexts("GridDiffusionSeed", parameterValueType.Integer, ["7", "9"])]);
        Assert.Equal(8, sets.Length);
        var modes = sets.Select(ToroidalModeParameters.read).ToArray();
        foreach (var expected in new[] { toroidalMode.NewScan(new(5)), toroidalMode.NewScan(new(20)), toroidalMode.NewDiffuse(7), toroidalMode.NewDiffuse(9) })
            Assert.Equal(2, modes.Count(mode => mode.Equals(expected)));
        foreach (var set in sets) Assert.Equal(set, ToroidalModeParameters.write(ToroidalModeParameters.read(set), set));
    }

    [Fact]
    public void Case_validation_ignores_inactive_fields_and_updates_only_the_selected_case()
    {
        var parameters = Defaults("Diffuse").WithBinding(ParameterBinding.create(ParamKeys.dwellTimeKey, 0));
        Assert.Equal(toroidalMode.NewDiffuse(0), ToroidalModeParameters.read(parameters));
        var changed = ToroidalModeParameters.write(toroidalMode.NewDiffuse(177), parameters);
        Assert.Equal(0, changed.TryFind(ParamKeys.dwellTimeKey).Value);
        Assert.Equal(177, changed.TryFind(ParamKeys.gridDiffusionSeedKey).Value);
        Assert.Throws<ArgumentException>(() => ToroidalModeParameters.read(parameters.WithBinding(ParameterBinding.create(ParamKeys.toroidalModeKey, toroidalModeKind.Scan))));
        Assert.Throws<ArgumentException>(() => ToroidalModeParameters.write(toroidalMode.NewStandard(new(0, 1)), parameters));
        Assert.Throws<ArgumentException>(() => ToroidalModeParameters.write(toroidalMode.NewScan(new(0)), parameters));
        Assert.Throws<ArgumentException>(() => ToroidalModeParameters.write(toroidalMode.NewDiffuse(-1), parameters));
    }
}
