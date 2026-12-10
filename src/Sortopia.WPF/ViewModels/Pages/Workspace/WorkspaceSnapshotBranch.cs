using System.IO;
using Microsoft.FSharp.Core;
using Sortopia.Core.Serialization;
using Sortopia.Evaluation.Sgd;
using Sortopia.FileDb;
using Sortopia.Functions;
using Sortopia.Runs;
using Sortopia.Workspaces;
using Sortopia.Workspaces.Serialization;
using Sortopia.WPF.ViewModels.Shared;

namespace Sortopia.WPF.ViewModels.Pages.Workspace;

public sealed partial class WorkspacePageViewModel
{
    public async Task<bool> BranchFromSnapshotAsync(string snapshotPath, Guid? sourceRunId = null)
    {
        if (IsBusy || resolvingNavigation) return false;
        var source = await Task.Run(() => SnapshotBranch.read(snapshotPath,
            sourceRunId is { } id ? FSharpOption<Guid>.Some(id) : null, CancellationToken.None));
        var projectFolder = Directory.GetParent(snapshotPath)!.Parent!.Parent!.Parent!.FullName;
        var target = ProducingRun.Find(projectFolder, source.Snapshot.ProjectId, source.Invocation.RunId)
            ?? throw new InvalidOperationException("Open this snapshot in its original workspace before branching.");
        if (!await OpenProducingRunAsync(target)) return false;
        if (!CanModifyWorkspace) return false;
        var sourceProject = Selected!.Parent!;
        var root = Roots.Single();
        var stem = $"{sourceProject.Name} g{source.Generation} branch";
        var name = stem;
        for (var suffix = 2; root.HasChildIdentity(WorkspaceEntityKind.Module, name)
            || Directory.Exists(Path.Combine(WorkspaceFolder, name)) || File.Exists(Path.Combine(WorkspaceFolder, name)); suffix++) name = $"{stem} {suffix}";

        var function = BranchFunction(source.Invocation.Results.FunctionName);
        var definition = ResultsFunctionCatalog.require(function);
        var parameters = source.Invocation.Parameters.ParamMap.Values
            .Where(binding => definition.RequiredParameters.Any(key => key.Name == binding.KeyName))
            .Select(binding => binding.KeyName == "DistinctSorterHashes" && binding.ValueType == parameterValueType.Boolean
                ? ParameterBinding.fromText(binding.KeyName, parameterValueType.DistinctSorterHashes, bool.Parse(binding.FormattedValue) ? "Global" : "None") : binding).ToList();
        if (source.Invocation.Results.FunctionName.Contains(".toroidal-") && !parameters.Any(binding => binding.KeyName == "ToroidalMode"))
        {
            var mode = source.Invocation.Results.FunctionName.Contains("toroidal-scan") ? toroidalModeKind.Scan
                : source.Invocation.Results.FunctionName.Contains("toroidal-diffuse") ? toroidalModeKind.Diffuse : toroidalModeKind.Standard;
            parameters.Add(ParameterBinding.create(ParamKeys.toroidalModeKey, mode));
        }
        var missing = definition.RequiredParameters.Where(key => parameters.All(binding => binding.KeyName != key.Name)).ToArray();
        parameters.AddRange(definition.ParameterSupport.Defaults.Invoke(new(
            Microsoft.FSharp.Collections.ListModule.OfSeq(parameters), [], Microsoft.FSharp.Collections.ListModule.OfArray(missing))));
        FunctionValidation.validate(definition, parameterSet.fromBindings(Microsoft.FSharp.Collections.ListModule.OfSeq(parameters)));

        var module = new WorkspaceTreeNode(WorkspaceEntityKind.Module, name, family: hierarchyKind.Branch);
        module.Editor!.LoadModuleOverrides(new moduleOverridesDto {
            resultsFunctionName = function, setupFunctionName = SetupFunctionNames.poolSource,
            resultsParameterDefaults = [], setupParameterDefaults = [],
            excludedResultsDefaults = [], excludedSetupDefaults = [], setupSources = []
        });
        var project = new WorkspaceTreeNode(WorkspaceEntityKind.Project, "Evolution", family: hierarchyKind.Branch);
        project.Editor!.LoadLocalSettings(new projectLocalSettingsDto {
            description = $"Branched from {sourceProject.Name}, generation {source.Generation}. Snapshot {source.Snapshot.Id:D}. Starts at generation zero.",
            resultsDatabaseName = "Results", setupDatabaseName = "Setup",
            resultsQueries = definition.SortopiaDataTypes.Select(type => new resultsDataTypeConfigDto { dataType = SortopiaDataTypeDto.fromDomain(type), queryParameterKeys = [] }).ToArray(),
            setupQueries = new[] { source.Snapshot.DataType, source.Tests.DataType }.Select(type => new resultsDataTypeConfigDto { dataType = SortopiaDataTypeDto.fromDomain(type), queryParameterKeys = [] }).ToArray(),
            resultsParameterDefaults = parameters.Select(ParameterBindingDto.fromDomain).ToArray(), setupParameterDefaults = [],
            setupSources = new[] { source.Snapshot, source.Tests }.Select(reference => SetupSourceConfigDto.fromDomain(SnapshotBranch.source(reference))).ToArray(),
            excludedResultsDefaults = [], excludedSetupDefaults = []
        });
        var run = new WorkspaceTreeNode(WorkspaceEntityKind.Run, "Run", family: hierarchyKind.Branch);
        var inputs = new runDto {
            schemaVersion = RunDtoSchema.version, runKind = "branch", id = run.Id, parentProjectId = project.Id, runName = run.Name,
            resultsParameterSpans = [], setupParameterSpans = [], linkedParameterKeys = [],
            sgd = source.Invocation.Sgd, reporting = source.Invocation.Reporting
        };
        run.Editor!.LoadRun(MessagePackSetup.deserialize<runDto>(MessagePackSetup.serialize(inputs)));
        project.Children.Add(run);
        module.Children.Add(project);
        root.Children.Add(module);
        Selected = project;
        SelectConfigurationItem("resultsDefaults");
        Status = $"Created a branch from generation {source.Generation}. Edit its evolution parameters, then save and generate run parameters. The branch starts at generation zero.";
        return true;
    }

    private static string BranchFunction(string source)
    {
        var family = source.EndsWith(".msuf4.simple", StringComparison.Ordinal) ? "msuf4.simple"
            : source.EndsWith(".msrs.simple", StringComparison.Ordinal) ? "msrs.simple"
            : throw new InvalidOperationException("This snapshot's model family does not support pool-seeded evolution.");
        return $"sorter-sgd.{(source.StartsWith("sorter-sgd.toroidal", StringComparison.Ordinal) ? "toroidal" : "from-pools")}.{family}";
    }
}
