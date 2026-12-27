namespace Sortopia.Functions

open System
open FSharp.UMX
open Sortopia.Runs

module FunctionConfiguration =
    let private version name saved current =
        if String.IsNullOrWhiteSpace saved then invalidArg "functionVersion" $"Function '{name}' needs a saved version."
        if saved <> current then invalidOp $"Function '{name}' is fixed at version {saved} in this project, but the installed version is {current}. Create a new project version to execute the current function. Existing saved data remains readable."

    let private validateProjections acceptsSetupKey (definition: functionDefinition<'executor>) (outputs: Map<sortopiaDataType, string<paramKeyName> list>) =
        if (outputs |> Map.toList |> List.map fst) <> definition.SortopiaDataTypes then
            invalidArg "dataTypes" "Saved data types, including their text, must exactly match the selected function."
        let required = (if definition.ParametersFromSources then ParamKeys.all else definition.RequiredParameters) |> List.map (fun key -> key.Name) |> Set.ofList
        for dataType in definition.SortopiaDataTypes do
            let actual = outputs[dataType]
            let valid key = required.Contains key || acceptsSetupKey dataType key
            if not (List.forall valid actual) || actual.Length <> (Set.ofList actual).Count then
                invalidArg "queryParameterKeys" $"Query keys for '{dataType}' must be unique required parameters of the selected function or query keys of its setup inputs."

    let validateOutputs definition outputs = validateProjections (fun _ _ -> false) definition outputs

    // Algorithm inputs and the snapshot's own sampling coordinates take precedence.
    let canCarrySetupKey (definition: functionDefinition<resultsFunction>) key =
        not (definition.RequiredParameters |> List.exists (fun p -> p.Name = key))
        && not (definition.SupportsEvolutionReporting &&
                (key = ParamKeys.snapshotIntervalKey.Name || key = ParamKeys.generationCurrentKey.Name || key = ParamKeys.generationFirstKey.Name))

    let resultsSpanKeys (config: resultsConfig) =
        let definition = ResultsFunctionCatalog.forSavedVersion config.FunctionName config.FunctionVersion
        config.QueryParameterKeys |> List.filter (fun key -> definition.RequiredParameters |> List.exists (fun p -> p.Name = key))

    // A sealed snapshot remains readable when the installed implementation changes.
    let private validateResultsWithSetup (setup: setupConfig option) (config: resultsConfig) =
        let definition = ResultsFunctionCatalog.forSavedVersion config.FunctionName config.FunctionVersion
        if String.IsNullOrWhiteSpace config.FunctionVersion then invalidArg "resultsFunctionVersion" "A results function version is required."
        if config.FunctionVersion = definition.Version then
            let dependencies = definition.OutputDependencies
            let carried dataType key =
                canCarrySetupKey definition key &&
                setup |> Option.exists (fun settings -> settings.Outputs |> List.exists (fun input ->
                    List.contains input.DataType dependencies[dataType] && List.contains key input.QueryParameterKeys))
            validateProjections carried definition config.DataTypes
            FunctionValidation.validateDefaults definition config.ParameterDefaults

    let validateResults config = validateResultsWithSetup None config
    let validateProjectResults (project: projectConfiguration) = validateResultsWithSetup project.Setup project.Results

    /// Portable invocations have frozen setup references, not the producer's
    /// workspace. Accept typed metadata only on projections with dependencies.
    let validateResultsInvocation (definition: functionDefinition<resultsFunction>) (config: resultsConfig) (parameters: parameterSet) =
        let dependencies = definition.OutputDependencies
        let carried dataType key =
            not dependencies[dataType].IsEmpty && canCarrySetupKey definition key && (ParamKeys.tryFind key).IsSome
        validateProjections carried definition config.DataTypes
        let extra = config.QueryParameterKeys |> List.filter (canCarrySetupKey definition)
        if extra.IsEmpty then FunctionValidation.validate definition parameters
        else
            FunctionParameters.validate (definition.ParametersFor parameters.ParamMap.Keys @ FunctionParameters.sourceRequirements extra) parameters
            FunctionParameters.project definition.RequiredParameters parameters |> FunctionValidation.validate definition

    let requiresSource name dataType =
        let definition = SetupFunctionCatalog.require name
        List.contains dataType definition.SourceDataTypes

    let usesSourceGeneration (config: setupConfig) =
        config.ParameterDefaults |> List.exists (fun binding -> binding.KeyName = ParamKeys.sourceGenerationKey.Name)
        || config.Outputs |> List.exists (fun entry -> List.contains ParamKeys.sourceGenerationKey.Name entry.QueryParameterKeys)

    let private sourceContract (config: setupConfig) (entry: setupDataTypeConfig) (source: sourceProjectSnapshot) =
        let keys = source.Results.DataTypes |> Map.tryFind entry.DataType |> Option.defaultValue []
        ResultsSourceContracts.forSetup config.FunctionName (usesSourceGeneration config) entry.SourceData.IsSome
            source.Results.FunctionName entry.DataType keys

    let validateSetupSource (config: setupConfig) (entry: setupDataTypeConfig) (source: sourceProjectSnapshot) =
        match SetupFunctionCatalog.functions |> Map.tryFind config.FunctionName with
        | Some definition when definition.ParametersFromSources && config.FunctionVersion = definition.Version && entry.SourceData.IsNone ->
            let contract = sourceContract config entry source
            SourceContracts.requireParameters contract |> ignore
            let outside = SourceContracts.missingQueryKeys entry.QueryParameterKeys contract
            if not outside.IsEmpty then
                let names = System.String.Join(", ", outside)
                invalidArg "queryParameterKeys" $"Setup query keys for '{entry.DataType}' must be a subset of source project '{source.ProjectName}' results query keys. Unsupported keys: {names}."
        | _ -> ()

    let validateSetup requireSources (config: setupConfig) =
        let definition = SetupFunctionCatalog.forSavedVersion config.FunctionName config.FunctionVersion
        let pinned = config.Outputs |> List.filter (fun entry -> entry.SourceData.IsSome)
        if not pinned.IsEmpty then
            if config.FunctionName <> SetupFunctionNames.poolSource then invalidArg "sourceData" "Exact snapshot sources require sorter-pool.source."
            if pinned.Length <> config.Outputs.Length then invalidArg "sourceData" "Pin both the snapshot and its matching tests."
            if pinned |> List.exists (fun entry -> entry.QueryParameterKeys |> List.exists (fun key -> key <> ParamKeys.sourceGenerationKey.Name || not entry.DataType.IsSorterPoolSet)) then
                invalidArg "sourceData" "Saved sources permit only SourceGeneration on SorterPoolSet."
            for entry in pinned do
                let identity = entry.SourceData.Value
                if identity.DataId = Guid.Empty || identity.QueryId = Guid.Empty then invalidArg "sourceData" "An exact source requires nonempty data and query IDs."
                if entry.DataType = sortopiaDataType.SorterPoolSet "" && identity.IsSetup then
                    invalidArg "sourceData" "Choose a saved permanent SorterPoolSet result."
        if String.IsNullOrWhiteSpace config.FunctionVersion then invalidArg "setupFunctionVersion" "A setup function version is required."
        if config.FunctionVersion = definition.Version then
            validateOutputs definition config.DataTypes
            FunctionValidation.validateDefaults definition config.ParameterDefaults
            if definition.ParametersFromSources then
                let parameters = parameterSet.fromBindings config.ParameterDefaults
                FunctionValidation.validate definition parameters
            if requireSources then
                for dataType in definition.SourceDataTypes do
                    if config.Outputs |> List.exists (fun entry -> entry.DataType = dataType && UMX.untag entry.SourceProjectId <> Guid.Empty) |> not then
                        invalidArg "sourceProjectId" $"Choose a source project for '{dataType}'; the selected setup function consumes this input."

    let private validateInputs executable (value: run) =
        let config = value.ProjectConfiguration.Results
        let results = ResultsFunctionCatalog.forSavedVersion value.ResultsFunctionName config.FunctionVersion
        value.Reporting |> Option.iter (fun reporting ->
            SgdReporting.validate reporting |> ignore
            if not results.SupportsEvolutionReporting then invalidArg "reporting" "The selected results function does not support evolution reporting.")
        value.Sgd |> Option.iter (fun controls ->
            SgdRun.validate controls |> ignore
            if not results.SupportsEvolutionReporting then invalidArg "sgd" "Only SGD runs support snapshot controls.")
        if executable then version (string config.FunctionName) config.FunctionVersion results.Version
        if executable && results.SupportsEvolutionReporting && value.Sgd.IsNone then
            invalidArg "sgd" "Set SnapshotInterval and SnapshotCount on the SGD run."
        if config.FunctionVersion = results.Version then
            validateProjectResults value.ProjectConfiguration
            FunctionValidation.validateInputs results (resultsSpanKeys config) value.ResultsParameterDefaults value.ResultsParameterSpans
        match value.Setup with
        | None ->
            if executable && not results.SourceDataTypes.IsEmpty then invalidArg "resultsFunctionName" "This results function requires a branch run with setup data."
        | Some settings ->
            let spans = value.SetupParameterSpans.Value
            let setup = SetupFunctionCatalog.forSavedVersion settings.FunctionName settings.FunctionVersion
            if executable then version (string settings.FunctionName) settings.FunctionVersion setup.Version
            if settings.FunctionVersion = setup.Version then
                let setup =
                    if not setup.ParametersFromSources then setup else
                    let resolved = setup.SourceDataTypes |> List.forall (fun dataType -> Map.containsKey dataType value.ResolvedSources)
                    if executable && not resolved then invalidArg "sourceProjectId" "Resolve both source projects before executing the copy setup."
                    let contract =
                        if resolved then
                            settings.Outputs |> List.map (fun entry ->
                                let contract = sourceContract settings entry value.ResolvedSources[entry.DataType]
                                let outside = SourceContracts.missingQueryKeys entry.QueryParameterKeys contract
                                let outsideNames = System.String.Join(", ", outside)
                                if not outside.IsEmpty then invalidArg "queryParameterKeys" $"Setup query keys for '{entry.DataType}' must be a subset of its source results query keys. Unsupported keys: {outsideNames}."
                                contract) |> SourceContracts.combine
                        else (settings.ParameterDefaults |> List.map _.KeyName) @ (spans |> List.map _.KeyName)
                             |> SourceContracts.resolve
                    { setup with RequiredParameters = SourceContracts.requireParameters contract }
                FunctionValidation.validateInputs setup
                    (settings.Outputs |> List.collect (fun output -> output.QueryParameterKeys)) settings.ParameterDefaults spans
            if executable && results.SourceDataTypes |> List.exists (fun input -> not (List.contains input setup.SortopiaDataTypes)) then
                invalidArg "functions" "The setup function does not provide all data types required by the results function."
    let validateRunInputs value = validateInputs true value
    let validateSavedRunInputs value = validateInputs false value
