namespace Sortopia.FileDb

open System
open System.Buffers
open System.Collections.Generic
open System.IO
open System.Security.Cryptography
open System.Threading
open MessagePack
open FSharp.UMX
open Sortopia.Core.Serialization
open Sortopia.Functions
open Sortopia.Models.Sorting
open Sortopia.Evaluation.Serialization
open Sortopia.Evaluation.Sgd

/// Forward-only adapters keep compressed chunks and individual pools bounded.
type private ForwardReadStream(read: byte array -> int -> int -> int) =
    inherit Stream()
    override _.CanRead = true
    override _.CanSeek = false
    override _.CanWrite = false
    override _.Length = raise (NotSupportedException())
    override _.Position with get () = raise (NotSupportedException()) and set _ = raise (NotSupportedException())
    override _.Read(buffer, offset, count) = read buffer offset count
    override _.ReadAsync(buffer, offset, count, token) =
        token.ThrowIfCancellationRequested()
        System.Threading.Tasks.Task.FromResult(read buffer offset count)
    override _.Flush() = ()
    override _.Seek(_, _) = raise (NotSupportedException())
    override _.SetLength _ = raise (NotSupportedException())
    override _.Write(_, _, _) = raise (NotSupportedException())

// A whole pool can span many default 4 KiB reads. MessagePack's framing reader
// retries its incomplete-value scan after each read; larger bounded segments
// avoid repeatedly scanning the same large pool while keeping memory bounded.
type private PoolReadBuffers() =
    inherit ArrayPool<byte>()
    override _.Rent(minimumLength) = ArrayPool<byte>.Shared.Rent(max (256 * 1024) minimumLength)
    override _.Return(buffer, clearArray) = ArrayPool<byte>.Shared.Return(buffer, clearArray)

/// Compact editor metadata. Execution always checks the actual source members.
type poolModelInfo = {
    Kind: sorterModelKind
    Channels: int
    PoolCount: int
}

type internal PoolModelCollector() =
    let mutable first = ValueNone
    let mutable mixed = false
    member _.Observe (pool: sorterPool) =
        for m in pool.Members do
            let current = struct (m.Model.Kind, int m.Model.ChannelCount)
            match first with
            | ValueNone -> first <- ValueSome current
            | ValueSome value when value <> current -> mixed <- true
            | _ -> ()
    member _.Result count =
        match first with
        | ValueSome struct (kind, width) when not mixed -> Some { Kind = kind; Channels = width; PoolCount = count }
        | _ -> None

type internal poolFileValidation = {
    Model: poolModelInfo option
    Generation: int
    TestsId: Guid
    PoolCount: int
    Lattice: sorterPoolLattice option
    ContentHash: byte array
    PayloadHash: byte array
}

module internal PoolSourceFile =
    let validateReference (reference: storedDataReference) (header: dataHeader) =
        let dto = header.Envelope
        if dto.ProjectId <> UMX.untag reference.ProjectId || dto.Id <> UMX.untag reference.Id
           || dto.QueryId <> UMX.untag reference.QueryId || RunExecutionPhase.fromIsSetup dto.IsSetup <> reference.Phase
           || dto.Kind <> "SorterPoolSet" || dto.Label <> Sortopia.Runs.SortopiaDataType.text reference.DataType then
            invalidOp "Stored pool identity does not match its reference."

    let private readLength (stream: Stream) array =
        let first = stream.ReadByte()
        let read count =
            let bytes = Array.zeroCreate<byte> count
            stream.ReadExactly bytes
            bytes |> Array.fold (fun value b -> (value <<< 8) ||| uint64 b) 0UL
        let value =
            match first with
            | n when array && n >= 0x90 && n <= 0x9f -> uint64 (n - 0x90)
            | 0xdc when array -> read 2
            | 0xdd when array -> read 4
            | 0xc4 when not array -> read 1
            | 0xc5 when not array -> read 2
            | 0xc6 when not array -> read 4
            | _ -> invalidOp "Invalid chunked pool payload framing."
        if value > uint64 Int32.MaxValue then invalidOp "Invalid chunked pool payload length."
        int value

    let private nextValue<'T> (reader: MessagePackStreamReader) token =
        let value = reader.ReadAsync(token).GetAwaiter().GetResult()
        if not value.HasValue then invalidOp "Truncated pool snapshot."
        let mutable bytes = value.Value
        let mutable packed = MessagePackReader(&bytes)
        let result = MessagePackSerializer.Deserialize<'T>(&packed, MessagePackSetup.options)
        if not packed.End then invalidOp "Unexpected trailing pool value."
        result

    /// The live model graph contains at most one pool. A normalized digest also
    /// permits reuse of older files whose equivalent evaluations used another DTO.
    let private scan normalize shouldRead visit (stream: Stream) header reference (testsId: Guid option) (channelCount: int option) (token: CancellationToken) =
        validateReference reference header
        let envelope = header.Envelope
        stream.Position <- header.PayloadOffset
        use payloadHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256)
        use checksum = IncrementalHash.CreateHash(HashAlgorithmName.SHA256)
        use wire = new ForwardReadStream(fun buffer offset count ->
            token.ThrowIfCancellationRequested()
            let read = stream.Read(buffer, offset, count)
            payloadHash.AppendData(buffer, offset, read)
            read)
        let mutable chunkIndex, chunkCount, rawLength = 0, 0, 0L
        let mutable chunk = Array.empty<byte>
        let mutable position = 0
        let mutable finished = false
        let finish () =
            if not finished then
                if stream.Position <> stream.Length || checksum.GetHashAndReset() <> envelope.Checksum then
                    invalidOp "Stored pool payload length or checksum failed."
                finished <- true
        use raw: Stream =
            if envelope.Version = 1 then
                if header.PayloadLength > int64 Array.MaxLength then invalidOp "Legacy pool payload is too large."
                let compressed = Array.zeroCreate<byte> (int header.PayloadLength)
                wire.ReadExactly compressed
                checksum.AppendData compressed
                finish ()
                new MemoryStream(DataCodec.legacyBytes envelope.Kind envelope.RawLength compressed, false)
            else
                chunkCount <- readLength wire true
                if chunkCount < 1 || int64 chunkCount > header.PayloadLength / 3L then invalidOp "Invalid pool chunk count."
                new ForwardReadStream(fun buffer offset count ->
                    token.ThrowIfCancellationRequested()
                    if count = 0 then 0 else
                    if position = chunk.Length && chunkIndex < chunkCount then
                        let length = readLength wire false
                        if length < 1 || length > 2 * ChunkedStorage.chunkSize + 1024 then invalidOp "Pool chunk exceeds its bounded size."
                        let compressed = Array.zeroCreate<byte> length
                        wire.ReadExactly compressed
                        checksum.AppendData compressed
                        chunk <- MessagePackSerializer.Deserialize<byte array>(ReadOnlyMemory<byte>(compressed), DataCodec.chunkOptions)
                        if isNull chunk || chunk.Length = 0 || chunk.Length > ChunkedStorage.chunkSize then invalidOp "Invalid raw pool chunk."
                        rawLength <- rawLength + int64 chunk.Length
                        if rawLength > envelope.RawLength then invalidOp "Pool payload exceeds its declared raw length."
                        position <- 0
                        chunkIndex <- chunkIndex + 1
                    let available = min count (chunk.Length - position)
                    if available > 0 then
                        Array.Copy(chunk, position, buffer, offset, available)
                        position <- position + available
                    else
                        if rawLength <> envelope.RawLength then invalidOp "Pool raw length does not match its envelope."
                        finish ()
                    available)
        let buffers = SequencePool(1, PoolReadBuffers())
        use reader = new MessagePackStreamReader(raw, true, buffers)
        let fields = reader.ReadArrayHeaderAsync(token).GetAwaiter().GetResult()
        if fields <> 4 && fields <> 5 && fields <> 6 then invalidOp "Invalid pool snapshot header."
        let version = nextValue<int> reader token
        let generation = nextValue<int> reader token
        let identity = nextValue<Guid> reader token
        if version < 2 || version > SorterPoolSetDto.currentVersion || generation < 0 || identity = Guid.Empty
           || (version >= 4 && fields < 5) || (version = 6 && fields <> 6) || (version >= 7 && fields <> 5) then invalidOp "Unsupported or invalid pool snapshot."
        if testsId |> Option.exists ((<>) identity) then invalidArg "tests" "Select the exact SortableTests used by the source pool snapshot."
        let count = reader.ReadArrayHeaderAsync(token).GetAwaiter().GetResult()
        if count < 1 then invalidOp "A pool snapshot needs pools."
        let ids = HashSet<Guid>()
        use content = IncrementalHash.CreateHash(HashAlgorithmName.SHA256)
        content.AppendData(MessagePackSetup.serialize (generation, identity, count))
        let collector = PoolModelCollector()
        let validatePool () =
            token.ThrowIfCancellationRequested()
            let dto = nextValue<sorterPoolDto> reader token
            if isNull (box dto) || not (ids.Add dto.Id) then invalidOp "Invalid or duplicate pool identity."
            if shouldRead dto.Id then
                // Global hash selection may empty pools, with or without a lattice.
                let value = SorterPoolSetDto.toDomain { Version = version; Generation = generation; TestsId = identity; Pools = [|dto|]; Lattice = None }
                if channelCount |> Option.exists (fun width -> value.Pools[0].Members |> Array.exists (fun memberValue -> int (SorterModel.getChannelCount memberValue.Model) <> width)) then
                    invalidArg "source" "Source pool members and tests must have matching channel counts."
                collector.Observe value.Pools[0]
                visit count value.Pools[0]
                if normalize then
                    // Normalize only when comparing differently encoded cached copies.
                    let normalized = (SorterPoolSetDto.fromDomain value).Pools[0]
                    let writer = ChunkWriter(ChunkedStorage.chunkSize, ChunkedStorage.maxRawBytes, content.AppendData)
                    MessagePackSerializer.Serialize(writer, normalized, MessagePackSetup.options, token)
                    writer.Complete()
        for _ = 1 to count do validatePool ()
        let latticeDto = if fields >= 5 then nextValue<sorterPoolLatticeDto option> reader token else None
        let lattice =
            SorterPoolLatticeDto.fromSnapshot version latticeDto
            |> Option.map (SorterPoolLattice.validate (ids |> Seq.map UMX.tag))
        if normalize then
            lattice |> Option.iter (fun value -> content.AppendData(MessagePackSetup.serialize (SorterPoolLatticeDto.fromDomain value)))
        // Version 6 carried an obsolete sixth field; consume it without retaining it.
        if fields = 6 && not (reader.ReadAsync(token).GetAwaiter().GetResult().HasValue) then
            invalidOp "Incomplete legacy pool snapshot."
        if reader.ReadAsync(token).GetAwaiter().GetResult().HasValue || not reader.RemainingBytes.IsEmpty then
            invalidOp "Unexpected trailing pool snapshot data."
        if not finished then invalidOp "Incomplete pool payload verification."
        { Model = collector.Result count
          Generation = generation; TestsId = identity; PoolCount = count; Lattice = lattice
          ContentHash = content.GetHashAndReset(); PayloadHash = payloadHash.GetHashAndReset() }

    let validate stream header reference testsId channelCount token =
        scan true (fun _ -> true) (fun _ _ -> ()) stream header reference testsId channelCount token

    let inspect stream header reference token =
        scan false (fun _ -> true) (fun _ _ -> ()) stream header reference None None token

    exception private FoundModel of poolModelInfo

    /// Editor hint only. The setup pass validates every member, including any
    /// conflicting kinds later in this file, before producing work items.
    let preview stream header reference token =
        let first count (pool: sorterPool) =
            if pool.Members.Length > 0 then
                let model = pool.Members[0].Model
                raise (FoundModel { Kind = model.Kind; Channels = int model.ChannelCount; PoolCount = count })
        try
            scan false (fun _ -> true) first stream header reference None None token |> ignore
            invalidArg "source" "The source SorterPoolSet is empty."
        with FoundModel info -> info

    /// Legacy summaries need only layout metadata from their exact source population.
    let layout stream header reference testsId token =
        (scan false (fun _ -> false) (fun _ _ -> ()) stream header reference (Some testsId) None token).Lattice

    let select stream header reference selection count token =
        InitialPoolSelection.validate selection
        let candidates = ResizeArray<_>()
        let first = scan false (fun _ -> true) (fun _ pool -> candidates.Add(pool.Id, InitialPoolSelection.score selection pool))
                         stream header reference None None token
        let chosen = InitialPoolSelection.selectIds selection count (candidates.ToArray())
        let wanted = HashSet<Guid>(chosen |> Array.map UMX.untag)
        let selected = Dictionary<_, _>()
        let second = scan false wanted.Contains (fun _ pool -> selected.Add(pool.Id, SorterPoolGenealogy.clear pool))
                          stream header reference None None token
        if first.PayloadHash <> second.PayloadHash then invalidOp "The source pool payload changed during selection."
        { Generation = UMX.tag first.Generation; TestsId = UMX.tag first.TestsId; Pools = chosen |> Array.map (fun id -> selected[id])
          Lattice = first.Lattice |> Option.map (SorterPoolLattice.restrict chosen) }

    let payloadHash (stream: Stream) (header: dataHeader) (token: CancellationToken) =
        stream.Position <- header.PayloadOffset
        use hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256)
        let buffer = Array.zeroCreate<byte> (64 * 1024)
        let mutable remaining = header.PayloadLength
        while remaining > 0L do
            token.ThrowIfCancellationRequested()
            let count = stream.Read(buffer, 0, int (min remaining (int64 buffer.Length)))
            if count = 0 then invalidOp "Truncated pool payload."
            hash.AppendData(buffer, 0, count)
            remaining <- remaining - int64 count
        hash.GetHashAndReset()

    /// Rewrap the original payload with the destination identity. The source
    /// handle stays open, and the copied bytes must match the validated bytes.
    let copy (source: Stream) (destination: Stream) (header: dataHeader) (key: dataKey) payloadHash (token: CancellationToken) =
        let dto = {
            header.Envelope with
                ProjectId = UMX.untag key.Reference.ProjectId
                Id = UMX.untag key.Id
                QueryId = UMX.untag key.QueryId
                IsSetup = RunExecutionPhase.toIsSetup key.Reference.Phase
                QueryBytes = key.QueryBytes
                IdentityBytes = key.IdentityBytes
                Payload = [||] }
        let prefix = ArrayBufferWriter<byte>()
        let mutable writer = MessagePackWriter(prefix)
        if dto.Version = 2 then
            writer.WriteArrayHeader 4
            writer.Write 2
            writer.Write(MessagePackSetup.serialize dto)
            writer.Write header.PayloadLength
            writer.Flush()
            destination.Write prefix.WrittenSpan
        else
            let bytes = MessagePackSetup.serialize dto
            // The empty final binary is encoded as bin8, length zero.
            if bytes[bytes.Length - 2] <> 0xc4uy || bytes[bytes.Length - 1] <> 0uy then invalidOp "Unexpected legacy envelope encoding."
            destination.Write(bytes, 0, bytes.Length - 2)
            writer.WriteBinHeader(int header.PayloadLength)
            writer.Flush()
            destination.Write prefix.WrittenSpan
        source.Position <- header.PayloadOffset
        use hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256)
        let buffer = Array.zeroCreate<byte> (64 * 1024)
        let mutable remaining = header.PayloadLength
        while remaining > 0L do
            token.ThrowIfCancellationRequested()
            let count = source.Read(buffer, 0, int (min (int64 buffer.Length) remaining))
            if count = 0 then invalidOp "Truncated source pool payload."
            hash.AppendData(buffer, 0, count)
            destination.Write(buffer, 0, count)
            remaining <- remaining - int64 count
        if hash.GetHashAndReset() <> payloadHash then invalidOp "The source pool payload changed during copying."

module PoolModelMetadata =
    open Sortopia.Runs

    // Keep the index outside the immutable data envelope. Older readers and
    // projects moved without the index can continue using the same payload.
    let internal indexPath (path: string) = path + ".kind"

    let internal save path (header: dataEnvelopeDto) (snapshot: sorterPoolSet) =
        let target = indexPath path
        let temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp"
        try
            let collector = PoolModelCollector()
            for pool in snapshot.Pools do collector.Observe pool
            match collector.Result snapshot.Pools.Length with
            | None -> ()
            | Some info ->
                try
                    File.WriteAllLines(temporary, [| Convert.ToHexString header.Checksum; SorterModelKind.toString info.Kind
                                                     string info.Channels; string info.PoolCount |])
                    File.Move(temporary, target, true)
                finally
                    if File.Exists temporary then File.Delete temporary
        with :? IOException | :? UnauthorizedAccessException -> ()

    let private cached path (header: dataEnvelopeDto) =
        let file = indexPath path
        try
            if not (File.Exists file) || FileInfo(file).Length > 256L then None else
            match File.ReadAllLines file with
            | [| checksum; kind; width; count |] when checksum = Convert.ToHexString header.Checksum ->
                match Int32.TryParse width, Int32.TryParse count with
                | (true, w), (true, n) when w > 0 && n > 0 ->
                    Some { Kind = SorterModelKind.fromString kind; Channels = w; PoolCount = n }
                | _ -> None
            | _ -> None
        with :? ArgumentException | :? IOException | :? UnauthorizedAccessException -> None

    let private readPreview path stream (header: dataHeader) token =
        let dto = header.Envelope
        if dto.Kind <> "SorterPoolSet" then invalidArg "path" "Expected a SorterPoolSet."
        let reference = { ProjectId = UMX.tag dto.ProjectId; Id = UMX.tag dto.Id; QueryId = UMX.tag dto.QueryId
                          Phase = RunExecutionPhase.fromIsSetup dto.IsSetup; DataType = sortopiaDataType.SorterPoolSet dto.Label }
        match cached path dto with
        | Some info -> info
        | None -> PoolSourceFile.preview stream header reference token

    let preview (path: string) (token: CancellationToken) =
        use stream = File.OpenRead path
        readPreview path stream (DataEnvelope.readStreamHeader stream token) token

    /// Initial projects can hold several parameter combinations. Match the
    /// fixed setup values against the saved projection, leaving sweep keys open.
    let tryPreviewInitial folder projectId (bindings: parameterBinding seq) (token: CancellationToken) =
        let known = bindings |> Seq.map (fun b -> b.KeyName, b.Value) |> Map.ofSeq
        Directory.EnumerateFiles(folder, "*.msgpack") |> Seq.tryPick (fun path ->
            token.ThrowIfCancellationRequested()
            use stream = File.OpenRead path
            let header = DataEnvelope.readStreamHeader stream token
            let dto = header.Envelope
            if dto.ProjectId <> projectId || dto.IsSetup || dto.Kind <> "SorterPoolSet" then None else
            let matches (binding: parameterBinding) =
                Map.tryFind binding.KeyName known |> Option.forall ((=) binding.Value)
            if List.forall matches (DataKey.readQuery dto.QueryBytes).Parameters then
                Some (readPreview path stream header token)
            else None)
