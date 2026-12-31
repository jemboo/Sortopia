using System.IO;
using Microsoft.FSharp.Core;
using Sortopia.FileDb;
using Sortopia.Functions;
using Sortopia.Models.Sorting;
using Sortopia.Runs;
using Sortopia.Workspaces.Serialization;

namespace Sortopia.WPF.ViewModels.Pages.Workspace;

public sealed partial class WorkspaceConfigurationViewModel
{
    // Resolve just the referenced folder. Enumerating other projects' effective
    // defaults here would recursively resolve every evolution project in the tree.
    internal Func<Guid, string?>? SourceFolder { get; set; }
    private (Guid Project, Guid Snapshot)? poolModelKey;
    private poolModelInfo? poolModel;
    private (string Key, string Value)[] poolQuery = [];
    private functionDefinition<FSharpFunc<runHost, Unit>>? poolDefinition;
    private string poolModelError = "";

    private void RememberPoolModel(Guid project, Guid snapshot, poolModelInfo? model)
    {
        poolModelKey = (project, snapshot);
        poolModel = model;
        poolDefinition = model is null ? null : SgdFunctions.toroidalForSavedKind(ResultsFunctionVersion, model.Kind);
        poolModelError = "";
    }

    // Reading EffectiveSetupDefaults here would itself resolve all source
    // projects, including this project's results. Read only the raw settings.
    private parameterBindingDto[] PreviewDefaults() => frozenSettings?.setupParameterDefaults ??
        MergeDefaults(Parent?.PreviewDefaults() ?? [], SetupParameterDefaultsOverride.IsOverridden ? SetupParameterDefaults : [])
            .Where(row => !excludedSetupDefaults.Contains(row.keyName)).ToArray();

    private static IEnumerable<parameterBinding> ValidQuery(parameterBindingDto[] defaults)
    {
        foreach (var row in defaults)
        {
            parameterBinding binding;
            try { binding = ParameterBindingDto.toDomain(row); }
            catch (ArgumentException) { continue; }
            yield return binding;
        }
    }

    private poolModelInfo? SourceModel()
    {
        if (ResultsFunctionName != ResultsFunctionNames.toroidalSgd || !ShowPoolSnapshotSource) return null;
        if (IsRun) return Parent?.SourceModel();
        var input = EffectiveSetupDataTypes.FirstOrDefault(item => item.dataType.kind == "SorterPoolSet");
        var project = input?.sourceProjectId ?? Guid.Empty;
        var snapshot = input?.sourceData?.DataId ?? Guid.Empty;
        if (project == Guid.Empty) return null;
        var defaults = snapshot == Guid.Empty ? PreviewDefaults() : [];
        if (poolModel is not null && poolModelKey == (project, snapshot)
            && (snapshot != Guid.Empty || poolQuery.SequenceEqual(defaults.Select(d => (d.keyName, d.value)))))
            return poolModel;
        poolQuery = defaults.Select(d => (d.keyName, d.value)).ToArray();
        RememberPoolModel(project, snapshot, null);
        try
        {
            var folder = SourceFolder is null ? sources().FirstOrDefault(p => p.Id == project)?.Folder : SourceFolder(project);
            if (string.IsNullOrEmpty(folder)) return null;
            var directory = Path.Combine(folder, "data", "results", "SorterPoolSet");
            if (!Directory.Exists(directory)) return null;
            var model = snapshot != Guid.Empty
                ? PoolModelMetadata.preview(Path.Combine(directory, snapshot + ".msgpack"), CancellationToken.None)
                : PoolModelMetadata.tryPreviewInitial(directory, project, ValidQuery(defaults), CancellationToken.None)?.Value;
            RememberPoolModel(project, snapshot, model);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            poolModelError = error.GetBaseException().Message;
        }
        return poolModel;
    }

    private functionDefinition<FSharpFunc<runHost, Unit>> ResultsDefinition()
    {
        if (SourceModel() is not null && (IsRun ? Parent : this)?.poolDefinition is { } selected)
            return selected;
        return ResultsFunctionCatalog.forSavedVersion(ResultsFunctionName, ResultsFunctionVersion);
    }

    private paramKeyDescriptor[] ResultsRequirements()
    {
        var definition = ResultsDefinition();
        if (definition.SourceSpecificKeys.IsEmpty) return definition.RequiredParameters.ToArray();
        // Until a source exists, retain any settings already supplied by a draft.
        var existing = ResultsParameterDefaults.Select(row => row.Key)
            .Concat(Parent?.EffectiveOutputDefaults.Select(row => row.keyName) ?? [])
            .Concat(EffectiveResultsDataTypes.SelectMany(output => output.queryParameterKeys))
            .Concat(frozenSettings?.resultsParameterDefaults?.Select(row => row.keyName) ?? []);
        return definition.ParametersFor(existing).ToArray();
    }

    public string ToroidalSourceHint => ResultsFunctionName != ResultsFunctionNames.toroidalSgd ? ""
        : SourceModel() is { } info ? $"Encoding · {SorterEncoding.toString(info.Kind.Encoding)}    Ordering · {(info.Kind.IsRanked ? "Ranked" : "Index")}    Activation · {info.Kind.Activation}    Channels · {info.Channels}    Pools · {info.PoolCount}"
        : poolModelError.Length > 0 ? poolModelError
        : "Choose a source SorterPoolSet or snapshot to show its mutation parameters.";

    private bool OfferResultsFunction(string name) =>
        name == ResultsFunctionName || !name.StartsWith("sorter-sgd.toroidal", StringComparison.Ordinal)
        || name == ResultsFunctionNames.toroidalSgd;
}
