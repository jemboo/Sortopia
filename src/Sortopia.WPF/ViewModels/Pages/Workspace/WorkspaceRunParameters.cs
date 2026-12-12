using System.IO;
using System.Numerics;
using Sortopia.FileDb;
using Sortopia.Functions;
using Sortopia.Workspaces.Persistence;
using Sortopia.WPF.Commands;

namespace Sortopia.WPF.ViewModels.Pages.Workspace;

public sealed partial class WorkspacePageViewModel
{
    public RelayCommand GenerateRunParametersCommand { get; private set; } = null!;
    public RelayCommand ExecutePageCommand { get; private set; } = null!;
    public RelayCommand RefreshRunParameterFilesCommand { get; private set; } = null!;
    public RelayCommand RemoveRunParameterFilesCommand { get; private set; } = null!;
    private Func<string, Guid?, Task>? openResultsExecution;
    private void InitializeRunParameterCommands(Func<string, Guid?, Task>? openResultsExecution)
    {
        this.openResultsExecution = openResultsExecution;
        GenerateRunParametersCommand = new RelayCommand(async () => await GenerateRunParametersAsync(), () => CanGenerateRunParameters);
        ExecutePageCommand = new RelayCommand(async () => await OpenExecutePageAsync(), () => CanModifyWorkspace && this.openResultsExecution is not null && RunParametersFolder.Length > 0);
        RefreshRunParameterFilesCommand = new RelayCommand(async () => await RefreshRunParameterFilesAsync(),
            () => !IsBusy && Selected is { IsRun: true } && SelectedExecution?.Files.IsRefreshing != true);
        RemoveRunParameterFilesCommand = new RelayCommand(async () => await RemoveRunParameterFilesAsync(),
            () => CanModifyWorkspace && Selected is { IsRun: true, SavedFolderPath: not null } && SelectedExecution?.Files.Rows.Any(row => row.RunId == Selected.Id && row.FileStatus != "Missing") == true);
    }
    public string RunParameterFilesDraftNotice => HasUnsavedChanges
        ? "Unsaved workspace edits are shown in the preview. Saved files retain the configuration used when they were generated. Save relevant edits before generating files."
        : "The preview uses the current configuration. The table shows saved files, including files from earlier generations.";
    public string RunParameterPreviewSummary
    {
        get
        {
            if (Selected is not { IsRun: true, Editor: { } editor }) return "";
            var results = editor.ResultsParameterSetsPreview;
            var setup = editor.SetupParameterSetsPreview;
            if (results.Error.Length > 0 || Selected.IsBranch && setup.Error.Length > 0)
                return "Preview unavailable until the parameter errors are corrected. Existing files can still be inspected.";
            static string FileCombinations(BigInteger count) => count.IsOne ? "1 file" : $"{count:N0} file combinations";
            if (editor.LinkedParameterKeys.Count > 0)
            {
                var count = setup.TotalCount * results.TotalCount;
                foreach (var key in editor.LinkedParameterKeys)
                {
                    var first = editor.SetupParameters.SingleOrDefault(span => span.Key == key);
                    var second = editor.ResultsParameters.SingleOrDefault(span => span.Key == key);
                    if (first is null || second is null || first.Values.Count == 0 || first.ValueType != second.ValueType
                        || !first.Values.Select(value => Sortopia.Runs.ParameterValue.parse(first.ValueType, value.Text)).ToHashSet()
                            .SetEquals(second.Values.Select(value => Sortopia.Runs.ParameterValue.parse(second.ValueType, value.Text))))
                        return $"Matched parameter {key} needs the same values in setup and results.";
                    if (first.Values.Select(value => Sortopia.Runs.ParameterValue.parse(first.ValueType, value.Text)).Distinct().Count() != first.Values.Count
                        || second.Values.Select(value => Sortopia.Runs.ParameterValue.parse(second.ValueType, value.Text)).Distinct().Count() != second.Values.Count)
                        return $"Matched parameter {key} needs unique typed values in setup and results.";
                    count /= first.Values.Count;
                }
                return $"Preview: {FileCombinations(count)}, matching setup and results on {string.Join(", ", editor.LinkedParameterKeys)}. No files are written by this preview.";
            }
            return Selected.IsBranch ? $"Preview: {setup.TotalCount:N0} setup × {results.TotalCount:N0} results = {FileCombinations(setup.TotalCount * results.TotalCount)}. No files are written by this preview."
                : $"Preview: {results.TotalCount:N0} results parameter set(s). No files are written by this preview.";
        }
    }
    public async Task RefreshRunParameterFilesAsync()
    {
        if (IsBusy || Selected is not { IsRun: true, Parent: { } parent } node) return;
        await SelectedExecution!.Files.RefreshAsync(RunParametersFolder, parent.Id, node.Id);
        RefreshDiskStatus();
        await RefreshExecutionProgressAsync();
    }
    public Task RemoveRunParameterFilesAsync() => !RemoveRunParameterFilesCommand.CanExecute(null) ? Task.CompletedTask : RunAsync(async token =>
    {
        var node = Selected!;
        var previous = savedWorkspace!;
        var updated = await Task.Run(() => WorkspaceFileStore.RemoveRunParameterFiles(previous, node.Parent!.Id, node.Id, token));
        ApplySavedLifecycleChanges(updated);
        SelectedExecution!.Files.ForgetRemovedFiles();
        await SelectedExecution.Files.RefreshAsync(RunParametersFolder, node.Parent!.Id, node.Id, token: token);
        Status = $"Removed parameter files for '{node.Name}' and generated data no longer used by remaining files. Ancestors unlock when no descendant run has parameter files.";
    });
    public string RunParametersFolder
    {
        get
        {
            // Prepared work is independent of the editable configuration's validity.
            if (Selected?.IsRun != true || savedWorkspace is null) return "";
            var file = Roots.SelectMany(root => root.DescendantsAndSelf())
                .FirstOrDefault(node => node.IsRun && node.Id == Selected.Id)?.SavedFolderPath;
            return file is null ? "" : Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(file))!, "runParameters");
        }
    }
    public Task OpenExecutePageAsync() => ExecutePageCommand.CanExecute(null)
        ? openResultsExecution!(RunParametersFolder, Selected!.Id) : Task.CompletedTask;
    private void NotifyRunParameterCommands()
    {
        OnPropertyChanged(nameof(RunParametersFolder));
        OnPropertyChanged(nameof(RunParameterFilesDraftNotice)); OnPropertyChanged(nameof(RunParameterPreviewSummary));
        GenerateRunParametersCommand.RaiseCanExecuteChanged(); ExecutePageCommand.RaiseCanExecuteChanged();
        RefreshRunParameterFilesCommand.RaiseCanExecuteChanged();
        RemoveRunParameterFilesCommand.RaiseCanExecuteChanged();
    }

    public Task GenerateRunParametersAsync()
    {
        if (!CanGenerateRunParameters) return Task.CompletedTask;
        var scope = savedRunScope!;
        var value = scope.Run;
        var state = SelectedExecution!;
        var saved = savedWorkspace!;
        var filesFolder = RunParametersFolder;
        var fileState = state.Files;
        return RunAsync(async token =>
        {
            state.Begin("Generating run parameters locally…");
            Status = $"Generating parameter files for '{value.RunName}'…";
            var acceptingProgress = true;
            Guid[] generatedIds = [];
            var progress = new ThrottledExecutionProgress(update =>
            {
                if (acceptingProgress && state.IsRunning) state.Update(update);
            });
            try
            {
                var generated = await Task.Run(() => WorkspaceRunGeneration.generate(saved, value.Id, progress, token));
                acceptingProgress = false;
                ApplySavedLifecycleChanges(generated.Workspace);
                var report = generated.Report;
                generatedIds = report.WorkItemIds;
                state.FinishGeneration(report);
                Status = $"Run '{value.RunName}': {state.Summary}";
                Error = report.Execution.Error;
            }
            catch (Exception error)
            {
                acceptingProgress = false;
                state.Finish(new runExecutionReport(runExecutionStatus.Failed, [], [], error.GetBaseException().Message));
                Error = state.Error;
                Status = "Parameter generation failed.";
            }
            finally { await fileState.RefreshAsync(filesFolder, value.ParentProjectId, value.Id, generatedIds, token); }
        });
    }
}
