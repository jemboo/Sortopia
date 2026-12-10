using System.IO;
using Sortopia.Core.Serialization;
using Sortopia.Workspaces.Serialization;

namespace Sortopia.WPF.ViewModels.Pages.Workspace;

// Capture editor values, not live tree nodes or disk folders. Every paste gets its
// own IDs and mutable DTOs, even after the source is edited, removed, or reopened.
internal sealed class WorkspaceCopySnapshot
{
    private readonly WorkspaceEntityKind kind;
    private readonly Sortopia.Workspaces.hierarchyKind family;
    private readonly Guid id;
    private readonly string name;
    private readonly byte[] settings;
    private readonly WorkspaceCopySnapshot[] children;

    internal WorkspaceCopySnapshot(WorkspaceTreeNode source)
    {
        kind = source.Kind; family = source.Family; id = source.Id; name = source.Name;
        settings = kind switch
        {
            WorkspaceEntityKind.Module => MessagePackSetup.serialize(source.Editor!.ToModuleOverrides()),
            WorkspaceEntityKind.Project => MessagePackSetup.serialize(ProjectSettings(source)),
            WorkspaceEntityKind.Run => MessagePackSetup.serialize(source.Editor!.ToRunInputs(source.Id, source.Name, source.Parent!.Id)),
            _ => throw new InvalidOperationException("Select a module, project, or run to copy.")
        };
        children = source.Children.Select(child => new WorkspaceCopySnapshot(child)).ToArray();
    }

    private static projectLocalSettingsDto ProjectSettings(WorkspaceTreeNode source)
    {
        if (!source.IsSealed) return source.Editor!.ToLocalSettings();
        // Keep the editing choices retained when generation sealed the project.
        var retained = ProjectLifecycle.localSettings(source.Editor!.ToProjectState(null!, null));
        if (retained is not null) return retained;
        var local = source.Editor.ToLocalSettings();
        var snapshot = source.Editor.ToProjectSettings();
        var inherited = source.Parent?.Editor?.ToProjectSettings();
        // Programmatic sealed snapshots may have no editing state. Do not bring
        // back defaults that their runs already supply through parameter spans.
        string[] Exclusions(bool setup)
        {
            var defaults = (setup ? inherited?.setupParameterDefaults : inherited?.resultsParameterDefaults) ?? [];
            var spans = source.Children.SelectMany(child => setup ? child.Editor!.SetupParameters : child.Editor!.ResultsParameters);
            return defaults.Select(binding => binding.keyName).Concat(spans.Select(span => span.Key))
                .Except((setup ? snapshot.setupParameterDefaults : snapshot.resultsParameterDefaults).Select(binding => binding.keyName))
                .Distinct().ToArray();
        }
        local.excludedResultsDefaults = Exclusions(false);
        local.excludedSetupDefaults = Exclusions(true);
        return local;
    }

    internal WorkspaceTreeNode CreateCopy()
    {
        var ids = new Dictionary<Guid, Guid>();
        void Allocate(WorkspaceCopySnapshot item)
        {
            ids.Add(item.id, Guid.NewGuid());
            foreach (var child in item.children) Allocate(child);
        }
        Allocate(this);
        return Create(ids);
    }

    private WorkspaceTreeNode Create(Dictionary<Guid, Guid> ids)
    {
        Guid Map(Guid source) => ids.GetValueOrDefault(source, source);
        void Remap(setupSourceConfigDto[]? sources)
        { foreach (var source in sources ?? []) if (source.sourceData is null) source.sourceProjectId = Map(source.sourceProjectId); }
        var copy = new WorkspaceTreeNode(kind, name, ids[id], family);
        switch (kind)
        {
            case WorkspaceEntityKind.Module:
                var module = MessagePackSetup.deserialize<moduleOverridesDto>(settings);
                Remap(module.setupSources);
                copy.Editor!.LoadModuleOverrides(module);
                break;
            case WorkspaceEntityKind.Project:
                var local = MessagePackSetup.deserialize<projectLocalSettingsDto>(settings);
                Remap(local.setupSources);
                copy.Editor!.LoadLocalSettings(local);
                break;
            case WorkspaceEntityKind.Run:
                copy.Editor!.LoadRun(MessagePackSetup.deserialize<runDto>(settings));
                break;
        }
        foreach (var child in children) copy.Children.Add(child.Create(ids));
        return copy;
    }
}

public sealed partial class WorkspacePageViewModel
{
    private WorkspaceCopySnapshot? copiedItem;
    private WorkspaceTreeNode? copyPreview;
    private bool CanCopy => CanModifyWorkspace && !HasStructuralErrors && Selected?.Parent is not null;
    public string CopyHint => "Copy configuration and runs with new IDs. Saved results, checkpoints, and generated parameter files are not copied (Ctrl+C in the tree).";
    private string CopyPasteError
    {
        get
        {
            if (copyPreview is null || Selected is null) return "Select a parent for the copied item.";
            if (!Selected.CanContain(copyPreview))
                return $"A {copyPreview.KindLabel.ToLowerInvariant()} cannot be placed in a {Selected.KindLabel.ToLowerInvariant()}. Choose a matching parent.";
            if (copyPreview.Kind == WorkspaceEntityKind.Module && FindModuleFunctionConflicts(copyPreview, Selected).Count > 0)
                return $"Cannot paste a copy of '{copyPreview.Name}' here: a setup or results function would be defined more than once along a module path. Choose a parent without a conflicting function definition.";
            return "";
        }
    }
    private void Copy()
    {
        try
        {
            var snapshot = new WorkspaceCopySnapshot(Selected!);
            var preview = snapshot.CreateCopy();
            ClearCut();
            copiedItem = snapshot; copyPreview = preview;
            Error = "";
            Status = $"Copied '{preview.Name}'. Select a parent and choose Paste to create an editable copy of its configuration and runs, without generated files.";
            NotifyCommands();
        }
        catch (Exception exception) { Error = $"Could not copy the selection. {exception.GetBaseException().Message}"; }
    }
    private void PasteCopy()
    {
        var parent = Selected!;
        var copy = copiedItem!.CreateCopy();
        var originalName = copy.Name;
        var name = originalName;
        for (var suffix = 1; ; suffix++)
        {
            copy.Name = name;
            var destination = Path.Combine(parent.GetFolderPath(WorkspaceFolder), copy.IsRun ? "runs" : "", copy.PathName);
            if (!parent.HasChildIdentity(copy.Kind, name) && !Directory.Exists(destination) && !File.Exists(destination)) break;
            name = originalName + " copy" + (suffix == 1 ? "" : " " + suffix);
        }
        parent.ValidateChildPlacement(copy);
        var last = parent.Children.LastOrDefault(child => child.Kind == copy.Kind);
        var index = last is null ? parent.Children.TakeWhile(child => child.Kind < copy.Kind).Count() : parent.Children.IndexOf(last) + 1;
        parent.Children.Insert(index, copy);
        Selected = copy;
        Status = $"Pasted '{copy.Name}' under '{parent.Name}' in the draft. Save workspace to keep the copy. Generated files are not copied.";
    }
}
