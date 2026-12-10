using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Sortopia.Evaluation.Sgd;
using Sortopia.FileDb;
using Sortopia.Functions;
using Sortopia.Runs;
using Sortopia.Workspaces;
using Sortopia.Workspaces.Persistence;
using Sortopia.Workspaces.Serialization;
using Xunit;

namespace Sortopia.FileDb.Tests;

public sealed partial class PreparedExecutionTests
{
    [Fact]
    public void Unified_toroidal_pool_contract_validates_population_limits()
    {
        var definition = ResultsFunctionCatalog.require(ResultsFunctionNames.toroidalSorterPools);
        Assert.Equal(new[] { "SorterPoolLatticeWidth", "SorterPoolLatticeHeight", "SorterCountPerPool", "InitialSorterCount", "InitialSorterSelection" }, definition.RequiredParameters.Select(key => key.Name));
        var defaults = definition.ParameterSupport.Defaults.Invoke(new([], [], definition.RequiredParameters));
        FunctionValidation.validate(definition, parameterSet.fromBindings(defaults));
        Assert.False(definition.SupportsEvolutionReporting);
        Assert.Equal(definition.RequiredParameters.Select(key => key.Name), Assert.Single(definition.DataTypes).Value);
        foreach (var key in new[] { ParamKeys.initialSorterCountKey, ParamKeys.sorterCountPerPoolKey })
        {
            var invalid = defaults.Where(binding => binding.KeyName != key.Name).Append(ParameterBinding.create(key, 0));
            Assert.Throws<ArgumentException>(() => FunctionValidation.validate(definition, parameterSet.fromBindings(ListModule.OfSeq(invalid))));
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Toroidal_pool_branch_runs_and_replays_without_evolution_controls(bool select, bool unified)
    {
        var (world, _, _, original, _, _) = EvaluationCopyWorkspace(4);
        var name = select ? ResultsFunctionNames.selectedToroidal2dSorterPools : ResultsFunctionNames.toroidal2dSorterPools;
        parameterBinding[] parameters = [ParameterBinding.create(ParamKeys.sorterPoolLatticeWidthKey, 2), ParameterBinding.create(ParamKeys.sorterPoolLatticeHeightKey, 1)];
        if (select) parameters = [..parameters, ParameterBinding.create(ParamKeys.sorterCountPerPoolKey, 1), ParameterBinding.create(ParamKeys.initialSorterSelectionKey, InitialSorterSelection.defaultValue)];
        if (unified)
        {
            name = ResultsFunctionNames.toroidalSorterPools;
            if (!select) parameters = [..parameters, ParameterBinding.create(ParamKeys.sorterCountPerPoolKey, 2), ParameterBinding.create(ParamKeys.initialSorterSelectionKey, initialSorterSelection.InOrder)];
            parameters = [..parameters, ParameterBinding.create(ParamKeys.initialSorterCountKey, select ? 2 : 3)];
        }
        var consumer = Project("Toroidal", new("Toroidal pools", Results(name,
            parameters), original.Configuration().Setup),
            setup: [new() { keyName = "ChannelCount", values = ["4"] }]);
        var module = WorkspaceFixtures.InheritedModule(Guid.NewGuid(), "Toroidal", ModuleDefaults.configuration(true),
            ModuleOverridesDto.toDomain(hierarchyKind.Branch, new moduleOverridesDto { resultsFunctionName = name, setupFunctionName = SetupFunctionNames.evaluationSource }), [], [consumer]);
        var saved = WorkspaceFileStore.LoadWorkspace(Root);
        world = WorkspaceFileStore.SaveDocument(new(world.Definition, [..world.Modules, module]), saved, Token).Workspace.CreateEditDocument();
        consumer = new WorkspaceDocumentIndex(world).FindProject(consumer.Definition.id).Document;
        var value = consumer.ResolvedRuns()[0];
        Assert.Null(value.Sgd);
        Assert.Null(value.Reporting);
        var scope = WorkspaceRunDocument.resolveByRunId(world, value.Id);
        var report = FileRunExecution.executeInScope(scope, Root, null!, Token);
        Completed(report);
        var output = Assert.Single(Assert.Single(report.Results).StoredOutputs);
        var folder = Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(consumer.Definition.id).RelativeFolder);
        ISortopiaDb store = new SortopiaFileDb(folder, consumer.Definition.id);
        var pools = Assert.IsType<sortopiaStorageData.SorterPoolSet>(store.Load(output.Reference, Token).ResultValue.Value).Item;
        Assert.Equal(new[] { 2, 1 }, pools.Lattice.Value.Lengths);
        Assert.Equal(select ? new[] { 1, 1 } : new[] { 2, 1 }, pools.Pools.Select(pool => pool.Members.Length));
        Assert.Equal(0, pools.Generation);
        var sourceOutput = Assert.Single(Assert.Single(report.Setup).StoredOutputs, item => item.Reference.DataType.IsSorterModelSet);
        var models = Assert.IsType<sortopiaStorageData.SorterModelSet>(store.Load(sourceOutput.Reference, Token).ResultValue.Value).Item.SorterModels;
        if (select)
        {
            var chosen = pools.Pools.SelectMany(pool => pool.Members).Select(member => member.Model).ToArray();
            Assert.Equal(2, chosen.Distinct().Count());
            Assert.All(chosen, model => Assert.Contains(model, models));
        }
        else
        {
            Assert.Equal(new[] { models[0], models[2] }, pools.Pools[0].Members.Select(member => member.Model));
            Assert.Equal(new[] { models[1] }, pools.Pools[1].Members.Select(member => member.Model));
        }

        Completed(Prepare(world, consumer).Execution);
        var path = Assert.Single(Directory.GetFiles(Path.Combine(folder, "runParameters"), "*.msgpack"));
        var item = RunParameterFiles.loadFile(path);
        Assert.Single(RunOutputFiles.keys(item));
        Assert.Empty(RunOutputFiles.samples(item).Snapshots);
        var replay = RunParameterExecution.executeFile(path, null!, Token);
        Completed(replay);
        Assert.True(Assert.Single(Assert.Single(replay.Results).StoredOutputs).Reused);
    }

    [Fact]
    public void Toroidal_pool_catalog_uses_explicit_dimensions_and_ordinary_source_queries()
    {
        var name = ResultsFunctionNames.toroidal2dSorterPools;
        var definition = ResultsFunctionCatalog.require(name);
        Assert.False(definition.SupportsEvolutionReporting);
        Assert.True(ResultsFunctionCatalog.require(ResultsFunctionNames.standardMsuf4SimpleSgd).SupportsEvolutionReporting);
        Assert.True(ResultsFunctionCatalog.require(ResultsFunctionNames.fromPoolsMsrsSimpleSgd).SupportsEvolutionReporting);
        Assert.Equal(new[] { "SorterPoolLatticeWidth", "SorterPoolLatticeHeight" }, definition.RequiredParameters.Select(key => key.Name));
        Assert.Equal(new[] { sortopiaDataType.NewSorterModelSet(""), sortopiaDataType.NewSortableTests("") }.Order(), definition.SourceDataTypes.Order());
        var keys = ResultsSourceContracts.resolve(name, sortopiaDataType.NewSorterPoolSet(""), new[] { "SorterPoolLatticeWidth" });
        Assert.Equal(new[] { "SorterPoolLatticeWidth" }, keys.QueryKeys);
        Assert.All(definition.RequiredParameters, key => Assert.NotNull(ParamKeys.tryFind(key.Name)));
        var defaults = definition.ParameterSupport.Defaults.Invoke(new([], [], definition.RequiredParameters));
        Assert.Equal(new[] { "2", "2" }, defaults.Select(binding => binding.FormattedValue));
        FunctionValidation.validate(definition, parameterSet.fromBindings(defaults));
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(2, -1)]
    [InlineData(int.MaxValue, 2)]
    public void Toroidal_pool_catalog_rejects_invalid_grid_parameters(int width, int height)
    {
        var parameters = parameterSet.fromBindings([
            ParameterBinding.create(ParamKeys.sorterPoolLatticeWidthKey, width), ParameterBinding.create(ParamKeys.sorterPoolLatticeHeightKey, height)]);
        Assert.Throws<ArgumentException>(() => FunctionValidation.validate(ResultsFunctionCatalog.require(ResultsFunctionNames.toroidal2dSorterPools), parameters));
    }

    [Fact]
    public void Selected_toroidal_pool_catalog_saves_selection_and_population_size_in_its_contract()
    {
        var definition = ResultsFunctionCatalog.require(ResultsFunctionNames.selectedToroidal2dSorterPools);
        Assert.Equal(new[] { "SorterPoolLatticeWidth", "SorterPoolLatticeHeight", "SorterCountPerPool", "InitialSorterSelection" }, definition.RequiredParameters.Select(key => key.Name));
        var defaults = definition.ParameterSupport.Defaults.Invoke(new([], [], definition.RequiredParameters));
        FunctionValidation.validate(definition, parameterSet.fromBindings(defaults));
        Assert.False(definition.SupportsEvolutionReporting);
        Assert.Equal(definition.RequiredParameters.Select(key => key.Name), Assert.Single(definition.DataTypes).Value);
        foreach (var size in new[] { 0, int.MaxValue })
        {
            var invalid = defaults.Where(binding => binding.KeyName != ParamKeys.sorterCountPerPoolKey.Name)
                .Append(ParameterBinding.create(ParamKeys.sorterCountPerPoolKey, size));
            Assert.Throws<ArgumentException>(() => FunctionValidation.validate(definition, parameterSet.fromBindings(ListModule.OfSeq(invalid))));
        }
    }
}
