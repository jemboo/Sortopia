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
    public void Toroidal_scan_branches_resume_extend_and_reconstruct_lineage(bool msrs)
        => CheckToroidalBranch(msrs, scan: true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Toroidal_scan_catalog_has_positive_dwell_and_no_migration_or_subselection_parameters(bool msrs)
    {
        var name = msrs ? ResultsFunctionNames.toroidalScanMsrsSimpleSgd : ResultsFunctionNames.toroidalScanMsuf4SimpleSgd;
        var definition = ResultsFunctionCatalog.require(name);
        Assert.Equal("3", definition.Version);
        Assert.True(definition.SupportsEvolutionReporting);
        Assert.DoesNotContain(definition.RequiredParameters, key => key.Name is "InitialPoolSelection" or "InitialSorterSelection" or "InitialSorterModelCount" or "MigrationCount" or "MigrationInterval");
        var defaults = definition.ParameterSupport.Defaults.Invoke(new([], [], definition.RequiredParameters));
        var parameters = parameterSet.fromBindings(defaults);
        Assert.Equal(toroidalMode.NewScan(new(10)), parameters.TryFind(ParamKeys.toroidalModeKey).Value);
        FunctionValidation.validate(definition, parameters);
        foreach (var dwell in new[] { 0, -1 })
            Assert.Throws<ArgumentException>(() => ParameterBinding.create(ParamKeys.toroidalModeKey, toroidalMode.NewScan(new(dwell))));
        FunctionValidation.validate(definition, parameters.WithBinding(ParameterBinding.create(ParamKeys.toroidalModeKey, toroidalMode.NewScan(new(int.MaxValue)))));
        Assert.Contains(definition.DataTypes.Values, keys => keys.Contains(ParamKeys.toroidalModeKey.Name));
    }
}
