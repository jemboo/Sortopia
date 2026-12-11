using System.IO;
using System.Security.Cryptography;
using Sortopia.Core.Serialization;
using Sortopia.Functions;
using Sortopia.Runs;
using Sortopia.Workspaces;
using Sortopia.Workspaces.Persistence;
using Sortopia.Workspaces.Serialization;
using Sortopia.WPF.Settings;
using Sortopia.WPF.ViewModels.Pages.Workspace;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed class WorkspaceClipboardTests : IDisposable
{
    private readonly DirectoryInfo temporary = Directory.CreateTempSubdirectory("Sortopia-workspace-clipboard-");
    private string Root => Path.Combine(temporary.FullName, "Workspace");
    private WorkspacePageViewModel Open() => new(() => { }, _ => null,
        new WorkspaceFolderSettings(Path.Combine(temporary.FullName, "settings.txt")), () => WorkspaceUnsavedChoice.Discard);
    private async Task<WorkspacePageViewModel> Create()
    {
        Directory.CreateDirectory(Root);
        new WorkspaceFolderSettings(Path.Combine(temporary.FullName, "settings.txt")).Save(Root);
        var page = Open();
        page.AddModuleCommand.Execute(null); page.Selected!.Name = "Module";
        page.Selected.Editor!.LoadModule(WorkspaceHierarchyTests.ModuleSettings());
        page.AddProjectCommand.Execute(null); page.Selected!.Name = "Project";
        page.AddRunCommand.Execute(null); page.Selected!.Name = "Run";
        page.Selected.Editor!.DescriptionOverride.IsOverridden = true;
        page.Selected.Editor.Description = "Original run";
        await page.SaveWorkspaceAsync(); Assert.Empty(page.OperationError);
        return page;
    }
    private static WorkspaceTreeNode Find(WorkspacePageViewModel page, WorkspaceEntityKind kind) => page.Roots[0].DescendantsAndSelf().First(node => node.Kind == kind);
    private static Dictionary<string, string> Files(string folder) => Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
        .ToDictionary(path => path, path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));

    [Theory]
    [InlineData(WorkspaceEntityKind.Module)]
    [InlineData(WorkspaceEntityKind.Project)]
    [InlineData(WorkspaceEntityKind.Run)]
    public async Task Copy_paste_creates_independent_definitions_without_copying_generated_files(WorkspaceEntityKind kind)
    {
        var page = await Create();
        var source = Find(page, kind);
        var parent = source.Parent!;
        var project = Find(page, WorkspaceEntityKind.Project);
        var generated = Directory.CreateDirectory(Path.Combine(project.GetFolderPath(Root), "results-for-copy-test")).FullName;
        File.WriteAllText(Path.Combine(generated, "checkpoint.bin"), "Original results");
        var before = Files(Root);
        var originalIds = source.DescendantsAndSelf().Select(node => node.Id).ToHashSet();
        page.Selected = source; page.CopyCommand.Execute(null);
        Assert.False(page.HasUnsavedChanges); Assert.False(page.HasCutItem);
        page.Selected = parent; Assert.True(page.PasteCommand.CanExecute(null), page.PasteHint);
        await page.PasteAsync(); Assert.Empty(page.OperationError);
        var copy = page.Selected!;
        Assert.Equal(source.Name + " copy", copy.Name);
        Assert.Equal(source.DescendantsAndSelf().Count(), copy.DescendantsAndSelf().Count());
        Assert.All(copy.DescendantsAndSelf(), node =>
        {
            Assert.DoesNotContain(node.Id, originalIds);
            Assert.False(node.HasGeneratedParameters); Assert.False(node.IsSealed);
            Assert.Null(node.SavedFolderPath); Assert.Null(node.PendingCopy);
        });
        Assert.Equal(before, Files(Root));
        Assert.Equal("Original run", copy.DescendantsAndSelf().Single(node => node.IsRun).Editor!.Description);
        await page.SaveWorkspaceAsync(); Assert.Empty(page.OperationError);
        var saved = WorkspaceFileStore.LoadWorkspace(Root).CreateEditDocument();
        var copiedRun = new WorkspaceDocumentIndex(saved).Runs.Single(entry => entry.Document.id == copy.DescendantsAndSelf().Single(node => node.IsRun).Id);
        Assert.Equal(copy.DescendantsAndSelf().Single(node => node.IsRun).Parent!.Id, copiedRun.Document.parentProjectId);
        if (!copy.IsRun) Assert.All(Directory.GetFiles(copy.GetFolderPath(Root), "*", SearchOption.AllDirectories), file => Assert.Equal(".msgpack", Path.GetExtension(file)));
        Assert.Equal("Original results", File.ReadAllText(Path.Combine(generated, "checkpoint.bin")));
        Assert.Contains(Open().Roots[0].DescendantsAndSelf(), node => node.Id == copy.Id);
    }

    [Fact]
    public async Task Clipboard_is_a_snapshot_and_can_be_pasted_again_after_saving()
    {
        var page = await Create();
        var run = Find(page, WorkspaceEntityKind.Run);
        page.Selected = run; page.CopyCommand.Execute(null);
        run.Editor!.Description = "Changed after copying";
        page.Selected = run.Parent; await page.PasteAsync();
        var firstId = page.Selected!.Id;
        Assert.Equal("Original run", page.Selected.Editor!.Description);
        page.Selected.Editor.Description = "Edited first copy";
        await page.SaveWorkspaceAsync(); Assert.Empty(page.OperationError);
        page.Selected = Find(page, WorkspaceEntityKind.Project); await page.PasteAsync();
        Assert.Equal("Run copy 2", page.Selected!.Name); Assert.NotEqual(firstId, page.Selected.Id);
        Assert.Equal("Original run", page.Selected.Editor!.Description);
        page.DiscardChangesCommand.Execute(null);
        Assert.DoesNotContain(page.Roots[0].DescendantsAndSelf(), node => node.Name == "Run copy 2");
    }

    [Fact]
    public async Task A_copied_run_can_belong_to_a_different_project_and_inherit_its_defaults()
    {
        var page = await Create();
        var run = Find(page, WorkspaceEntityKind.Run);
        page.Selected = Find(page, WorkspaceEntityKind.Module); page.AddProjectCommand.Execute(null);
        var destination = page.Selected!; destination.Name = "Destination";
        destination.Editor!.DescriptionOverride.IsOverridden = true; destination.Editor.Description = "Destination defaults";
        run.Editor!.DescriptionOverride.IsOverridden = false;
        page.Selected = run; page.CopyCommand.Execute(null);
        page.Selected = destination; await page.PasteAsync(); Assert.Empty(page.OperationError);
        Assert.NotEqual(run.Id, page.Selected!.Id); Assert.Equal("Run", page.Selected.Name);
        Assert.Equal("Destination defaults", page.Selected.Editor!.Description);
        await page.SaveWorkspaceAsync(); Assert.Empty(page.OperationError);
        var saved = WorkspaceFileStore.LoadWorkspace(Root).CreateEditDocument().Modules[0].Projects.Single(p => p.Definition.id == destination.Id);
        Assert.Equal(destination.Id, saved.Runs.Single().parentProjectId);
    }

    [Fact]
    public async Task Copied_sealed_projects_are_editable_and_keep_runs_and_query_settings()
    {
        var page = await Create();
        page.Selected = Find(page, WorkspaceEntityKind.Run);
        WorkspaceParameterSetsPreviewTests.AddSpan(page.Selected!, "ChannelCount", false, "8", "10");
        await page.SaveWorkspaceAsync(); Assert.Empty(page.OperationError);
        page.Selected = Find(page, WorkspaceEntityKind.Run);
        await page.GenerateRunParametersAsync(); Assert.Empty(page.OperationError);
        var source = page.Selected!.Parent!;
        Assert.True(source.IsSealed);
        var before = Files(source.GetFolderPath(Root));
        page.Selected = source; page.CopyCommand.Execute(null); page.Selected = source.Parent;
        await page.PasteAsync(); Assert.Empty(page.OperationError);
        var copy = page.Selected!;
        Assert.False(copy.IsSealed); Assert.True(copy.Editor!.CanEditQuerySelection);
        Assert.Equal(MessagePackSetup.serialize(source.Editor!.ToProjectSettings().resultsDataTypes), MessagePackSetup.serialize(copy.Editor.ToProjectSettings().resultsDataTypes));
        Assert.Equal(new[] { "8", "10" }, copy.Children.Single().Editor!.ResultsParameters.Single(span => span.Key == "ChannelCount").Values.Select(value => value.Text));
        Assert.Empty(copy.Editor.ResultsParameterDefaultsError);
        await page.SaveWorkspaceAsync(); Assert.Empty(page.OperationError);
        Assert.False(Directory.Exists(Path.Combine(copy.GetFolderPath(Root), "runParameters")));
        Assert.Equal(before, Files(source.GetFolderPath(Root)));
    }

    [Fact]
    public async Task Copying_and_cutting_replace_each_other_and_type_and_function_guards_remain()
    {
        var page = await Create();
        var module = Find(page, WorkspaceEntityKind.Module);
        page.Selected = module; page.CutCommand.Execute(null); Assert.True(module.IsCut);
        page.CopyCommand.Execute(null); Assert.False(module.IsCut); Assert.False(page.HasCutItem);
        page.Selected = Find(page, WorkspaceEntityKind.Project);
        Assert.False(page.PasteCommand.CanExecute(null)); Assert.Contains("cannot be placed", page.PasteHint);
        page.Selected = module;
        Assert.False(page.PasteCommand.CanExecute(null)); Assert.Contains("more than once", page.PasteHint);
        page.Selected = page.Roots[0]; Assert.True(page.PasteCommand.CanExecute(null));
        page.Selected = Find(page, WorkspaceEntityKind.Run); page.CutCommand.Execute(null);
        page.CancelCutCommand.Execute(null); page.Selected = page.Roots[0];
        Assert.False(page.PasteCommand.CanExecute(null)); Assert.False(page.CopyCommand.CanExecute(null));
    }

    [Fact]
    public async Task Copy_name_avoids_occupied_disk_paths_without_overwriting_them()
    {
        var page = await Create();
        var module = Find(page, WorkspaceEntityKind.Module);
        var occupied = Directory.CreateDirectory(Path.Combine(Root, "Module copy")).FullName;
        File.WriteAllText(Path.Combine(occupied, "keep.txt"), "Existing folder");
        page.Selected = module; page.CopyCommand.Execute(null); page.Selected = page.Roots[0];
        await page.PasteAsync(); Assert.Empty(page.OperationError);
        Assert.Equal("Module copy 2", page.Selected!.Name);
        await page.SaveWorkspaceAsync(); Assert.Empty(page.OperationError);
        Assert.Equal("Existing folder", File.ReadAllText(Path.Combine(occupied, "keep.txt")));
    }

    [Fact]
    public async Task Module_copy_remaps_internal_sources_and_preserves_external_source_ids()
    {
        var page = await Create();
        page.Selected = page.Roots[0]; page.AddBranchModuleCommand.Execute(null);
        var module = page.Selected!; module.Name = "Branch";
        module.Editor!.LoadModule(WorkspaceHierarchyTests.ModuleSettings(true));
        module.Editor.SetupFunctionName = SetupFunctionNames.poolSource;
        page.AddProjectCommand.Execute(null); var source = page.Selected!; source.Name = "Internal source";
        page.Selected = module; page.AddProjectCommand.Execute(null); var consumer = page.Selected!; consumer.Name = "Consumer";
        var externalId = Find(page, WorkspaceEntityKind.Project).Id;
        consumer.Editor!.LoadLocalSettings(new projectLocalSettingsDto
        {
            resultsDatabaseName = "Results", setupDatabaseName = "Setup",
            setupSources = [new() { dataType = new() { kind = "SortableTests", value = "" }, sourceProjectId = source.Id },
                new() { dataType = new() { kind = "SorterPoolSet", value = "" }, sourceProjectId = externalId }]
        });
        page.Selected = module; page.CopyCommand.Execute(null); page.Selected = page.Roots[0];
        await page.PasteAsync(); Assert.Empty(page.OperationError);
        var copy = page.Selected!;
        var copiedSources = copy.Children.Single(node => node.Name == "Consumer").Editor!.ToLocalSettings().setupSources;
        Assert.Equal(copy.Children.Single(node => node.Name == "Internal source").Id, copiedSources.Single(s => s.dataType.kind == "SortableTests").sourceProjectId);
        Assert.Equal(externalId, copiedSources.Single(s => s.dataType.kind == "SorterPoolSet").sourceProjectId);
        Assert.Equal(source.Id, consumer.Editor.ToLocalSettings().setupSources.Single(s => s.dataType.kind == "SortableTests").sourceProjectId);
    }

    [Fact]
    public async Task Run_copy_preserves_sgd_controls_typed_spans_and_reporting()
    {
        var page = await Create();
        Find(page, WorkspaceEntityKind.Module).Editor!.ResultsFunctionName = ResultsFunctionNames.toroidalMsuf4SimpleSgd;
        var run = Find(page, WorkspaceEntityKind.Run);
        run.Editor!.SnapshotInterval = "20"; run.Editor.SnapshotCount = "30"; run.Editor.TempSnapshotInterval = "5";
        WorkspaceParameterSetsPreviewTests.AddSpan(run, "ToroidalMode", false, "Scan(dwellTime=10)", "Diffuse(gridDiffusionSeed=0)");
        var before = run.Editor.ToRunInputs(run.Id, run.Name, run.Parent!.Id);
        page.Selected = run; page.CopyCommand.Execute(null); page.Selected = run.Parent;
        await page.PasteAsync(); Assert.Empty(page.OperationError);
        var after = page.Selected!.Editor!.ToRunInputs(page.Selected.Id, page.Selected.Name, page.Selected.Parent!.Id);
        Assert.Equal(before.sgd, after.sgd); Assert.Equal(before.reporting, after.reporting);
        Assert.Equal(MessagePackSetup.serialize(before.resultsParameterSpans), MessagePackSetup.serialize(after.resultsParameterSpans));
    }

    [Fact]
    public async Task Copied_programmatic_sealed_snapshot_does_not_restore_excluded_defaults()
    {
        var page = await Create();
        var project = Find(page, WorkspaceEntityKind.Project);
        var run = project.Children.Single();
        WorkspaceParameterSetsPreviewTests.AddSpan(run, "ChannelCount", false, "8", "10");
        var snapshot = project.Editor!.ToProjectSettings();
        project.ApplyProjectState(projectStateDto.NewSealed(snapshot, null));
        var copy = new WorkspaceCopySnapshot(project).CreateCopy();
        copy.Name = "Programmatic copy";
        project.Parent!.Children.Add(copy);
        Assert.False(copy.IsSealed);
        Assert.Empty(copy.Editor!.ResultsParameterDefaultsError);
        Assert.Contains("ChannelCount", copy.Editor.ToLocalSettings().excludedResultsDefaults);
        Assert.Equal(MessagePackSetup.serialize(snapshot.resultsDataTypes), MessagePackSetup.serialize(copy.Editor.ToProjectSettings().resultsDataTypes));
    }

    [Fact]
    public async Task Unfinished_values_are_copied_without_aliasing_and_can_be_saved_as_drafts()
    {
        var page = await Create();
        var project = Find(page, WorkspaceEntityKind.Project);
        project.Editor!.LoadLocalSettings(new projectLocalSettingsDto
        {
            resultsDatabaseName = "Results",
            resultsParameterDefaults = [RunExecutionTests.Binding("ChannelCount", "unfinished", parameterValueType.Integer)]
        });
        page.Selected = project; page.CopyCommand.Execute(null); page.Selected = project.Parent;
        await page.PasteAsync(); Assert.Empty(page.OperationError);
        var copy = page.Selected!;
        Assert.Equal("unfinished", copy.Editor!.ResultsParameterDefaults.Single().Value.Text);
        copy.Editor.ResultsParameterDefaults.Single().Value.Text = "16";
        Assert.Equal("unfinished", project.Editor.ResultsParameterDefaults.Single().Value.Text);
        await page.SaveWorkspaceAsync(); Assert.Empty(page.OperationError);
        var reopened = Open();
        Assert.Equal("16", reopened.Roots[0].DescendantsAndSelf().Single(n => n.Id == copy.Id).Editor!.ResultsParameterDefaults.Single().Value.Text);
    }

    public void Dispose() => temporary.Delete(true);
}
