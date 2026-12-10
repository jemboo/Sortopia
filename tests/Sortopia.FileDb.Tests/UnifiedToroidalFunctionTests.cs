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
        var parameters = parameterSet.fromBindings(defaults.Select(binding => original.Parameters.TryFind(binding.KeyName)?.Value ?? binding))
            .WithBinding(ParameterBinding.create(ParamKeys.toroidalModeKey, ToroidalModeKind.fromString(mode)));
        var unified = new runParameters(Guid.NewGuid(), original.ProjectId, original.RunId, Results(name, []), parameters,
            original.SetupInputs, original.SetNumber, original.SetupSetNumber, original.SetupSuffixStages, original.ResultsSuffixStages, original.Reporting, original.Sgd);
        var id = RunParameterFiles.saveWorkItem(branch.Folder, unified, Token);
        unified = RunParameterFiles.loadWorkItem(branch.Folder, id);
        Assert.Equal(ToroidalModeKind.fromString(mode), unified.Parameters.TryFind(ParamKeys.toroidalModeKey).Value);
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
        foreach (var choice in ToroidalModeKind.all)
        {
            var values = parameters.WithBinding(ParameterBinding.create(ParamKeys.toroidalModeKey, choice));
            // Evolution includes the mode even if a project omits it from its display/query projection.
            var config = new resultsConfig("Results", name, "1", [new(sortopiaDataType.NewSorterPoolSet(""), [])], []);
            var plan = FileResultsHost.planForRun(unified.ProjectId, config, values, unified.SetupInputs, unified.Reporting, unified.Sgd);
            var anchor = plan.Values.Single(output => output.SnapshotShape is { Value.Item1: 0 }).Key;
            Assert.True(temporaryIds.Add(TemporarySnapshots.identity(anchor, unified.Reporting)));
            foreach (var output in plan)
            {
                Assert.True(ids.Add(output.Value.Key.Id));
                Assert.Equal(choice, output.Key.QueryParameters.TryFind(ParamKeys.toroidalModeKey).Value);
            }
        }
    }
}

public sealed class UnifiedToroidalContractTests
{
    // Captured from the installed build before unified functions were added.
    [Theory]
    [InlineData("toroidal-diffuse.msrs", "2", "67f1d3ea-c478-274c-87b5-c6cb2827164f", "641f7617-4cbe-1e4d-c6bd-bec4883a3cb3")]
    [InlineData("toroidal-diffuse.msuf4", "2", "eb700627-4549-ac18-cca6-c0e00bb2eca8", "45b28175-8eb4-68fc-00e3-e06f10dc7de2")]
    [InlineData("toroidal-scan.msrs", "2", "953e8f6c-224e-1a4b-4ce2-b1ebd476e90d", "7e32dcfd-f028-5eaa-52f5-e4d3225c00fa")]
    [InlineData("toroidal-scan.msuf4", "2", "f7406d01-1586-65e8-c3b4-3d163658f6f4", "dc30007c-b40d-6629-da68-0413dea83c70")]
    [InlineData("toroidal-standard.msrs", "3", "e2d000c7-1619-c1f1-ff3e-9654178b8f95", "893b66d0-5a97-3e85-3653-5d71e09520bc")]
    [InlineData("toroidal-standard.msuf4", "3", "7402f7d3-8800-87c1-9bdf-84180aa4fa2c", "46ce8346-1f7d-b209-d7ec-d8599e1e86f5")]
    public void Legacy_function_versions_and_saved_identities_are_unchanged(string suffix, string version, string id, string queryId)
    {
        var name = "sorter-sgd." + suffix + ".simple";
        var definition = ResultsFunctionCatalog.requireVersion(name, version);
        Assert.DoesNotContain(definition.RequiredParameters, key => key.Name == "ToroidalMode");
        var parameters = parameterSet.fromBindings(definition.ParameterSupport.Defaults.Invoke(new([], [], definition.RequiredParameters)));
        var output = Assert.Single(definition.Outputs);
        var key = DataKey.create(Guid.Parse("94fd7641-6d83-4727-a7e7-14a913a5c536"), "Results", false, name, definition.Version,
            output.DataType, output.ParameterKeys, parameters, []);
        Assert.Equal(Guid.Parse(id), key.Id);
        Assert.Equal(Guid.Parse(queryId), key.QueryId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Unified_contract_has_typed_modes_defaults_and_only_validates_active_controls(bool msrs)
    {
        var name = msrs ? ResultsFunctionNames.toroidalMsrsSimpleSgd : ResultsFunctionNames.toroidalMsuf4SimpleSgd;
        var definition = ResultsFunctionCatalog.require(name);
        Assert.Equal("1", definition.Version);
        Assert.True(definition.SupportsEvolutionReporting);
        Assert.DoesNotContain(definition.RequiredParameters, key => key.Name is "InitialPoolSelection" or "InitialSorterSelection" or "InitialSorterModelCount");
        Assert.Equal(parameterValueType.ToroidalMode, definition.RequiredParameters.Single(key => key.Name == "ToroidalMode").ValueType);
        Assert.Equal(!msrs, definition.RequiredParameters.Any(key => key.Name == "SeedModificationRate"));
        var parameters = parameterSet.fromBindings(definition.ParameterSupport.Defaults.Invoke(new([], [], definition.RequiredParameters)));
        Assert.Equal(toroidalModeKind.Standard, parameters.TryFind(ParamKeys.toroidalModeKey).Value);
        Assert.Equal(10, parameters.TryFind(ParamKeys.migrationIntervalKey).Value);
        Assert.Equal(1, parameters.TryFind(ParamKeys.migrationCountKey).Value);
        Assert.Equal(10, parameters.TryFind(ParamKeys.dwellTimeKey).Value);
        Assert.Equal(0, parameters.TryFind(ParamKeys.gridDiffusionSeedKey).Value);
        Assert.Equal(new[] { "Standard", "Scan", "Diffuse" }, ParameterValue.choices(parameterValueType.ToroidalMode));
        foreach (var mode in ToroidalModeKind.all)
        {
            var chosen = parameters.WithBinding(ParameterBinding.create(ParamKeys.toroidalModeKey, mode));
            FunctionValidation.validate(definition, chosen);
            foreach (var (key, bad, active) in new[] {
                (ParamKeys.migrationIntervalKey, 0, mode == toroidalModeKind.Standard), (ParamKeys.migrationCountKey, -1, mode == toroidalModeKind.Standard),
                (ParamKeys.dwellTimeKey, 0, mode == toroidalModeKind.Scan), (ParamKeys.gridDiffusionSeedKey, -1, mode == toroidalModeKind.Diffuse) })
            {
                var changed = chosen.WithBinding(ParameterBinding.create(key, bad));
                if (active) Assert.Throws<ArgumentException>(() => FunctionValidation.validate(definition, changed));
                else FunctionValidation.validate(definition, changed);
            }
        }
        var bindings = ListModule.OfSeq(parameters.ParamMap.Values.Where(binding => binding.KeyName != "ToroidalMode"));
        var modes = ParameterSpan.fromTexts("ToroidalMode", parameterValueType.ToroidalMode, ["Scan", "Diffuse"]);
        Assert.Empty(definition.InputError.Invoke(bindings).Invoke([modes]));
        var invalid = ListModule.OfSeq(bindings.Select(binding => binding.KeyName == "GridDiffusionSeed" ? ParameterBinding.create(ParamKeys.gridDiffusionSeedKey, -1) : binding));
        Assert.Contains("GridDiffusionSeed", definition.InputError.Invoke(invalid).Invoke([modes]));
    }

    [Theory]
    [InlineData("Standard")]
    [InlineData("Scan")]
    [InlineData("Diffuse")]
    public void Toroidal_mode_round_trips_as_a_typed_canonical_value(string text)
    {
        var binding = ParameterBinding.create(ParamKeys.toroidalModeKey, ToroidalModeKind.fromString(text));
        Assert.Equal(binding, ParameterBinding.fromText("ToroidalMode", parameterValueType.ToroidalMode, " " + text.ToLowerInvariant() + " "));
        Assert.Equal(binding, ParameterBindingDto.toDomain(MessagePackSetup.deserialize<parameterBindingDto>(MessagePackSetup.serialize(ParameterBindingDto.fromDomain(binding)))));
        Assert.Equal(text, binding.FormattedValue);
        Assert.Equal(ToroidalModeKind.fromString(text), ParameterValue.tryGet<toroidalModeKind>(binding.Value).Value);
        Assert.Throws<ArgumentException>(() => ParameterBinding.fromText("ToroidalMode", parameterValueType.Text, text));
        Assert.Throws<ArgumentException>(() => ParameterBinding.fromText("ToroidalMode", parameterValueType.ToroidalMode, "Other"));
    }
}
