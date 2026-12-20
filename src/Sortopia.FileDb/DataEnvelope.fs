namespace Sortopia.FileDb

open System
open System.Buffers
open System.IO
open System.Threading
open MessagePack
open FSharp.UMX
open Sortopia.Core.Serialization
open Sortopia.Runs
open Sortopia.Functions

[<MessagePackObject>]
type dataEnvelopeDto = {
    [<Key(0)>] Version: int
    [<Key(1)>] ProjectId: Guid
    [<Key(2)>] Id: Guid
    [<Key(3)>] QueryId: Guid
    [<Key(4)>] IsSetup: bool
    [<Key(5)>] Kind: string
    [<Key(6)>] Label: string
    [<Key(7)>] QueryBytes: byte array
    [<Key(8)>] IdentityBytes: byte array
    [<Key(9)>] Compression: string
    [<Key(10)>] RawLength: int64
    [<Key(11)>] Checksum: byte array
    [<Key(12)>] Payload: byte array
}

type internal dataHeader = { Envelope: dataEnvelopeDto; PayloadLength: int64; PayloadOffset: int64 }

/// Query lookup and inspection share a bounded envelope reader. Payloads stay on disk.
module internal DataEnvelope =
    let dependencies (value: dataEnvelopeDto) =
        use stream = new MemoryStream(value.IdentityBytes, false)
        stream.Position <- int64 value.QueryBytes.Length
        use reader = new BinaryReader(stream, System.Text.Encoding.UTF8)
        let count = reader.ReadInt32()
        if count < 0 || count > 4096 then invalidOp "Invalid stored dependency count."
        let inputs = [ for _ in 1..count do
                        let project = Guid(reader.ReadBytes 16)
                        let id = Guid(reader.ReadBytes 16)
                        let query = Guid(reader.ReadBytes 16)
                        let setup = reader.ReadBoolean()
                        let kind = reader.ReadString()
                        let label = reader.ReadString()
                        yield { ProjectId = UMX.tag project; Id = UMX.tag id; QueryId = UMX.tag query
                                Phase = RunExecutionPhase.fromIsSetup setup; DataType = SortopiaDataType.create kind label } ]
        if stream.Position <> stream.Length then invalidOp "Unexpected stored dependency metadata."
        inputs

    let private readHeaderCore path (stream: Stream) (token: CancellationToken) =
        token.ThrowIfCancellationRequested()
        stream.Position <- 0L
        let bytes = Array.zeroCreate<byte> (int (min stream.Length (1024L * 1024L)))
        stream.ReadExactly bytes
        let chunked = bytes.Length > 0 && bytes[0] = 0x94uy
        let headerBytes, chunkedLength =
            if chunked then ChunkedStorage.readHeader bytes stream.Length else bytes, 0L
        let mutable reader = MessagePackReader(ReadOnlyMemory<byte>(headerBytes))
        if reader.ReadArrayHeader() <> 13 then invalidOp $"Unsupported data envelope: {path}"
        let version = reader.ReadInt32()
        let projectId = MessagePackSerializer.Deserialize<Guid>(&reader, MessagePackSetup.options)
        let id = MessagePackSerializer.Deserialize<Guid>(&reader, MessagePackSetup.options)
        let queryId = MessagePackSerializer.Deserialize<Guid>(&reader, MessagePackSetup.options)
        let setup = reader.ReadBoolean()
        let kind = reader.ReadString()
        let label = reader.ReadString()
        let query = reader.ReadBytes().Value.ToArray()
        let identity = reader.ReadBytes().Value.ToArray()
        let compression = reader.ReadString()
        let rawLength = reader.ReadInt64()
        let checksum = reader.ReadBytes().Value.ToArray()
        let mutable length = 0u
        let mutable headerLength = 0
        if MessagePackPrimitives.TryReadBinHeader(ReadOnlySpan<byte>(headerBytes, int reader.Consumed, headerBytes.Length - int reader.Consumed), &length, &headerLength) <> MessagePackPrimitives.DecodeResult.Success then
            invalidOp $"Incomplete data envelope or metadata exceeding the 1 MiB header limit: {path}"
        if (if chunked then version <> 2 || compression <> "messagepack-lz4-chunks/1" else version <> 1 || compression <> "messagepack-lz4-array/1") then
            invalidOp $"Unsupported data schema or compression: {path}"
        let expectedLength = if chunked then int64 headerBytes.Length else stream.Length
        if rawLength < 0L || rawLength > DataCodec.maxRawBytes || stream.Length > DataCodec.maxBytes || checksum.Length <> 32
           || (chunked && length <> 0u) || int64 length + reader.Consumed + int64 headerLength <> expectedLength then
            invalidOp $"Invalid stored payload size or checksum metadata: {path}"
        if UMX.untag (DataKey.hashQueryId query) <> queryId || UMX.untag (DataKey.hashId identity) <> id
           || not (identity.AsSpan().StartsWith(query.AsSpan())) then invalidOp $"Stored data identity hashes are invalid: {path}"
        token.ThrowIfCancellationRequested()
        { Envelope = { Version = version; ProjectId = projectId; Id = id; QueryId = queryId; IsSetup = setup
                       Kind = kind; Label = label; QueryBytes = query; IdentityBytes = identity
                       Compression = compression; RawLength = rawLength; Checksum = checksum; Payload = [||] }
          PayloadLength = if chunked then chunkedLength else int64 length
          PayloadOffset = if chunked then stream.Length - chunkedLength else reader.Consumed + int64 headerLength }

    let readStreamHeader stream token = readHeaderCore "stored data" stream token

    let readHeader path token =
        use stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
        readHeaderCore path stream token

    let read (stream: Stream) token =
        let bytes = ChunkedStorage.read stream token
        if bytes.Length > 0 && bytes[0][0] = 0x94uy then
            let wrapper = ChunkedStorage.unwrap bytes
            let dto = ChunkedStorage.deserialize<dataEnvelopeDto> [| wrapper.Header |]
            if dto.Version <> 2 || dto.Compression <> "messagepack-lz4-chunks/1" || isNull dto.Payload || dto.Payload.Length <> 0 then
                invalidOp "Unsupported chunked data schema or compression."
            dto, Chunked wrapper.Chunks
        else
            let dto = ChunkedStorage.deserialize<dataEnvelopeDto> bytes
            if dto.Version <> 1 || dto.Compression <> "messagepack-lz4-array/1" then invalidOp "Unsupported stored-data schema or compression."
            dto, Legacy dto.Payload

    let write stream dto payload token =
        match payload with
        | Legacy _ -> ChunkedStorage.write stream dto token
        | Chunked chunks ->
            ChunkedStorage.wrap (MessagePackSetup.serialize dto) chunks |> fun value -> ChunkedStorage.write stream value token

/// Identify a summary across machines without decoding the statistics payload.
module GridHistoryStorage =
    let summaryChecksum (path: string) (token: CancellationToken) =
        let header = (DataEnvelope.readHeader path token).Envelope
        if header.IsSetup || header.Kind <> "SorterPoolSummarySet" then
            invalidArg "path" "Expected a SorterPoolSummarySet result."
        header.Checksum
