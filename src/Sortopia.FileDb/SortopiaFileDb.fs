namespace Sortopia.FileDb

open System
open System.IO
open System.Diagnostics
open System.Threading
open System.Security.Cryptography
open MessagePack
open FSharp.UMX
open Sortopia.Runs
open Sortopia.Functions
open Sortopia.Core.Serialization

type storedData = { Reference: storedDataReference; Value: sortopiaStorageData }

type ISortopiaDb =
    abstract TryLoad: dataKey * CancellationToken -> Result<storedData option, string>
    abstract Load: storedDataReference * CancellationToken -> Result<storedData, string>
    abstract FindResults: dataKey * CancellationToken -> Result<storedData list, string>
    abstract GetOrCreate: dataKey * (unit -> Result<sortopiaStorageData, string>) * CancellationToken -> Result<storedData * bool, string>

/// Immutable data files. Each writer holds a project lock only for get-or-create;
/// readers need no lock, and incomplete temporary files are never considered data.
type SortopiaFileDb(projectFolder: string, projectId: Guid<projectId>) =
    let projectFolder = Path.GetFullPath projectFolder
    let dataFolder = Path.Combine(projectFolder, "data")
    let protect action =
        try Ok (action ()) with
        | :? OperationCanceledException -> reraise ()
        | error -> Error (error.GetBaseException().Message)
    let require = function Ok value -> value | Error message -> invalidOp message
    let checkPath (path: string) =
        let full = Path.GetFullPath path
        if not (full.StartsWith(projectFolder + string Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) then
            invalidOp "Data path must be inside its project folder."
        let mutable current = full
        while current.Length >= projectFolder.Length do
            if (File.Exists current || Directory.Exists current) && File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint) then
                invalidOp "Data storage does not follow filesystem links."
            current <- Path.GetDirectoryName current
    let typeFolder (reference: storedDataReference) =
        if reference.ProjectId <> projectId then invalidArg "reference" "The data belongs to a different project."
        Path.Combine(dataFolder, (if RunExecutionPhase.toIsSetup reference.Phase then "setup" else "results"), SortopiaDataType.kindName reference.DataType)
    let filePath reference =
        let path = Path.Combine(typeFolder reference, string reference.Id + ".msgpack")
        checkPath path
        path
    let readEnvelope reference (expectedQuery: byte array option) (expectedIdentity: byte array option) (token: CancellationToken) =
        token.ThrowIfCancellationRequested()
        let path = filePath reference
        use stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
        if stream.Length > int64 DataCodec.maxBytes then invalidOp $"Stored data is too large: {path}"
        let dto, payload = DataEnvelope.read stream token
        if dto.ProjectId <> UMX.untag reference.ProjectId || dto.Id <> UMX.untag reference.Id
           || dto.QueryId <> UMX.untag reference.QueryId || RunExecutionPhase.fromIsSetup dto.IsSetup <> reference.Phase
           || dto.Kind <> SortopiaDataType.kindName reference.DataType || dto.Label <> SortopiaDataType.text reference.DataType then
            invalidOp $"Stored data identity does not match its reference: {path}"
        if isNull dto.QueryBytes || isNull dto.IdentityBytes || isNull dto.Payload || isNull dto.Checksum then
            invalidOp $"Incomplete stored data: {path}"
        if dto.RawLength < 0L || dto.RawLength > DataCodec.maxRawBytes then invalidOp "Invalid uncompressed data length."
        if DataKey.hashQueryId dto.QueryBytes <> reference.QueryId || DataKey.hashId dto.IdentityBytes <> reference.Id
           || dto.IdentityBytes.Length < dto.QueryBytes.Length
           || not (dto.IdentityBytes.AsSpan().StartsWith(dto.QueryBytes.AsSpan())) then
            invalidOp $"Stored data key is corrupt: {path}"
        expectedQuery |> Option.iter (fun query ->
            if query <> dto.QueryBytes then
                invalidOp $"Stored query key collision: {path}")
        expectedIdentity |> Option.iter (fun identity ->
            if identity <> dto.IdentityBytes then
                invalidOp $"Stored data key collision: {path}")
        if ChunkedStorage.hash (DataCodec.payloadChunks payload) <> dto.Checksum then invalidOp $"Stored data checksum failed: {path}"
        token.ThrowIfCancellationRequested()
        dto, payload
    let read reference expectedQuery expectedIdentity token =
        let dto, payload = readEnvelope reference expectedQuery expectedIdentity token
        { Reference = reference; Value = DataCodec.decodeStored dto.Kind dto.RawLength payload }
    let tryReadExisting reference (token: CancellationToken) read =
        token.ThrowIfCancellationRequested()
        // Outputs that have not been generated are ordinary cache misses. Avoid
        // throwing an exception per output during workspace status refreshes.
        let path = filePath reference
        // A directory occupying the expected filename is an error, not a miss.
        if not (File.Exists path || Directory.Exists path) then None
        else
            try Some (read ()) with
            // The file can still disappear between the existence check and open.
            | :? FileNotFoundException | :? DirectoryNotFoundException -> None
    let tryRead (key: dataKey) token =
        tryReadExisting key.Reference token (fun () -> read key.Reference (Some key.QueryBytes) (Some key.IdentityBytes) token)
    let acquireWriter (token: CancellationToken) =
        let lockPath = Path.Combine(dataFolder, ".write.lock")
        checkPath lockPath
        Directory.CreateDirectory dataFolder |> ignore
        let timer = Stopwatch.StartNew()
        let mutable handle = None
        while handle.IsNone do
            token.ThrowIfCancellationRequested()
            try handle <- Some (new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            with :? IOException when timer.Elapsed < TimeSpan.FromSeconds 30.0 ->
                token.WaitHandle.WaitOne(25) |> ignore
        handle.Value
    let publish (key: dataKey) value (token: CancellationToken) =
        if SortopiaStorageData.kind value <> SortopiaDataType.kindName key.Reference.DataType then
            invalidOp $"Function returned '{SortopiaStorageData.kind value}' for '{key.Reference.DataType}'."
        let payload, rawLength = DataCodec.encode value
        let reference = key.Reference
        let dto = {
            Version = (match payload with Legacy _ -> 1 | Chunked _ -> 2); ProjectId = UMX.untag projectId; Id = UMX.untag key.Id; QueryId = UMX.untag key.QueryId
            IsSetup = RunExecutionPhase.toIsSetup reference.Phase; Kind = SortopiaDataType.kindName reference.DataType; Label = SortopiaDataType.text reference.DataType
            QueryBytes = key.QueryBytes; IdentityBytes = key.IdentityBytes; Compression = DataCodec.compression payload
            RawLength = rawLength; Checksum = ChunkedStorage.hash (DataCodec.payloadChunks payload)
            Payload = (match payload with Legacy bytes -> bytes | Chunked _ -> [||]) }
        let destination = filePath reference
        Directory.CreateDirectory(Path.GetDirectoryName destination) |> ignore
        let temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp"
        try
            do
                use stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)
                DataEnvelope.write stream dto payload token
                stream.Flush(true)
            token.ThrowIfCancellationRequested()
            File.Move(temporary, destination, false)
        finally
            if File.Exists temporary then File.Delete temporary
        match value with
        | sortopiaStorageData.SorterPoolSet pools when not dto.IsSetup -> PoolModelMetadata.save destination dto pools
        | _ -> ()
        { Reference = reference; Value = value }

    member _.ProjectFolder = projectFolder
    member _.GetPath reference = filePath reference

    member internal _.ValidatePoolSource(reference, token) =
        use stream = new FileStream(filePath reference, FileMode.Open, FileAccess.Read, FileShare.Read)
        PoolSourceFile.inspect stream (DataEnvelope.readStreamHeader stream token) reference token |> ignore

    /// Validate a sampled population one pool at a time, including its actual
    /// generation and count, without retaining every model in the grid.
    member internal _.TryValidateSnapshot(key: dataKey, generation, poolCount, token) = protect (fun () ->
        tryReadExisting key.Reference token (fun () ->
            use stream = new FileStream(filePath key.Reference, FileMode.Open, FileAccess.Read, FileShare.Read)
            let header = DataEnvelope.readStreamHeader stream token
            if header.Envelope.QueryBytes <> key.QueryBytes || header.Envelope.IdentityBytes <> key.IdentityBytes then
                invalidOp "Stored snapshot key collision."
            let metadata = PoolSourceFile.inspect stream header key.Reference token
            if metadata.Generation <> generation || metadata.PoolCount <> poolCount then
                invalidOp "Snapshot does not match its generation and pool count."
            key.Reference))

    member internal _.SelectPoolSource(reference, selection, count, token) =
        use stream = new FileStream(filePath reference, FileMode.Open, FileAccess.Read, FileShare.Read)
        PoolSourceFile.select stream (DataEnvelope.readStreamHeader stream token) reference selection count token

    member internal _.PoolSummaryLayout(summary: Sortopia.Evaluation.Sgd.sorterPoolSummarySet, inputs: storedDataReference list, token) =
        match summary.Lattice with
        | Some _ -> summary
        | None ->
            let sources = inputs |> List.filter (fun reference -> reference.DataType = sortopiaDataType.SorterPoolSet "")
            let lattice =
                match sources with
                | [reference] when File.Exists(filePath reference) ->
                    use stream = new FileStream(filePath reference, FileMode.Open, FileAccess.Read, FileShare.Read)
                    PoolSourceFile.layout stream (DataEnvelope.readStreamHeader stream token) reference (UMX.untag summary.TestsId) token
                | _ -> None
            { summary with Lattice = lattice } |> Sortopia.Evaluation.Sgd.SorterPoolSummarySet.validate

    /// Prefer exact matches. Legacy matches keep their stored reference and query
    /// so loading a source still verifies its original identity and dependencies.
    member private _.ResultMatches(key: dataKey, token: CancellationToken) =
        if key.Reference.Phase <> runExecutionPhase.Results then invalidArg "key" "Source queries address results data."
        let folder = typeFolder key.Reference
        checkPath folder
        if not (Directory.Exists folder) then [] else
        let matchesLegacy = DataKey.legacyQueryMatcher key
        let exact, legacy = ResizeArray<_>(), ResizeArray<_>()
        for path in Directory.EnumerateFiles(folder, "*.msgpack") |> Seq.sort do
            token.ThrowIfCancellationRequested()
            checkPath path
            let header = (DataEnvelope.readHeader path token).Envelope
            let id = Guid.Parse(Path.GetFileNameWithoutExtension path)
            if header.ProjectId <> UMX.untag projectId || header.IsSetup || header.Id <> id
               || header.Kind <> SortopiaDataType.kindName key.Reference.DataType then
                invalidOp $"Stored data does not match its type folder: {path}"
            let reference = { key.Reference with Id = UMX.tag id; QueryId = UMX.tag header.QueryId }
            if header.QueryId = UMX.untag key.QueryId then
                if header.QueryBytes <> key.QueryBytes then invalidOp "Stored source query key collision."
                exact.Add(reference, header.QueryBytes)
            elif exact.Count = 0 && matchesLegacy header.QueryBytes then
                legacy.Add(reference, header.QueryBytes)
        (if exact.Count > 0 then exact else legacy) |> Seq.toList

    /// Resolve immutable identities without decoding their model populations.
    member this.FindResultReferences(key: dataKey, token: CancellationToken) = protect (fun () ->
        this.ResultMatches(key, token) |> List.map fst)

    /// Validate one pool at a time and atomically copy its saved payload. Cached
    /// copies receive the same bounded validation and semantic replay check.
    member internal _.CopyPoolSourceChecked(key: dataKey, sourcePath: string, sourceReference: storedDataReference,
                                     testsId: Guid, channelCount: int, generation: int option, token: CancellationToken,
                                     check: poolFileValidation -> unit) =
        if key.Reference.Phase <> runExecutionPhase.Setup || not key.Reference.DataType.IsSorterPoolSet
           || key.Reference.DataType <> sourceReference.DataType then invalidArg "key" "Expected a copied setup pool output."
        use source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read)
        let sourceHeader = DataEnvelope.readStreamHeader source token
        let expected = PoolSourceFile.validate source sourceHeader sourceReference (Some testsId) (Some channelCount) token
        check expected
        if generation |> Option.exists (fun generation -> expected.Generation <> generation) then
            invalidArg "source" "Source pool generation does not match the requested snapshot."
        let destination = filePath key.Reference
        let validateExisting () =
            use existing = new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read)
            let header = DataEnvelope.readStreamHeader existing token
            PoolSourceFile.validateReference key.Reference header
            if header.Envelope.QueryBytes <> key.QueryBytes || header.Envelope.IdentityBytes <> key.IdentityBytes then
                invalidOp "Stored setup pool key collision."
            // Byte-identical saved payloads have already passed the source's full
            // semantic validation. Reuse them after a bounded byte/hash check.
            let sameEncoding = header.Envelope.Version = sourceHeader.Envelope.Version
                               && header.Envelope.RawLength = sourceHeader.Envelope.RawLength
                               && header.Envelope.Checksum = sourceHeader.Envelope.Checksum
                               && header.PayloadLength = sourceHeader.PayloadLength
            if not (sameEncoding && PoolSourceFile.payloadHash existing header token = expected.PayloadHash) then
                let actual = PoolSourceFile.validate existing header key.Reference (Some testsId) (Some channelCount) token
                if actual.ContentHash <> expected.ContentHash then invalidOp "Saved setup pools differ from their source snapshot."
            { Reference = key.Reference; Reused = true }
        if File.Exists destination then validateExisting () else
        let reused =
            use writer = acquireWriter token
            if File.Exists destination then true else
            Directory.CreateDirectory(Path.GetDirectoryName destination) |> ignore
            let temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp"
            try
                do
                    use output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)
                    PoolSourceFile.copy source output sourceHeader key expected.PayloadHash token
                    if output.Length > DataCodec.maxBytes then invalidOp "Copied pools exceed the storage size limit."
                    output.Flush(true)
                token.ThrowIfCancellationRequested()
                File.Move(temporary, destination, false)
            finally
                if File.Exists temporary then File.Delete temporary
            false
        if reused then validateExisting () else { Reference = key.Reference; Reused = false }

    member internal this.CopyPoolSource(key, sourcePath, sourceReference, testsId, channelCount, generation, token) =
        this.CopyPoolSourceChecked(key, sourcePath, sourceReference, testsId, channelCount, generation, token, ignore)

    /// Fast, read-only file integrity check for status displays. This verifies
    /// the envelope and compressed payload checksum, without decoding models.
    /// Consumers must still use TryLoad/Load for full payload validation.
    member _.CheckIntegrity(key: dataKey, token: CancellationToken) = protect (fun () ->
        tryReadExisting key.Reference token (fun () ->
            readEnvelope key.Reference (Some key.QueryBytes) (Some key.IdentityBytes) token |> ignore
            key.Reference))

    /// Read immutable query metadata without loading model/test payloads.
    /// The exact saved reference is checked before any values are returned.
    member _.ReadQueryParameters(reference: storedDataReference, token: CancellationToken) =
        let path = filePath reference
        let header = (DataEnvelope.readHeader path token).Envelope
        if header.ProjectId <> UMX.untag reference.ProjectId || header.Id <> UMX.untag reference.Id
           || header.QueryId <> UMX.untag reference.QueryId || RunExecutionPhase.fromIsSetup header.IsSetup <> reference.Phase
           || header.Kind <> SortopiaDataType.kindName reference.DataType || header.Label <> SortopiaDataType.text reference.DataType then
            invalidOp $"Stored query metadata does not match its reference: {path}"
        let query = DataKey.readQuery header.QueryBytes
        if query.ProjectId <> reference.ProjectId || query.Phase <> reference.Phase || query.DataType <> reference.DataType then
            invalidOp $"Stored query metadata does not match its envelope: {path}"
        token.ThrowIfCancellationRequested()
        query.Parameters

    interface ISortopiaDb with
        member _.TryLoad(key, token) = protect (fun () -> tryRead key token)
        member _.Load(reference, token) = protect (fun () -> read reference None None token)
        member this.FindResults(key, token) = protect (fun () ->
            this.ResultMatches(key, token) |> List.map (fun (reference, query) ->
                read reference (Some query) None token))
        member _.GetOrCreate(key, factory, token) = protect (fun () ->
            match tryRead key token with
            | Some value -> value, true
            | None when key.Reference.Phase = runExecutionPhase.Setup ->
                use writer = acquireWriter token
                // Another process may have published while this writer waited.
                match tryRead key token with
                | Some value -> value, true
                | None ->
                    token.ThrowIfCancellationRequested()
                    let value = factory () |> require
                    token.ThrowIfCancellationRequested()
                    publish key value token, false
            | None ->
                // Results jobs own distinct outputs. Do not hold the setup writer
                // lock during computation, compression, or independent publication.
                token.ThrowIfCancellationRequested()
                let value = factory () |> require
                token.ThrowIfCancellationRequested()
                publish key value token, false)
