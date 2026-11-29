namespace Sortopia.FileDb

open System
open System.Buffers
open System.IO
open System.Security.Cryptography
open System.Threading
open MessagePack
open Sortopia.Core.Serialization

/// The large-file wrapper keeps its metadata before a sequence of bounded binary values.
/// A single MessagePack binary value and a CLR byte array cannot hold these files.
[<MessagePackObject>]
type chunkedFileDto = {
    [<Key(0)>] Version: int
    [<Key(1)>] Header: byte array
    [<Key(2)>] PayloadLength: int64
    [<Key(3)>] Chunks: byte array array
}

type internal BufferSegment(memory: ReadOnlyMemory<byte>) =
    inherit ReadOnlySequenceSegment<byte>()
    do base.Memory <- memory
    member this.Append(memory) =
        let next = BufferSegment(memory)
        next.RunningIndex <- this.RunningIndex + int64 this.Memory.Length
        this.Next <- next
        next

/// Flushes bounded buffers as serialization progresses, with 64-bit accounting.
type internal ChunkWriter(chunkSize: int, limit: int64, consume: byte array -> unit) =
    let mutable buffer = Array.empty<byte>
    let mutable used = 0
    let mutable length = 0L
    let flush () =
        if used > 0 then consume (buffer.AsSpan(0, used).ToArray())
        used <- 0
    let ensure hint =
        let required = max 1 hint
        if required > buffer.Length - used then
            if buffer.Length < chunkSize && required <= chunkSize - used then
                // Keep small files cheap; grow to the chunk size only when needed.
                let capacity = max (used + required) (min chunkSize (max 256 (buffer.Length * 2)))
                Array.Resize(&buffer, capacity)
            else
                flush ()
                if required > buffer.Length then buffer <- Array.zeroCreate (max chunkSize required)
    member _.Length = length
    member _.Complete() = flush ()
    interface IBufferWriter<byte> with
        member _.Advance(count) =
            if count < 0 || count > buffer.Length - used then invalidArg "count" "Invalid buffer advance."
            if int64 count > limit - length then invalidOp "The data exceeds the storage size limit."
            used <- used + count
            length <- length + int64 count
        member _.GetMemory(hint) = ensure hint; buffer.AsMemory(used)
        member _.GetSpan(hint) = ensure hint; buffer.AsSpan(used)

module internal ChunkedStorage =
    [<Literal>]
    let chunkSize = 16 * 1024 * 1024
    [<Literal>]
    let maxBytes = 8589934592L
    [<Literal>]
    let maxRawBytes = 34359738368L

    let sequence (chunks: byte array array) =
        if chunks.Length = 0 then ReadOnlySequence<byte>.Empty else
        let first = BufferSegment(ReadOnlyMemory<byte>(chunks[0]))
        let mutable last = first
        for chunk in chunks |> Seq.skip 1 do last <- last.Append(ReadOnlyMemory<byte>(chunk))
        ReadOnlySequence<byte>(first, 0, last, last.Memory.Length)

    let deserialize<'T> chunks =
        let mutable bytes = sequence chunks
        let mutable reader = MessagePackReader(&bytes)
        let value = MessagePackSerializer.Deserialize<'T>(&reader, MessagePackSetup.options)
        if not reader.End then invalidOp "Unexpected trailing stored data."
        value

    let serialize limit value =
        let chunks = ResizeArray<byte array>()
        let writer = ChunkWriter(chunkSize, limit, chunks.Add)
        MessagePackSerializer.Serialize(writer, value, MessagePackSetup.options)
        writer.Complete()
        chunks.ToArray()

    let read (stream: Stream) (token: CancellationToken) =
        if stream.Length > maxBytes then invalidOp "The stored data exceeds the 8 GiB file limit."
        let chunks = ResizeArray<byte array>()
        while stream.Position < stream.Length do
            token.ThrowIfCancellationRequested()
            let bytes = Array.zeroCreate<byte> (int (min (int64 chunkSize) (stream.Length - stream.Position)))
            stream.ReadExactly bytes
            chunks.Add bytes
        chunks.ToArray()

    let write (stream: Stream) value (token: CancellationToken) =
        let writer = ChunkWriter(chunkSize, maxBytes, fun bytes -> token.ThrowIfCancellationRequested(); stream.Write bytes)
        MessagePackSerializer.Serialize(writer, value, MessagePackSetup.options, token)
        writer.Complete()

    let hash (chunks: byte array array) =
        use hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256)
        for chunk in chunks do hash.AppendData chunk
        hash.GetHashAndReset()

    let wireLength (chunks: byte array array) =
        let arrayHeader = if chunks.Length < 16 then 1L elif chunks.Length <= 65535 then 3L else 5L
        chunks |> Array.fold (fun size chunk ->
            let header = if chunk.Length <= 255 then 2L elif chunk.Length <= 65535 then 3L else 5L
            size + header + int64 chunk.Length) arrayHeader

    let wrap header chunks = { Version = 2; Header = header; PayloadLength = wireLength chunks; Chunks = chunks }

    /// Reads only the wrapper prefix. Its declared length covers the array header and binaries.
    let readHeader (bytes: byte array) fileLength =
        let mutable reader = MessagePackReader(ReadOnlyMemory<byte>(bytes))
        if reader.ReadArrayHeader() <> 4 || reader.ReadInt32() <> 2 then invalidOp "Unsupported chunked storage schema."
        let header = reader.ReadBytes().Value.ToArray()
        let length = reader.ReadInt64()
        if fileLength > maxBytes || length < 1L || length <> fileLength - reader.Consumed then
            invalidOp "Invalid chunked storage length."
        header, length

    let unwrap chunks =
        let value = deserialize<chunkedFileDto> chunks
        if isNull (box value) || value.Version <> 2 || isNull value.Header || isNull value.Chunks
           || value.Chunks |> Array.exists isNull then invalidOp "Invalid chunked storage envelope."
        if value.PayloadLength <> wireLength value.Chunks then invalidOp "Invalid chunked storage length."
        value
