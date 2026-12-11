using Sortopia.Functions;
using Sortopia.Evaluation.Sgd;
using Sortopia.Runs;
using Xunit;

namespace Sortopia.FileDb.Tests;

public sealed partial class PreparedExecutionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Toroidal_diffuse_branches_resume_extend_and_reconstruct_lineage(bool msrs)
        => CheckToroidalBranch(msrs, scan: false, diffuse: true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Toroidal_diffuse_catalog_has_rng_and_seed_without_dwell_migration_or_subselection(bool msrs)
    {
        var name = msrs ? ResultsFunctionNames.toroidalDiffuseMsrsSimpleSgd : ResultsFunctionNames.toroidalDiffuseMsuf4SimpleSgd;
        var definition = ResultsFunctionCatalog.require(name);
        Assert.Equal("3", definition.Version);
        Assert.True(definition.SupportsEvolutionReporting);
        Assert.DoesNotContain(definition.RequiredParameters, key => key.Name is "DwellTime" or "InitialPoolSelection" or "InitialSorterSelection" or "InitialSorterModelCount" or "MigrationCount" or "MigrationInterval");
        Assert.Contains(definition.RequiredParameters, key => key.Name == "ToroidalMode");
        Assert.DoesNotContain(definition.RequiredParameters, key => key.Name == "GridDiffusionSeed");
        Assert.Single(definition.RequiredParameters, key => key.Name == "RngType");
        var defaults = definition.ParameterSupport.Defaults.Invoke(new([], [], definition.RequiredParameters));
        var parameters = parameterSet.fromBindings(defaults);
        Assert.Equal(toroidalMode.NewDiffuse(0), parameters.TryFind(ParamKeys.toroidalModeKey).Value);
        var sourceDefaults = SetupFunctionCatalog.require(SetupFunctionNames.poolSource).ParameterSupport.Defaults
            .Invoke(new([], [], definition.RequiredParameters));
        Assert.NotNull(parameterSet.fromBindings(sourceDefaults).TryFind(ParamKeys.toroidalModeKey));
        FunctionValidation.validate(definition, parameters);
        Assert.Throws<ArgumentException>(() => ParameterBinding.create(ParamKeys.toroidalModeKey, toroidalMode.NewDiffuse(-1)));
        foreach (var rng in new[] { "LCG", "Net", "SplitMix64" })
            FunctionValidation.validate(definition, parameters.WithBinding(ParameterBinding.create(ParamKeys.rngTypeKey, rng))
                .WithBinding(ParameterBinding.create(ParamKeys.toroidalModeKey, toroidalMode.NewDiffuse(int.MaxValue))));
        Assert.All(definition.DataTypes.Values, keys => {
            Assert.Contains(ParamKeys.toroidalModeKey.Name, keys);
            Assert.Contains(ParamKeys.rngTypeKey.Name, keys);
            Assert.DoesNotContain("DwellTime", keys);
        });
    }
}
