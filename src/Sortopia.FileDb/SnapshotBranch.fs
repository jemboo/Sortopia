namespace Sortopia.FileDb

open System
open System.IO
open System.Threading
open FSharp.UMX
open Sortopia.Runs
open Sortopia.Functions

type snapshotBranchSource = {
    Snapshot: storedDataReference
    Tests: storedDataReference
    Generation: int
    Invocation: runParameters
    Model: poolModelInfo option
}

/// A permanent snapshot and its exact producing parameter combination. No payload is decoded.
type snapshotBranchChoice = {
    Path: string
    Generation: int
    Snapshot: storedDataReference
    Invocation: runParameters
}

/// Select immutable saved outputs, independent of the producer's current defaults.
module SnapshotBranch =
    let source (reference: storedDataReference) : setupSourceConfig =
        { DataType = reference.DataType; SourceProjectId = reference.ProjectId
          SourceData = Some { DataId = UMX.untag reference.Id; QueryId = UMX.untag reference.QueryId
                              IsSetup = RunExecutionPhase.toIsSetup reference.Phase } }

    let private savedSnapshot path (token: CancellationToken) =
        let dto = (DataEnvelope.readHeader path token).Envelope
        if dto.IsSetup || dto.Kind <> "SorterPoolSet" || dto.Label <> "" then
            invalidArg "snapshot" "Choose a saved permanent SorterPoolSet result."
        let query = DataKey.readQuery dto.QueryBytes
        let reference = { ProjectId = UMX.tag dto.ProjectId; Id = UMX.tag dto.Id; QueryId = UMX.tag dto.QueryId
                          Phase = runExecutionPhase.Results; DataType = sortopiaDataType.SorterPoolSet "" }
        if DataKey.hashId dto.IdentityBytes <> reference.Id || DataKey.hashQueryId dto.QueryBytes <> reference.QueryId
           || query.ProjectId <> reference.ProjectId || query.Phase <> reference.Phase || query.DataType <> reference.DataType then
            invalidOp "The saved snapshot identity is inconsistent."
        let generation = (parameterSet.fromBindings query.Parameters).TryFind ParamKeys.generationCurrentKey
                         |> Option.defaultWith (fun () -> invalidOp "The saved snapshot has no generation parameter.")
        reference, generation

    /// Display a pinned generation even when the original run definition is no longer available.
    let generation folder (reference: storedDataReference) token =
        let path = SortopiaFileDb(folder, reference.ProjectId).GetPath reference
        let actual, generation = savedSnapshot path token
        if actual <> reference then invalidOp "The saved snapshot does not match the selected source."
        generation

    let private matches (reference: storedDataReference) generation (item: runParameters) =
        match item.Sgd with
        | Some controls when item.ProjectId = reference.ProjectId ->
            let parameters = item.Parameters.WithBinding(ParameterBinding.create ParamKeys.snapshotIntervalKey controls.SnapshotInterval)
                                            .WithBinding(ParameterBinding.create ParamKeys.generationCurrentKey generation)
            let key = DataKey.create item.ProjectId (string item.Results.DatabaseName) false (string item.Results.FunctionName)
                          item.Results.FunctionVersion reference.DataType (parameters.ParamMap |> Map.toList |> List.map fst) parameters item.SetupInputs
            key.Reference = reference
        | _ -> false

    /// Enumerate saved generations, rather than expanding a run's potentially enormous reporting schedule.
    /// Use each invocation's saved function version so older producers remain selectable.
    let choices folder (token: CancellationToken) =
        let parameters = Path.Combine(folder, "runParameters")
        let snapshots = Path.Combine(folder, "data", "results", "SorterPoolSet")
        if not (Directory.Exists parameters && Directory.Exists snapshots) then [||] else
        let items = Directory.EnumerateFiles(parameters, "*.msgpack") |> Seq.map (fun path ->
            token.ThrowIfCancellationRequested()
            RunParameterFiles.loadFile path) |> Seq.filter (fun item -> item.Sgd.IsSome) |> Seq.toArray
        Directory.EnumerateFiles(snapshots, "*.msgpack") |> Seq.collect (fun path ->
            token.ThrowIfCancellationRequested()
            let reference, generation = savedSnapshot path token
            if not (String.Equals(SortopiaFileDb(folder, reference.ProjectId).GetPath reference, path, StringComparison.OrdinalIgnoreCase)) then
                invalidOp "The snapshot filename does not match its saved identity."
            items |> Seq.filter (matches reference generation) |> Seq.map (fun item ->
                { Path = path; Generation = generation; Snapshot = reference; Invocation = item }))
        |> Seq.sortBy (fun choice -> choice.Invocation.RunId, choice.Invocation.SetNumber, choice.Generation, choice.Snapshot.Id)
        |> Seq.toArray

    let private readMatching path (runId: Guid<runId> option) (workItemId: Guid<workItemId> option) (token: CancellationToken) =
        let path = Path.GetFullPath path
        let header = DataEnvelope.readHeader path token
        let dto = header.Envelope
        let query = DataKey.readQuery dto.QueryBytes
        if dto.IsSetup || dto.Kind <> "SorterPoolSet" || dto.Label <> "" then
            invalidArg "snapshot" "Choose a saved permanent SorterPoolSet result."
        let reference = { ProjectId = UMX.tag dto.ProjectId; Id = UMX.tag dto.Id; QueryId = UMX.tag dto.QueryId
                          Phase = runExecutionPhase.Results; DataType = sortopiaDataType.SorterPoolSet "" }
        let project = path |> Path.GetDirectoryName |> Path.GetDirectoryName |> Path.GetDirectoryName |> Path.GetDirectoryName
        let store = SortopiaFileDb(project, reference.ProjectId)
        if not (String.Equals(store.GetPath reference, path, StringComparison.OrdinalIgnoreCase)) then
            invalidArg "snapshot" "The snapshot must be in its producing project's results folder."
        let generation = (parameterSet.fromBindings query.Parameters).TryFind ParamKeys.generationCurrentKey
                         |> Option.defaultWith (fun () -> invalidOp "The saved snapshot has no generation parameter.")
        // Reconstruct this single saved identity with the invocation's saved version.
        // Read-only branching must not require executing an obsolete function or
        // planning every generation in a large run.
        let parameterFolder = Path.Combine(project, "runParameters")
        let candidates =
            if not (Directory.Exists parameterFolder) then [||] else
            Directory.EnumerateFiles(parameterFolder, "*.msgpack") |> Seq.choose (fun file ->
                token.ThrowIfCancellationRequested()
                try
                    let item = RunParameterFiles.loadFile file
                    if (runId |> Option.forall ((=) item.RunId)) && (workItemId |> Option.forall ((=) item.Id))
                       && matches reference generation item then Some item else None
                with :? OperationCanceledException -> reraise () | _ -> None) |> Seq.toArray
        if candidates.Length = 0 then invalidOp "The snapshot's producing run parameters are unavailable."
        let invocation = candidates |> Array.sortBy _.Id |> Array.head
        // Equivalent invocations can share a saved output. Its exact reference is
        // unambiguous; a selected invocation supplies editable evolution and schedule defaults.
        if not (ResultsFunctionCatalog.require invocation.Results.FunctionName).SupportsEvolutionReporting then
            invalidArg "snapshot" "Choose a snapshot from an evolution run."
        let tests = DataEnvelope.dependencies dto |> List.filter (fun value -> value.DataType = sortopiaDataType.SortableTests "")
        let tests = match tests with [value] -> value | _ -> invalidOp "The snapshot must identify exactly one SortableTests dependency."
        use stream = File.OpenRead path
        let metadata = PoolSourceFile.inspect stream header reference token
        if metadata.Generation <> generation then invalidOp "The snapshot generation disagrees with its query."
        { Snapshot = reference; Tests = tests; Generation = generation; Invocation = invocation; Model = metadata.Model }

    let read path runId token = readMatching path runId None token

    /// Keep the parameter combination chosen in the editor, even when invocations share a snapshot.
    let readWorkItem path workItemId token = readMatching path None (Some workItemId) token
