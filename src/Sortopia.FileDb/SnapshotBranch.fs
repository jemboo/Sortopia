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
}

/// Select immutable saved outputs, independent of the producer's current defaults.
module SnapshotBranch =
    let source (reference: storedDataReference) : setupSourceConfig =
        { DataType = reference.DataType; SourceProjectId = reference.ProjectId
          SourceData = Some { DataId = UMX.untag reference.Id; QueryId = UMX.untag reference.QueryId
                              IsSetup = RunExecutionPhase.toIsSetup reference.Phase } }

    let read path (runId: Guid<runId> option) (token: CancellationToken) =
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
                    match item.Sgd with
                    | Some controls when runId |> Option.forall ((=) item.RunId) ->
                        let parameters = item.Parameters.WithBinding(ParameterBinding.create ParamKeys.snapshotIntervalKey controls.SnapshotInterval)
                                                        .WithBinding(ParameterBinding.create ParamKeys.generationCurrentKey generation)
                        let key = DataKey.create item.ProjectId (string item.Results.DatabaseName) false (string item.Results.FunctionName)
                                      item.Results.FunctionVersion reference.DataType (parameters.ParamMap |> Map.toList |> List.map fst) parameters item.SetupInputs
                        if key.Reference = reference then Some item else None
                    | _ -> None
                with :? OperationCanceledException -> reraise () | _ -> None) |> Seq.toArray
        if candidates.Length = 0 then invalidOp "The snapshot's producing run parameters are unavailable."
        let invocation = candidates |> Array.sortBy _.Id |> Array.head
        // Equivalent invocations can share a saved output. Its exact reference is
        // unambiguous; a selected invocation only supplies editable schedule defaults.
        if not (ResultsFunctionCatalog.require invocation.Results.FunctionName).SupportsEvolutionReporting then
            invalidArg "snapshot" "Choose a snapshot from an evolution run."
        let tests = DataEnvelope.dependencies dto |> List.filter (fun value -> value.DataType = sortopiaDataType.SortableTests "")
        let tests = match tests with [value] -> value | _ -> invalidOp "The snapshot must identify exactly one SortableTests dependency."
        use stream = File.OpenRead path
        let metadata = PoolSourceFile.inspect stream header reference token
        if metadata.Generation <> generation then invalidOp "The snapshot generation disagrees with its query."
        { Snapshot = reference; Tests = tests; Generation = generation; Invocation = invocation }
