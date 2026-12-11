using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Sortopia.Core.Serialization;
using Microsoft.FSharp.Core;
using Sortopia.FileDb;
using Sortopia.Functions;
using Sortopia.WPF.ViewModels.Pages.FileInspector;
using Sortopia.WPF.ViewModels.Pages.Workspace;
using Sortopia.WPF.Settings;
using Sortopia.Workspaces.Serialization;
using Sortopia.Workspaces.Persistence;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed partial class ResultsExecutionSetupQueriesTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Saving_branch_reporting_preserves_snapshot_controls_on_older_generated_runs(bool hasReporting)
    {
        var workspace = await Generate(sgd: true, generations: 2, snapshotInterval: 2);
        var sourceRunId = workspace.Selected!.Id;
        var row = workspace.SelectedExecution!.Files.Rows[0];
        Assert.Equal(runExecutionStatus.Completed, RunParameterExecution.executeFile(row.Path, null!, TestContext.Current.CancellationToken).Status);
        var item = RunParameterFiles.loadFile(row.Path);
        var folder = RunParameterFiles.projectFolder(Path.GetDirectoryName(row.Path)!);
        var path = RunOutputFiles.snapshotPath(folder, item, 2);
        workspace.Cancel();
        // An older sealed function remains readable, while new branches use the installed version.
        var projectPath = WorkspaceDefinitionFiles.Require(folder, "project");
        var definition = MessagePackSetup.deserialize<projectDefinitionDto>(File.ReadAllBytes(projectPath));
        definition.configuration.resultsFunctionVersion = "0";
        File.WriteAllBytes(projectPath, MessagePackSetup.serialize(definition));
        var runPath = Path.Combine(folder, "runs", sourceRunId + ".msgpack");
        if (!hasReporting)
        {
            var run = MessagePackSetup.deserialize<runDto>(File.ReadAllBytes(runPath));
            run.reporting = null;
            File.WriteAllBytes(runPath, MessagePackSetup.serialize(run));
        }
        var originalFiles = Directory.GetFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(file => file, File.ReadAllBytes);
        var settings = new WorkspaceFolderSettings(Path.Combine(temporary.FullName, "settings.txt"));
        workspace = new WorkspacePageViewModel(() => { }, _ => null, settings);
        try
        {
            Assert.True(await workspace.BranchFromSnapshotAsync(path, item.RunId));
            var branch = workspace.Selected!.Children.Single();
            workspace.Selected = branch;
            Assert.True(branch.Editor!.CanEditSnapshotInterval);
            branch.Editor.SnapshotInterval = "5";
            branch.Editor.SnapshotCount = "3";
            branch.Editor.SummaryReporting.Interval = "2";
            Assert.Empty(branch.Editor.ReportingError);
            await workspace.SaveWorkspaceAsync();
            Assert.Empty(workspace.OperationError);
            var reloaded = new WorkspaceDocumentIndex(WorkspaceFileStore.LoadWorkspace(workspace.WorkspaceFolder).CreateEditDocument()).TryFindRun(branch.Id).Value;
            Assert.False(reloaded.Parent.Document.Definition.isSealed);
            Assert.Equal(5, reloaded.Document.sgd.Value.SnapshotInterval);
            Assert.Equal(3, reloaded.Document.sgd.Value.SnapshotCount);
            Assert.Equal("Constant(2)", reloaded.Document.reporting.Value.SummarySchedule);
            foreach (var original in originalFiles) Assert.Equal(original.Value, File.ReadAllBytes(original.Key));
        }
        finally { workspace.Cancel(); }
    }

    [Fact]
    public async Task Copying_a_module_keeps_exact_snapshot_sources_on_the_original_producer()
    {
        var workspace = await Generate(sgd: true, generations: 2, snapshotInterval: 2);
        try
        {
            var producer = workspace.Selected!.Parent!;
            var producerModule = producer.Parent!;
            var row = workspace.SelectedExecution!.Files.Rows[0];
            Assert.Equal(runExecutionStatus.Completed, RunParameterExecution.executeFile(row.Path, null!, TestContext.Current.CancellationToken).Status);
            var item = RunParameterFiles.loadFile(row.Path);
            var path = RunOutputFiles.snapshotPath(RunParameterFiles.projectFolder(Path.GetDirectoryName(row.Path)!), item, 2);
            Assert.True(await workspace.BranchFromSnapshotAsync(path, item.RunId));
            var branch = workspace.Selected!;
            var branchModule = branch.Parent!;
            workspace.Selected = workspace.Roots[0];
            workspace.AddBranchModuleCommand.Execute(null);
            var container = workspace.Selected!;
            workspace.Roots[0].Children.Remove(branchModule);
            producerModule.MarkMoved();
            workspace.Roots[0].Children.Remove(producerModule);
            container.Children.Add(producerModule);
            container.Children.Add(branchModule);
            await workspace.SaveWorkspaceAsync(); Assert.True(workspace.Error.Length == 0, workspace.Error);
            workspace.Selected = workspace.Roots[0].Children.Single(node => node.Id == container.Id);
            workspace.CopyCommand.Execute(null);
            workspace.Selected = workspace.Roots[0];
            await workspace.PasteAsync(); Assert.Empty(workspace.OperationError);
            var copy = workspace.Selected!;
            var copiedBranch = copy.DescendantsAndSelf().Single(node => node.IsProject && node.Name == branch.Name);
            foreach (var input in copiedBranch.Editor!.ToProjectSettings().setupDataTypes)
            {
                Assert.Equal(producer.Id, input.sourceProjectId);
                Assert.NotNull(input.sourceData);
            }
            var copiedRunId = copiedBranch.Children.Single().Id;
            await workspace.SaveWorkspaceAsync(); Assert.Empty(workspace.Error);
            workspace.Selected = workspace.Roots[0].DescendantsAndSelf().Single(node => node.Id == copiedRunId);
            await workspace.GenerateRunParametersAsync(); Assert.Empty(workspace.Error);
            Assert.Single(workspace.SelectedExecution!.Files.Rows);
        }
        finally { workspace.Cancel(); }
    }

    [Fact]
    public async Task Branch_action_pins_the_displayed_snapshot_and_tests_and_saves_editable_evolution_parameters()
    {
        var workspace = await Generate(sgd: true, generations: 4, snapshotInterval: 2, tempSnapshotInterval: 1);
        try
        {
            var sourceRun = workspace.Selected!;
            var row = workspace.SelectedExecution!.Files.Rows[0];
            Assert.Equal(runExecutionStatus.Completed, RunParameterExecution.executeFile(row.Path, null!, TestContext.Current.CancellationToken).Status);
            var item = RunParameterFiles.loadFile(row.Path);
            var folder = RunParameterFiles.projectFolder(Path.GetDirectoryName(row.Path)!);
            var path = RunOutputFiles.snapshotPath(folder, item, 2);
            var original = RunOutputFiles.loadSnapshot(folder, item, 2, TestContext.Current.CancellationToken);
            var files = Directory.GetFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(file => file, file => SHA256.HashData(File.ReadAllBytes(file)));
            var branchSource = SnapshotBranch.read(path, FSharpOption<Guid>.Some(item.RunId), TestContext.Current.CancellationToken);

            Assert.True(await workspace.BranchFromSnapshotAsync(path, item.RunId));
            var project = workspace.Selected!;
            Assert.True(project.IsProject);
            Assert.False(project.IsSealed);
            Assert.NotEqual(sourceRun.Parent!.Id, project.Id);
            Assert.Equal(SetupFunctionNames.poolSource, project.Editor!.SetupFunctionName);
            Assert.Equal(ResultsFunctionNames.fromPoolsMsuf4SimpleSgd, project.Editor.ResultsFunctionName);
            Assert.Equal("2", Assert.Single(project.Editor.SetupParameterDefaults).Value.Text);
            Assert.Equal("SourceGeneration", Assert.Single(project.Editor.SetupParameterDefaults).Key);
            var mutation = project.Editor.ResultsParameterDefaults.Single(value => value.Key == "ModificationRate");
            mutation.Value.Text = "0.25";
            Assert.Empty(mutation.Value.Error);
            await workspace.SaveWorkspaceAsync(); Assert.Empty(workspace.Error);
            var runId = project.Children.Single().Id;
            workspace.Selected = workspace.Roots.SelectMany(root => root.DescendantsAndSelf()).Single(node => node.Id == runId);
            await workspace.GenerateRunParametersAsync(); Assert.Empty(workspace.Error);
            var branchRow = Assert.Single(workspace.SelectedExecution!.Files.Rows);
            var branch = RunParameterFiles.loadFile(branchRow.Path);
            Assert.Equal("0.25", branch.Parameters.TryFindText("ModificationRate").Value);
            var branchFolder = RunParameterFiles.projectFolder(Path.GetDirectoryName(branchRow.Path)!);
            Assert.False(Directory.Exists(Path.Combine(branchFolder, "data", "results")));
            foreach (var reference in branch.SetupInputs)
            {
                using var header = JsonDocument.Parse(FileInspection.inspectData(new SortopiaFileDb(branchFolder, branch.ProjectId).GetPath(reference), TestContext.Current.CancellationToken).Json);
                var dependency = Assert.Single(header.RootElement.GetProperty("First100Dependencies").EnumerateArray());
                Assert.Equal(reference.DataType.IsSorterPoolSet ? branchSource.Snapshot.Id : branchSource.Tests.Id, dependency.GetProperty("DataId").GetGuid());
            }
            Assert.Equal(runExecutionStatus.Completed, RunParameterExecution.executeFile(branchRow.Path, null!, TestContext.Current.CancellationToken).Status);
            var initial = RunOutputFiles.loadSnapshot(branchFolder, branch, 0, TestContext.Current.CancellationToken);
            Assert.Equal(0, initial.Generation);
            Assert.Equal(original.TestsId, initial.TestsId);
            Assert.Equal(original.Pools.SelectMany(pool => pool.Members).Select(member => member.Id), initial.Pools.SelectMany(pool => pool.Members).Select(member => member.Id));
            Assert.All(initial.Pools.SelectMany(pool => pool.Members), member => Assert.Equal(0, member.Birthday));
            foreach (var file in files) Assert.Equal(file.Value, SHA256.HashData(File.ReadAllBytes(file.Key)));
        }
        finally { workspace.Cancel(); }
    }
}

public sealed partial class ToroidalLatticeTests
{
    [Fact]
    public void Branch_command_uses_the_selected_permanent_generation_and_rejects_summary_only_generations() => GridDispatcher(async () =>
    {
        var fixture = NetworkFixture();
        var selected = new List<string>();
        using var model = new FileInspectorPageViewModel(() => { }, _ => null, branchSnapshot: (path, _) => { selected.Add(path); return Task.CompletedTask; });
        await model.OpenFileAsync(Path.GetDirectoryName(fixture.SummaryPath)!, fixture.SummaryPath);
        Assert.Empty(model.Error);
        model.Lattice!.SelectedGeneration = 2;
        Assert.True(model.BranchFromSnapshotCommand.CanExecute(null));
        await model.BranchFromSnapshotAsync();
        Assert.Equal(fixture.Snapshots[2], Assert.Single(selected));
        model.Lattice.SelectedGeneration = 3;
        Assert.False(model.BranchFromSnapshotCommand.CanExecute(null));
        await model.BranchFromSnapshotAsync();
        Assert.Single(selected);
        Assert.Contains("saved permanent snapshot", model.BranchSnapshotHint);
    });
}
