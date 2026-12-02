namespace Sortopia.FileDb

open System
open System.Buffers
open MessagePack
open Sortopia.Functions
open Sortopia.Core.Serialization
open Sortopia.Sorting.Serialization.Inputs
open Sortopia.Models.Sorting.Serialization
open Sortopia.Evaluation.Serialization

[<MessagePackObject>]
type sortopiaStorageDataDto = {
    [<Key(0)>] Version: int
    [<Key(1)>] Kind: string
    [<Key(2)>] Data: byte array
}

type internal storedPayload = Legacy of byte array | Chunked of byte array array

module internal DataCodec =
    [<Literal>]
    let maxBytes = ChunkedStorage.maxBytes // 8 GiB, including the stored envelope.
    [<Literal>]
    let maxRawBytes = ChunkedStorage.maxRawBytes // 32 GiB across bounded raw chunks.
    let compressedOptions = MessagePackSetup.options
                                .WithSecurity(MessagePackSetup.options.Security.WithMaximumDecompressedSize(Int32.MaxValue))
                                .WithCompression(MessagePackCompression.Lz4BlockArray)
    let chunkOptions = compressedOptions.WithSecurity(MessagePackSetup.options.Security.WithMaximumDecompressedSize(ChunkedStorage.chunkSize + 16))
    let supported kind = List.contains kind ["SortableTests"; "SorterModelSet"; "SorterSetEval"; "SorterPoolSet"; "SorterPoolSummarySet"]

    // The envelope is [Version, Kind, binary Data]. Count its small header without
    // serializing/copying the entire payload a second time just to get its length.
    let payloadLength (dto: sortopiaStorageDataDto) =
        let header = ArrayBufferWriter<byte>(64)
        let mutable writer = MessagePackWriter(header)
        writer.WriteArrayHeader 3
        writer.Write dto.Version
        writer.Write dto.Kind
        writer.WriteBinHeader dto.Data.Length
        writer.Flush()
        int64 header.WrittenCount + int64 dto.Data.Length

    let private encodePayload chunkSize value =
        let chunks = ResizeArray<byte array>()
        let mutable first = None
        let mutable compressedLength = 0L
        let compress (bytes: byte array) =
            let compressed = MessagePackSerializer.Serialize(bytes, chunkOptions)
            compressedLength <- compressedLength + int64 compressed.Length
            if compressedLength > maxBytes then invalidOp "The stored data exceeds the 8 GiB file limit."
            chunks.Add compressed
        let accept bytes =
            match first with
            | None when chunks.Count = 0 -> first <- Some bytes
            | Some previous -> compress previous; first <- None; compress bytes
            | None -> compress bytes
        let writer = ChunkWriter(chunkSize, maxRawBytes, fun bytes ->
            // A formatter may request a buffer larger than the normal chunk size.
            for offset in 0 .. chunkSize .. bytes.Length - 1 do
                accept (bytes.AsSpan(offset, min chunkSize (bytes.Length - offset)).ToArray()))
        let serialize dto = MessagePackSerializer.Serialize(writer, dto, MessagePackSetup.options)
        match value with
        | sortopiaStorageData.SortableTests tests -> tests |> SortableTestsDto.fromDomain |> serialize
        | sortopiaStorageData.SorterModelSet models -> models |> SorterModelSetDto.fromDomain |> serialize
        | sortopiaStorageData.SorterSetEval evaluation -> evaluation |> SorterSetEvalDto.fromDomain |> serialize
        | sortopiaStorageData.SorterPoolSet pools -> pools |> SorterPoolSetDto.fromDomain |> serialize
        | sortopiaStorageData.SorterPoolSummarySet summaries -> SorterPoolSummarySetCodec.encodeTo writer summaries
        writer.Complete()
        match first with
        | Some data ->
            // Preserve the existing wire format for small files and all old readers.
            let dto = { Version = 2; Kind = SortopiaStorageData.kind value; Data = data }
            Legacy (MessagePackSerializer.Serialize(dto, compressedOptions)), payloadLength dto
        | None -> Chunked (chunks.ToArray()), writer.Length

    let legacyBytes kind rawLength (bytes: byte array) =
        if rawLength < 0L || rawLength > maxRawBytes then invalidOp "Invalid uncompressed data length."
        let options = compressedOptions.WithSecurity(MessagePackSetup.options.Security.WithMaximumDecompressedSize(int (min rawLength (int64 Int32.MaxValue))))
        let dto = MessagePackSerializer.Deserialize<sortopiaStorageDataDto>(ReadOnlyMemory<byte>(bytes), options)
        if isNull (box dto) || dto.Version <> 2 then invalidOp "Unsupported data payload schema."
        if dto.Kind <> kind || isNull dto.Data then invalidOp "Invalid data payload."
        if payloadLength dto <> int64 rawLength then invalidOp "Data payload length does not match its envelope."
        dto.Data

    let private decodePayload kind rawLength (bytes: byte array) =
        let data = legacyBytes kind rawLength bytes
        match kind with
        | "SortableTests" ->
            data |> MessagePackSetup.deserialize<sortableTestsDto> |> SortableTestsDto.toDomain |> sortopiaStorageData.SortableTests
        | "SorterModelSet" -> data |> MessagePackSetup.deserialize<sorterModelSetDto> |> SorterModelSetDto.toDomain |> sortopiaStorageData.SorterModelSet
        | "SorterSetEval" -> data |> MessagePackSetup.deserialize<sorterSetEvalDto> |> SorterSetEvalDto.toDomain |> sortopiaStorageData.SorterSetEval
        | "SorterPoolSet" -> data |> MessagePackSetup.deserialize<sorterPoolSetDto> |> SorterPoolSetDto.toDomain |> sortopiaStorageData.SorterPoolSet
        | "SorterPoolSummarySet" -> data |> SorterPoolSummarySetCodec.decode |> sortopiaStorageData.SorterPoolSummarySet
        | _ -> invalidOp $"Unsupported stored data kind '{kind}'."

    // Large model graphs coexist with their DTOs and uncompressed buffers during
    // conversion. Do not multiply that transient memory across parallel files.
    // Evolution itself and small reports remain independent.
    let private modelConversion = obj ()
    let private convert kind action =
        if kind = "SorterModelSet" || kind = "SorterPoolSet" then lock modelConversion action
        else action ()

    let encodeWithChunkSize chunkSize value =
        if chunkSize < 1 || chunkSize > ChunkedStorage.chunkSize then invalidArg "chunkSize" "Invalid chunk size."
        convert (SortopiaStorageData.kind value) (fun () -> encodePayload chunkSize value)
    let encode value = encodeWithChunkSize ChunkedStorage.chunkSize value
    let decode kind rawLength bytes = convert kind (fun () -> decodePayload kind rawLength bytes)

    let decodeStored kind rawLength payload =
        match payload with
        | Legacy bytes -> decode kind rawLength bytes
        | Chunked chunks -> convert kind (fun () ->
            if rawLength < 0L || rawLength > maxRawBytes then invalidOp "Invalid uncompressed data length."
            let mutable total = 0L
            let raw = chunks |> Array.map (fun chunk ->
                let bytes = MessagePackSerializer.Deserialize<byte array>(ReadOnlyMemory<byte>(chunk), chunkOptions)
                if isNull bytes || bytes.Length = 0 || bytes.Length > ChunkedStorage.chunkSize then invalidOp "Invalid raw data chunk."
                total <- total + int64 bytes.Length
                if total > rawLength then invalidOp "Data payload length does not match its envelope."
                bytes)
            if total <> rawLength then invalidOp "Data payload length does not match its envelope."
            match kind with
            | "SortableTests" -> ChunkedStorage.deserialize<sortableTestsDto> raw |> SortableTestsDto.toDomain |> sortopiaStorageData.SortableTests
            | "SorterModelSet" -> ChunkedStorage.deserialize<sorterModelSetDto> raw |> SorterModelSetDto.toDomain |> sortopiaStorageData.SorterModelSet
            | "SorterSetEval" -> ChunkedStorage.deserialize<sorterSetEvalDto> raw |> SorterSetEvalDto.toDomain |> sortopiaStorageData.SorterSetEval
            | "SorterPoolSet" -> ChunkedStorage.deserialize<sorterPoolSetDto> raw |> SorterPoolSetDto.toDomain |> sortopiaStorageData.SorterPoolSet
            | "SorterPoolSummarySet" -> ChunkedStorage.sequence raw |> SorterPoolSummarySetCodec.decodeSequence |> sortopiaStorageData.SorterPoolSummarySet
            | _ -> invalidOp $"Unsupported stored data kind '{kind}'.")

    let payloadChunks = function Legacy bytes -> [| bytes |] | Chunked chunks -> chunks
    let compression = function Legacy _ -> "messagepack-lz4-array/1" | Chunked _ -> "messagepack-lz4-chunks/1"
