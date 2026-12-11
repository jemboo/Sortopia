using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Sortopia.Core.Serialization;
using Sortopia.FileDb;
using Sortopia.Functions;
using Sortopia.Runs;
using Sortopia.WPF.Settings;
using Sortopia.WPF.ViewModels.Pages.Workspace;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed partial class ResultsExecutionSetupQueriesTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Source_generation_defaults_and_sweeps_survive_reopening_and_select_exact_inputs(bool sweep, bool inherited = false)
    {
        var workspace = await Generate(sgd: true, generations: 4, snapshotInterval: 2);
        try
        {
            var token = TestContext.Current.CancellationToken;
            var sourcePath = workspace.SelectedExecution!.Files.Rows[0].Path;
            Assert.Equal(runExecutionStatus.Completed, RunParameterExecution.executeFile(sourcePath, null!, token).Status);
            var source = RunParameterFiles.loadFile(sourcePath);
            var sourceFolder = RunParameterFiles.projectFolder(Path.GetDirectoryName(sourcePath)!);
            var originalFiles = Directory.GetFiles(sourceFolder, "*", SearchOption.AllDirectories)
                .ToDictionary(path => path, path => SHA256.HashData(File.ReadAllBytes(path)));
            var snapshots = new[] { 2, 4 }.ToDictionary(generation =>
                SnapshotBranch.readWorkItem(RunOutputFiles.snapshotPath(sourceFolder, source, generation), source.Id, token).Snapshot.Id, generation => generation);
            Assert.True(await workspace.BranchFromSnapshotAsync(RunOutputFiles.snapshotPath(sourceFolder, source, 2), source.RunId));
            var project = workspace.Selected!;
            var editor = project.Editor!;
            Assert.Equal("2", editor.SetupParameterDefaults.Single(row => row.Key == "SourceGeneration").Value.Text);
            if (inherited)
            {
                var module = project.Parent!.Editor!;
                var defaults = module.ToModuleOverrides();
                defaults.setupSources = editor.ToLocalSettings().setupSources;
                defaults.setupParameterDefaults = editor.ToProjectSettings().setupParameterDefaults;
                module.LoadModuleOverrides(defaults);
                editor.SetupParameterDefaultsOverride.IsOverridden = false;
                Assert.Equal("2", editor.ToProjectSettings().setupParameterDefaults.Single(row => row.keyName == "SourceGeneration").value);
            }
            editor.ResultsParameterDefaults.Single(row => row.Key == "ModificationRate").Value.Text = "0.25";
            var run = project.Children.Single();
            if (sweep)
            {
                editor.SetupQueryOutputs.Single(output => output.Kind == "SorterPoolSet").FixedParameters
                    .Single(row => row.Key == "SourceGeneration").UseAsQueryKeyCommand.Execute(null);
                var span = Assert.Single(run.Editor!.SetupParameters);
                Assert.Equal("SourceGeneration", span.Key);
                foreach (var generation in new[] { "2", "4" })
                {
                    span.AddValueCommand.Execute(null);
                    span.Values[^1].Text = generation;
                }
                // Selecting the source again must keep the generation sweep and edited evolution defaults.
                await editor.PoolSnapshotSource.LoadAsync();
                await editor.PoolSnapshotSource.ApplyAsync();
                Assert.Empty(editor.PoolSnapshotSource.Error);
                Assert.Equal(new[] { "2", "4" }, Assert.Single(run.Editor.SetupParameters).Values.Select(value => value.Text));
            }
            else
                (inherited ? project.Parent!.Editor! : editor).SetupParameterDefaults.Single(row => row.Key == "SourceGeneration").Value.Text = "4";
            Assert.Equal("0.25", editor.ResultsParameterDefaults.Single(row => row.Key == "ModificationRate").Value.Text);
            Assert.Empty(editor.ToProjectSettings().setupDataTypes.Single(row => row.dataType.kind == "SortableTests").queryParameterKeys);
            run.Editor!.SnapshotInterval = "2"; run.Editor.SnapshotCount = "1";
            await workspace.SaveWorkspaceAsync(); Assert.Empty(workspace.Error);
            workspace.Cancel();
            workspace = new WorkspacePageViewModel(() => { }, _ => null, new WorkspaceFolderSettings(Path.Combine(temporary.FullName, "settings.txt")));
            var reloaded = workspace.Roots[0].DescendantsAndSelf().Single(node => node.Id == project.Id).Editor!;
            workspace.Selected = workspace.Roots[0].DescendantsAndSelf().Single(node => node.Id == run.Id);
            Assert.Equal(sweep ? "Source generations: [2; 4]" : "Source generation: 4", workspace.Selected.Editor!.PoolSnapshotSource.GenerationText);
            if (sweep)
                Assert.Equal(new[] { "2", "4" }, Assert.Single(workspace.Selected.Editor.SetupParameters).Values.Select(value => value.Text));
            else
                Assert.Equal("4", reloaded.ToProjectSettings().setupParameterDefaults.Single(row => row.keyName == "SourceGeneration").value);
            await workspace.GenerateRunParametersAsync(); Assert.Empty(workspace.Error);
            var paths = workspace.SelectedExecution!.Files.Rows.Select(row => row.Path).ToArray();
            Assert.Equal(sweep ? 2 : 1, paths.Length);
            var generations = new List<int>();
            var testsIds = new HashSet<Guid>();
            foreach (var path in paths)
            {
                var item = RunParameterFiles.loadFile(path);
                Assert.Equal("0.25", item.Parameters.TryFindText("ModificationRate").Value);
                Assert.Null(item.Parameters.TryFindText("SourceGeneration")); // This is a setup parameter only.
                var folder = RunParameterFiles.projectFolder(Path.GetDirectoryName(path)!);
                var pools = item.SetupInputs.Single(input => input.DataType.IsSorterPoolSet);
                using var metadata = JsonDocument.Parse(FileInspection.inspectData(new SortopiaFileDb(folder, item.ProjectId).GetPath(pools), token).Json);
                var dependency = Assert.Single(metadata.RootElement.GetProperty("First100Dependencies").EnumerateArray());
                var generation = snapshots[dependency.GetProperty("DataId").GetGuid()];
                generations.Add(generation);
                testsIds.Add(item.SetupInputs.Single(input => input.DataType.IsSortableTests).Id);
                Assert.Equal(runExecutionStatus.Completed, RunParameterExecution.executeFile(path, null!, token).Status);
                var initial = RunOutputFiles.loadSnapshot(folder, item, 0, token);
                var original = RunOutputFiles.loadSnapshot(sourceFolder, source, generation, token);
                Assert.Equal(0, initial.Generation);
                Assert.Equal(original.TestsId, initial.TestsId);
                Assert.Equal(original.Pools.SelectMany(pool => pool.Members).Select(member => member.Id),
                    initial.Pools.SelectMany(pool => pool.Members).Select(member => member.Id));
            }
            Assert.Single(testsIds);
            Assert.Equal(sweep ? new[] { 2, 4 } : [4], generations.Order());
            foreach (var file in originalFiles) Assert.Equal(file.Value, SHA256.HashData(File.ReadAllBytes(file.Key)));
        }
        finally { workspace.Cancel(); }
    }
}
