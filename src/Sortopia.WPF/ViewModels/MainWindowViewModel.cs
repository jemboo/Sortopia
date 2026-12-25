using System.ComponentModel;
using Sortopia.WPF.Settings;
using Sortopia.WPF.ViewModels.Pages.FileInspector;
using Sortopia.WPF.ViewModels.Pages.ResultsExecution;
using Sortopia.WPF.ViewModels.Pages.Home;
using Sortopia.WPF.ViewModels.Pages.Networks;
using Sortopia.WPF.ViewModels.Pages.Workspace;
using Sortopia.WPF.ViewModels.Pages.RandomNetworks;
using Sortopia.WPF.ViewModels.Pages.Sgd;
using Sortopia.WPF.ViewModels.Shared;

namespace Sortopia.WPF.ViewModels;

/// <summary>Owns the top-level pages and selects the view model displayed by the shell.</summary>
public sealed class MainWindowViewModel : ViewModelBase, IDisposable
{
    private readonly HomePageViewModel homePage;
    private readonly FileInspectorPageViewModel fileInspectorPage;
    private readonly ResultsExecutionPageViewModel resultsExecutionPage;
    private readonly WorkspacePageViewModel workspacePage;
    private readonly NetworksPageViewModel networksPage;
    private readonly RandomNetworksPageViewModel randomNetworksPage;
    private readonly SgdPageViewModel sgdPage;
    private readonly SgdPageViewModel simpleSPage;
    private ViewModelBase currentPage;
    private string? inspectorWorkspaceFolder;

    public MainWindowViewModel(Func<string?, string?> pickWorkspaceFolder,
        WorkspaceFolderSettings? workspaceSettings = null, Func<WorkspaceUnsavedChoice>? confirmWorkspaceChanges = null,
        Func<WorkspaceFolderRequest, string?>? pickExistingWorkspaceFolder = null, Action<string>? openWorkspaceFolder = null,
        Func<WorkspaceResetRequest, bool>? confirmWorkspaceReset = null, Func<string?, string?>? pickWorkspaceExportFolder = null)
    {
        homePage = new HomePageViewModel(OpenNetworks, OpenRandomNetworks, OpenSgd, OpenWorkspace, () => OpenFileInspector(false), OpenResultsExecution, OpenSimpleS);
        networksPage = new NetworksPageViewModel(ReturnHome);
        randomNetworksPage = new RandomNetworksPageViewModel(ReturnHome);
        sgdPage = new SgdPageViewModel(ReturnHome);
        simpleSPage = new SgdPageViewModel(ReturnHome, simpleS: true);
        var columns = ExecutionColumnSettings.Local();
        fileInspectorPage = new FileInspectorPageViewModel(ReturnHome, pickWorkspaceFolder, OpenProducingRunAsync, BranchFromSnapshotAsync, columns);
        resultsExecutionPage = new ResultsExecutionPageViewModel(ReturnHome, pickWorkspaceFolder, launchSettings: new ResultsLaunchSettings(), openRun: OpenProducingRunAsync, inspectHistory: OpenEvolutionHistoryAsync, columnSettings: columns);
        workspacePage = new WorkspacePageViewModel(ReturnHome, pickWorkspaceFolder, workspaceSettings ?? new WorkspaceFolderSettings(), confirmWorkspaceChanges, pickExistingWorkspaceFolder, openWorkspaceFolder,
            () => OpenFileInspector(true), OpenWorkspaceResultsExecutionAsync, confirmWorkspaceReset, () => resultsExecutionPage.IsBusy, pickWorkspaceExportFolder);
        resultsExecutionPage.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ResultsExecutionPageViewModel.IsBusy)) workspacePage.NotifyResetAvailability();
        };
        currentPage = homePage;
        fileInspectorPage.PropertyChanged += OnSubpageChanged;
        sgdPage.PropertyChanged += OnSubpageChanged;
        simpleSPage.PropertyChanged += OnSubpageChanged;
    }

    public ViewModelBase CurrentPage
    {
        get => currentPage;
        private set
        {
            if (SetProperty(ref currentPage, value)) OnPropertyChanged(nameof(PageTitle));
        }
    }

    public string PageTitle => CurrentPage switch
    {
        NetworksPageViewModel => "Sorting networks",
        RandomNetworksPageViewModel => "Random networks",
        SgdPageViewModel sgd => sgd.Setup.IsSimpleS ? $"SGD SimpleS {sgd.CurrentStep}" : $"SGD {sgd.CurrentStep}",
        WorkspacePageViewModel => "Workspace",
        FileInspectorPageViewModel { IsPoolAnalysis: true } => "SorterPool mutation analysis",
        FileInspectorPageViewModel { IsGridViewer: true } => "SorterPoolSet Grid viewer",
        FileInspectorPageViewModel => "File inspector",
        ResultsExecutionPageViewModel => "Results execution",
        _ => "Home"
    };

    private void OnSubpageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender == CurrentPage && e.PropertyName is nameof(FileInspectorPageViewModel.IsGridViewer)
            or nameof(FileInspectorPageViewModel.IsPoolAnalysis) or nameof(SgdPageViewModel.CurrentStep))
            OnPropertyChanged(nameof(PageTitle));
    }

    private void OpenWorkspace() => CurrentPage = workspacePage;
    private async Task OpenProducingRunAsync(ProducingRun target)
    {
        if (await workspacePage.OpenProducingRunAsync(target)) CurrentPage = workspacePage;
    }
    private async Task BranchFromSnapshotAsync(string path, Guid? runId)
    {
        if (await workspacePage.BranchFromSnapshotAsync(path, runId)) CurrentPage = workspacePage;
    }
    private void OpenResultsExecution()
    {
        resultsExecutionPage.SetReturnAction(ReturnHome, false);
        CurrentPage = resultsExecutionPage;
    }
    private async Task OpenWorkspaceResultsExecutionAsync(string folder, Guid? runId)
    {
        resultsExecutionPage.SetReturnAction(OpenWorkspace, true);
        CurrentPage = resultsExecutionPage;
        await resultsExecutionPage.SetFolderAsync(folder, runId);
    }

    private void OpenFileInspector(bool fromWorkspace)
    {
        CurrentPage = fileInspectorPage;
        fileInspectorPage.SetReturnAction(fromWorkspace ? OpenWorkspace : ReturnHome);
        var folder = workspacePage.WorkspaceFolder;
        // Reopening the viewer keeps its folder, filter, page, and selected file. A new
        // workspace still starts at its own root, including after inspecting an external folder.
        if (folder.Length > 0 && (fileInspectorPage.RootFolder.Length == 0
            || !string.Equals(inspectorWorkspaceFolder, folder, StringComparison.OrdinalIgnoreCase)))
            _ = fileInspectorPage.OpenRootAsync(folder);
        inspectorWorkspaceFolder = folder;
    }

    private async Task OpenEvolutionHistoryAsync(string project, string path)
    {
        inspectorWorkspaceFolder = workspacePage.WorkspaceFolder;
        fileInspectorPage.SetReturnAction(() => CurrentPage = resultsExecutionPage);
        CurrentPage = fileInspectorPage;
        await fileInspectorPage.OpenFileAsync(project, path);
    }

    public Task<bool> TryCloseAsync() => workspacePage.TryLeaveAsync();

    private void OpenNetworks() => CurrentPage = networksPage;

    private void OpenRandomNetworks() => CurrentPage = randomNetworksPage;

    private void OpenSgd() => CurrentPage = sgdPage;
    private void OpenSimpleS() => CurrentPage = simpleSPage;

    private void ReturnHome()
    {
        if (CurrentPage is RandomNetworksPageViewModel generated) generated.Leave();
        else if (CurrentPage is SgdPageViewModel sgd) sgd.Stop();
        else if (CurrentPage == networksPage) networksPage.Pause();
        CurrentPage = homePage;
    }

    public void Dispose() { resultsExecutionPage.Dispose(); fileInspectorPage.Dispose(); workspacePage.Cancel(); networksPage.Dispose(); randomNetworksPage.Dispose(); sgdPage.Stop(); simpleSPage.Stop(); }
}
