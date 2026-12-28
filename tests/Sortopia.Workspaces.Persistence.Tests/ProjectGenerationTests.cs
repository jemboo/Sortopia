using Sortopia.Core.Serialization;
using Sortopia.FileDb;
using Sortopia.Functions;
using Sortopia.Workspaces.Serialization;
using Xunit;

namespace Sortopia.Workspaces.Persistence.Tests;

public sealed class ProjectGenerationTests : IDisposable
{
    private readonly DirectoryInfo temporary = Directory.CreateTempSubdirectory("Sortopia-project-generation-");
    private string Root => Path.Combine(temporary.FullName, "Workspace");
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static WorkspaceDocument Clone(WorkspaceDocument value) => MessagePackSetup.deserialize<WorkspaceDocument>(MessagePackSetup.serialize(value));
    private SavedWorkspace Create(bool branch = false)
    {
        var saved = WorkspaceFileStore.CreateDocument(Root, WorkspacePersistenceTests.Sample(branch), Token).Workspace;
        return WorkspaceFileStore.ResumeProjectEditing(saved, saved.CreateEditDocument().Modules[0].Projects[0].Definition.id, Token).Workspace;
    }
    private string ProjectFolder => Path.Combine(Root, "sorting", "search");

    [Fact]
    public void Add_module_saves_published_results_and_elapsed_time_while_execution_continues()
    {
        var original = Create();
        var project = original.CreateEditDocument().Modules[0].Projects[0];
        var run = project.Runs.Single();
        var generated = WorkspaceRunGeneration.generate(original, run.id, null!, Token);
        Assert.Equal(runExecutionStatus.Completed, generated.Report.Execution.Status);
        var files = Path.Combine(ProjectFolder, "runParameters");
        var jobs = RunParameterFiles.listWorkItems(files, Token);
        Assert.Equal(2, jobs.Length);
        void Execute(int i) => Assert.Equal(runExecutionStatus.Completed, RunParameterExecution.executeFile(
            Path.Combine(files, jobs[i].Id + ".msgpack"), null!, Token).Status);
        Execute(0);
        var destination = Path.Combine(temporary.FullName, "Target");
        var module = Path.Combine(destination, "sorting");
        var import = WorkspaceImport.PrepareModule(destination, Path.Combine(Root, "sorting"), module, Token);
        Assert.False(Directory.Exists(destination));
        Execute(1);
        using var timer = RunExecutionTiming.start(ProjectFolder, jobs[0]);
        WorkspaceFileStore.CreateDocument(destination, WorkspaceFixtures.Workspace(Guid.NewGuid(), "Target", "Target", [import.Definition]), Token, [import.Copy]);

        var folder = Path.Combine(module, "search");
        var imported = RunParameterFiles.listWorkItems(Path.Combine(folder, "runParameters"), Token);
        Assert.Equal(jobs.Select(item => item.Id).Order(), imported.Select(item => item.Id).Order());
        Assert.All(imported, job =>
        {
            Assert.Equal(outputState.Complete, RunOutputFiles.inspect(folder, job, Token).State);
            Assert.NotNull(RunExecutionTiming.tryRead(folder, job));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Transferred_parameter_files_still_belong_to_the_imported_run(bool wholeModule)
    {
        var original = Create();
        var project = original.CreateEditDocument().Modules[0].Projects[0];
        var run = project.Runs[0];
        var generated = WorkspaceRunGeneration.generate(original, run.id, null!, Token);
        Assert.Equal(runExecutionStatus.Completed, generated.Report.Execution.Status);
        var destination = Path.Combine(temporary.FullName, "Target");
        var module = generated.Workspace.CreateEditDocument().Modules[0];
        var folder = Path.Combine(destination, "sorting");
        WorkspaceFolderCopy copy;
        if (wholeModule)
        {
            var import = WorkspaceImport.PrepareModule(destination, Path.Combine(Root, "sorting"), folder, Token);
            module = import.Definition;
            copy = import.Copy;
        }
        else
        {
            var import = WorkspaceImport.PrepareProject(destination, ProjectFolder, Path.Combine(folder, "search"), Token);
            module = WorkspaceDocumentModule.withModuleChildren(module, [], [import.Definition]);
            copy = import.Copy;
        }
        WorkspaceFileStore.CreateDocument(destination, WorkspaceFixtures.Workspace(Guid.NewGuid(), "Target", "Target", [module]), Token, [copy]);
        var reopened = WorkspaceFileStore.LoadWorkspace(destination);
        Assert.Equal(project.Definition.id, reopened.ResolveRun(run.id).Run.ParentProjectId);
        var items = RunParameterFiles.listWorkItems(Path.Combine(folder, "search", "runParameters"), Token);
        Assert.NotEmpty(items);
        Assert.All(items, item =>
        {
            Assert.Equal(project.Definition.id, item.ProjectId);
            Assert.Equal(run.id, item.RunId);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Generation_seals_only_after_validation_and_keeps_incomplete_sibling_inputs(bool branch)
    {
        var saved = Create(branch);
        var selected = saved.CreateEditDocument().Modules[0].Projects[0].Runs[0];
        var sibling = MessagePackSetup.deserialize<runDto>(MessagePackSetup.serialize(selected));
        sibling.id = Guid.NewGuid(); sibling.runName = "Unfinished"; sibling.resultsParameterSpans[0].values = ["unfinished"];
        var p = saved.CreateEditDocument().Modules[0].Projects[0];
        var edit = new WorkspaceDocument(saved.CreateEditDocument().Definition, [new ModuleDocument(saved.CreateEditDocument().Modules[0].Definition, [], [new ProjectDocument(p.Definition, [selected, sibling])])]);
        saved = WorkspaceFileStore.SaveDocument(edit, saved, Token).Workspace;
        Assert.False(saved.CreateEditDocument().Modules[0].Projects[0].Definition.isSealed);
        var generated = WorkspaceRunGeneration.generate(saved, selected.id, null!, Token);
        Assert.Equal(runExecutionStatus.Completed, generated.Report.Execution.Status);
        Assert.NotEmpty(generated.Report.WorkItemIds);
        var restored = WorkspaceFileStore.LoadWorkspace(Root).CreateEditDocument().Modules[0].Projects[0];
        Assert.True(restored.Definition.isSealed); Assert.Equal(2, restored.Runs.Length);
        Assert.Equal("unfinished", restored.Runs[1].resultsParameterSpans[0].values[0]);
        Assert.Contains("generated", WorkspaceFileStore.ResumeProjectEditingReason(generated.Workspace, restored.Definition.id));
        Assert.Throws<InvalidOperationException>(() => WorkspaceFileStore.ResumeProjectEditing(generated.Workspace, restored.Definition.id, Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Validation_or_cancellation_before_writes_does_not_seal(bool cancel)
    {
        var saved = Create();
        var selected = saved.CreateEditDocument().Modules[0].Projects[0].Runs[0];
        if (!cancel)
        {
            var edit = Clone(saved.CreateEditDocument()); edit.Modules[0].Projects[0].Runs[0].resultsParameterSpans[0].values = ["unfinished"];
            saved = WorkspaceFileStore.SaveDocument(edit, saved, Token).Workspace;
        }
        var before = File.ReadAllBytes(WorkspaceDefinitionFiles.Require(ProjectFolder, "project"));
        using var cancellation = new CancellationTokenSource(); if (cancel) cancellation.Cancel();
        try
        {
            var result = WorkspaceRunGeneration.generate(saved, selected.id, null!, cancellation.Token);
            Assert.NotEqual(runExecutionStatus.Completed, result.Report.Execution.Status);
        }
        catch (ArgumentException) when (!cancel) { }
        Assert.False(WorkspaceFileStore.LoadWorkspace(Root).CreateEditDocument().Modules[0].Projects[0].Definition.isSealed);
        Assert.Equal(before, File.ReadAllBytes(WorkspaceDefinitionFiles.Require(ProjectFolder, "project")));
        Assert.False(Directory.Exists(Path.Combine(ProjectFolder, "runParameters")));
        Assert.False(Directory.Exists(Path.Combine(ProjectFolder, "data")));
    }

    [Fact]
    public void Failed_sealing_write_generates_no_artifacts_and_can_be_retried()
    {
        var saved = Create(); var id = saved.CreateEditDocument().Modules[0].Projects[0].Runs[0].id;
        using (var locked = new FileStream(WorkspaceDefinitionFiles.Require(ProjectFolder, "project"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var result = WorkspaceRunGeneration.generate(saved, id, null!, Token);
            Assert.Equal(runExecutionStatus.Failed, result.Report.Execution.Status);
            Assert.False(result.Workspace.CreateEditDocument().Modules[0].Projects[0].Definition.isSealed);
            Assert.False(Directory.Exists(Path.Combine(ProjectFolder, "runParameters")));
        }
        Assert.Equal(runExecutionStatus.Completed, WorkspaceRunGeneration.generate(saved, id, null!, Token).Report.Execution.Status);
    }

    [Theory]
    [InlineData("runParameters/test.msgpack")]
    public void Existing_generated_files_prevent_resume_even_if_unreadable(string relative)
    {
        var saved = WorkspaceFileStore.CreateDocument(Root, WorkspacePersistenceTests.Sample(), Token).Workspace;
        var path = Path.Combine(ProjectFolder, relative); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, "unknown");
        Assert.Throws<InvalidOperationException>(() => WorkspaceFileStore.ResumeProjectEditing(saved, saved.CreateEditDocument().Modules[0].Projects[0].Definition.id, Token));
        Assert.True(WorkspaceFileStore.LoadWorkspace(Root).CreateEditDocument().Modules[0].Projects[0].Definition.isSealed);
    }

    [Fact]
    public void A_source_without_run_parameter_files_can_resume_and_discards_its_data_cache()
    {
        var document = WorkspacePersistenceTests.Sample();
        var source = document.Modules[0].Projects[0];
        var consumer = WorkspacePersistenceTests.Sample(true).Modules[0];
        consumer.Definition.moduleName = "consumer";
        consumer.Projects[0].Definition.configuration.setupDataTypes[0].sourceProjectId = source.Definition.id;
        document = new(document.Definition, [document.Modules[0], consumer]);
        var saved = WorkspaceFileStore.CreateDocument(Root, document, Token).Workspace;
        var data = Directory.CreateDirectory(Path.Combine(ProjectFolder, "data", "results")).FullName;
        File.WriteAllText(Path.Combine(data, "stale.msgpack"), "invalid without run parameters");
        Assert.Empty(WorkspaceFileStore.ResumeProjectEditingReason(saved, source.Definition.id));
        var resumed = WorkspaceFileStore.ResumeProjectEditing(saved, source.Definition.id, Token).Workspace;
        Assert.False(resumed.CreateEditDocument().Modules[0].Projects[0].Definition.isSealed);
        Assert.False(Directory.Exists(data));
    }

    [Fact]
    public void Resuming_recaptures_current_module_functions_instead_of_the_old_sealed_function()
    {
        var saved = WorkspaceFileStore.CreateDocument(Root, WorkspacePersistenceTests.Sample(), Token).Workspace;
        var edit = Clone(saved.CreateEditDocument());
        edit.Modules[0].Definition.localOverrides.resultsFunctionName = ResultsFunctionNames.mergeSortableTests;
        saved = WorkspaceFileStore.SaveDocument(edit, saved, Token).Workspace;
        var resumed = WorkspaceFileStore.ResumeProjectEditing(saved, saved.CreateEditDocument().Modules[0].Projects[0].Definition.id, Token).Workspace;
        Assert.Equal(ResultsFunctionNames.mergeSortableTests, resumed.CreateEditDocument().Modules[0].Projects[0].Definition.inheritedDefaults.resultsFunctionName);
    }
    public void Dispose() => temporary.Delete(true);
}
