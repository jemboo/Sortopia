using System.IO;
using System.Collections.ObjectModel;
using Sortopia.WPF.Commands;
using Sortopia.Workspaces.Persistence;
using Sortopia.WPF.Settings;
using Sortopia.Workspaces;
using Sortopia.Workspaces.Serialization;

namespace Sortopia.WPF.ViewModels.Pages.Workspace;

public enum WorkspaceUnsavedChoice { Save, Discard, Cancel }
public sealed record WorkspaceFolderRequest(WorkspaceEntityKind Kind, string InitialDirectory, string ContainerFolder);

public sealed partial class WorkspacePageViewModel : ViewModelBase
{
    private readonly Action returnHome;
    private readonly Func<string?, string?> pickFolder;
    private readonly Func<WorkspaceUnsavedChoice> confirmUnsavedChanges;
    private readonly Func<WorkspaceFolderRequest, string?> pickExistingFolder;
    private readonly Action<string>? openFolder;
    private readonly WorkspaceFolderSettings settings;
    private string workspaceFolder = "";
    private string status = "No Workspace folder selected.";
    private string error = "";
    private WorkspaceTreeNode? selected;
    private WorkspaceTreeNode? cutNode;
    private IReadOnlyList<string> retainedFolders = [];
    private SavedWorkspace? savedWorkspace;
    private HashSet<Guid> savedNodeIds = [];
    private string? pendingRemovalName;
    private string savedConfigurationError = "";
    private bool hasUnsavedChanges;
    private bool resolvingNavigation;
    private CancellationTokenSource? cancellation;
    private enum WorkspaceFileState { NoFolder, Unavailable, Missing, Saved, Conflict }
    private WorkspaceFileState workspaceFileState;
    private string workspaceFileIssue = "";
    private int missingComponents;

    public WorkspacePageViewModel(Action returnHome, Func<string?, string?> pickFolder, WorkspaceFolderSettings settings,
        Func<WorkspaceUnsavedChoice>? confirmUnsavedChanges = null, Func<WorkspaceFolderRequest, string?>? pickExistingFolder = null,
        Action<string>? openFolder = null, Action? inspectFiles = null, Func<string, Guid?, Task>? openResultsExecution = null,
        Func<WorkspaceResetRequest, bool>? confirmReset = null, Func<bool>? isResultsExecutionBusy = null,
        Func<string?, string?>? pickExportFolder = null)
    {
        this.returnHome = returnHome;
        this.pickFolder = pickFolder;
        this.confirmUnsavedChanges = confirmUnsavedChanges ?? (() => WorkspaceUnsavedChoice.Cancel);
        this.pickExistingFolder = pickExistingFolder ?? (_ => null);
        this.openFolder = openFolder;
        this.settings = settings;
        InitializeSaveValidation();
        InitializeMoveValidation();
        InitializeImportValidation();
        InitializeInspector();
        ReturnHomeCommand = new RelayCommand(async () => await ReturnHomeAsync(), () => !IsBusy && !resolvingNavigation);
        InspectFilesCommand = new RelayCommand(inspectFiles ?? (() => { }), () => inspectFiles is not null && !IsBusy);
        BrowseWorkspaceFolderCommand = new RelayCommand(async () => await BrowseWorkspaceFolderAsync(), () => !IsBusy && !resolvingNavigation);
        OpenFolderCommand = new RelayCommand(OpenSelectedFolderInExplorer, () => CanEdit && this.openFolder is not null && Directory.Exists(SelectedExplorerFolder));
        AddModuleCommand = new RelayCommand(() => Add(WorkspaceEntityKind.Module, hierarchyKind.Root), () => CanAddModule(hierarchyKind.Root));
        AddBranchModuleCommand = new RelayCommand(() => Add(WorkspaceEntityKind.Module, hierarchyKind.Branch), () => CanAddModule(hierarchyKind.Branch));
        AddProjectCommand = new RelayCommand(() => Add(WorkspaceEntityKind.Project), () => CanAdd(WorkspaceEntityKind.Project));
        AddRunCommand = new RelayCommand(() => Add(WorkspaceEntityKind.Run), () => CanAdd(WorkspaceEntityKind.Run));
        CreateProjectVersionCommand = new RelayCommand(CreateProjectVersion, () => CanModifyWorkspace && Selected is { IsProject: true, IsSealed: true, Parent: not null });
        ResumeProjectEditingCommand = new RelayCommand(async () => await ResumeProjectEditingAsync(), () => CanModifyWorkspace && Selected is { IsProject: true, IsSealed: true } && ResumeProjectEditingHint.Length == 0);
        EditProjectDefaultsCommand = new RelayCommand(() =>
        { var key = ActiveItemKey; Selected = Selected!.Parent; SelectConfigurationItem(key); }, () => CanEdit && Selected?.HasParentDefaults == true);
        SelectValueSourceCommand = new RelayCommand(source =>
        {
            if (source is WorkspaceConfigurationViewModel editor
                && Roots.SelectMany(root => root.DescendantsAndSelf()).FirstOrDefault(item => ReferenceEquals(item.Editor, editor)) is { } node)
            { var key = ActiveItemKey; Selected = node; SelectConfigurationItem(key); }
        }, () => CanEdit);
        AddExistingModuleCommand = new RelayCommand(async () => await AddExistingAsync(WorkspaceEntityKind.Module), () => CanAddExisting(WorkspaceEntityKind.Module));
        AddExistingProjectCommand = new RelayCommand(async () => await AddExistingAsync(WorkspaceEntityKind.Project), () => CanAddExisting(WorkspaceEntityKind.Project));
        RemoveCommand = new RelayCommand(Remove, () => CanModifyWorkspace && Selected?.Parent is not null && !RemovalWouldBlockSave);
        CutCommand = new RelayCommand(Cut, () => CanModifyWorkspace && !HasStructuralErrors && Selected?.Parent is not null);
        CopyCommand = new RelayCommand(Copy, () => CanCopy);
        PasteCommand = new RelayCommand(async () => await PasteAsync(), () => CanPaste);
        CancelCutCommand = new RelayCommand(CancelCut, () => CanEdit && HasCutItem);
        SaveWorkspaceCommand = new RelayCommand(async () => await SaveWorkspaceAsync(), () => CanSaveWorkspace);
        InitializeExportCommand(pickExportFolder ?? pickFolder);
        InitializeRunParameterCommands(openResultsExecution);
        InitializeResetCommand(confirmReset, isResultsExecutionBusy);
        DiscardChangesCommand = new RelayCommand(DiscardEdits, () => CanEdit && (HasUnsavedChanges || HasStructuralErrors));
        CancelCommand = new RelayCommand(Cancel, () => IsBusy);
        try
        {
            var saved = settings.Load();
            if (!string.IsNullOrWhiteSpace(saved))
            {
                WorkspaceFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(saved));
                Status = "Workspace root folder selected.";
                if (!Directory.Exists(WorkspaceFolder))
                    Error = "The saved Workspace folder is unavailable. Browse to choose another folder.";
            }
        }
        catch (Exception exception) when (IsFolderError(exception))
        {
            Error = $"Could not load the Workspace folder. {exception.Message}";
        }
        if (WorkspaceFolder.Length > 0) OpenSelectedFolder();
        RefreshDiskStatus();
    }

    public string WorkspaceFolder { get => workspaceFolder; private set => SetProperty(ref workspaceFolder, value); }
    public string Status { get => status; private set => SetProperty(ref status, value); }
    private string DraftEditError => SaveIssues.FirstOrDefault() is { } issue
        ? $"{issue.Node.KindLabel} '{issue.Node.Name}': {issue.Section}: {issue.Message}" : savedConfigurationError;
    public bool HasEditErrors => DraftEditError.Length > 0;
    public string Error
    {
        get => error.Length > 0 ? error : HasImportFunctionConflicts ? ImportFunctionConflictSummary : DraftEditError;
        private set { if (SetProperty(ref error, value)) OnPropertyChanged(nameof(OperationError)); }
    }
    // Draft errors are already shown beside Save, with links to their fields.
    public string OperationError => error;
    public RelayCommand ReturnHomeCommand { get; }
    public RelayCommand InspectFilesCommand { get; }
    public RelayCommand BrowseWorkspaceFolderCommand { get; }
    public RelayCommand OpenFolderCommand { get; }
    public RelayCommand AddModuleCommand { get; }
    public RelayCommand AddBranchModuleCommand { get; }
    public string AddProjectLabel => $"New {(Selected?.IsBranch == true ? "branch" : "root")} project";
    public string AddRunLabel => $"New {(Selected?.IsBranch == true ? "branch" : "root")} run";
    public bool ShowRootModuleAction => Selected?.IsWorkspace == true || Selected is { Kind: WorkspaceEntityKind.Module, IsBranch: false };
    public bool ShowBranchModuleAction => Selected?.IsWorkspace == true || Selected is { Kind: WorkspaceEntityKind.Module, IsBranch: true };
    public bool ShowProjectAction => Selected?.Kind == WorkspaceEntityKind.Module;
    public bool ShowRunAction => Selected?.Kind == WorkspaceEntityKind.Project;
    public string SelectionHint => Selected?.IsProject == true && SelectedSaveIssues.FirstOrDefault() is { } issue
        ? $"Before adding a run, review {issue.Section}. {issue.Message}"
        : Selected?.ContainmentHint ?? "Select an item in the tree.";
    public string PasteHint => copiedItem is not null
        ? CopyPasteError.Length > 0 ? CopyPasteError : $"Paste a new copy of '{copyPreview!.Name}' under the selected parent (Ctrl+V in the tree). Local overrides are copied; other settings inherit from the destination."
        : cutNode is not null && Selected is not null && !Selected.CanContain(cutNode)
        ? $"A {cutNode.KindLabel.ToLowerInvariant()} cannot be placed in a {Selected.KindLabel.ToLowerInvariant()}. Choose a matching parent."
        : HasMoveFunctionConflicts ? MoveFunctionConflictSummary : "Paste under the selected parent (Ctrl+V in the tree).";
    public RelayCommand AddProjectCommand { get; }
    public RelayCommand AddRunCommand { get; }
    public RelayCommand CreateProjectVersionCommand { get; }
    public RelayCommand ResumeProjectEditingCommand { get; }
    public string ResumeProjectEditingHint
    {
        get
        {
            if (Selected is not { IsProject: true, IsSealed: true } || savedWorkspace is null) return "Select a saved, sealed project.";
            try { return WorkspaceFileStore.ResumeProjectEditingReason(savedWorkspace, Selected.Id); }
            catch (Exception error) when (IsFolderError(error) || error is InvalidOperationException) { return error.GetBaseException().Message; }
        }
    }
    public Task ResumeProjectEditingAsync() => !ResumeProjectEditingCommand.CanExecute(null) ? Task.CompletedTask : RunAsync(async token =>
    {
        var project = Selected!;
        var result = await Task.Run(() => WorkspaceFileStore.ResumeProjectEditing(savedWorkspace!, project.Id, token));
        ApplySavedLifecycleChanges(result.Workspace);
        Status = $"Project '{project.Name}' is editable again. Set its query keys, save, then generate run parameters when ready.";
    });
    public RelayCommand EditProjectDefaultsCommand { get; }
    public RelayCommand SelectValueSourceCommand { get; }
    public RelayCommand AddExistingModuleCommand { get; }
    public RelayCommand AddExistingProjectCommand { get; }
    public RelayCommand RemoveCommand { get; }
    public RelayCommand CutCommand { get; }
    public RelayCommand CopyCommand { get; }
    public RelayCommand PasteCommand { get; }
    public RelayCommand CancelCutCommand { get; }
    public bool HasCutItem => cutNode is not null;
    public RelayCommand DiscardChangesCommand { get; }
    public RelayCommand SaveWorkspaceCommand { get; }
    public RelayCommand CancelCommand { get; }
    public ObservableCollection<WorkspaceTreeNode> Roots { get; } = [];
    public WorkspaceTreeNode? Selected
    {
        get => selected;
        set
        {
            if (ReferenceEquals(selected, value)) return;
            if (selected is not null) selected.IsSelected = false;
            SetProperty(ref selected, value);
            if (selected is not null) selected.IsSelected = true;
            InspectorSelectionChanged();
            OnPropertyChanged(nameof(SelectedFolderPath));
            OnPropertyChanged(nameof(SelectedConfigurationPath));
            // Selection already refreshed the inspector and cannot invalidate the draft.
            NotifyCommandAvailability();
        }
    }
    public string SelectedConfigurationPath
    {
        get
        {
            var names = new Stack<string>();
            for (var node = Selected; node is not null; node = node.Parent) names.Push(node.Name);
            return string.Join(" / ", names);
        }
    }
    private string SelectedExplorerFolder => Selected?.IsRun == true ? Path.GetDirectoryName(SelectedFolderPath) ?? "" : SelectedFolderPath;
    public string SelectedFolderPath
    {
        get
        {
            if (Selected is null || WorkspaceFolder.Length == 0) return "";
            try { return Path.GetFullPath(Selected.GetFolderPath(WorkspaceFolder)); }
            catch (Exception exception) when (IsFolderError(exception)) { return ""; }
        }
    }
    private void OpenSelectedFolderInExplorer()
    {
        var folder = SelectedExplorerFolder;
        try
        {
            if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("The folder no longer exists.");
            openFolder!(folder);
            Error = "";
            Status = "Opened folder in File Explorer.";
        }
        catch (Exception exception) when (IsFolderError(exception) || exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Error = $"Could not open folder '{folder}'. {exception.Message}";
        }
    }
    public bool IsBusy => cancellation is not null;
    public bool CanEdit => !IsBusy && WorkspaceFolder.Length > 0;
    public bool CanModifyWorkspace => CanEdit && !HasPendingRemoval;
    public bool HasPendingRemoval => pendingRemovalName is not null;
    public string PendingRemovalMessage => HasPendingRemoval
        ? $"Removal of '{pendingRemovalName}' is pending. Choose Save workspace to finish deleting it, or Discard changes to undo it. Further edits are paused until then."
        : "";
    public bool HasSavedWorkspace => workspaceFileState == WorkspaceFileState.Saved;
    public bool ShowNewWorkspace => workspaceFileState == WorkspaceFileState.Missing && savedWorkspace is null;
    public bool ShowWorkspaceEditor => (savedWorkspace is not null || workspaceFileState is WorkspaceFileState.Missing or WorkspaceFileState.Saved);
    public bool HasMissingComponents => missingComponents > 0;
    public string MissingComponentsMessage => missingComponents == 1 ? "1 saved component is missing from disk."
        : $"{missingComponents} saved components are missing from disk.";
    public bool HasUnsavedChanges
    {
        get => hasUnsavedChanges;
        private set
        {
            SetProperty(ref hasUnsavedChanges, value);
            OnPropertyChanged(nameof(WorkspaceFileStatus));
            SaveWorkspaceCommand.RaiseCanExecuteChanged();
            DiscardChangesCommand.RaiseCanExecuteChanged();
        }
    }
    public string WorkspaceFileStatus => workspaceFileState switch
    {
        WorkspaceFileState.Saved => HasUnsavedChanges ? "Saved workspace file found at this location. Unsaved changes." : "Saved workspace file found at this location.",
        WorkspaceFileState.Missing => savedWorkspace is null ? "No workspace file at this location. Enter a name and save a workspace."
            : "The saved workspace definition is missing from disk. Save workspace to restore it.",
        WorkspaceFileState.Unavailable => "The selected root folder is unavailable.",
        WorkspaceFileState.Conflict => workspaceFileIssue,
        _ => "Choose a root folder to begin."
    };
    public string WorkspaceName
    {
        get => Roots.FirstOrDefault()?.NameInput ?? "";
        set { if (Roots.Count > 0) Roots[0].Name = value; }
    }
    public string WorkspaceNameError
    {
        get
        {
            if (!ShowWorkspaceEditor) return "";
            try { EntityName.validate(WorkspaceName); return ""; }
            catch (ArgumentException) { return "Enter a nonblank workspace name without leading/trailing whitespace or control characters."; }
        }
    }
    private bool CanSaveWorkspace => CanEdit && Directory.Exists(WorkspaceFolder) && workspaceFileState != WorkspaceFileState.Conflict
        && (ShowNewWorkspace || savedWorkspace is not null && (HasUnsavedChanges || HasMissingComponents))
        && !HasStructuralErrors && WorkspaceNameError.Length == 0;
    public IReadOnlyList<string> RetainedFolders
    {
        get => retainedFolders;
        private set { SetProperty(ref retainedFolders, value); OnPropertyChanged(nameof(HasRetainedFolders)); }
    }
    public bool HasRetainedFolders => RetainedFolders.Count > 0;

    private void ReplaceDraft(WorkspaceTreeNode root, bool preserveTreeState = false)
    {
        var selectedId = preserveTreeState ? Selected?.Id : null;
        var expanded = preserveTreeState
            ? Roots.SelectMany(node => node.DescendantsAndSelf()).ToDictionary(node => node.Id, node => node.IsExpanded)
            : null;
        if (expanded is not null)
            foreach (var node in root.DescendantsAndSelf())
                if (expanded.TryGetValue(node.Id, out var isExpanded)) node.IsExpanded = isExpanded;
        var selection = root.DescendantsAndSelf().FirstOrDefault(node => node.Id == selectedId) ?? root;
        rejectedModuleImport = null;
        pendingRemovalName = null;
        savedNodeIds = savedWorkspace is null ? [] : root.DescendantsAndSelf().Select(node => node.Id).ToHashSet();
        ClearCut();
        if (Roots.Count > 0)
        {
            Roots[0].Changed -= DraftChanged;
            Roots[0].ValidationChanged -= EditValidationChanged;
            Roots[0].MetadataChanged -= DraftMetadataChanged;
        }
        Roots.Clear();
        Roots.Add(root);
        if (savedWorkspace is not null) root.RememberSavedLocations(WorkspaceFolder);
        root.Changed += DraftChanged;
        root.ValidationChanged += EditValidationChanged;
        root.MetadataChanged += DraftMetadataChanged;
        saveIssues = null;
        Selected = selection;
        HasUnsavedChanges = false;
        RetainedFolders = [];
        NotifyDraftProperties();
    }
    private void ResetDraft()
    {
        savedWorkspace = null;
        savedConfigurationError = "";
        var name = WorkspaceFileStore.GetFolderName(WorkspaceFolder);
        ReplaceDraft(WorkspaceTreeNode.FromDocument(new WorkspaceDocument(new WorkspaceDefinition
        { id = Guid.NewGuid(), workspaceName = name, folderName = name }, [])));
    }
    private void OpenSelectedFolder()
    {
        executions.Clear();
        ResetDraft();
        try
        {
            if (WorkspaceDefinitionFiles.Find(WorkspaceFolder, "workspace") is null) return;
            ReplaceDraftFromSavedWorkspace(WorkspaceFileStore.LoadWorkspace(WorkspaceFolder));
            Status = HasSaveIssues ? "Loaded the saved draft. Select a tree node to review its configuration issues." : "Loaded the saved workspace definition.";
        }
        catch (Exception exception)
        {
            Error = $"Could not load the saved workspace. {exception.GetBaseException().Message}";
        }
    }
    private void Add(WorkspaceEntityKind kind, hierarchyKind? family = null)
    {
        var parent = Selected!;
        var childFamily = family ?? parent.Family;
        var stem = "New " + kind.ToString().ToLowerInvariant();
        var name = stem;
        for (var suffix = 2; parent.HasChildIdentity(kind, name); suffix++) name = stem + " " + suffix;
        var child = new WorkspaceTreeNode(kind, name, family: childFamily);
        parent.Children.Add(child);
        Selected = child;
        Status = $"Added {kind.ToString().ToLowerInvariant()} to the definition. Choose Save workspace to save it.";
    }
    private void CreateProjectVersion()
    {
        var source = Selected!;
        var parent = source.Parent!;
        var stem = source.Name + " v2";
        var name = stem;
        for (var suffix = 2; parent.HasChildIdentity(WorkspaceEntityKind.Project, name); suffix++) name = stem + " " + suffix;
        var version = new WorkspaceTreeNode(WorkspaceEntityKind.Project, name, family: source.Family);
        version.Editor!.LoadProject(source.Editor!.ToProjectSettings());
        parent.Children.Add(version);
        Selected = version;
        Status = "Created an editable project version with a new ID and no runs.";
    }
    private bool CanAddModule(hierarchyKind family) => CanAdd(WorkspaceEntityKind.Module) && (Selected!.IsWorkspace || Selected.Family == family);
    private bool CanAdd(WorkspaceEntityKind kind) => CanModifyWorkspace && Selected?.CanContain(kind) == true
        && (kind != WorkspaceEntityKind.Run || !HasStructuralErrors && Selected.Editor?.ValidationIssues.Any() != true);
    private bool CanAddExisting(WorkspaceEntityKind kind)
    {
        if (!CanAdd(kind) || !Directory.Exists(WorkspaceFolder)) return false;
        try { Selected!.GetFolderPath(WorkspaceFolder); return true; }
        catch (ArgumentException) { return false; }
    }
    public async Task AddExistingAsync(WorkspaceEntityKind kind)
    {
        if (kind is not (WorkspaceEntityKind.Module or WorkspaceEntityKind.Project) || !CanAddExisting(kind)) return;
        var parent = Selected!;
        try
        {
            var parentFolder = parent.GetFolderPath(WorkspaceFolder);
            var container = parentFolder;
            var initial = container;
            while (!Directory.Exists(initial)) initial = Path.GetDirectoryName(initial) ?? WorkspaceFolder;
            var selectedFolder = pickExistingFolder(new(kind, initial, container));
            if (selectedFolder is null) return;
            await RunAsync(async token =>
            {
                rejectedModuleImport = null;
                if (!Path.IsPathFullyQualified(selectedFolder)) throw new ArgumentException("Choose an absolute source folder.");
                var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(selectedFolder));
                var folderName = Sortopia.Runs.FolderName.validate(Path.GetFileName(folder));
                var destination = Path.Combine(container, folderName);
                WorkspaceFolderCopy? copy;
                WorkspaceTreeNode child;
                if (kind == WorkspaceEntityKind.Module)
                {
                    var import = await Task.Run(() => WorkspaceImport.PrepareModule(WorkspaceFolder, folder, destination, token), token);
                    child = WorkspaceTreeNode.FromModuleDocument(import.Definition);
                    copy = import.Copy;
                }
                else
                {
                    var import = await Task.Run(() => WorkspaceImport.PrepareProject(WorkspaceFolder, folder, destination, token), token);
                    child = WorkspaceTreeNode.FromProjectDocument(import.Definition);
                    copy = import.Copy;
                }
                token.ThrowIfCancellationRequested();
                parent.ValidateChildPlacement(child);
                var existingIds = Roots.SelectMany(root => root.DescendantsAndSelf()).Select(node => node.Id).ToHashSet();
                if (child.DescendantsAndSelf().FirstOrDefault(node => existingIds.Contains(node.Id)) is { } duplicate)
                    throw new ArgumentException($"'{duplicate.Name}' already exists in this workspace with the same ID. Use Copy and Paste on the existing item to create an editable copy without generated files.");
                if (kind == WorkspaceEntityKind.Module && FindModuleFunctionConflicts(child, parent).Count > 0)
                {
                    rejectedModuleImport = new(child, parent.Id, folder);
                    Status = $"Module '{child.Name}' was not imported because its function definitions conflict.";
                    return;
                }
                child.PendingCopy = copy;
                if (copy is not null) child.RememberImportLocations(copy.SourceFolder, copy.Id, copy.OriginalIds);
                parent.AddExistingChild(child);
                if (copy is null) child.RememberSavedLocations(WorkspaceFolder);
                Selected = child;
                Status = copy is null ? $"Added existing {kind.ToString().ToLowerInvariant()} '{child.Name}'. Save workspace to keep it in the definition."
                    : $"Added '{child.Name}' to the draft. Save workspace to copy it with its published results and checkpoints into {destination}.";
            });
        }
        catch (Exception exception) when (IsFolderError(exception)) { Error = exception.GetBaseException().Message; }
    }
    private bool RequiresRemovalSave(WorkspaceTreeNode node) => node.DescendantsAndSelf().Any(item => savedNodeIds.Contains(item.Id));
    // Don't pause the editors with a name error that would prevent committing the removal.
    private bool RemovalWouldBlockSave => Selected is { } node && RequiresRemovalSave(node)
        && Roots.SelectMany(root => root.DescendantsAndSelf()).Except(node.DescendantsAndSelf()).Any(item => item.NameError.Length > 0);
    public string RemoveHint => HasPendingRemoval ? PendingRemovalMessage
        : RemovalWouldBlockSave ? "Fix name errors on other items before removing this saved item."
        : "Remove from the draft. Save workspace deletes its saved files; Discard changes cancels removal. Further edits pause until the removal is saved or discarded.";
    private void Remove()
    {
        var removed = Selected!;
        if (RequiresRemovalSave(removed)) pendingRemovalName = removed.Name;
        if (HasPendingRemoval || removed.DescendantsAndSelf().Contains(cutNode)) ClearCut();
        var parent = Selected!.Parent!;
        parent.Children.Remove(Selected);
        Selected = parent;
        Status = removed.IsRun
            ? $"Removed run '{removed.Name}' from the draft. Save workspace to delete its definition, generated parameter files, and data unused by remaining runs. Discard changes cancels removal."
            : $"Removed '{removed.Name}' from the draft. Save workspace to delete its folder and all contents. Discard changes cancels removal.";
    }
    // Incomplete configurations can be moved and saved as drafts, just like other edits.
    private bool CanPaste => CanModifyWorkspace && !HasStructuralErrors && (copiedItem is not null
        ? CopyPasteError.Length == 0
        : cutNode is not null && Selected?.CanContain(cutNode) == true && !cutNode.DescendantsAndSelf().Contains(Selected) && !HasMoveFunctionConflicts);
    private void Cut()
    {
        copiedItem = null; copyPreview = null;
        ClearCut();
        cutNode = Selected!;
        cutNode.IsCut = true;
        OnPropertyChanged(nameof(HasCutItem));
        NotifyCommands();
        Status = $"Cut '{cutNode.Name}'. Select a parent and choose Paste. Press Escape in the tree to cancel.";
    }
    private void ClearCut()
    {
        if (cutNode is not null) cutNode.IsCut = false;
        cutNode = null;
        OnPropertyChanged(nameof(HasCutItem));
        NotifyCommands();
    }
    private void CancelCut()
    {
        ClearCut();
        Status = "Cut cancelled.";
    }
    public Task PasteAsync() => !CanPaste ? Task.CompletedTask : RunAsync(async token =>
    {
        if (copiedItem is not null) { PasteCopy(); return; }
        var node = cutNode!;
        var parent = Selected!;
        parent.ValidateChildPlacement(node);
        var destination = node.IsRun ? Path.Combine(parent.GetFolderPath(WorkspaceFolder), "runs", node.PathName)
            : Path.Combine(parent.GetFolderPath(WorkspaceFolder), node.PathName);
        if (!ReferenceEquals(parent, node.Parent) && !string.Equals(destination, node.SavedFolderPath, StringComparison.OrdinalIgnoreCase)
            && (Directory.Exists(destination) || File.Exists(destination)))
            throw new IOException($"The destination already exists. Choose another parent or folder name: {destination}");
        await PrepareImportedChildCopyAsync(node, destination, token);
        var oldParent = node.Parent!;
        oldParent.Children.Remove(node);
        // Append within the entity's typed collection, keeping modules/projects/runs grouped.
        var lastOfKind = parent.Children.LastOrDefault(child => child.Kind == node.Kind);
        var index = lastOfKind is null ? parent.Children.TakeWhile(child => child.Kind < node.Kind).Count() : parent.Children.IndexOf(lastOfKind) + 1;
        parent.Children.Insert(index, node);
        node.MarkMoved();
        ClearCut();
        Selected = node;
        Status = $"Moved '{node.Name}' under '{parent.Name}' in the draft. Save workspace to move it on disk.";
    });
    private async Task PrepareImportedChildCopyAsync(WorkspaceTreeNode node, string destination, CancellationToken token)
    {
        // A relocated child of an unsaved import becomes its own copy; exclude it from the parent copy.
        if (node.PendingCopy is null && node.ImportOriginId is { } originId && node.ImportSourcePath is { } source)
        {
            var origin = Roots.Single().DescendantsAndSelf().Select(item => item.PendingCopy).FirstOrDefault(copy => copy?.Id == originId)
                ?? throw new IOException("Save or discard the pending import before moving this child.");
            var copy = await Task.Run(() => origin.PrepareChild(WorkspaceFolder, source, destination, token), token);
            token.ThrowIfCancellationRequested();
            node.PendingCopy = copy;
            node.CopyOriginId = originId;
            node.CopyOriginRelativePath = Path.GetRelativePath(origin.SourceFolder, source);
            node.RememberImportLocations(source, copy.Id, copy.OriginalIds);
        }
    }
    private async Task PrepareLocationCopiesAsync(CancellationToken token)
    {
        var nodes = Roots.Single().DescendantsAndSelf().ToArray();
        // Visit parents before children so nested location edits use their nearest pending copy.
        foreach (var node in nodes)
        {
            if (!node.HasNamedFolder || node.PendingCopy is not null
                || node.ImportOriginId is not { } originId || node.ImportSourcePath is not { } source) continue;
            var origin = nodes.Single(item => item.PendingCopy?.Id == originId);
            var inheritedLocation = Path.Combine(origin.GetFolderPath(WorkspaceFolder), Path.GetRelativePath(origin.PendingCopy!.SourceFolder, source));
            var destination = node.GetFolderPath(WorkspaceFolder);
            if (!string.Equals(inheritedLocation, destination, StringComparison.Ordinal))
                await PrepareImportedChildCopyAsync(node, destination, token);
        }
    }
    private void DraftChanged()
    {
        savedConfigurationError = "";
        HasUnsavedChanges = true;
        EditValidationChanged();
    }
    private void DraftMetadataChanged()
    {
        RefreshMetadataSaveIssues();
        savedConfigurationError = "";
        HasUnsavedChanges = true;
        RetainedFolders = [];
        NotifyDraftProperties(metadataOnly: true);
    }
    private void NotifyDraftProperties(bool metadataOnly = false)
    {
        if (!metadataOnly) saveIssues = null;
        OnPropertyChanged(nameof(SelectedFolderPath));
        OnPropertyChanged(nameof(SelectedConfigurationPath));
        OnPropertyChanged(nameof(WorkspaceName));
        OnPropertyChanged(nameof(WorkspaceNameError));
        OnPropertyChanged(nameof(Error));
        OnPropertyChanged(nameof(OperationError));
        OnPropertyChanged(nameof(HasEditErrors));
        NotifyCommands(metadataOnly);
    }
    private void EditValidationChanged()
    {
        if (HasStructuralErrors) HasUnsavedChanges = true;
        RetainedFolders = [];
        NotifyDraftProperties();
    }
    public void RefreshDiskStatus()
    {
        if (IsBusy) return;
        workspaceFileIssue = "";
        try
        {
            workspaceFileState = WorkspaceFolder.Length == 0 ? WorkspaceFileState.NoFolder
                : !Directory.Exists(WorkspaceFolder) ? WorkspaceFileState.Unavailable
                : WorkspaceDefinitionFiles.Find(WorkspaceFolder, "workspace") is not null ? WorkspaceFileState.Saved : WorkspaceFileState.Missing;
        }
        catch (Exception exception) when (IsFolderError(exception))
        { workspaceFileState = WorkspaceFileState.Conflict; workspaceFileIssue = exception.Message; }
        missingComponents = Roots.Sum(root => root.RefreshDiskStatus(WorkspaceFolder));
        try { RefreshGeneratedLocks(); }
        catch (Exception exception) { KeepSealedAncestorsLocked(); Error = $"Could not refresh generated-parameter locks. {exception.GetBaseException().Message}"; }
        OnPropertyChanged(nameof(HasMissingComponents));
        OnPropertyChanged(nameof(MissingComponentsMessage));
        OnPropertyChanged(nameof(HasSavedWorkspace));
        OnPropertyChanged(nameof(ShowNewWorkspace));
        OnPropertyChanged(nameof(ShowWorkspaceEditor));
        OnPropertyChanged(nameof(WorkspaceFileStatus));
        OnPropertyChanged(nameof(WorkspaceNameError));
        NotifyCommands();
    }
    private void NotifyCommands(bool metadataOnly = false)
    {
        if (!metadataOnly) saveIssues = null;
        if (metadataOnly) RefreshMetadataInspector(); else RefreshInspector();
        NotifyCommandAvailability();
    }
    private void NotifyCommandAvailability()
    {
        NotifySaveValidation();
        NotifyMoveValidation();
        NotifyImportValidation();
        OnPropertyChanged(nameof(SelectedExecution));
        OnPropertyChanged(nameof(GenerationHint));
        OnPropertyChanged(nameof(GenerationInstructions));
        OnPropertyChanged(nameof(ResumeProjectEditingHint));
        OnPropertyChanged(nameof(ExportWorkspaceHint));
        NotifyRunParameterCommands();
        ResetGeneratedFilesCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(ResetGeneratedFilesHint));
        foreach (var property in new[] { nameof(AddProjectLabel), nameof(AddRunLabel), nameof(ShowRootModuleAction), nameof(ShowBranchModuleAction), nameof(ShowProjectAction), nameof(ShowRunAction), nameof(SelectionHint), nameof(PasteHint) }) OnPropertyChanged(property);
        OnPropertyChanged(nameof(IsBusy)); OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanModifyWorkspace)); OnPropertyChanged(nameof(HasPendingRemoval));
        OnPropertyChanged(nameof(PendingRemovalMessage)); OnPropertyChanged(nameof(RemoveHint));
        EditProjectQueryProjectionsCommand.RaiseCanExecuteChanged();
        OpenFunctionParameterCommand.RaiseCanExecuteChanged();
        foreach (var command in new[] { ReturnHomeCommand, InspectFilesCommand, BrowseWorkspaceFolderCommand, OpenFolderCommand, AddModuleCommand, AddBranchModuleCommand, AddProjectCommand, AddRunCommand, CreateProjectVersionCommand, ResumeProjectEditingCommand, EditProjectDefaultsCommand, SelectValueSourceCommand, AddExistingModuleCommand, AddExistingProjectCommand,
            RemoveCommand, CutCommand, CopyCommand, PasteCommand, CancelCutCommand, SaveWorkspaceCommand, ExportWorkspaceCommand, DiscardChangesCommand, CancelCommand })
            command.RaiseCanExecuteChanged();
    }
    public void Cancel() => cancellation?.Cancel();
    public Task SaveWorkspaceAsync() => !CanSaveWorkspace ? Task.CompletedTask : RunAsync(async token =>
    {
        try
        {
            var definition = Roots.Single().ToDocument();
            var original = savedWorkspace;
            await PrepareLocationCopiesAsync(token);
            var copies = Roots.Single().GetPendingCopies(WorkspaceFolder).ToArray();
            var moves = Roots.Single().GetPendingMoves(WorkspaceFolder);
            var result = await Task.Run(() => original is null ? WorkspaceFileStore.CreateDocument(WorkspaceFolder, definition, token, copies, moves)
                : WorkspaceFileStore.SaveDocument(definition, original, token, copies, moves), token);
            ReplaceDraftFromSavedWorkspace(result.Workspace, preserveTreeState: true);
            RetainedFolders = result.RetainedFolders;
            Error = string.Join(Environment.NewLine, result.CleanupWarnings);
            Status = $"Workspace '{definition.Definition.workspaceName}' saved." + (HasSaveIssues ? " Draft saved with configuration issues; you can close Sortopia and continue later." : "") + (result.CopiedFolders > 0
                ? $" Copied {result.CopiedFolders} imported {(result.CopiedFolders == 1 ? "component" : "components")}; sources are unchanged." : "")
                + (result.MovedFolders > 0 ? $" Moved {result.MovedFolders} {(result.MovedFolders == 1 ? "component" : "components")} with all contents." : "");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            Error = $"Could not save workspace ‘{WorkspaceName}’. {exception.GetBaseException().Message} Your edits are still open; correct the problem and save again.";
            Status = "Workspace changes have not been saved.";
        }
    });
    private async Task RunAsync(Func<CancellationToken, Task> action, bool refreshDiskStatus = true)
    {
        if (IsBusy || !CanEdit) return;
        using var source = new CancellationTokenSource();
        cancellation = source;
        NotifyCommands();
        Error = "";
        try { await action(source.Token); }
        catch (OperationCanceledException) { Status = "Workspace operation cancelled."; }
        catch (Exception exception) { Error = exception.GetBaseException().Message; }
        finally
        {
            cancellation = null;
            if (refreshDiskStatus) RefreshDiskStatus();
            else NotifyCommands();
        }
    }

    public Task<bool> ReturnHomeAsync() => TryNavigateAsync(discard =>
    {
        if (discard) DiscardEdits();
        returnHome();
    });

    public Task<bool> TryLeaveAsync() => TryNavigateAsync(discard => { if (discard) DiscardEdits(); });

    private void DiscardEdits()
    {
        if (savedWorkspace is not null) ReplaceDraftFromSavedWorkspace(savedWorkspace);
        else ResetDraft();
        Error = "";
        Status = "Unsaved workspace changes discarded.";
        RefreshDiskStatus();
    }

    private async Task<bool> TryNavigateAsync(Action<bool> navigate)
    {
        if (resolvingNavigation) return false;
        if (IsBusy)
        {
            Error = "Wait for the workspace operation to finish, or cancel it before leaving.";
            return false;
        }
        resolvingNavigation = true;
        NotifyCommands();
        try
        {
            var discard = false;
            if (HasUnsavedChanges || HasStructuralErrors)
            {
                switch (confirmUnsavedChanges())
                {
                    case WorkspaceUnsavedChoice.Cancel: return false;
                    case WorkspaceUnsavedChoice.Discard: discard = true; break;
                    case WorkspaceUnsavedChoice.Save:
                        if (!CanSaveWorkspace)
                        {
                            Error = SaveHint;
                            return false;
                        }
                        await SaveWorkspaceAsync();
                        if (HasUnsavedChanges || HasStructuralErrors || OperationError.Length > 0) return false;
                        break;
                    default: return false;
                }
            }
            navigate(discard);
            ClearCut();
            return true;
        }
        finally { resolvingNavigation = false; NotifyCommands(); }
    }

    public async Task BrowseWorkspaceFolderAsync()
    {
        if (IsBusy || resolvingNavigation) return;
        try
        {
            var selected = pickFolder(string.IsNullOrEmpty(WorkspaceFolder) ? null : WorkspaceFolder);
            if (selected is null) return;
            var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(selected));
            if (!Directory.Exists(folder)) throw new DirectoryNotFoundException($"Folder does not exist: {folder}");
            if (string.Equals(folder, WorkspaceFolder, StringComparison.OrdinalIgnoreCase)) return;
            await TryNavigateAsync(_ =>
            {
                settings.Save(folder);
                WorkspaceFolder = folder;
                Status = "Workspace root folder selected.";
                Error = "";
                OpenSelectedFolder();
                RefreshDiskStatus();
            });
        }
        catch (Exception exception) when (IsFolderError(exception))
        {
            Error = $"Could not set the Workspace folder. {exception.Message}";
        }
    }

    private static bool IsFolderError(Exception exception) =>
        exception is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}
