using Microsoft.FSharp.Collections;
using Microsoft.FSharp.Core;
using Sortopia.Evaluation.Sgd;
using Sortopia.FileDb;
using Sortopia.Functions;
using Sortopia.Models.Sorting;
using Sortopia.Runs;
using Sortopia.Workspaces;
using Sortopia.Workspaces.Persistence;
using Sortopia.Workspaces.Serialization;
using Xunit;

namespace Sortopia.FileDb.Tests;

public sealed partial class PreparedExecutionTests
{
    private (string Folder, string Path) ToroidalBranch(bool msrs, bool scan, bool diffuse = false, bool unified = false)
    {
        var (world, original) = SgdWorkspace(msrs: msrs, sourceCount: 8);
        var originalRun = original.ResolvedRuns()[0];
        var setupSpans = originalRun.SetupParameterSpans.Value.Select(span => new parameterSpanDto { keyName = span.KeyName, values = span.Values.ToArray() }).ToArray();
        var initializer = Project("Lattice", new("Initial lattice", Results(ResultsFunctionNames.toroidal2dSorterPools,
            [ParameterBinding.create(ParamKeys.sorterPoolLatticeWidthKey, 2), ParameterBinding.create(ParamKeys.sorterPoolLatticeHeightKey, 2)]),
            original.Configuration().Setup), setup: setupSpans);
        ModuleDocument Module(ProjectDocument project, string setupName) => WorkspaceFixtures.InheritedModule(Guid.NewGuid(), project.Definition.projectName,
            ModuleDefaults.configuration(true), ModuleOverridesDto.toDomain(hierarchyKind.Branch,
                new moduleOverridesDto { resultsFunctionName = project.Configuration().ResultsFunctionName, setupFunctionName = setupName }), [], [project]);
        var saved = WorkspaceFileStore.LoadWorkspace(Root);
        world = WorkspaceFileStore.SaveDocument(new(world.Definition, [..world.Modules, Module(initializer, SetupFunctionNames.evaluationSource)]), saved, Token).Workspace.CreateEditDocument();
        Completed(FileRunExecution.executeInScope(WorkspaceRunDocument.resolveByRunId(world, initializer.Runs[0].id), Root, null!, Token));

        var testsProject = new WorkspaceDocumentIndex(world).Projects.Single(project => project.Document.Definition.projectName == "SortableTests").Document;
        var prefix = setupSpans.Single(span => span.keyName == "PrefixLibId").values.Single();
        var poolType = sortopiaDataType.NewSorterPoolSet("");
        var testsType = sortopiaDataType.NewSortableTests("");
        var setup = new setupConfig("Setup", SetupFunctionNames.poolSource, "1", [
            new(poolType, initializer.Definition.id, ["SorterPoolLatticeWidth", "SorterPoolLatticeHeight"], null),
            new(testsType, testsProject.Definition.id, ["PrefixLibId"], null)], [
            ParameterBinding.create(ParamKeys.sorterPoolLatticeWidthKey, 2), ParameterBinding.create(ParamKeys.sorterPoolLatticeHeightKey, 2),
            Bind("PrefixLibId", prefix, parameterValueType.PrefixLibId)]);
        var name = unified ? (msrs ? ResultsFunctionNames.toroidalMsrsSimpleSgd : ResultsFunctionNames.toroidalMsuf4SimpleSgd) : diffuse
            ? (msrs ? ResultsFunctionNames.toroidalDiffuseMsrsSimpleSgd : ResultsFunctionNames.toroidalDiffuseMsuf4SimpleSgd)
            : scan
            ? (msrs ? ResultsFunctionNames.toroidalScanMsrsSimpleSgd : ResultsFunctionNames.toroidalScanMsuf4SimpleSgd)
            : (msrs ? ResultsFunctionNames.toroidalStandardMsrsSimpleSgd : ResultsFunctionNames.toroidalStandardMsuf4SimpleSgd);
        var defaults = SgdParameters.Where(binding => binding.KeyName is not ("InitialSorterSelection" or "InitialSorterModelCount")
                && (!msrs || binding.KeyName != "SeedModificationRate"))
            .Select(binding => binding.KeyName switch {
                "SorterPoolCount" => ParameterBinding.create(ParamKeys.sorterPoolCountKey, 4),
                "DistinctSorterHashes" => ParameterBinding.create(ParamKeys.distinctSorterHashesKey, distinctSorterHashes.Global),
                "ParentSorterFraction" => ParameterBinding.create(ParamKeys.parentSorterFractionKey, 0.0),
                _ => binding })
            .Concat(diffuse ? [ParameterBinding.create(ParamKeys.gridDiffusionSeedKey, 31)]
                : scan ? [ParameterBinding.create(ParamKeys.dwellTimeKey, 2)]
                : new[] { ParameterBinding.create(ParamKeys.migrationIntervalKey, 1), ParameterBinding.create(ParamKeys.migrationCountKey, 1) }).ToArray();
        if (unified)
        {
            var definition = ResultsFunctionCatalog.require(name);
            defaults = [..defaults, ..definition.ParameterSupport.Defaults.Invoke(new([], [], definition.RequiredParameters))
                .Where(binding => !defaults.Any(existing => existing.KeyName == binding.KeyName) && binding.KeyName != "ToroidalMode"),
                ParameterBinding.create(ParamKeys.toroidalModeKey, diffuse ? toroidalModeKind.Diffuse : scan ? toroidalModeKind.Scan : toroidalModeKind.Standard)];
        }
        var consumer = Project("Migration", new("Migration", Results(name, defaults), FSharpOption<setupConfig>.Some(setup)));
        var run = RunDto.fromDomain(consumer.ResolvedRuns()[0]);
        run.sgd = FSharpOption<sgdRunConfig>.Some(new(2, 2, FSharpOption<int>.Some(1)));
        consumer = WorkspaceFixtures.WithRuns(consumer, [RunDto.toDomain(consumer.Snapshot(), run)]);
        saved = WorkspaceFileStore.LoadWorkspace(Root);
        world = WorkspaceFileStore.SaveDocument(new(world.Definition, [..world.Modules, Module(consumer, SetupFunctionNames.poolSource)]), saved, Token).Workspace.CreateEditDocument();
        consumer = new WorkspaceDocumentIndex(world).FindProject(consumer.Definition.id).Document;
        Completed(Prepare(world, consumer).Execution);
        var folder = Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(consumer.Definition.id).RelativeFolder);
        return (folder, Assert.Single(Directory.GetFiles(Path.Combine(folder, "runParameters"), "*.msgpack")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Toroidal_migration_branches_resume_extend_and_reconstruct_lineage(bool msrs)
        => CheckToroidalBranch(msrs, scan: false);

    private void CheckToroidalBranch(bool msrs, bool scan, bool diffuse = false, bool unified = false)
    {
        var branch = ToroidalBranch(msrs, scan, diffuse, unified);
        var folder = Isolate(branch.Folder);
        var path = Path.Combine(folder, "runParameters", Path.GetFileName(branch.Path));
        var item = RunParameterFiles.loadFile(path);
        Assert.Null(item.Parameters.TryFindText("InitialPoolSelection"));
        var baseline = Path.Combine(temporary.FullName, "Uninterrupted migration");
        foreach (var file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(baseline, Path.GetRelativePath(folder, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }
        List<int> progress = [];
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var interrupted = ExecuteWithGenerations(path, progress, cancellation.Token, generation => { if (generation == 1) cancellation.Cancel(); });
        Assert.Equal(runExecutionStatus.Cancelled, interrupted.Status);
        progress.Clear();
        Completed(ExecuteWithGenerations(path, progress, Token));
        Assert.Equal(1, progress[0]);
        Assert.Equal(4, progress[^1]);
        SetTarget(folder, item.RunId, 2, 3);
        Completed(RunParameterExecution.executeFile(path, null!, Token));
        var baselinePath = Path.Combine(baseline, "runParameters", Path.GetFileName(path));
        SetTarget(baseline, item.RunId, 2, 3);
        Completed(RunParameterExecution.executeFile(baselinePath, null!, Token));
        item = RunParameterFiles.loadFile(path);
        foreach (var key in RunOutputFiles.keys(item))
            Assert.Equal(File.ReadAllBytes(new SortopiaFileDb(baseline, item.ProjectId).GetPath(key.Reference)),
                File.ReadAllBytes(new SortopiaFileDb(folder, item.ProjectId).GetPath(key.Reference)));
        var initial = RunOutputFiles.loadSnapshot(folder, item, 0, Token);
        var final = RunOutputFiles.loadSnapshot(folder, item, 6, Token);
        foreach (var snapshot in new[] { initial, final })
        {
            var hashes = snapshot.Pools.SelectMany(pool => pool.Members).Select(member => Sortopia.Evaluation.SorterEval.getSequenceHash(member.Evaluation)).ToArray();
            Assert.Equal(hashes.Length, hashes.Distinct().Count());
        }
        Assert.Equal(initial.Lattice, final.Lattice);
        var snapshotPath = RunOutputFiles.snapshotPath(folder, item, 6);
        var history = RunOutputFiles.loadSummaryHistory(folder, item, Token).Value;
        Assert.Equal(initial.Lattice, history.Summary.Lattice);
        var fromSummary = FileInspection.loadPoolSummaryHistory(history.Files[0].Item2, Token);
        Assert.Equal(Enumerable.Range(0, 7), fromSummary.Summary.Rows.Select(row => row.Generation).Distinct());
        Assert.Equal(initial.Lattice, fromSummary.Summary.Lattice);
        for (var poolIndex = 0; poolIndex < final.Pools.Length; poolIndex++)
        {
            Assert.Equal(2, final.Pools[poolIndex].Genealogy.Value.Version);
            foreach (var member in final.Pools[poolIndex].Members)
            {
                var lineage = FileInspection.loadAllPoolLineage(snapshotPath, final, poolIndex, member.Id, Token);
                Assert.Equal(7, lineage.Length);
                Assert.Null(lineage[0].ParentId);
                Assert.Equal(member.Id, lineage[^1].Id);
                Assert.Equal(SorterModel.getId(member.Model), SorterModel.getId(lineage[^1].Model));
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Toroidal_migration_catalog_has_configurable_defaults_and_no_pool_subselection(bool msrs)
    {
        var name = msrs ? ResultsFunctionNames.toroidalStandardMsrsSimpleSgd : ResultsFunctionNames.toroidalStandardMsuf4SimpleSgd;
        var definition = ResultsFunctionCatalog.require(name);
        Assert.Equal("3", definition.Version);
        Assert.True(definition.SupportsEvolutionReporting);
        Assert.DoesNotContain(definition.RequiredParameters, key => key.Name is "InitialPoolSelection" or "InitialSorterSelection" or "InitialSorterModelCount");
        var defaults = definition.ParameterSupport.Defaults.Invoke(new([], [], definition.RequiredParameters));
        var parameters = parameterSet.fromBindings(defaults);
        Assert.Equal(10, parameters.TryFind(ParamKeys.migrationIntervalKey).Value);
        Assert.Equal(1, parameters.TryFind(ParamKeys.migrationCountKey).Value);
        FunctionValidation.validate(definition, parameters);
        Assert.Throws<ArgumentException>(() => FunctionValidation.validate(definition, parameters.WithBinding(ParameterBinding.create(ParamKeys.migrationIntervalKey, 0))));
        Assert.Throws<ArgumentException>(() => FunctionValidation.validate(definition, parameters.WithBinding(ParameterBinding.create(ParamKeys.migrationCountKey, -1))));
        FunctionValidation.validate(definition, parameters.WithBinding(ParameterBinding.create(ParamKeys.migrationCountKey, 0)));
    }
}
