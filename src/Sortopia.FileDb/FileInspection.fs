namespace Sortopia.FileDb

open Sortopia.Evaluation

open System
open System.Buffers
open System.IO
open System.Security.Cryptography
open System.Text.Json
open System.Threading
open MessagePack
open FSharp.UMX
open Sortopia.Core.Serialization
open Sortopia.Runs
open Sortopia.Functions
open Sortopia.Evaluation.Sgd
open Sortopia.Sorting.Inputs

type dataFileInspection = { Kind: string; Description: string; Json: string }
type dataFileQuery = { DataType: sortopiaDataType; Parameters: parameterBinding list }
type poolSnapshotFile = { Generation: int; Path: string }

/// Read-only file inspection. Metadata stays lightweight; pool histograms have an explicit payload reader.
module FileInspection =
    let private json value = JsonSerializer.Serialize(value)
    let private maxMetadataBytes = 4 * 1024 * 1024

    /// Typed column values from the saved query, without decoding the data payload.
    let readDataQuery path (token: CancellationToken) =
        let header = (DataEnvelope.readHeader path token).Envelope
        let query = DataKey.readQuery header.QueryBytes
        if UMX.untag query.ProjectId <> header.ProjectId || RunExecutionPhase.toIsSetup query.Phase <> header.IsSetup
           || SortopiaDataType.kindName query.DataType <> header.Kind || SortopiaDataType.text query.DataType <> header.Label then
            invalidOp "Stored query metadata does not match its envelope."
        token.ThrowIfCancellationRequested()
        { DataType = query.DataType; Parameters = query.Parameters }

    let inspectData path (token: CancellationToken) =
        let header = DataEnvelope.readHeader path token
        let dto = header.Envelope
        let version, projectId, id, queryId = dto.Version, dto.ProjectId, dto.Id, dto.QueryId
        let isSetup, kind, label = dto.IsSetup, dto.Kind, dto.Label
        let query, identity = dto.QueryBytes, dto.IdentityBytes
        let compression, rawLength, checksum = dto.Compression, dto.RawLength, dto.Checksum
        let payloadLength = header.PayloadLength
        use queryStream = new MemoryStream(query, false)
        use queryReader = new BinaryReader(queryStream)
        if queryReader.ReadString() <> "sortopia-data-key/1" then invalidOp "Unsupported query key format."
        if Guid(queryReader.ReadBytes 16) <> projectId then invalidOp "Query project ID does not match the envelope."
        let database = queryReader.ReadString()
        if queryReader.ReadBoolean() <> isSetup then invalidOp "Query phase does not match the envelope."
        let functionName = queryReader.ReadString()
        let functionVersion = queryReader.ReadString()
        if queryReader.ReadString() <> kind || queryReader.ReadString() <> label then invalidOp "Query data type does not match the envelope."
        let queryParameterCount = queryReader.ReadInt32()
        let parameters = (DataKey.readQuery query).Parameters |> List.map (fun binding ->
            {| Key = binding.KeyName; Type = string binding.ValueType; Value = binding.FormattedValue |})
        use identityStream = new MemoryStream(identity, false)
        identityStream.Position <- int64 query.Length
        use identityReader = new BinaryReader(identityStream)
        let dependencyCount = identityReader.ReadInt32()
        if dependencyCount < 0 || queryParameterCount < 0 then invalidOp "Invalid key metadata counts."
        let dependencies = [|
            for _ in 1 .. min dependencyCount 100 do
                let project = Guid(identityReader.ReadBytes 16)
                let data = Guid(identityReader.ReadBytes 16)
                let query = Guid(identityReader.ReadBytes 16)
                let setup = identityReader.ReadBoolean()
                let kind = identityReader.ReadString()
                let label = identityReader.ReadString()
                {| ProjectId = project; DataId = data; QueryId = query; Phase = if setup then "Setup" else "Results"
                   DataType = kind; Label = label |} |]
        { Kind = if isSetup then "Setup data" else "Results data"
          Description = "Summary only. Envelope length and identity hashes checked. The compressed payload was not decoded or checksum-verified; use Check outputs to validate execution data."
          Json = json {| SchemaVersion = version; ProjectId = projectId; DataId = id; QueryId = queryId
                         DataType = kind; Label = label; Database = database; FunctionName = functionName; FunctionVersion = functionVersion
                         QueryParameterCount = queryParameterCount; QueryParameters = parameters
                         DependencyCount = dependencyCount; First100Dependencies = dependencies
                         Compression = compression; CompressedPayloadBytes = payloadLength; UncompressedPayloadBytes = rawLength
                         PayloadSha256 = Convert.ToHexString(checksum).ToLowerInvariant() |} }

    /// Decode only a selected pool-summary payload using the database's identity, checksum and domain validation.
    let private readPoolSummary resolveLayout path (token: CancellationToken) =
        let path = Path.GetFullPath path
        let header = (DataEnvelope.readHeader path token).Envelope
        if header.Kind <> "SorterPoolSummarySet" then invalidArg "path" "Select a SorterPoolSummarySet data file."
        let reference =
            { ProjectId = UMX.tag header.ProjectId; Id = UMX.tag header.Id; QueryId = UMX.tag header.QueryId
              Phase = RunExecutionPhase.fromIsSetup header.IsSetup; DataType = sortopiaDataType.SorterPoolSummarySet header.Label }
        let project = path |> Path.GetDirectoryName |> Path.GetDirectoryName |> Path.GetDirectoryName |> Path.GetDirectoryName
        let store = SortopiaFileDb(project, reference.ProjectId)
        if not (String.Equals(store.GetPath reference, path, StringComparison.OrdinalIgnoreCase)) then
            invalidArg "path" "The summary filename and data folder must match its stored identity."
        let loaded = (store :> ISortopiaDb).Load(reference, token)
        token.ThrowIfCancellationRequested()
        match loaded with
        | Ok { Value = sortopiaStorageData.SorterPoolSummarySet summary } ->
            if resolveLayout then store.PoolSummaryLayout(summary, DataEnvelope.dependencies header, token) else summary
        | Ok _ -> invalidOp "Expected a pool summary set."
        | Error message -> invalidOp message

    let loadPoolSummary path token = readPoolSummary true path token

    let private summaryIdentity (header: dataEnvelopeDto) =
        let query = DataKey.readQuery header.QueryBytes
        let keys = query.Parameters |> List.map (fun binding -> string binding.KeyName) |> Set.ofList
        if not (Set.isSubset (set ["GenerationFirst"; "GenerationCurrent"; "SummaryGenerations"]) keys) then None else
        let first = DataKey.withQueryBinding header.QueryBytes header.IdentityBytes (ParameterBinding.create ParamKeys.generationFirstKey 0)
        let last = DataKey.withQueryBinding first.QueryBytes first.IdentityBytes (ParameterBinding.create ParamKeys.generationCurrentKey 0)
        let all = DataKey.withQueryBinding last.QueryBytes last.IdentityBytes (ParameterBinding.fromText (UMX.tag "SummaryGenerations") parameterValueType.Text "0")
        Some all.Id

    /// Show the selected batch first, then discover related files by their small headers.
    let poolSummaryFiles path (token: CancellationToken) = seq {
        let path = Path.GetFullPath path
        let header = (DataEnvelope.readHeader path token).Envelope
        let identity = summaryIdentity header
        let mutable layout = None
        let file candidate = { Path = candidate; Read = fun readToken ->
            let summary = readPoolSummary false candidate readToken
            let summary =
                if summary.Lattice.IsSome then summary
                elif layout.IsSome then { summary with Lattice = layout } |> SorterPoolSummarySet.validate
                else
                    let project = path |> Path.GetDirectoryName |> Path.GetDirectoryName |> Path.GetDirectoryName |> Path.GetDirectoryName
                    SortopiaFileDb(project, UMX.tag header.ProjectId).PoolSummaryLayout(summary, DataEnvelope.dependencies header, readToken)
            layout <- summary.Lattice
            summary }
        yield file path
        if identity.IsSome then
            for candidate in Directory.EnumerateFiles(Path.GetDirectoryName path, "*.msgpack") do
                token.ThrowIfCancellationRequested()
                if not (String.Equals(candidate, path, StringComparison.OrdinalIgnoreCase)) then
                    let matches =
                        try
                            if File.GetAttributes(candidate).HasFlag FileAttributes.ReparsePoint then false else
                            let other = (DataEnvelope.readHeader candidate token).Envelope
                            other.Kind = "SorterPoolSummarySet" && summaryIdentity other = identity
                            && String.Equals(Path.GetFileNameWithoutExtension candidate, other.Id.ToString(), StringComparison.OrdinalIgnoreCase)
                        with
                        | :? IOException | :? InvalidOperationException | :? ArgumentException | :? MessagePackSerializationException -> false
                    if matches then yield file candidate
    }

    /// Related batches share every query value and dependency except their sampled generations.
    /// This also works when the producing run's metadata is no longer present.
    let loadPoolSummaryHistory path (token: CancellationToken) : evolutionSummaryHistory =
        let path = Path.GetFullPath path
        let selected = readPoolSummary false path token
        let header = (DataEnvelope.readHeader path token).Envelope
        let normalize = summaryIdentity
        let identity = normalize header
        let paths =
            if identity.IsNone then [|path|] else
            Directory.EnumerateFiles(Path.GetDirectoryName path, "*.msgpack") |> Seq.filter (fun candidate ->
                token.ThrowIfCancellationRequested()
                try
                    if File.GetAttributes(candidate).HasFlag FileAttributes.ReparsePoint then false else
                    let other = (DataEnvelope.readHeader candidate token).Envelope
                    other.Kind = "SorterPoolSummarySet" && normalize other = identity
                    && String.Equals(Path.GetFileNameWithoutExtension candidate, other.Id.ToString(), StringComparison.OrdinalIgnoreCase)
                with
                | :? IOException | :? InvalidOperationException | :? ArgumentException | :? MessagePackSerializationException -> false)
            |> Seq.toArray
        let rows = System.Collections.Generic.Dictionary<struct (int<generation> * int<sorterPoolIndex>), sgdPoolStatistics>()
        let files = ResizeArray<int<generation> array * string>()
        let mutable lattice = selected.Lattice
        for candidate in paths do
            token.ThrowIfCancellationRequested()
            let summary = if String.Equals(candidate, path, StringComparison.OrdinalIgnoreCase) then selected else readPoolSummary false candidate token
            if summary.TestsId <> selected.TestsId then invalidOp "Summary batches have different test identities."
            match lattice, summary.Lattice with
            | Some existing, Some other when existing <> other -> invalidOp "Summary batches have different lattice layouts."
            | None, Some value -> lattice <- Some value
            | _ -> ()
            for row in summary.Rows do
                let key = struct (row.Generation, row.PoolIndex)
                match rows.TryGetValue key with
                | true, existing when existing <> row -> invalidOp "Overlapping summary batches contain conflicting samples."
                | _ -> rows[key] <- row
            files.Add(summary.Rows |> Array.map _.Generation |> Array.distinct, candidate)
        let combined = { TestsId = selected.TestsId; Rows = rows.Values |> Seq.sortBy (fun row -> row.Generation, row.PoolIndex) |> Seq.toArray; Lattice = lattice }
                       |> SorterPoolSummarySet.validate
        let project = path |> Path.GetDirectoryName |> Path.GetDirectoryName |> Path.GetDirectoryName |> Path.GetDirectoryName
        let store = SortopiaFileDb(project, UMX.tag header.ProjectId)
        { Summary = store.PoolSummaryLayout(combined, DataEnvelope.dependencies header, token)
          Files = files.ToArray() |> Array.sortBy (fst >> Array.head); MissingGenerations = [||] }

    /// Explicit population reads use the same checksum and identity checks as execution.
    let loadPoolSnapshot path (token: CancellationToken) =
        let path = Path.GetFullPath path
        let header = (DataEnvelope.readHeader path token).Envelope
        if header.Kind <> "SorterPoolSet" then invalidArg "path" "Select a SorterPoolSet snapshot."
        let reference =
            { ProjectId = UMX.tag header.ProjectId; Id = UMX.tag header.Id; QueryId = UMX.tag header.QueryId
              Phase = RunExecutionPhase.fromIsSetup header.IsSetup; DataType = sortopiaDataType.SorterPoolSet header.Label }
        let project = path |> Path.GetDirectoryName |> Path.GetDirectoryName |> Path.GetDirectoryName |> Path.GetDirectoryName
        let store = SortopiaFileDb(project, reference.ProjectId)
        if not (String.Equals(store.GetPath reference, path, StringComparison.OrdinalIgnoreCase)) then
            invalidArg "path" "The snapshot filename and folder must match its stored identity."
        match (store :> ISortopiaDb).Load(reference, token) with
        | Ok { Value = sortopiaStorageData.SorterPoolSet snapshot } -> snapshot
        | Ok _ -> invalidOp "Expected a pool snapshot."
        | Error message -> invalidOp message

    /// Find snapshots for a population or summary with the exact same evolution identity.
    /// Summary sampling keys and GenerationCurrent may differ; no population payloads are decoded here.
    let listPoolSnapshots path (token: CancellationToken) =
        let path = Path.GetFullPath path
        let header = (DataEnvelope.readHeader path token).Envelope
        if header.Kind <> "SorterPoolSet" && header.Kind <> "SorterPoolSummarySet" then
            invalidArg "path" "Select a SorterPoolSet snapshot or summary."
        let generationOf bytes =
            (DataKey.readQuery bytes).Parameters |> parameterSet.fromBindings
            |> fun parameters -> parameters.TryFind ParamKeys.generationCurrentKey
        match generationOf header.QueryBytes with
        | None -> [||] // Static initializers have no evolution timeline.
        | Some _ ->
            let normalized (envelope: dataEnvelopeDto) =
                let query = DataKey.readQuery envelope.QueryBytes
                let bindings = query.Parameters |> List.filter (fun binding ->
                    envelope.Kind <> "SorterPoolSummarySet" || (string binding.KeyName <> "GenerationFirst" && string binding.KeyName <> "SummaryGenerations"))
                let parameters = (parameterSet.fromExactBindings bindings).WithBinding(ParameterBinding.create ParamKeys.generationCurrentKey 0)
                DataKey.create query.ProjectId query.Database (query.Phase = runExecutionPhase.Setup)
                    query.FunctionName query.FunctionVersion (sortopiaDataType.SorterPoolSet envelope.Label)
                    (parameters.ParamMap |> Map.toList |> List.map fst) parameters (DataEnvelope.dependencies envelope)
                |> _.Id
            let identity = normalized header
            let folder = if header.Kind = "SorterPoolSet" then Path.GetDirectoryName path
                         else Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName path), "SorterPoolSet")
            (if Directory.Exists folder then Directory.EnumerateFiles(folder, "*.msgpack") else Seq.empty)
            |> Seq.choose (fun candidate ->
                token.ThrowIfCancellationRequested()
                // An unrelated incomplete file must not hide this snapshot's timeline.
                try
                    if File.GetAttributes(candidate).HasFlag FileAttributes.ReparsePoint then None
                    else
                        let other = (DataEnvelope.readHeader candidate token).Envelope
                        if other.Kind <> "SorterPoolSet" then None
                        else
                            match generationOf other.QueryBytes with
                            | Some generation when normalized other = identity
                                                   && String.Equals(Path.GetFileNameWithoutExtension candidate, other.Id.ToString(), StringComparison.OrdinalIgnoreCase) ->
                                Some { Generation = generation; Path = candidate }
                            | _ -> None
                with
                | :? IOException | :? InvalidOperationException | :? ArgumentException | :? MessagePackSerializationException -> None)
            |> Seq.sortBy _.Generation
            |> Seq.toArray

    /// Resolve the exact test input saved in the snapshot identity, without run metadata
    /// or a search that could select tests from a different parameter sweep.
    let loadPoolTests path (snapshot: sorterPoolSet) (token: CancellationToken) =
        let path = Path.GetFullPath path
        let header = (DataEnvelope.readHeader path token).Envelope
        if header.Kind <> "SorterPoolSet" then invalidArg "path" "Select a SorterPoolSet snapshot."
        let reference =
            DataEnvelope.dependencies header
            |> List.filter (fun reference -> reference.DataType = sortopiaDataType.SortableTests "")
            |> function
                | [reference] -> reference
                | _ -> invalidOp "The snapshot does not identify a unique saved test input for recomputation."
        let project = path |> Path.GetDirectoryName |> Path.GetDirectoryName |> Path.GetDirectoryName |> Path.GetDirectoryName
        let store = SortopiaFileDb(project, UMX.tag header.ProjectId)
        match (store :> ISortopiaDb).Load(reference, token) with
        | Ok { Value = sortopiaStorageData.SortableTests tests } ->
            if SortableTests.getId tests <> snapshot.TestsId then
                invalidOp "The saved test input does not match the snapshot's test ID."
            StandardSgd.prepareTests token tests
        | Ok _ -> invalidOp "Expected saved sortable test inputs."
        | Error message -> invalidOp $"Cannot load snapshot test inputs for recomputation: {message}"

    /// Saved query values and dependency identity suffice even when run metadata
    /// has been removed. Never search for an ancestor in another parameter sweep.
    let private loadPoolLineageInterval path (snapshot: sorterPoolSet) poolIndex memberId (token: CancellationToken) =
        token.ThrowIfCancellationRequested()
        if poolIndex < 0 || poolIndex >= snapshot.Pools.Length then invalidArg "poolIndex" "Unknown pool."
        let genealogy = snapshot.Pools[poolIndex].Genealogy
                        |> Option.defaultWith (fun () -> invalidOp "This snapshot was saved without genealogy.")
        if genealogy.BaseGeneration = snapshot.Generation then invalidOp "This is the initial snapshot; there is no earlier interval."
        if genealogy.BaseGeneration > snapshot.Generation then invalidOp "The genealogy anchor must be an earlier generation."
        let header = (DataEnvelope.readHeader path token).Envelope
        let parameters = (readDataQuery path token).Parameters |> parameterSet.fromBindings
        if header.Kind <> "SorterPoolSet" || parameters.TryFind ParamKeys.generationCurrentKey <> Some (int snapshot.Generation) then
            invalidArg "snapshot" "The selected snapshot does not match its saved file."
        let key = DataKey.withQueryBinding header.QueryBytes header.IdentityBytes
                      (ParameterBinding.create ParamKeys.generationCurrentKey (int genealogy.BaseGeneration))
        let project = path |> Path.GetFullPath |> Path.GetDirectoryName |> Path.GetDirectoryName |> Path.GetDirectoryName |> Path.GetDirectoryName
        let previousPath = SortopiaFileDb(project, UMX.tag header.ProjectId).GetPath key.Reference
        if not (File.Exists previousPath) then
            raise (FileNotFoundException($"Previous snapshot at generation {genealogy.BaseGeneration} is missing.", previousPath))
        let previous = loadPoolSnapshot previousPath token
        let mutator = SgdFunctions.snapshotMutator parameters snapshot
        previousPath, previous, SorterPoolGenealogy.reconstructLineageWithCancellation token mutator previous snapshot poolIndex memberId

    let loadPoolLineage path snapshot poolIndex memberId token =
        let _, _, lineage = loadPoolLineageInterval path snapshot poolIndex memberId token
        lineage

    /// Follow the exact saved anchors back to the initial member. Each interval is
    /// validated independently, and shared snapshot boundary members appear only once.
    let loadAllPoolLineage path snapshot poolIndex memberId (token: CancellationToken) =
        let intervals = ResizeArray<sorterPoolAncestor array>()
        let mutable currentPath = path
        let mutable current = snapshot
        let mutable currentMember = memberId
        let mutable currentPoolIndex = poolIndex
        let mutable complete = false
        while not complete do
            token.ThrowIfCancellationRequested()
            let previousPath, previous, lineage = loadPoolLineageInterval currentPath current currentPoolIndex currentMember token
            intervals.Add lineage
            let root = lineage[0]
            if root.ParentId.IsNone then complete <- true
            else
                if current.Pools[currentPoolIndex].Genealogy.Value.Version = 2<genealogyVersion> then
                    currentPoolIndex <- previous.Pools |> Array.findIndex (fun pool -> pool.Members |> Array.exists (fun memberValue -> memberValue.Id = root.Id))
                let earlierPool = previous.Pools[currentPoolIndex]
                match earlierPool.Genealogy with
                | Some genealogy when genealogy.BaseGeneration < previous.Generation ->
                    currentPath <- previousPath
                    current <- previous
                    currentMember <- root.Id
                | _ -> invalidOp $"Earlier ancestry is unavailable at generation {previous.Generation}: survivor genealogy was not recorded before this snapshot."
        let result = ResizeArray<sorterPoolAncestor>()
        for index = intervals.Count - 1 downto 0 do
            let interval = intervals[index]
            // Retain the older interval's birth mutation at each shared boundary.
            let first = if index = intervals.Count - 1 then 0 else 1
            for row = first to interval.Length - 1 do
                token.ThrowIfCancellationRequested()
                result.Add interval[row]
        result.ToArray()

    let inspectPrepared path (token: CancellationToken) =
        use stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
        if stream.Length > int64 maxMetadataBytes then
            { Kind = "Large execution metadata"; Description = "Detailed decoding is limited to 4 MiB files. The contents were not loaded."; Json = "" }
        else
            let bytes = Array.zeroCreate<byte> (int stream.Length)
            stream.ReadExactly bytes
            token.ThrowIfCancellationRequested()
            let options = MessagePackSetup.options.WithCompression(MessagePackCompression.Lz4BlockArray)
                            .WithSecurity(MessagePackSetup.options.Security.WithMaximumDecompressedSize(16 * 1024 * 1024).WithMaximumObjectGraphDepth(64))
            let envelope = MessagePackSerializer.Deserialize<runParametersEnvelopeDto>(ReadOnlyMemory<byte>(bytes), options, token)
            if isNull (box envelope) || envelope.Version <> 1 || isNull envelope.Payload || isNull envelope.Checksum
               || SHA256.HashData envelope.Payload <> envelope.Checksum then invalidOp "Invalid execution metadata envelope or checksum."
            let id = Guid.Parse(Path.GetFileNameWithoutExtension path)
            match envelope.Kind with
            | "runParameters" ->
                if Guid(SHA256.HashData(envelope.Payload).[0..15]) <> id then invalidOp "Work item contents do not match the file ID."
                let item = RunParameterCodec.decode (UMX.tag id) envelope.Payload
                let dto = RunParameterCodec.toDto item
                let parameters = dto.Parameters |> Array.map (fun item ->
                    let binding = RunParameterCodec.readBinding item
                    {| Key = item.Key; Type = string binding.ValueType; Value = binding.FormattedValue |})
                { Kind = "Run parameters"; Description = "One immutable results invocation: typed parameter values, fixed outputs, and project-local setup inputs. Envelope checksum and work item ID verified."
                  Json = json {| SchemaVersion = (if item.Sgd.IsSome then 4 elif item.Reporting.IsSome then 3 else dto.Version)
                                 SnapshotInterval = item.Sgd |> Option.map _.SnapshotInterval |> Option.toNullable
                                 SnapshotCountSource = if item.Sgd.IsSome then $"runs/{dto.RunId}.msgpack" else ""
                                 Reporting = item.Reporting |> Option.defaultValue Unchecked.defaultof<_>; Id = id; ProjectId = dto.ProjectId; RunId = dto.RunId
                                 FunctionName = dto.FunctionName; FunctionVersion = dto.FunctionVersion; DatabaseName = dto.DatabaseName
                                 SetNumber = dto.SetNumber; SetupSetNumber = Option.toNullable dto.SetupSetNumber
                                 SetupSuffixStages = Option.toNullable dto.SetupSuffixStages; ResultsSuffixStages = Option.toNullable dto.ResultsSuffixStages
                                 Outputs = dto.Outputs; Parameters = parameters; SetupInputs = dto.SetupInputs |} }
            | kind -> invalidOp $"Unsupported execution metadata kind: {kind}"

    /// Match output identities, not filenames or the run that merely consumes a setup file.
    /// Equivalent invocations may share an output, so retain every matching invocation.
    let producingParameters path (token: CancellationToken) =
        let path = Path.GetFullPath path
        let category = Path.GetFileName(Path.GetDirectoryName path)
        if category.Equals("runParameters", StringComparison.OrdinalIgnoreCase) then
            [| RunParameterFiles.loadFile path |]
        else
            let project = path |> Path.GetDirectoryName |> Path.GetDirectoryName |> Path.GetDirectoryName |> Path.GetDirectoryName
            let parameters = Path.Combine(project, "runParameters")
            if not (Directory.Exists parameters) then [||] else
            Directory.EnumerateFiles(parameters, "*.msgpack") |> Seq.choose (fun file ->
                token.ThrowIfCancellationRequested()
                try
                    let item = RunParameterFiles.loadFile file
                    let store = SortopiaFileDb(project, item.ProjectId)
                    let matches =
                        if category.Equals("temporarySnapshots", StringComparison.OrdinalIgnoreCase) then
                            item.Sgd.IsSome && String.Equals(RunOutputFiles.temporarySnapshotPath project item, path, StringComparison.OrdinalIgnoreCase)
                        else RunOutputFiles.keys item |> Array.exists (fun key -> String.Equals(store.GetPath key.Reference, path, StringComparison.OrdinalIgnoreCase))
                    if matches then Some item else None
                with
                | :? OperationCanceledException -> reraise ()
                | _ -> None) |> Seq.toArray

    let inspectTemporary path (token: CancellationToken) =
        let items = producingParameters path token
        if Array.isEmpty items then
            { Kind = "Temporary snapshot"; Description = "No matching saved invocation was found. This replaceable checkpoint is used when resuming evolution."; Json = "" }
        else
            let item = items[0]
            let project = path |> Path.GetDirectoryName |> Path.GetDirectoryName |> Path.GetDirectoryName |> Path.GetDirectoryName
            let anchor = snd (RunOutputFiles.samples item).Snapshots[0]
            let generation = TemporarySnapshots.tryGeneration project (TemporarySnapshots.identity anchor item.Reporting) token
            { Kind = "Temporary snapshot"; Description = "Replaceable evolution checkpoint. Snapshot header checked; population payload was not decoded."
              Json = json {| Generation = Option.toNullable generation; ProjectId = UMX.untag item.ProjectId
                             RunIds = items |> Array.map (fun item -> UMX.untag item.RunId) |> Array.distinct |} }
