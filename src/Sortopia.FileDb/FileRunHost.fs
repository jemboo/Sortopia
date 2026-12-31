namespace Sortopia.FileDb

open System
open System.Threading
open FSharp.UMX
open Sortopia.Runs
open Sortopia.Functions
open Sortopia.GridHistory
open Sortopia.Workspaces

module internal HostStorage =
    let require = function Ok value -> value | Error message -> invalidOp message
    let noSources () = invalidOp "Source results are available only to setup functions with configured sources."

/// Saves one phase's declared outputs and reads its authorized inputs.
/// Output factories run only on cache misses; input reads never count as saved outputs.
type FileRunDatabase internal (store: ISortopiaDb, plan: Map<runDataOutput, plannedOutput>, token: CancellationToken,
                               inputs: Map<storedDataReference, unit -> sortopiaStorageData>,
                               findSource: Guid<projectId> * sortopiaDataType * parameterSet -> storedData,
                               ?temporarySnapshots: ITemporaryEvolutionSnapshots,
                               ?selectPools: storedDataReference * Sortopia.Evaluation.Sgd.initialPoolSelection * int -> Sortopia.Evaluation.Sgd.sorterPoolSet,
                               ?validation: OutputValidationCache,
                               ?indexSummary: storedDataReference * Sortopia.Evaluation.Sgd.sorterPoolSummarySet -> unit,
                               ?reuseHistory: plannedOutput -> storedDataReference option) =
    let saved = ResizeArray<storedOutput>()
    let outputs = RunOutputs(plan |> Map.toList |> List.map fst, fun () -> saved |> Seq.toList)
    let loaded = Collections.Generic.Dictionary<storedDataReference, storedData>()
    let planned descriptor =
        token.ThrowIfCancellationRequested()
        plan |> Map.tryFind descriptor |> Option.defaultWith (fun () -> invalidArg "output" "The output does not match this invocation's plan.")
    let publish descriptor factory (supplied: sortopiaStorageData option) =
        let output = planned descriptor
        let previous = saved |> Seq.tryFind (fun value -> value.Reference = output.Key.Reference)
        let validate value =
            if SortopiaStorageData.kind value <> SortopiaDataType.kindName descriptor.DataType then invalidOp "The generated payload does not match its declared saved data type."
            output.Validate value
        supplied |> Option.iter validate
        let make () =
            token.ThrowIfCancellationRequested()
            let value = factory ()
            validate value
            Ok value
        let reusable =
            if supplied.IsSome then None else
            reuseHistory |> Option.bind (fun reuse -> reuse output)
            |> Option.orElseWith (fun () -> validation |> Option.bind (fun cache -> cache.TryReuse output))
        match reusable with
        | Some reference ->
            if previous.IsNone then saved.Add { Reference = reference; Reused = true }
        | None ->
            let value, reused = store.GetOrCreate(output.Key, make, token) |> HostStorage.require
            validate value.Value
            // Source-based setup reads the suffix length immediately after Save.
            // Reuse the actual published value, including on a cache hit. This
            // dictionary lives only for this setup invocation, never the batch.
            if value.Reference.Phase = runExecutionPhase.Setup && value.Reference.DataType.IsSorterModelSet then
                loaded[value.Reference] <- value
            if reused then
                supplied |> Option.iter (fun expected ->
                    if DataCodec.encode value.Value <> DataCodec.encode expected then
                        invalidOp $"Saved output differs from replay: {output.Key.Id}")
            else
                // The result is already committed. Index its in-memory rows without
                // touching prior batches, temporary snapshots or checkpoint identities.
                match indexSummary, value.Value with
                | Some index, sortopiaStorageData.SorterPoolSummarySet summary -> index (value.Reference, summary)
                | _ -> ()
            if previous.IsNone then saved.Add { Reference = value.Reference; Reused = reused }
    new(store, plan, token) = FileRunDatabase(store, plan, token, Map.empty, fun _ -> HostStorage.noSources ())
    member _.Outputs = outputs
    interface ISelectedPoolSource with
        member _.SelectPools(reference, selection, count) =
            token.ThrowIfCancellationRequested()
            let read = Map.tryFind reference inputs |> Option.defaultWith (fun () -> invalidArg "reference" "Pool selection requires an authorized input.")
            match selectPools with
            | Some select -> select (reference, selection, count)
            | None ->
                match read () with
                | sortopiaStorageData.SorterPoolSet value -> Sortopia.Evaluation.Sgd.InitialPoolSelection.selectSet selection count value
                | _ -> invalidOp "Expected source sorter pools."
    interface ITemporaryEvolutionSnapshots with
        member _.Resume = temporarySnapshots |> Option.bind _.Resume
        member _.SaveTemporary value = temporarySnapshots |> Option.iter (fun store -> store.SaveTemporary value)
        member _.ClearTemporary generation = temporarySnapshots |> Option.iter (fun store -> store.ClearTemporary generation)
    interface IRunDatabase with
        member _.Find(output: runDataOutput) = (planned output).Key.Reference
        member _.Find(dataType: sortopiaDataType) =
            token.ThrowIfCancellationRequested()
            let references = Seq.append (inputs |> Map.toSeq |> Seq.map fst)
                                        (plan |> Map.toSeq |> Seq.map (fun (_, output) -> output.Key.Reference))
            match references |> Seq.filter (fun reference -> reference.DataType = dataType) |> Seq.distinct |> Seq.toList with
            | [reference] -> reference
            | [] -> invalidArg "dataType" $"No declared input or planned output matches '{dataType}'."
            | _ -> invalidArg "dataType" $"Ambiguous data type '{dataType}'; use an exact output descriptor or source query."
        member _.Find(projectId, dataType, parameters) =
            token.ThrowIfCancellationRequested()
            let data = findSource (projectId, dataType, parameters)
            loaded[data.Reference] <- data
            data.Reference
        member _.Load reference =
            token.ThrowIfCancellationRequested()
            match loaded.TryGetValue reference, Map.tryFind reference inputs with
            | (true, data), _ -> data.Value
            | _, Some read -> read ()
            | _ ->
                let output = plan |> Map.toSeq |> Seq.map snd |> Seq.tryFind (fun output -> output.Key.Reference = reference)
                             |> Option.defaultWith (fun () -> invalidArg "reference" "The reference is not an authorized input or planned output for this invocation.")
                let value =
                    match store.TryLoad(output.Key, token) |> HostStorage.require with
                    | Some saved -> saved.Value
                    | None -> invalidOp "The planned output has not been generated. Execute this invocation before loading its outputs."
                output.Validate value
                value
        member _.Save(output, factory: unit -> sortopiaStorageData) = publish output factory None
        member _.Save(output, value: sortopiaStorageData) = publish output (fun () -> value) (Some value)

/// Results execution needs only a project folder, a frozen configuration and exact
/// setup references. It deliberately has no workspace or upstream-project access.
module FileResultsHost =
    let plan projectId (config: resultsConfig) parameters (inputs: storedDataReference list) =
        let definition = ResultsFunctionCatalog.requireVersion config.FunctionName config.FunctionVersion
        FunctionConfiguration.validateResultsInvocation definition config parameters
        if inputs |> List.exists (fun reference -> reference.ProjectId <> projectId || reference.Phase <> runExecutionPhase.Setup) then
            invalidArg "inputs" "Results inputs must be project-local setup references."
        OutputPlan.create projectId (string config.DatabaseName) false (string config.FunctionName) config.FunctionVersion
                          definition.Outputs config.DataTypes parameters inputs

    let planForRun projectId (config: resultsConfig) parameters inputs reporting sgd =
        let ordinary = plan projectId config parameters inputs
        if not (ResultsFunctionCatalog.requireVersion config.FunctionName config.FunctionVersion).SupportsEvolutionReporting then
            if Option.isSome reporting || Option.isSome sgd then
                invalidArg "reporting" "The selected results function does not support evolution reporting."
            ordinary
        else
            let final = ordinary |> Map.toList |> List.map fst |> List.find (fun output -> output.DataType = sortopiaDataType.SorterPoolSet "")
            let samples = EvolutionSampling.planForRun parameters final reporting sgd |> EvolutionSampling.outputs parameters
            let sampled = OutputPlan.bind projectId (string config.DatabaseName) false (string config.FunctionName) config.FunctionVersion samples
            sampled |> Map.map (fun descriptor output ->
                if descriptor.DataType.IsSorterPoolSet then
                    { output with SnapshotShape = Some (FunctionParameters.required ParamKeys.generationCurrentKey descriptor.QueryParameters,
                                                        FunctionParameters.required ParamKeys.sorterPoolCountKey parameters) }
                else output)

    let private checkpointSelection (store: SortopiaFileDb) parameters plan reporting sgd token =
        if Option.isNone sgd then None, [], None else
        let latest, missing, available = OutputPlan.evolutionHistory store plan token
        let basis = plan |> Map.toSeq |> Seq.map fst |> Seq.find (fun output -> output.DataType.IsSorterPoolSet)
        let samples = EvolutionSampling.planForRun parameters basis reporting sgd
        let id = TemporarySnapshots.identity plan[snd samples.Snapshots[0]].Key reporting
        let permanentGeneration = latest |> Option.bind _.SnapshotShape |> Option.map fst |> Option.defaultValue -1
        let useTemporary =
            TemporarySnapshots.tryGeneration store.ProjectFolder id token
            |> Option.exists (fun generation -> generation <= SgdRun.target sgd.Value && generation > permanentGeneration
                                                && (missing |> Option.forall (fun boundary -> generation < boundary)))
        latest, available, Some (id, samples, useTemporary)

    /// Execution checks only the checkpoint it will consume. Explicit full
    /// inspection remains available separately for auditing older results.
    let internal inspectEvolution (store: SortopiaFileDb) parameters plan reporting sgd (validation: OutputValidationCache) token =
        try
            let latest, available, temporary = checkpointSelection store parameters plan reporting sgd token
            match temporary with
            | Some (id, samples, true) -> TemporarySnapshots.load store.ProjectFolder id parameters samples token |> ignore
            | _ -> latest |> Option.iter (fun output ->
                if (validation.Validate output).IsNone then invalidOp "The resume checkpoint disappeared during validation.")
            { State = if available.Length = Map.count plan then outputState.Complete
                      elif available.IsEmpty then outputState.Pending else outputState.Partial
              Available = available; ExpectedCount = Map.count plan; Error = "" }
        with
        | :? OperationCanceledException -> reraise ()
        | error -> { State = outputState.Invalid; Available = []; ExpectedCount = Map.count plan; Error = error.Message }

    let internal createWithValidation evaluationParallelism folder projectId (config: resultsConfig) parameters (outputs: storedOutput list)
                                      (prepared: Map<storedDataReference, sortopiaStorageData>) reporting sgd (validation: OutputValidationCache) (token: CancellationToken) =
        if evaluationParallelism < 1 then invalidArg "evaluationParallelism" "Evaluation parallelism must be positive."
        let definition = ResultsFunctionCatalog.requireVersion config.FunctionName config.FunctionVersion
        // Setup can produce more types than results consumes; freeze only those needed.
        let inputs = outputs |> List.map _.Reference |> List.filter (fun reference -> List.contains reference.DataType definition.SourceDataTypes)
        let plan = planForRun projectId config parameters inputs reporting sgd
        let fileStore = SortopiaFileDb(folder, projectId)
        let store = fileStore :> ISortopiaDb
        let reads = inputs |> List.map (fun reference ->
            reference, fun () ->
                match prepared |> Map.tryFind reference with
                | Some value -> value
                | None -> (store.Load(reference, token) |> HostStorage.require).Value) |> Map.ofList
        let latest, _, temporarySelection = checkpointSelection fileStore parameters plan reporting sgd token
        let temporary =
            temporarySelection |> Option.map (fun (id, samples, useTemporary) ->
                let resume = if useTemporary then TemporarySnapshots.load folder id parameters samples token else None
                TemporarySnapshots.create folder id parameters resume token)
        let resume = temporary |> Option.bind _.Resume |> Option.map _.Snapshot |> Option.orElseWith (fun () ->
            latest |> Option.map (fun output ->
                match store.TryLoad(output.Key, token) |> HostStorage.require with
                | Some saved ->
                    output.Validate saved.Value
                    match saved.Value with
                    | sortopiaStorageData.SorterPoolSet snapshot -> snapshot
                    | _ -> invalidOp "Expected a sampled pool set."
                | None -> invalidOp "The resume checkpoint disappeared during preparation."))
        let historical =
            resume |> Option.map (fun snapshot ->
                plan |> Map.toSeq |> Seq.choose (fun (descriptor, output) ->
                    if FunctionParameters.required ParamKeys.generationCurrentKey descriptor.QueryParameters <= int snapshot.Generation then
                        Some output.Key.Reference else None) |> Set.ofSeq) |> Option.defaultValue Set.empty
        let reuseHistory (output: plannedOutput) =
            if not (historical.Contains output.Key.Reference) then None
            elif OutputPlan.exists fileStore output token then Some output.Key.Reference
            else invalidOp "A checkpoint output disappeared during continuation."
        let indexSummary =
            if not ((string config.FunctionName).StartsWith("sorter-sgd.toroidal", StringComparison.Ordinal)) then None
            else
                // A single measure is used only to recover missing scores from legacy summaries.
                // Split runs persist each pool's actual scores, just as the viewer expects.
                let measure = parameters.TryFind ParamKeys.sorterEvalMeasureKey |> Option.toObj
                let index = GridHistoryIndex(GridHistoryIndex.DefaultFolder, measure,
                                             Func<_,_,_>(GridHistoryStorage.summaryChecksum))
                Some (fun (reference, summary) -> index.IndexPublished(fileStore.GetPath reference, summary, token))
        let database = FileRunDatabase(store, plan, token, reads, (fun _ -> HostStorage.noSources ()), ?temporarySnapshots = temporary,
                                       ?indexSummary = indexSummary,
                                       validation = validation, reuseHistory = reuseHistory,
                                       selectPools = (fun (reference, selection, count) -> fileStore.SelectPoolSource(reference, selection, count, token)))
        { Phase = runExecutionPhase.Results; Parameters = FunctionParameters.project definition.RequiredParameters parameters; CancellationToken = token; EvaluationParallelism = evaluationParallelism; Reporting = reporting; PreparationCache = None
          Database = database; Outputs = database.Outputs; GenerationProgress = None; EvaluationBudget = None; Sgd = sgd; ResumeSnapshot = resume }

    let internal createWithPreparedInputs evaluationParallelism folder projectId config parameters outputs prepared reporting sgd token =
        let validation = OutputValidationCache(SortopiaFileDb(folder, projectId), token)
        createWithValidation evaluationParallelism folder projectId config parameters outputs prepared reporting sgd validation token

    let createWithParallelism evaluationParallelism folder projectId config parameters outputs token =
        createWithPreparedInputs evaluationParallelism folder projectId config parameters outputs Map.empty None None token

    let create folder projectId config parameters outputs token =
        createWithParallelism Environment.ProcessorCount folder projectId config parameters outputs token

/// Binds a saved run to setup/results storage and read-only source access, much
/// like GeneSort's runHost/runStorage/workflowSources, without catalog registration.
type FileRunHost(scope: RunExecutionScope, workspaceRoot: string, token: CancellationToken) =
    let value = scope.Run
    let parent = scope.Parent
    let folder = WorkspaceData.scopedProjectFolder scope workspaceRoot parent.Id
    let store = SortopiaFileDb(folder, parent.Id) :> ISortopiaDb
    member _.Run = value
    member _.ProjectFolder = folder
    member _.CancellationToken = token
    member internal _.PreparePoolSource parameters = FilePoolSetup.prepare scope workspaceRoot parameters token
    member _.ForSetup parameters =
        match value.Setup with
        | None -> invalidOp "A root run has no setup database."
        | Some setup ->
            let entries = setup.Outputs |> List.filter (fun entry -> FunctionConfiguration.requiresSource setup.FunctionName entry.DataType)
            // Planning and execution must share the same frozen source payloads.
            // Re-reading large pools here duplicates their entire model graph.
            let sourceCache = Collections.Generic.Dictionary<struct (Guid<projectId> * sortopiaDataType * parameterSet), storedData>()
            let findSource (projectId, dataType, parameters) =
                token.ThrowIfCancellationRequested()
                let key = struct (projectId, dataType, parameters)
                match sourceCache.TryGetValue key with
                | true, source -> source
                | _ ->
                    let entry = entries |> List.tryFind (fun entry -> entry.SourceProjectId = projectId && entry.DataType = dataType)
                                |> Option.defaultWith (fun () -> invalidArg "sourceProjectId" "This project and data type are not configured as a source for this setup function.")
                    let source = WorkspaceData.loadScopedSource scope workspaceRoot entry parameters token
                    sourceCache.Add(key, source)
                    source
            let definition = SetupFunctionCatalog.forSavedVersion setup.FunctionName setup.FunctionVersion
            let sources = entries |> List.map (fun entry -> findSource (entry.SourceProjectId, entry.DataType, parameters))
            if setup.FunctionName = SetupFunctionNames.poolSource then
                let pool = sources |> List.find (fun source -> source.Reference.DataType = sortopiaDataType.SorterPoolSet "")
                let tests = sources |> List.find (fun source -> source.Reference.DataType = sortopiaDataType.SortableTests "")
                let entry = entries |> List.find (fun entry -> entry.DataType = pool.Reference.DataType)
                let sourceStore = SortopiaFileDb(WorkspaceData.scopedProjectFolder scope workspaceRoot entry.SourceProjectId, entry.SourceProjectId)
                FilePoolSetup.validateExactTests entry (sourceStore.GetPath pool.Reference) tests.Reference token
            let inputs = sources |> List.map _.Reference
            let plan = OutputPlan.create parent.Id (string setup.DatabaseName) true (string setup.FunctionName)
                                        setup.FunctionVersion definition.Outputs
                                        setup.DataTypes parameters inputs
            let reads = sources |> List.map (fun data -> data.Reference, fun () -> data.Value) |> Map.ofList
            let database = FileRunDatabase(store, plan, token, reads, findSource)
            { Phase = runExecutionPhase.Setup; Parameters = parameters; CancellationToken = token; EvaluationParallelism = Environment.ProcessorCount; Reporting = None; PreparationCache = None
              Database = database; Outputs = database.Outputs; GenerationProgress = None; EvaluationBudget = None; Sgd = None; ResumeSnapshot = None }
    member _.ForResults(parameters, setupOutputs) =
        FileResultsHost.createWithPreparedInputs Environment.ProcessorCount folder parent.Id parent.Configuration.Results parameters setupOutputs Map.empty value.Reporting value.Sgd token
    interface IRunHostFactory with
        member this.Run = this.Run
        member this.CancellationToken = this.CancellationToken
        member this.ForSetup parameters = this.ForSetup parameters
        member this.ForResults(parameters, outputs) = this.ForResults(parameters, outputs)
