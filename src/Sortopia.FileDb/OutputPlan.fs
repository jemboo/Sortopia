namespace Sortopia.FileDb

open System
open System.Buffers
open System.IO
open System.Security.Cryptography
open System.Threading
open Sortopia.Runs
open Sortopia.Functions

/// The same exact key is used for completion checks and publication.
type plannedOutput = {
    Key: dataKey
    Validate: sortopiaStorageData -> unit
    SnapshotShape: (int * int) option
}

type outputState = Pending = 0 | Partial = 1 | Complete = 2 | Invalid = 3

type outputInspection = {
    State: outputState
    Available: storedOutput list
    ExpectedCount: int
    Error: string
}

module OutputPlan =
    let internal exists (store: SortopiaFileDb) (output: plannedOutput) (token: CancellationToken) =
        token.ThrowIfCancellationRequested()
        let path = store.GetPath output.Key.Reference
        if Directory.Exists path then invalidOp $"Expected a stored output file: {path}"
        File.Exists path

    /// Continuation needs the last checkpoint with a complete reporting prefix.
    /// Older files are only checked for presence, never opened or hashed here.
    let internal evolutionHistory store (plan: Map<runDataOutput, plannedOutput>) token =
        let mutable latest = None
        let mutable missing = None
        let available = ResizeArray<storedOutput>()
        let ordered = plan |> Map.toArray |> Array.sortBy (fun (descriptor, _) ->
            FunctionParameters.required ParamKeys.generationCurrentKey descriptor.QueryParameters,
            if descriptor.DataType.IsSorterPoolSet then 1 else 0)
        for descriptor, output in ordered do
            let present = exists store output token
            if present then available.Add { Reference = output.Key.Reference; Reused = true }
            if missing.IsNone then
                if not present then missing <- Some (FunctionParameters.required ParamKeys.generationCurrentKey descriptor.QueryParameters)
                elif descriptor.DataType.IsSorterPoolSet then latest <- Some output
        latest, missing, List.ofSeq available

    let bind projectId databaseName isSetup functionName version (outputs: (runDataOutput * (sortopiaStorageData -> unit)) list) =
        outputs |> List.map (fun (output, validate) ->
            let keys = output.QueryParameters.ParamMap |> Map.toList |> List.map fst
            output, { Key = DataKey.create projectId databaseName isSetup functionName version output.DataType keys output.QueryParameters output.Dependencies
                      Validate = validate; SnapshotShape = None }) |> Map.ofList

    /// Display-only availability. Never open output files, even if an existing
    /// file is empty, damaged or currently held open by another process.
    let inspectPresence (store: SortopiaFileDb) (keys: dataKey array) (token: CancellationToken) =
        let available = ResizeArray<storedOutput>()
        for key in keys do
            token.ThrowIfCancellationRequested()
            if File.Exists (store.GetPath key.Reference) then
                available.Add { Reference = key.Reference; Reused = true }
        token.ThrowIfCancellationRequested()
        { State = if available.Count = keys.Length then outputState.Complete
                  elif available.Count = 0 then outputState.Pending else outputState.Partial
          Available = List.ofSeq available; ExpectedCount = keys.Length; Error = "" }

    /// Explicit integrity check without materializing saved models or snapshots.
    /// Routine availability displays use inspectPresence instead.
    let inspectIntegrity (store: SortopiaFileDb) (keys: dataKey array) (token: CancellationToken) =
        let available, errors = ResizeArray<storedOutput>(), ResizeArray<string>()
        for key in keys do
            token.ThrowIfCancellationRequested()
            match store.CheckIntegrity(key, token) with
            | Ok (Some reference) -> available.Add { Reference = reference; Reused = true }
            | Ok None -> ()
            | Error error -> errors.Add $"{key.Reference.DataType}: {error}"
        token.ThrowIfCancellationRequested()
        { State = if errors.Count > 0 then outputState.Invalid
                  elif available.Count = keys.Length then outputState.Complete
                  elif available.Count = 0 then outputState.Pending else outputState.Partial
          Available = List.ofSeq available; ExpectedCount = keys.Length; Error = String.Join(Environment.NewLine, errors) }

    /// Project query projections are explicit, independent of catalog parameter contributions.
    let create projectId databaseName isSetup functionName version
               (outputs: functionOutputDefinition list) (queryProjections: Map<sortopiaDataType, _>)
               parameters (inputs: storedDataReference list) =
        if (outputs |> List.map _.DataType |> List.sort) <> (queryProjections |> Map.toList |> List.map fst) then
            invalidArg "queryProjections" "Query projections must match the declared output types exactly."
        let expected = outputs |> List.collect _.Dependencies |> List.distinct |> List.sort
        if expected <> (inputs |> List.map _.DataType |> List.sort) then
            invalidArg "inputs" "Supply exactly one reference for each declared input type."
        let references = inputs |> List.map (fun reference -> reference.DataType, reference) |> Map.ofList
        outputs |> List.map (fun output ->
            let inputs = output.Dependencies |> List.map (fun input -> references[input])
            RunDataOutput.create output.DataType queryProjections[output.DataType] parameters inputs, ignore)
        |> bind projectId databaseName isSetup functionName version

    /// Both paths validate identity, checksum, schema and domain data. Sampled
    /// populations additionally check their shape using a bounded pool reader.
    let internal validateExisting (store: ISortopiaDb) output token =
        match store, output.SnapshotShape with
        | (:? SortopiaFileDb as files), Some (generation, count) ->
            files.TryValidateSnapshot(output.Key, generation, count, token)
            |> function Ok value -> value | Error message -> invalidOp message
        | _ ->
            match store.TryLoad(output.Key, token) with
            | Ok (Some saved) -> output.Validate saved.Value; Some saved.Reference
            | Ok None -> None
            | Error message -> invalidOp message

    let internal inspectUsing validate (plan: Map<runDataOutput, plannedOutput>) (token: CancellationToken) =
        let available = ResizeArray<storedOutput>()
        let errors = ResizeArray<string>()
        for KeyValue(descriptor, output) in plan do
            token.ThrowIfCancellationRequested()
            try
                match validate output with
                | Some reference -> available.Add { Reference = reference; Reused = true }
                | None -> ()
            with
            | :? OperationCanceledException -> reraise ()
            | error -> errors.Add $"{descriptor.DataType}: {error.Message}"
        token.ThrowIfCancellationRequested()
        { State = if errors.Count > 0 then outputState.Invalid
                  elif available.Count = plan.Count then outputState.Complete
                  elif available.Count = 0 then outputState.Pending else outputState.Partial
          Available = List.ofSeq available; ExpectedCount = plan.Count; Error = String.Join(Environment.NewLine, errors) }

    /// Existence alone is insufficient; invalid data is never a cache miss.
    let inspect store plan token = inspectUsing (fun output -> validateExisting store output token) plan token

/// Execution-local validation receipts retain only hashes, never populations.
/// Every reuse hashes the actual bytes; timestamps and file sizes are insufficient.
type internal OutputValidationCache(store: SortopiaFileDb, token: CancellationToken) =
    let receipts = Collections.Concurrent.ConcurrentDictionary<dataKey, byte array>()
    let fingerprint (key: dataKey) =
        token.ThrowIfCancellationRequested()
        let path = store.GetPath key.Reference
        if not (File.Exists path) then None else
        use stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
        use hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256)
        let buffer = ArrayPool<byte>.Shared.Rent(64 * 1024)
        try
            let mutable count = stream.Read(buffer, 0, buffer.Length)
            while count > 0 do
                token.ThrowIfCancellationRequested()
                hash.AppendData(buffer, 0, count)
                count <- stream.Read(buffer, 0, buffer.Length)
            token.ThrowIfCancellationRequested()
            Some (hash.GetHashAndReset())
        finally ArrayPool<byte>.Shared.Return buffer
    let matches key bytes =
        match bytes, receipts.TryGetValue key with
        | Some bytes, (true, validated) -> bytes = validated
        | _ -> false
    member _.TryReuse(output: plannedOutput) =
        if matches output.Key (fingerprint output.Key) then Some output.Key.Reference else None
    member _.Validate(output: plannedOutput) =
        let before = fingerprint output.Key
        if matches output.Key before then Some output.Key.Reference else
        receipts.TryRemove output.Key |> ignore
        let result = OutputPlan.validateExisting store output token
        if result.IsSome then
            match before with
            | Some bytes when fingerprint output.Key = before -> receipts[output.Key] <- bytes
            | _ -> ()
        result
    member this.Inspect(plan, progress: int -> int -> unit) =
        let mutable completed = 0
        OutputPlan.inspectUsing (fun output ->
            progress completed (Map.count plan)
            let result = this.Validate output
            completed <- completed + 1
            result) plan token
