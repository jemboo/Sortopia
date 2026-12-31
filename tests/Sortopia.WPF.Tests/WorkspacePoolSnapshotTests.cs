using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Sortopia.Core.Serialization;
using Sortopia.FileDb;
using Sortopia.Functions;
using Sortopia.Runs;
using Sortopia.Workspaces.Serialization;
using Sortopia.WPF.Settings;
using Sortopia.WPF.ViewModels.Pages.Workspace;
using Sortopia.WPF.Views.Pages.Workspace;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed partial class ResultsExecutionSetupQueriesTests
{
    [Fact]
    public async Task Initial_pools_do_not_require_a_generation_or_appear_as_evolution_snapshots()
    {
        static WorkspaceSourceProject PoolSource(string function) =>
            new(Guid.NewGuid(), "Pools", true, new()
            {
                resultsFunctionName = function,
                resultsDataTypes = [new() { dataType = new() { kind = "SorterPoolSet", value = "" }, queryParameterKeys = [] }]
            }, new WorkspaceTreeNode(WorkspaceEntityKind.Project, "Pools").Editor!);

        var initial = PoolSource(ResultsFunctionNames.toroidalSorterPools);
        var evolution = PoolSource(ResultsFunctionNames.toroidalMsuf4SimpleSgd);
        var input = new setupDataTypeConfigDto { sourceProjectId = initial.Id, dataType = new() { kind = "SorterPoolSet", value = "" } };
        var picker = new WorkspacePoolSnapshotSource(() => [initial, evolution], () => input, () => true,
            (_, _) => throw new InvalidOperationException("The initial pool selection must not be replaced."),
            () => throw new InvalidOperationException("The initial pool selection must not be cleared."));

        await picker.LoadAsync();
        Assert.Equal(evolution.Id, Assert.Single(picker.Projects).Id);
        Assert.Null(picker.SelectedProjectId);
        Assert.Empty(picker.Error);
        Assert.Empty(picker.Runs);
        Assert.False(picker.CanApply);
        Assert.Contains("No source generation is required", picker.GenerationText);
        RenderSnapshotEditor(picker, true);
        Assert.Equal(initial.Id, input.sourceProjectId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Clearing_a_snapshot_restores_the_previous_local_sources_and_query_keys(bool unified)
    {
        var workspace = await Generate(sgd: true, generations: 2, snapshotInterval: 2);
        try
        {
            var source = workspace.Selected!.Parent!;
            var path = workspace.SelectedExecution!.Files.Rows[0].Path;
            Assert.Equal(runExecutionStatus.Completed, RunParameterExecution.executeFile(path, null!, TestContext.Current.CancellationToken).Status);
            var item = RunParameterFiles.loadFile(path);
            var evolution = new WorkspaceSourceProject(source.Id, source.Name, true, source.Editor!.ToProjectSettings(), source.Editor)
            {
                Folder = RunParameterFiles.projectFolder(Path.GetDirectoryName(path)!)
            };
            var initial = SourceEvaluationInputsTests.Source("SorterPoolSet", "InitialSorterCount");
            initial.Settings.resultsFunctionName = ResultsFunctionNames.toroidalSorterPools;
            var tests = SourceEvaluationInputsTests.Source("SortableTests", "PrefixLibId");
            IEnumerable<WorkspaceSourceProject> Sources() => [initial, tests, evolution];
            var module = new WorkspaceConfigurationViewModel(WorkspaceEntityKind.Module, true, () => null, () => "Module", Sources);
            module.SetupFunctionName = SetupFunctionNames.poolSource;
            module.ResultsFunctionName = unified ? ResultsFunctionNames.toroidalSgd : ResultsFunctionNames.toroidalMsuf4SimpleSgd;
            var project = new WorkspaceConfigurationViewModel(WorkspaceEntityKind.Project, true, () => module, () => "Project", Sources);
            project.LoadLocalSettings(new projectLocalSettingsDto
            {
                setupSources = [
                    new() { dataType = initial.Settings.resultsDataTypes[0].dataType, sourceProjectId = initial.Id },
                    new() { dataType = tests.Settings.resultsDataTypes[0].dataType, sourceProjectId = tests.Id }
                ],
                setupQueries = [new() { dataType = initial.Settings.resultsDataTypes[0].dataType, queryParameterKeys = ["InitialSorterCount"] }]
            });
            var before = project.ToProjectSettings();
            Assert.Contains(before.setupDataTypes, row => row.queryParameterKeys.Contains("InitialSorterCount"));
            var picker = project.PoolSnapshotSource;
            await picker.LoadAsync();
            picker.SelectedProjectId = source.Id;
            await picker.LoadAsync();
            picker.CopyEvolutionParameters = false;
            picker.SelectedRun = picker.Runs.Single(row => row.Id == item.Id);
            picker.SelectedSnapshot = picker.Generations.Single(row => row.Generation == 2);
            await picker.ApplyAsync();
            Assert.Empty(picker.Error);
            Assert.False(project.ShowSetupSourceSettings);
            if (unified)
            {
                Assert.Contains("Msuf4", project.ToroidalSourceHint);
                Assert.Contains("AllActive", project.ToroidalSourceHint);
                Assert.Contains("Channels · 8", project.ToroidalSourceHint);
                var keys = project.PhaseContract(false).RequiredKeys;
                Assert.DoesNotContain("SorterEvalMeasure", keys);
                var model = PoolModelMetadata.preview(RunOutputFiles.snapshotPath(evolution.Folder!, item, 2), TestContext.Current.CancellationToken);
                var copied = WorkspaceSnapshotDefaults.FromInvocation(item, ResultsFunctionNames.toroidalSgd, model);
                foreach (var name in new[] { "SorterEval_L", "SorterEval_R" })
                {
                    Assert.Contains(name, keys);
                    var measure = copied.Single(value => value.keyName == name).value;
                    Assert.Equal(item.Parameters.TryFind(ParamKeys.sorterEvalMeasureKey).Value, measure);
                    var editor = new WorkspaceTypedValue(measure, () => parameterValueType.Text, key: () => name);
                    Assert.True(editor.IsMeasure);
                    Assert.Empty(editor.Error);
                }
                Assert.Contains("SeedModificationRate", keys);
                Assert.Contains("SelfSymRate", keys);
                Assert.DoesNotContain("ActivatorMutationRate", keys);
                Assert.DoesNotContain("MinPathCount", keys);
                Assert.DoesNotContain("SeedOrthoRate", keys);
                Assert.DoesNotContain("InsertionRate", keys);
            }
            picker.ClearCommand.Execute(null);
            Assert.True(project.ShowSetupSourceSettings);
            Assert.Equal(MessagePackSetup.serialize(before), MessagePackSetup.serialize(project.ToProjectSettings()));
        }
        finally { workspace.Cancel(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task New_project_selects_exact_source_run_and_generation_keeps_tests_and_reloads_locked_generation(bool preserveSweep)
    {
        var workspace = await Generate(sgd: true, generations: 4, snapshotInterval: 2);
        try
        {
            var sourceProject = workspace.Selected!.Parent!;
            var rows = workspace.SelectedExecution!.Files.Rows;
            foreach (var row in rows.Take(2))
                Assert.Equal(runExecutionStatus.Completed, RunParameterExecution.executeFile(row.Path, null!, TestContext.Current.CancellationToken).Status);
            var item = RunParameterFiles.loadFile(rows[0].Path);
            var other = RunParameterFiles.loadFile(rows[1].Path);
            var folder = RunParameterFiles.projectFolder(Path.GetDirectoryName(rows[0].Path)!);
            var snapshot = RunOutputFiles.snapshotPath(folder, item, 2);
            var originalFiles = Directory.GetFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(path => path, path => SHA256.HashData(File.ReadAllBytes(path)));
            Assert.True(await workspace.BranchFromSnapshotAsync(snapshot, item.RunId));
            var template = workspace.Selected!;
            var current = template.Editor!.PoolSnapshotSource;
            await current.LoadAsync();
            Assert.Empty(current.Error);
            Assert.Equal("Source generation: 2", current.GenerationText);
            RenderSnapshotEditor(current, true);

            var local = template.Editor.ToLocalSettings();
            local.setupSources = []; local.setupParameterDefaults = []; local.description = "Select a source in the new project";
            workspace.Selected = template.Parent;
            workspace.AddProjectCommand.Execute(null);
            var project = workspace.Selected!;
            project.Editor!.LoadLocalSettings(local);
            project.Editor.ResultsParameterDefaults.Single(row => row.Key == "ModificationRate").Value.Text = "0.55";
            if (preserveSweep)
                project.Editor.ResultsQueryOutputs.First().FixedParameters.Single(row => row.Key == "OrthoRate").UseAsQueryKeyCommand.Execute(null);
            var picker = project.Editor.PoolSnapshotSource;
            await picker.LoadAsync();
            Assert.True(picker.CopyEvolutionParameters);
            Assert.Equal("Source generation: not selected", picker.GenerationText);
            picker.SelectedProjectId = sourceProject.Id;
            await picker.LoadAsync();
            picker.SelectedProjectId = null; // Transient empty selection during a WPF items refresh.
            Assert.Equal(sourceProject.Id, picker.SelectedProjectId);
            Assert.Empty(picker.Error);
            Assert.Equal(2, picker.Runs.Length);
            Assert.False(picker.CanApply); // Multiple combinations must never select one silently.
            picker.SelectedRun = picker.Runs.Single(run => run.Id == other.Id);
            Assert.Equal(new[] { 0, 2, 4 }, picker.Generations.Select(value => value.Generation));
            Assert.DoesNotContain(picker.Generations, value => value.Generation == 3);
            picker.SelectedSnapshot = picker.Generations.Single(value => value.Generation == 4);
            Assert.True(project.Editor.ShowSetupSourceSettings);
            var chosen = picker.SelectedSnapshot;
            var expected = SnapshotBranch.readWorkItem(chosen.Path, other.Id, TestContext.Current.CancellationToken);
            await picker.ApplyAsync();
            Assert.Empty(picker.Error);
            Assert.False(project.Editor.ShowSetupSourceSettings);
            Assert.Equal("Source generation: 4", picker.GenerationText);
            Assert.False(picker.CopyEvolutionParameters);
            foreach (var value in project.Editor.ToProjectSettings().resultsParameterDefaults)
                if (other.Parameters.TryFindText(value.keyName) is { } originalValue)
                    Assert.Equal(originalValue.Value, value.value);
            if (preserveSweep)
            {
                Assert.DoesNotContain(project.Editor.ToProjectSettings().resultsParameterDefaults, value => value.keyName == "OrthoRate");
                Assert.Contains(project.Editor.ResultsQueryOutputs.SelectMany(output => output.Keys), key => key.Key == "OrthoRate" && key.Selected);
            }
            var modification = project.Editor.ResultsParameterDefaults.Single(row => row.Key == "ModificationRate");
            modification.Value.Text = "0.25";
            await picker.LoadAsync(true);
            await picker.ApplyAsync(); // Further selections keep edits unless copying is explicitly requested.
            Assert.Empty(picker.Error);
            Assert.Equal("0.25", project.Editor.ResultsParameterDefaults.Single(row => row.Key == "ModificationRate").Value.Text);
            picker.CopyEvolutionParameters = true;
            await picker.ApplyAsync();
            Assert.Empty(picker.Error);
            modification = project.Editor.ResultsParameterDefaults.Single(row => row.Key == "ModificationRate");
            Assert.Equal(other.Parameters.TryFindText("ModificationRate").Value, modification.Value.Text);
            modification.Value.Text = "0.25";
            foreach (var input in project.Editor.ToProjectSettings().setupDataTypes)
            {
                Assert.NotNull(input.sourceData);
                Assert.Equal(input.dataType.kind == "SorterPoolSet" ? expected.Snapshot.Id : expected.Tests.Id, input.sourceData.DataId);
            }
            workspace.AddRunCommand.Execute(null);
            var run = workspace.Selected!;
            if (preserveSweep)
            {
                var span = run.Editor!.ResultsParameters.Single(row => row.Key == "OrthoRate");
                span.AddValueCommand.Execute(null);
                span.Values[0].Text = "0.77";
            }
            run.Editor!.SnapshotInterval = "2"; run.Editor.SnapshotCount = "1";
            await workspace.SaveWorkspaceAsync(); Assert.Empty(workspace.Error);
            workspace.Selected = workspace.Roots[0].DescendantsAndSelf().Single(node => node.Id == run.Id);
            await workspace.GenerateRunParametersAsync(); Assert.Empty(workspace.Error);
            var branchPath = Assert.Single(workspace.SelectedExecution!.Files.Rows).Path;
            Assert.Equal(runExecutionStatus.Completed, RunParameterExecution.executeFile(branchPath, null!, TestContext.Current.CancellationToken).Status);
            var branch = RunParameterFiles.loadFile(branchPath);
            Assert.Equal("0.25", branch.Parameters.TryFindText("ModificationRate").Value);
            if (preserveSweep) Assert.Equal("0.77", branch.Parameters.TryFindText("OrthoRate").Value);
            var branchFolder = RunParameterFiles.projectFolder(Path.GetDirectoryName(branchPath)!);
            var initial = RunOutputFiles.loadSnapshot(branchFolder, branch, 0, TestContext.Current.CancellationToken);
            var original = RunOutputFiles.loadSnapshot(folder, other, 4, TestContext.Current.CancellationToken);
            Assert.Equal(0, initial.Generation);
            Assert.Equal(original.TestsId, initial.TestsId);
            Assert.Equal(original.Pools.SelectMany(pool => pool.Members).Select(member => member.Id), initial.Pools.SelectMany(pool => pool.Members).Select(member => member.Id));
            workspace.Cancel();
            workspace = new WorkspacePageViewModel(() => { }, _ => null, new WorkspaceFolderSettings(Path.Combine(temporary.FullName, "settings.txt")));
            var reloaded = workspace.Roots[0].DescendantsAndSelf().Single(node => node.Id == project.Id).Editor!.PoolSnapshotSource;
            RenderSnapshotEditor(reloaded, false); // Opening the editor resolves the saved generation automatically.
            Assert.Empty(reloaded.Error);
            Assert.Equal("Source generation: 4", reloaded.GenerationText);
            Assert.Contains(sourceProject.Name, reloaded.Hint);
            Assert.False(reloaded.CanEdit); Assert.False(reloaded.CanApply);
            Assert.Equal("0.25", workspace.Roots[0].DescendantsAndSelf().Single(node => node.Id == project.Id).Editor!
                .ToProjectSettings().resultsParameterDefaults.Single(value => value.keyName == "ModificationRate").value);
            foreach (var file in originalFiles) Assert.Equal(file.Value, SHA256.HashData(File.ReadAllBytes(file.Key)));
        }
        finally { workspace.Cancel(); }
    }

    [Theory]
    [InlineData("Standard(migrationInterval=37, migrationCount=3)")]
    [InlineData("Scan(dwellTime=17)")]
    [InlineData("Diffuse(gridDiffusionSeed=29)")]
    public async Task Source_evolution_defaults_copy_compound_mode_and_omit_snapshot_coordinates(string mode)
    {
        var workspace = await Generate(sgd: true, generations: 2, snapshotInterval: 2);
        try
        {
            var item = RunParameterFiles.loadFile(workspace.SelectedExecution!.Files.Rows[0].Path);
            var parameters = item.Parameters.WithBinding(ParameterBinding.fromText("ToroidalMode", parameterValueType.ToroidalMode, mode))
                .WithBinding(ParameterBinding.create(ParamKeys.generationCurrentKey, 2400))
                .WithBinding(ParameterBinding.create(ParamKeys.snapshotIntervalKey, 100));
            var source = new runParameters(item.Id, item.ProjectId, item.RunId, item.Results, parameters, item.SetupInputs,
                item.SetNumber, item.SetupSetNumber, item.SetupSuffixStages, item.ResultsSuffixStages, item.Reporting, item.Sgd);
            var copied = WorkspaceSnapshotDefaults.FromInvocation(source, ResultsFunctionNames.toroidalMsuf4SimpleSgd);
            Assert.Equal(mode, copied.Single(value => value.keyName == "ToroidalMode").value);
            Assert.DoesNotContain(copied, value => value.keyName is "GenerationCurrent" or "SnapshotInterval" or "DwellTime" or "GridDiffusionSeed" or "MigrationInterval" or "MigrationCount");
        }
        finally { workspace.Cancel(); }
    }

    private static void RenderSnapshotEditor(WorkspacePoolSnapshotSource source, bool editable)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            Window? window = null;
            try
            {
                var control = new WorkspacePoolSnapshotEditor { DataContext = source };
                window = new Window { Content = control, Width = 570, Height = 620, ShowInTaskbar = false };
                window.Show(); window.UpdateLayout();
                var timeout = System.Diagnostics.Stopwatch.StartNew();
                while (source.IsBusy && timeout.Elapsed < TimeSpan.FromSeconds(15))
                {
                    var frame = new DispatcherFrame();
                    var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(20) };
                    timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
                    timer.Start(); Dispatcher.PushFrame(frame);
                }
                Assert.False(source.IsBusy);
                window.UpdateLayout();
                Assert.Equal(source.GenerationText, ((TextBlock)control.FindName("SourceGenerationText")).Text);
                var project = (ComboBox)control.FindName("SnapshotProjectInput");
                Assert.False(Validation.GetHasError(project));
                Assert.Equal(source.SelectedProjectId, project.SelectedValue);
                var showDetails = editable && source.HasSnapshotProject;
                var input = (ComboBox)control.FindName("SnapshotGenerationInput");
                Assert.Equal(showDetails, input.IsVisible); Assert.Equal(editable, input.IsEnabled);
                var copy = (CheckBox)control.FindName("CopySourceEvolutionParametersInput");
                Assert.Equal(source.CopyEvolutionParameters, copy.IsChecked);
                Assert.Equal(showDetails, copy.IsVisible); Assert.Equal(editable, copy.IsEnabled);
                Assert.True(control.ActualWidth <= window.ActualWidth);
                var bitmap = new RenderTargetBitmap(570, 620, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(window);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var file = File.Create(Path.Combine(AppContext.BaseDirectory, $"source-generation-{(editable ? "editable" : "locked")}.png"));
                encoder.Save(file);
            }
            catch (Exception exception) { failure = exception; }
            finally { window?.Close(); Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
