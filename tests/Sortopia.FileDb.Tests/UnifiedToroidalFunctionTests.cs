using Microsoft.FSharp.Collections;
using Sortopia.Core.Serialization;
using Sortopia.Evaluation.Sgd;
using Sortopia.Evaluation.Serialization;
using Sortopia.Functions;
using Sortopia.Runs;
using Sortopia.Workspaces.Serialization;
using Xunit;

namespace Sortopia.FileDb.Tests;

public sealed partial class PreparedExecutionTests
{
    [Theory]
    [InlineData("Standard")]
    [InlineData("Scan")]
    [InlineData("Diffuse")]
    public void MsufK_resumes_and_replays_lineage_with_a_six_channel_seed(string mode)
        => CheckToroidalBranch(false, mode == "Scan", mode == "Diffuse", unified: true, msufK: true);

    [Theory]
    [InlineData("Standard", 48)]
    [InlineData("Scan", 44)]
    [InlineData("Diffuse", 0)]
    public void MsufK_MaxPaths_applies_threshold_only_to_new_mutants_through_resume_and_lineage_replay(string mode, int minimum)
        => CheckToroidalBranch(false, mode == "Scan", mode == "Diffuse", unified: true, msufK: true, minPathCount: minimum);

    [Theory]
    [InlineData(false, "Standard")]
    [InlineData(false, "Scan")]
    [InlineData(false, "Diffuse")]
    [InlineData(true, "Standard")]
    [InlineData(true, "Scan")]
    [InlineData(true, "Diffuse")]
    public void Unified_toroidal_modes_resume_temporary_checkpoints_extend_permanent_checkpoints_and_reconstruct_lineage(bool msrs, string mode)
        => CheckToroidalBranch(msrs, mode == "Scan", mode == "Diffuse", unified: true);

    [Theory]
    [InlineData(false, "Standard")]
    [InlineData(false, "Scan")]
    [InlineData(false, "Diffuse")]
    [InlineData(true, "Standard")]
    [InlineData(true, "Scan")]
    [InlineData(true, "Diffuse")]
    public void Unified_modes_match_legacy_payloads_and_preserve_existing_files(bool msrs, string mode)
    {
        var branch = ToroidalBranch(msrs, mode == "Scan", mode == "Diffuse");
        var original = RunParameterFiles.loadFile(branch.Path);
        Completed(RunParameterExecution.executeFile(branch.Path, null!, Token));
        var savedFiles = Directory.GetFiles(branch.Folder, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, File.ReadAllBytes);
        var name = msrs ? ResultsFunctionNames.toroidalMsrsSimpleSgd : ResultsFunctionNames.toroidalMsuf4SimpleSgd;
        var definition = ResultsFunctionCatalog.require(name);
        var defaults = definition.ParameterSupport.Defaults.Invoke(new([], [], definition.RequiredParameters));
        var parameters = parameterSet.fromBindings(defaults.Select(binding => original.Parameters.TryFind(binding.KeyName)?.Value ?? binding));
        var unified = new runParameters(Guid.NewGuid(), original.ProjectId, original.RunId, Results(name, []), parameters,
            original.SetupInputs, original.SetNumber, original.SetupSetNumber, original.SetupSuffixStages, original.ResultsSuffixStages, original.Reporting, original.Sgd);
        var id = RunParameterFiles.saveWorkItem(branch.Folder, unified, Token);
        unified = RunParameterFiles.loadWorkItem(branch.Folder, id);
        Assert.Equal(ToroidalModeKind.fromString(mode), ToroidalMode.kind(unified.Parameters.TryFind(ParamKeys.toroidalModeKey).Value));
        var path = Path.Combine(branch.Folder, "runParameters", id + ".msgpack");
        List<int> progress = [];
        Completed(ExecuteWithGenerations(path, progress, Token));
        Assert.Equal(0, progress[0]); // Legacy results must not become a different function's resume checkpoint.
        foreach (var generation in new[] { 0, 2, 4 })
            Assert.Equal(MessagePackSetup.serialize(SorterPoolSetDto.fromDomain(RunOutputFiles.loadSnapshot(branch.Folder, original, generation, Token))),
                MessagePackSetup.serialize(SorterPoolSetDto.fromDomain(RunOutputFiles.loadSnapshot(branch.Folder, unified, generation, Token))));
        Assert.Equal(RunOutputFiles.loadSummaryHistory(branch.Folder, original, Token).Value.Summary,
            RunOutputFiles.loadSummaryHistory(branch.Folder, unified, Token).Value.Summary);
        foreach (var saved in savedFiles) Assert.Equal(saved.Value, File.ReadAllBytes(saved.Key));
        Completed(RunParameterExecution.executeFile(branch.Path, null!, Token));
        foreach (var saved in savedFiles) Assert.Equal(saved.Value, File.ReadAllBytes(saved.Key));

        var ids = new HashSet<Guid>();
        var temporaryIds = new HashSet<Guid>();
        foreach (var configuration in new[] { toroidalMode.NewStandard(new(10, 1)), toroidalMode.NewStandard(new(11, 1)),
            toroidalMode.NewStandard(new(10, 2)), toroidalMode.NewScan(new(10)), toroidalMode.NewScan(new(11)),
            toroidalMode.NewDiffuse(0), toroidalMode.NewDiffuse(1) })
        {
            var values = parameters.WithBinding(ParameterBinding.create(ParamKeys.toroidalModeKey, configuration));
            // Evolution includes the mode even if a project omits it from its display/query projection.
            var config = new resultsConfig("Results", name, definition.Version, [new(sortopiaDataType.NewSorterPoolSet(""), [])], []);
            var plan = FileResultsHost.planForRun(unified.ProjectId, config, values, unified.SetupInputs, unified.Reporting, unified.Sgd);
            var anchor = plan.Values.Single(output => output.SnapshotShape is { Value.Item1: 0 }).Key;
            Assert.True(temporaryIds.Add(TemporarySnapshots.identity(anchor, unified.Reporting)));
            foreach (var output in plan)
            {
                Assert.True(ids.Add(output.Value.Key.Id));
                Assert.Equal(configuration, output.Key.QueryParameters.TryFind(ParamKeys.toroidalModeKey).Value);
            }
        }
    }
}

public sealed class UnifiedToroidalContractTests
{
    [Theory]
    [InlineData("toroidal-standard.msuf4", "4", "Standard")]
    [InlineData("toroidal-standard.msrs", "4", "Standard")]
    [InlineData("toroidal-scan.msuf4", "3", "Scan")]
    [InlineData("toroidal-scan.msrs", "3", "Scan")]
    [InlineData("toroidal-diffuse.msuf4", "3", "Diffuse")]
    [InlineData("toroidal-diffuse.msrs", "3", "Diffuse")]
    public void Named_variants_require_one_compound_parameter_and_reject_other_cases(string suffix, string version, string mode)
    {
        var definition = ResultsFunctionCatalog.requireVersion("sorter-sgd." + suffix + ".simple", version);
        var parameters = parameterSet.fromBindings(definition.ParameterSupport.Defaults.Invoke(new([], [], definition.RequiredParameters)));
        Assert.Equal(ToroidalModeKind.fromString(mode), ToroidalMode.kind(ToroidalModeParameters.read(parameters)));
        foreach (var choice in ToroidalModeKind.all)
        {
            var changed = parameters.WithBinding(ParameterBinding.create(ParamKeys.toroidalModeKey, ToroidalMode.defaultForKind(choice)));
            if (choice == ToroidalModeKind.fromString(mode)) FunctionValidation.validate(definition, changed);
            else Assert.Throws<ArgumentException>(() => FunctionValidation.validate(definition, changed));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unified_contract_has_one_typed_mode_and_no_independent_case_parameters(bool msrs)
    {
        var name = msrs ? ResultsFunctionNames.toroidalMsrsSimpleSgd : ResultsFunctionNames.toroidalMsuf4SimpleSgd;
        var definition = ResultsFunctionCatalog.require(name);
        Assert.Equal("2", definition.Version);
        Assert.True(definition.SupportsEvolutionReporting);
        Assert.DoesNotContain(definition.RequiredParameters, key => key.Name is "MigrationInterval" or "MigrationCount" or "DwellTime" or "GridDiffusionSeed" or "InitialPoolSelection");
        Assert.Equal(parameterValueType.ToroidalMode, definition.RequiredParameters.Single(key => key.Name == "ToroidalMode").ValueType);
        Assert.Equal(!msrs, definition.RequiredParameters.Any(key => key.Name == "SeedModificationRate"));
        var parameters = parameterSet.fromBindings(definition.ParameterSupport.Defaults.Invoke(new([], [], definition.RequiredParameters)));
        Assert.Equal(ToroidalMode.defaultValue, ToroidalModeParameters.read(parameters));
        foreach (var mode in ToroidalModeKind.all)
            FunctionValidation.validate(definition, ToroidalModeParameters.write(ToroidalMode.defaultForKind(mode), parameters));
        var defaults = ListModule.OfSeq(parameters.ParamMap.Values.Where(value => value.KeyName != "ToroidalMode"));
        var span = ParameterSpan.fromTexts("ToroidalMode", parameterValueType.ToroidalMode,
            ["Standard(migrationInterval=0, migrationCount=1)", "Scan(dwellTime=5)", "Diffuse(gridDiffusionSeed=19)"]);
        Assert.Empty(definition.InputError.Invoke(defaults).Invoke([span]));
        var invalid = ParameterSpan.fromTexts("ToroidalMode", parameterValueType.ToroidalMode, ["Scan(dwellTime=0)"]);
        Assert.NotEmpty(definition.InputError.Invoke(defaults).Invoke([invalid]));
    }
}
