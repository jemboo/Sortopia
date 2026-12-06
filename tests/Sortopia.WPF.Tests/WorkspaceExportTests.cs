using Sortopia.Workspaces.Serialization;
using System.IO;
using Sortopia.Workspaces;
using Sortopia.Workspaces.Persistence;
using Sortopia.WPF.Settings;
using Sortopia.WPF.ViewModels.Pages.Workspace;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed class WorkspaceExportTests : IDisposable
{
    private readonly DirectoryInfo temporary = Directory.CreateTempSubdirectory("Sortopia-workspace-export-ui-");
    private string Root => Path.Combine(temporary.FullName, "Workspace");
    private string Destination => Path.Combine(temporary.FullName, "Export");
    private WorkspaceFolderSettings Settings => new(Path.Combine(temporary.FullName, "settings.txt"));

    private void CreateWorkspace()
    {
        WorkspaceFileStore.CreateDocument(Root, WorkspaceFixtures.Workspace(Guid.NewGuid(), "Research", "Workspace", []), TestContext.Current.CancellationToken);
        Directory.CreateDirectory(Destination);
        Settings.Save(Root);
    }

    [Fact]
    public async Task Export_preserves_current_workspace_and_handles_cancel_and_failure()
    {
        CreateWorkspace();
        string? selection = Destination;
        var page = new WorkspacePageViewModel(() => { }, _ => throw new Exception("Wrong picker"), Settings,
            pickExportFolder: _ => selection);
        var selected = page.Selected;
        Assert.True(page.ExportWorkspaceCommand.CanExecute(null));
        await page.ExportWorkspaceAsync();
        Assert.Empty(page.OperationError);
        Assert.Contains(Destination, page.Status);
        Assert.Equal("Research", WorkspaceFileStore.LoadWorkspace(Destination).CreateEditDocument().Definition.workspaceName);
        Assert.Equal(Root, page.WorkspaceFolder);
        Assert.Equal(Root, Settings.Load());
        Assert.Same(selected, page.Selected);
        Assert.False(page.HasUnsavedChanges);
        Assert.False(page.IsBusy);
        Assert.True(page.CanEdit);
        Assert.True(page.ExportWorkspaceCommand.CanExecute(null));
        Assert.False(page.CancelCommand.CanExecute(null));
        var status = page.Status;
        selection = null;
        await page.ExportWorkspaceAsync();
        Assert.Equal(status, page.Status);
        selection = Destination;
        await page.ExportWorkspaceAsync();
        Assert.Contains("empty", page.OperationError);
        Assert.Equal("Workspace export failed.", page.Status);
        Assert.False(page.IsBusy);
        Assert.True(page.CanEdit);
        Assert.False(page.CancelCommand.CanExecute(null));
        Assert.True(page.ExportWorkspaceCommand.CanExecute(null));
        Assert.Equal("Research", WorkspaceFileStore.LoadWorkspace(Destination).CreateEditDocument().Definition.workspaceName);
    }

    [Fact]
    public async Task Export_does_not_reload_or_rescan_the_open_workspace()
    {
        CreateWorkspace();
        var definition = WorkspaceDefinitionFiles.Require(Root, "workspace");
        byte[] bytes = [0xc1, 0xff, 0x00];
        var page = new WorkspacePageViewModel(() => { }, _ => null, Settings, pickExportFolder: _ =>
        {
            // The loaded editor stays usable even if the exported bytes are not decodable.
            File.WriteAllBytes(definition, bytes);
            return Destination;
        });
        var selected = page.Selected;
        var busyStates = new List<bool>();
        page.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(page.IsBusy)) busyStates.Add(page.IsBusy);
        };

        await page.ExportWorkspaceAsync();

        Assert.Empty(page.OperationError);
        Assert.Equal($"Workspace exported to '{Destination}'.", page.Status);
        Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(Destination, Path.GetFileName(definition))));
        Assert.Equal(bytes, File.ReadAllBytes(definition));
        Assert.Equal(new[] { true, false }, busyStates);
        Assert.True(page.HasSavedWorkspace);
        Assert.True(page.CanEdit);
        Assert.True(page.ExportWorkspaceCommand.CanExecute(null));
        Assert.False(page.CancelCommand.CanExecute(null));
        Assert.Same(selected, page.Selected);
        Assert.False(page.HasUnsavedChanges);
    }

    [Fact]
    public async Task Cancelling_export_restores_commands_and_allows_retry()
    {
        CreateWorkspace();
        var cancel = true;
        var page = new WorkspacePageViewModel(() => { }, _ => null, Settings, pickExportFolder: _ => Destination);
        page.PropertyChanged += (_, args) =>
        {
            if (cancel && args.PropertyName == nameof(page.Status) && page.Status == "Exporting workspace…")
                page.CancelCommand.Execute(null);
        };

        await page.ExportWorkspaceAsync();

        Assert.Empty(page.OperationError);
        Assert.Equal("Workspace operation cancelled.", page.Status);
        Assert.Empty(Directory.GetFileSystemEntries(Destination));
        Assert.False(page.IsBusy);
        Assert.True(page.CanEdit);
        Assert.True(page.ExportWorkspaceCommand.CanExecute(null));
        Assert.False(page.CancelCommand.CanExecute(null));

        cancel = false;
        await page.ExportWorkspaceAsync();
        Assert.Empty(page.OperationError);
        Assert.Equal($"Workspace exported to '{Destination}'.", page.Status);
        Assert.False(page.IsBusy);
    }

    [Fact]
    public async Task Export_requires_a_saved_workspace_and_no_pending_changes_or_execution()
    {
        var blank = new WorkspacePageViewModel(() => { }, _ => null, Settings);
        Assert.False(blank.ExportWorkspaceCommand.CanExecute(null));
        CreateWorkspace();
        var running = false;
        var picks = 0;
        var page = new WorkspacePageViewModel(() => { }, _ => null, Settings,
            isResultsExecutionBusy: () => running, pickExportFolder: _ => { picks++; return Destination; });
        page.AddModuleCommand.Execute(null);
        Assert.False(page.ExportWorkspaceCommand.CanExecute(null));
        await page.ExportWorkspaceAsync();
        Assert.Equal(0, picks);
        Assert.Contains("Save", page.ExportWorkspaceHint);
        await page.SaveWorkspaceAsync();
        Assert.True(page.ExportWorkspaceCommand.CanExecute(null));
        running = true;
        Assert.False(page.ExportWorkspaceCommand.CanExecute(null));
        running = false;
        await page.ExportWorkspaceAsync();
        Assert.Equal(1, picks);
        Assert.Empty(page.OperationError);
        Assert.Single(WorkspaceFileStore.LoadWorkspace(Destination).CreateEditDocument().Modules);
    }

    public void Dispose() => temporary.Delete(true);
}
