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
    private (string Folder, string Path) ToroidalBranch(bool msrs, bool scan, bool diffuse = false, bool unified = false,
        int migrationInterval = 1, int migrationCount = 1, bool msufK = false, int? minPathCount = null, string? sourceVariant = null,
        parameterSpanDto[]? sweep = null)
    {
        var (world, original) = SgdWorkspace(msrs: msrs, sourceCount: 8, width: msufK || sourceVariant?.StartsWith("msuf6.") == true ? 12 : 8, msufK: msufK,
            minPathCount: minPathCount.HasValue ? 48 : null, sourceVariant: sourceVariant);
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
        var name = minPathCount.HasValue ? ResultsFunctionNames.toroidalMsufKSimpleSMaxPathsSgd
            : msufK ? ResultsFunctionNames.toroidalMsufKSimpleSgd
            : unified ? (msrs ? ResultsFunctionNames.toroidalMsrsSimpleSgd : ResultsFunctionNames.toroidalMsuf4SimpleSgd) : diffuse
            ? (msrs ? ResultsFunctionNames.toroidalDiffuseMsrsSimpleSgd : ResultsFunctionNames.toroidalDiffuseMsuf4SimpleSgd)
            : scan
            ? (msrs ? ResultsFunctionNames.toroidalScanMsrsSimpleSgd : ResultsFunctionNames.toroidalScanMsuf4SimpleSgd)
            : (msrs ? ResultsFunctionNames.toroidalStandardMsrsSimpleSgd : ResultsFunctionNames.toroidalStandardMsuf4SimpleSgd);
        var defaults = SgdParameters.Concat(msufK ? MsufKSeedWeights : []).Where(binding => binding.KeyName is not ("InitialSorterSelection" or "InitialSorterModelCount")
                && (!msrs || binding.KeyName != "SeedModificationRate"))
            .Select(binding => binding.KeyName switch {
                "SorterPoolCount" => ParameterBinding.create(ParamKeys.sorterPoolCountKey, 4),
                "DistinctSorterHashes" => ParameterBinding.create(ParamKeys.distinctSorterHashesKey, distinctSorterHashes.Global),
                "ParentSorterFraction" => ParameterBinding.create(ParamKeys.parentSorterFractionKey, 0.0),
                _ => binding })
            .Append(ParameterBinding.create(ParamKeys.lifespanKey, 2))
            .Append(ParameterBinding.create(ParamKeys.toroidalModeKey, diffuse ? toroidalMode.NewDiffuse(31)
                : scan ? toroidalMode.NewScan(new(2)) : toroidalMode.NewStandard(new(migrationInterval, migrationCount)))).ToArray();
        if (minPathCount is int minimum)
            defaults = [.. defaults, ParameterBinding.create(ParamKeys.minPathCountKey, minimum)];
        var settings = Results(name, defaults);
        if (sourceVariant is not null)
        {
            var kind = KindFor(sourceVariant);
            var recipe = SgdFunctions.toroidalForKind(kind);
            var supplied = defaults.Where(b => recipe.RequiredParameters.Any(k => k.Name == b.KeyName))
                .Select(b => b.KeyName == "MutatorVariantKey" ? ParameterBinding.create(ParamKeys.mutatorVariantKey, "V1") : b).ToList();
            var missing = recipe.RequiredParameters.Where(key => supplied.All(b => b.KeyName != key.Name));
            supplied.AddRange(recipe.ParameterSupport.Defaults.Invoke(new(ListModule.OfSeq(supplied), [], ListModule.OfSeq(missing))));
            settings = new resultsConfig("Results", ResultsFunctionNames.toroidalSgd, recipe.Version,
                [new(poolType, ListModule.OfSeq(recipe.RequiredParameters.Select(k => k.Name)))],
                ListModule.OfSeq(supplied.Select(b => b.KeyName == "MinPathCount" ? ParameterBinding.create(ParamKeys.minPathCountKey, 20) : b)));
        }
        var consumer = Project("Migration", new("Migration", settings, FSharpOption<setupConfig>.Some(setup)), results: sweep);
        var run = RunDto.fromDomain(consumer.ResolvedRuns()[0]);
        run.sgd = FSharpOption<sgdRunConfig>.Some(new(2, 2, FSharpOption<int>.Some(1)));
        consumer = WorkspaceFixtures.WithRuns(consumer, [RunDto.toDomain(consumer.Snapshot(), run)]);
        saved = WorkspaceFileStore.LoadWorkspace(Root);
        world = WorkspaceFileStore.SaveDocument(new(world.Definition, [..world.Modules, Module(consumer, SetupFunctionNames.poolSource)]), saved, Token).Workspace.CreateEditDocument();
        consumer = new WorkspaceDocumentIndex(world).FindProject(consumer.Definition.id).Document;
        Completed(Prepare(world, consumer).Execution);
        var folder = Path.Combine(Root, new WorkspaceDocumentIndex(world).FindProject(consumer.Definition.id).RelativeFolder);
        var files = Directory.GetFiles(Path.Combine(folder, "runParameters"), "*.msgpack");
        return (folder, sweep is null ? Assert.Single(files) : files.First());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Toroidal_migration_branches_resume_extend_and_reconstruct_lineage(bool msrs)
        => CheckToroidalBranch(msrs, scan: false);

    private static runParameters WithParameters(runParameters item, parameterSet parameters) =>
        new(Guid.Empty, item.ProjectId, item.RunId, item.Results, parameters, item.SetupInputs, item.SetNumber,
            item.SetupSetNumber, item.SetupSuffixStages, item.ResultsSuffixStages, item.Reporting, item.Sgd);

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Disabled_counts_share_prepared_work_results_and_resume_points(bool msrs, bool unified)
    {
        var (folder, path) = ToroidalBranch(msrs, false, unified: unified, migrationInterval: 0, migrationCount: 3);
        var item = RunParameterFiles.loadFile(path);
        Assert.Equal(toroidalMode.NewStandard(new(0, 0)), ToroidalModeParameters.read(item.Parameters));
        var other = WithParameters(item, ToroidalModeParameters.write(toroidalMode.NewStandard(new(0, 8)), item.Parameters));
        Assert.Equal(item.Id, RunParameterFiles.saveWorkItem(folder, other, Token));
        Assert.Single(Directory.GetFiles(Path.Combine(folder, "runParameters"), "*.msgpack"));
        Assert.Equal(RunOutputFiles.keys(item).Select(k => k.Reference), RunOutputFiles.keys(other).Select(k => k.Reference));
        Assert.Equal(RunOutputFiles.temporarySnapshotPath(folder, item), RunOutputFiles.temporarySnapshotPath(folder, other));
        var enabled = WithParameters(item, ToroidalModeParameters.write(toroidalMode.NewStandard(new(5, 8)), item.Parameters));
        Assert.NotEqual(RunOutputFiles.temporarySnapshotPath(folder, item), RunOutputFiles.temporarySnapshotPath(folder, enabled));
        Assert.NotEqual(RunOutputFiles.snapshotPath(folder, item, 0), RunOutputFiles.snapshotPath(folder, enabled, 0));
    }

    [Fact]
    public void Frozen_zero_interval_files_keep_their_original_query_and_resume_after_regeneration()
    {
        var (folder, path) = ToroidalBranch(false, false, unified: true, migrationInterval: 0, migrationCount: 3);
        var current = RunParameterFiles.loadFile(path);
        // Reproduce the previously stored invocation in this test's temporary project.
        var oldMode = ParameterBinding.create(ParamKeys.toroidalModeKey, toroidalMode.NewStandard(new(0, 3)));
        var exact = parameterSet.fromExactBindings(current.Parameters.ParamMap.Values.Select(b => b.KeyName == oldMode.KeyName ? oldMode : b));
        var id = RunParameterFiles.saveWorkItem(folder, WithParameters(current, exact), Token);
        Assert.NotEqual(current.Id, id);
        File.Delete(path);
        var oldPath = Path.Combine(folder, "runParameters", id + ".msgpack");
        var original = File.ReadAllBytes(oldPath);
        var item = RunParameterFiles.loadFile(oldPath);
        Assert.Equal(oldMode, item.Parameters.TryFind(oldMode.KeyName).Value);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var stopped = ExecuteWithGenerations(oldPath, [], cancel.Token, generation => { if (generation == 1) cancel.Cancel(); });
        Assert.Equal(runExecutionStatus.Cancelled, stopped.Status);
        Assert.True(File.Exists(RunOutputFiles.temporarySnapshotPath(folder, item)));
        var initialPath = RunOutputFiles.snapshotPath(folder, item, 0);
        var initial = File.ReadAllBytes(initialPath);
        var world = WorkspaceFileStore.LoadWorkspace(Root).CreateEditDocument();
        var generated = Prepare(world, new WorkspaceDocumentIndex(world).FindProject(item.ProjectId).Document);
        Completed(generated.Execution);
        Assert.Equal(id, Assert.Single(generated.WorkItemIds));
        Assert.False(File.Exists(path));
        List<int> progress = [];
        Completed(ExecuteWithGenerations(oldPath, progress, Token));
        Assert.Equal(1, progress[0]);
        Assert.Equal(original, File.ReadAllBytes(oldPath));
        Assert.Equal(initial, File.ReadAllBytes(initialPath));
        Assert.Contains(oldMode, FileInspection.readDataQuery(initialPath, Token).Parameters);
        Assert.Equal(3, FileInspection.listPoolSnapshots(initialPath, Token).Length);
        Assert.Equal(3, SnapshotBranch.choices(folder, Token).Length);
        Assert.True(RunOutputFiles.loadSummaryHistory(folder, item, Token).Value.Summary.Rows.Length > 0);
        var store = new SortopiaFileDb(folder, item.ProjectId);
        var query = RunOutputFiles.samples(current).Snapshots[0].Item2;
        var expected = RunOutputFiles.samples(item).Snapshots[0].Item2.Reference;
        Assert.Equal(expected, Assert.Single(store.FindResultReferences(query, Token).ResultValue));
        Assert.Equal(expected, Assert.Single(((ISortopiaDb)store).FindResults(query, Token).ResultValue).Reference);
        SetTarget(folder, item.RunId, 2, 3);
        progress.Clear();
        Completed(ExecuteWithGenerations(oldPath, progress, Token));
        Assert.Equal(4, progress[0]);
        Assert.Equal(6, progress[^1]);

        // A new canonical result takes precedence over a compatible legacy result.
        // Explicit old references and their timelines stay separate.
        Assert.Equal(current.Id, RunParameterFiles.saveWorkItem(folder, current, Token));
        Completed(RunParameterExecution.executeFile(path, null!, Token));
        Assert.Equal(query.Reference, Assert.Single(store.FindResultReferences(query, Token).ResultValue));
        Assert.Equal(expected, Assert.Single(store.FindResultReferences(RunOutputFiles.samples(item).Snapshots[0].Item2, Token).ResultValue));
        Assert.Equal(4, FileInspection.listPoolSnapshots(initialPath, Token).Length);
        Assert.Equal(initial, File.ReadAllBytes(initialPath));
    }

    private void CheckToroidalBranch(bool msrs, bool scan, bool diffuse = false, bool unified = false, bool msufK = false, int? minPathCount = null)
    {
        var branch = ToroidalBranch(msrs, scan, diffuse, unified, msufK: msufK, minPathCount: minPathCount);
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
        if (minPathCount is int minimum)
        {
            var originalIds = initial.Pools.SelectMany(pool => pool.Members).Select(member => member.Id).ToHashSet();
            // The first children and the starting members both have birthday zero.
            foreach (var snapshot in new[] { initial, RunOutputFiles.loadSnapshot(folder, item, 2, Token), final })
            {
                var members = snapshot.Pools.SelectMany(pool => pool.Members).ToArray();
                Assert.NotEmpty(members);
                Assert.All(members, member =>
                {
                    var selected = member.Model;
                    var expected = originalIds.Contains(member.Id) ? 48 : minimum;
                    Assert.Equal(expected, selected.MinPathCount.Value);
                    Assert.NotEmpty(selected.Prefix);
                    Assert.Equal(Sortopia.Models.Sorting.sorterModel.createWithMinPathCount(selected.Encoding, expected).ActiveMask,
                        selected.ActiveMask);
                });
            }
        }
        foreach (var snapshot in new[] { initial, final })
        {
            Assert.All(snapshot.Pools.SelectMany(pool => pool.Members), member => Assert.Equal(2, member.Lifespan));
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
                if (minPathCount is int threshold)
                {
                    Assert.Equal(48, lineage[0].Model.MinPathCount.Value);
                    Assert.All(lineage.Skip(1), ancestor =>
                        Assert.Equal(threshold, ancestor.Model.MinPathCount.Value));
                }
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
        Assert.Equal("4", definition.Version);
        Assert.True(definition.SupportsEvolutionReporting);
        Assert.DoesNotContain(definition.RequiredParameters, key => key.Name is "InitialPoolSelection" or "InitialSorterSelection" or "InitialSorterModelCount");
        var defaults = definition.ParameterSupport.Defaults.Invoke(new([], [], definition.RequiredParameters));
        var parameters = parameterSet.fromBindings(defaults);
        Assert.Equal(toroidalMode.NewStandard(new(10, 1)), parameters.TryFind(ParamKeys.toroidalModeKey).Value);
        FunctionValidation.validate(definition, parameters);
        Assert.Throws<ArgumentException>(() => ParameterBinding.create(ParamKeys.toroidalModeKey, toroidalMode.NewStandard(new(-1, 1))));
        Assert.Throws<ArgumentException>(() => ParameterBinding.create(ParamKeys.toroidalModeKey, toroidalMode.NewStandard(new(10, -1))));
        FunctionValidation.validate(definition, parameters.WithBinding(ParameterBinding.create(ParamKeys.toroidalModeKey, toroidalMode.NewStandard(new(0, 1)))));
        FunctionValidation.validate(definition, parameters.WithBinding(ParameterBinding.create(ParamKeys.toroidalModeKey, toroidalMode.NewStandard(new(10, 0)))));
    }
}
