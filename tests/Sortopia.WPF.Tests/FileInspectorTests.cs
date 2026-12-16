using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Sortopia.Core.Serialization;
using Sortopia.Workspaces;
using Sortopia.Workspaces.Persistence;
using Sortopia.Workspaces.Serialization;
using Sortopia.WPF.Settings;
using Sortopia.WPF.ViewModels;
using Sortopia.WPF.ViewModels.Pages.FileInspector;
using Sortopia.WPF.ViewModels.Pages.Home;
using Sortopia.WPF.ViewModels.Pages.Workspace;
using Sortopia.WPF.Views.Pages.FileInspector;
using Xunit;

namespace Sortopia.WPF.Tests;

public sealed class FileInspectorTests : IDisposable
{
    private readonly DirectoryInfo temporary = Directory.CreateTempSubdirectory("Sortopia-inspector-ui-");
    private string Root => Path.Combine(temporary.FullName, "Workspace");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string CreateWorkspace()
    {
        WorkspaceFileStore.CreateDocument(Root, WorkspaceFixtures.Workspace(Guid.NewGuid(), "Research", "Workspace", []), Token);
        return WorkspaceDefinitionFiles.Require(Root, "workspace");
    }
    private static InspectorFile Entry(string path) => new(WorkspaceFileInspection.entry(path));
    private static IEnumerable<InspectionNode> Flatten(IEnumerable<InspectionNode> nodes) => nodes.SelectMany(n => new[] { n }.Concat(Flatten(n.Children)));

    [Fact]
    public async Task Inspect_refresh_and_errors_leave_saved_files_unchanged()
    {
        var path = CreateWorkspace();
        var bytes = File.ReadAllBytes(path);
        using var page = new FileInspectorPageViewModel(() => { }, _ => null);
        await page.OpenRootAsync(Root);
        await page.InspectAsync(Entry(path));
        Assert.Equal("Workspace definition", page.Kind);
        Assert.Contains(Flatten(page.Details), item => item.Name == "Workspace Name" && item.Value == "Research");
        var broken = Path.Combine(Root, "broken.msgpack");
        File.WriteAllBytes(broken, [0xc1]);
        await page.InspectAsync(Entry(broken));
        Assert.Contains("Could not inspect", page.Kind);
        Assert.Contains(broken, page.Error);
        Assert.Empty(page.Details);
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await page.InspectAsync(Entry(path));
            Assert.NotEmpty(page.Error);
        }
        await page.InspectAsync(Entry(path));
        Assert.Empty(page.Error);
        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Equal(2, Directory.GetFiles(Root).Length);
    }

    [Fact]
    public async Task References_navigate_to_saved_children_and_refresh_keeps_the_selection()
    {
        var id = Guid.NewGuid();
        var module = WorkspaceFixtures.InheritedModule(id, "Sorting", ModuleDefaults.configuration(false), ModuleOverridesDto.toDomain(hierarchyKind.Root, new moduleOverridesDto()), [], []);
        WorkspaceFileStore.CreateDocument(Root, WorkspaceFixtures.Workspace(Guid.NewGuid(), "Research", "Workspace", [module]), Token);
        using var page = new FileInspectorPageViewModel(() => { }, _ => null);
        await page.OpenRootAsync(Root);
        await page.InspectAsync(Entry(WorkspaceDefinitionFiles.Require(Root, "workspace")));
        await page.OpenReferenceAsync(Assert.Single(page.References));
        Assert.Equal("Module definition", page.Kind);
        Assert.Equal(Path.Combine(Root, "Sorting"), page.CurrentFolder);
        Assert.True(page.CanGoUp);
        var path = page.Selected!.FullPath;
        var dto = WorkspaceDefinitionCodec.decodeModule(File.ReadAllBytes(path));
        dto.moduleName = "Changed on disk";
        File.WriteAllBytes(path, MessagePackSetup.serialize(dto));
        await page.RefreshAsync();
        Assert.Equal(path, page.Selected!.FullPath);
        Assert.Contains(Flatten(page.Details), item => item.Value == "Changed on disk");
        Assert.Contains(page.Details, item => item.Name == "Captured inherited defaults");
        Assert.Contains(page.Details, item => item.Name == "Local overrides");
    }

    [Fact]
    public async Task A_new_selection_supersedes_an_in_progress_read()
    {
        var path = CreateWorkspace();
        var other = Path.Combine(Root, "notes.txt");
        File.WriteAllText(other, "Not a configuration file");
        using var page = new FileInspectorPageViewModel(() => { }, _ => null);
        await page.OpenRootAsync(Root);
        var old = page.InspectAsync(Entry(path));
        var current = page.InspectAsync(Entry(other));
        await Task.WhenAll(old, current);
        Assert.Equal("Other file", page.Kind);
        Assert.Contains(page.Metadata, item => item.Name == "Name" && item.Value == "notes.txt");
        Assert.Empty(page.Error);
        Assert.False(page.IsInspecting);
    }

    private static async Task WaitForInspectorAsync(FileInspectorPageViewModel inspector)
    {
        if (!inspector.IsBrowsing && !inspector.IsInspecting) return;
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void CheckIdle(object? sender, PropertyChangedEventArgs args)
        {
            if (!inspector.IsBrowsing && !inspector.IsInspecting) idle.TrySetResult();
        }
        inspector.PropertyChanged += CheckIdle;
        try { await idle.Task.WaitAsync(TimeSpan.FromSeconds(30), Token); }
        finally { inspector.PropertyChanged -= CheckIdle; }
    }

    [Fact]
    public void Shell_inspector_navigation_preserves_the_workspace_draft_and_returns_to_it()
    {
        CreateWorkspace();
        WpfTestThread.RunWithDispatcher(async () =>
        {
            var settings = new WorkspaceFolderSettings(Path.Combine(temporary.FullName, "settings.txt"));
            settings.Save(Root);
            using var shell = new MainWindowViewModel(_ => null, settings);
            var home = Assert.IsType<HomePageViewModel>(shell.CurrentPage);
            home.OpenWorkspaceCommand.Execute(null);
            var editor = Assert.IsType<WorkspacePageViewModel>(shell.CurrentPage);
            editor.WorkspaceName = "Unsaved title";
            editor.InspectFilesCommand.Execute(null);
            var inspector = Assert.IsType<FileInspectorPageViewModel>(shell.CurrentPage);
            inspector.ReturnCommand.Execute(null);
            Assert.Same(editor, shell.CurrentPage);
            Assert.True(editor.HasUnsavedChanges);
            Assert.Equal("Unsaved title", editor.WorkspaceName);
            Assert.Equal("Research", WorkspaceFileStore.LoadWorkspace(Root).CreateEditDocument().Definition.workspaceName);
            await WaitForInspectorAsync(inspector);
        });
    }

    [Fact]
    public void Returning_to_the_file_viewer_keeps_the_folder_filter_and_selected_row()
    {
        CreateWorkspace();
        var folder = Directory.CreateDirectory(Path.Combine(Root, "SavedFiles")).FullName;
        var path = Path.Combine(folder, "selected.txt");
        File.WriteAllText(path, "Saved file");
        File.WriteAllText(Path.Combine(folder, "other.txt"), "Another file");
        WpfTestThread.RunWithDispatcher(async () =>
        {
            var settings = new WorkspaceFolderSettings(Path.Combine(temporary.FullName, "settings.txt"));
            settings.Save(Root);
            using var shell = new MainWindowViewModel(_ => null, settings);
            var home = Assert.IsType<HomePageViewModel>(shell.CurrentPage);
            home.OpenWorkspaceCommand.Execute(null);
            var editor = Assert.IsType<WorkspacePageViewModel>(shell.CurrentPage);
            editor.InspectFilesCommand.Execute(null);
            var inspector = Assert.IsType<FileInspectorPageViewModel>(shell.CurrentPage);
            await WaitForInspectorAsync(inspector);
            await inspector.OpenFileAsync(Root, path);
            var selected = inspector.Selected;
            Assert.NotNull(selected);
            Assert.Empty(inspector.Error);
            var entries = inspector.Entries;
            void CheckSelection()
            {
                Assert.Same(inspector, shell.CurrentPage);
                Assert.Equal(folder, inspector.CurrentFolder);
                Assert.Equal("selected.txt", inspector.Filter);
                Assert.Same(entries, inspector.Entries);
                Assert.Same(selected, inspector.Selected);
                var view = new FileInspectorPage { DataContext = inspector };
                try
                {
                    view.Measure(new Size(1080, 740)); view.Arrange(new Rect(0, 0, 1080, 740)); view.UpdateLayout();
                    Assert.Same(selected, ((DataGrid)view.FindName("FileList")).SelectedItem);
                }
                finally { view.DataContext = null; }
            }
            CheckSelection();
            inspector.ReturnCommand.Execute(null);
            Assert.Same(editor, shell.CurrentPage);
            editor.InspectFilesCommand.Execute(null);
            CheckSelection();
            inspector.ReturnCommand.Execute(null);
            home.OpenFileInspectorCommand.Execute(null);
            CheckSelection();
        });
    }

    [Fact]
    public async Task Page_renders_file_metadata_and_configuration_with_a_resizable_layout()
    {
        var local = ModuleOverridesDto.toDomain(hierarchyKind.Root, new moduleOverridesDto {
            description = "Create reusable binary tests", resultsFunctionName = "sortable-tests.standard",
            resultsParameterDefaults = [new() { keyName = "ChannelCount", valueType = 1, value = "16" }, new() { keyName = "SortableDataFormat", valueType = 0, value = "Bools" }]
        });
        var module = WorkspaceFixtures.InheritedModule(Guid.NewGuid(), "StandardTests", ModuleDefaults.configuration(false), local, [], []);
        WorkspaceFileStore.CreateDocument(Root, WorkspaceFixtures.Workspace(Guid.NewGuid(), "Research", "Workspace", [module]), Token);
        var folder = Path.Combine(Root, "StandardTests");
        var path = WorkspaceDefinitionFiles.Require(folder, "module");
        using var model = new FileInspectorPageViewModel(() => { }, _ => null);
        await model.OpenRootAsync(folder);
        await model.InspectAsync(Entry(path));
        Assert.Empty(model.Error);
        WpfTestThread.Run(() =>
        {
            var page = new FileInspectorPage { DataContext = model };
            page.Measure(new Size(1080, 740));
            page.Arrange(new Rect(0, 0, 1080, 740));
            page.UpdateLayout();
            Assert.Equal(model.Entries.Count, ((DataGrid)page.FindName("FileList")).Items.Count);
            Assert.Equal(model.Details.Count, ((TreeView)page.FindName("FileDetails")).Items.Count);
            Assert.True(((DataGrid)page.FindName("FileList")).ActualWidth > 200);
            var list = (DataGrid)page.FindName("FileList");
            Assert.Contains(list.Columns, column => Equals(column.Header, "Created"));
            Assert.DoesNotContain(list.Columns, column => Equals(column.Header, "Type"));
            Assert.All(list.Columns, column => Assert.True(column.CanUserSort));
            System.Windows.Data.BindingOperations.ClearBinding(list, System.Windows.Controls.Primitives.Selector.SelectedItemProperty);
            var selected = (DataGridRow)list.ItemContainerGenerator.ContainerFromIndex(0);
            selected.IsSelected = true;
            selected.Focus();
            var tree = (TreeView)page.FindName("FileDetails");
            ((TreeViewItem)tree.ItemContainerGenerator.ContainerFromIndex(0)).IsSelected = true;
            page.UpdateLayout();
            Assert.Equal(Color.FromRgb(0x31, 0x5e, 0x87), ((SolidColorBrush)selected.Background).Color);
            Assert.Equal(Color.FromRgb(0xf1, 0xf5, 0xf9), ((SolidColorBrush)selected.Foreground).Color);
            if (Environment.GetEnvironmentVariable("SORTOPIA_INSPECTOR_SCREENSHOT") is { Length: > 0 } output)
            {
                var image = new RenderTargetBitmap(1080, 740, 96, 96, PixelFormats.Pbgra32);
                image.Render(page);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                using var file = File.Create(output);
                encoder.Save(file);
            }
        });
    }

    public void Dispose() => temporary.Delete(true);
}
