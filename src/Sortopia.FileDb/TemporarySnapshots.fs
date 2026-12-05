namespace Sortopia.FileDb

open System
open System.IO
open System.Buffers
open System.Threading
open System.Security.Cryptography
open MessagePack
open FSharp.UMX
open Sortopia.Core.Serialization
open Sortopia.Runs
open Sortopia.Functions
open Sortopia.Evaluation.Sgd

[<MessagePackObject>]
type temporarySnapshotEnvelope = {
    [<Key(0)>] Version: int
    [<Key(1)>] Id: Guid
    [<Key(2)>] Generation: int
    [<Key(3)>] Checksum: byte array
    [<Key(4)>] Payload: byte array
}

[<CLIMutable>]
type temporarySnapshotPayload = {
    Snapshot: byte array
    SnapshotLength: int64
    Summaries: byte array option
    SummariesLength: int64
}

[<CLIMutable>]
type chunkedSnapshotPayload = {
    Snapshot: byte array array
    SnapshotChunked: bool
    SnapshotLength: int64
    Summaries: byte array array option
    SummariesChunked: bool
    SummariesLength: int64
}

/// One atomically replaced, resumable snapshot per invocation and summary schedule.
module TemporarySnapshots =
    let identity (anchor: dataKey) reporting =
        let schedule = reporting |> Option.map _.SummarySchedule |> Option.defaultValue "Constant(1)"
        Array.append anchor.IdentityBytes (System.Text.Encoding.UTF8.GetBytes("temporary-snapshot/1:" + schedule))
        |> DataKey.hashId |> UMX.untag

    let path folder id =
        let root = Path.GetFullPath folder
        let result = Path.Combine(root, "data", "results", "temporarySnapshots", string id + ".msgpack")
        let mutable current = result
        while not (String.IsNullOrEmpty current) && current.Length >= root.Length do
            if (File.Exists current || Directory.Exists current) && File.GetAttributes(current).HasFlag FileAttributes.ReparsePoint then
                invalidOp "Temporary snapshot storage does not follow filesystem links."
            current <- Path.GetDirectoryName current
        result

    let private openRead file = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read ||| FileShare.Delete)

    let internal write stream id generation (snapshot, snapshotLength) (summaries, summariesLength) token =
        let isChunked = function Chunked _ -> true | Legacy _ -> false
        let chunked = isChunked snapshot || summaries |> Option.exists isChunked
        let payload =
            if chunked then
                ChunkedStorage.serialize DataCodec.maxBytes {
                    Snapshot = DataCodec.payloadChunks snapshot; SnapshotChunked = isChunked snapshot; SnapshotLength = snapshotLength
                    Summaries = summaries |> Option.map DataCodec.payloadChunks; SummariesChunked = summaries |> Option.exists isChunked
                    SummariesLength = summariesLength }
            else
                let legacy = function Legacy bytes -> bytes | _ -> invalidOp "Expected a legacy payload."
                [| MessagePackSetup.serialize { Snapshot = legacy snapshot; SnapshotLength = snapshotLength; Summaries = summaries |> Option.map legacy; SummariesLength = summariesLength } |]
        let envelope = { Version = (if chunked then 2 else 1); Id = id; Generation = generation
                         Checksum = ChunkedStorage.hash payload; Payload = (if chunked then [||] else payload[0]) }
        if chunked then
            ChunkedStorage.wrap (MessagePackSetup.serialize envelope) payload |> fun wrapper -> ChunkedStorage.write stream wrapper token
        else ChunkedStorage.write stream envelope token

    /// Progress reads only a small header from an atomic file, never the population payload.
    let tryGeneration folder id (token: CancellationToken) =
        token.ThrowIfCancellationRequested()
        try
            use stream = openRead (path folder id)
            let bytes = Array.zeroCreate<byte> (int (min 512L stream.Length))
            stream.ReadExactly bytes
            let chunked = bytes.Length > 0 && bytes[0] = 0x94uy
            let headerBytes = if chunked then ChunkedStorage.readHeader bytes stream.Length |> fst else bytes
            let mutable reader = MessagePackReader(ReadOnlyMemory<byte>(headerBytes))
            if reader.ReadArrayHeader() <> 5 || reader.ReadInt32() <> (if chunked then 2 else 1) then invalidOp "Invalid temporary snapshot header."
            if MessagePackSerializer.Deserialize<Guid>(&reader, MessagePackSetup.options) <> id then invalidOp "Temporary snapshot identity mismatch."
            let generation = reader.ReadInt32()
            let checksum = reader.ReadBytes().Value.ToArray()
            let mutable length, headerLength = 0u, 0
            if MessagePackPrimitives.TryReadBinHeader(ReadOnlySpan<byte>(headerBytes, int reader.Consumed, headerBytes.Length - int reader.Consumed), &length, &headerLength) <> MessagePackPrimitives.DecodeResult.Success
               || generation < 0 || checksum.Length <> 32 || stream.Length > int64 DataCodec.maxBytes
               || (chunked && length <> 0u)
               || int64 length + reader.Consumed + int64 headerLength <> (if chunked then int64 headerBytes.Length else stream.Length) then
                invalidOp "Invalid temporary snapshot size or generation."
            Some generation
        with :? FileNotFoundException | :? DirectoryNotFoundException -> None

    let load folder id parameters (plan: evolutionSamplingPlan) (token: CancellationToken) =
        token.ThrowIfCancellationRequested()
        try
            use stream = openRead (path folder id)
            if stream.Length > int64 DataCodec.maxBytes then invalidOp "Temporary snapshot is too large."
            let bytes = ChunkedStorage.read stream token
            let chunked = bytes.Length > 0 && bytes[0][0] = 0x94uy
            let envelope, chunks =
                if chunked then
                    let wrapper = ChunkedStorage.unwrap bytes
                    ChunkedStorage.deserialize<temporarySnapshotEnvelope> [| wrapper.Header |], wrapper.Chunks
                else
                    let envelope = ChunkedStorage.deserialize<temporarySnapshotEnvelope> bytes
                    envelope, [| envelope.Payload |]
            if envelope.Version <> (if chunked then 2 else 1) || envelope.Id <> id || envelope.Generation < 0 || isNull envelope.Payload
               || (chunked && envelope.Payload.Length <> 0)
               || isNull envelope.Checksum || ChunkedStorage.hash chunks <> envelope.Checksum then
                invalidOp "Temporary snapshot identity or checksum is invalid."
            let snapshotPayload, snapshotLength, summaryPayload, summaryLength =
                if chunked then
                    let payload = ChunkedStorage.deserialize<chunkedSnapshotPayload> chunks
                    let restore chunked (chunks: byte array array) =
                        if isNull chunks || chunks |> Array.exists isNull then invalidOp "Missing temporary snapshot payload."
                        if chunked then Chunked chunks else
                        if chunks.Length <> 1 then invalidOp "Invalid temporary snapshot payload."
                        Legacy chunks[0]
                    restore payload.SnapshotChunked payload.Snapshot, payload.SnapshotLength,
                    payload.Summaries |> Option.map (restore payload.SummariesChunked), payload.SummariesLength
                else
                    let payload = MessagePackSetup.deserialize<temporarySnapshotPayload> envelope.Payload
                    Legacy payload.Snapshot, payload.SnapshotLength, payload.Summaries |> Option.map Legacy, payload.SummariesLength
            let snapshot =
                match DataCodec.decodeStored "SorterPoolSet" snapshotLength snapshotPayload with
                | sortopiaStorageData.SorterPoolSet snapshot -> snapshot
                | _ -> invalidOp "Expected a temporary pool snapshot."
            EvolutionSampling.checkSnapshot parameters (UMX.tag envelope.Generation) snapshot
            let rows =
                match summaryPayload with
                | None -> [||]
                | Some bytes ->
                    match DataCodec.decodeStored "SorterPoolSummarySet" summaryLength bytes with
                    | sortopiaStorageData.SorterPoolSummarySet summary when summary.TestsId = snapshot.TestsId -> summary.Rows
                    | _ -> invalidOp "Temporary summaries do not match their snapshot."
            let expected = plan.Summaries |> Array.filter (fun (generations, _) -> Array.last generations > snapshot.Generation)
                           |> Array.collect (fst >> Array.filter (fun generation -> generation <= snapshot.Generation))
            if expected.Length = 0 then
                if rows.Length <> 0 then invalidOp "Unexpected pending temporary summaries."
            else EvolutionSampling.checkSummary parameters expected { TestsId = snapshot.TestsId; Rows = rows; Lattice = snapshot.Lattice }
            token.ThrowIfCancellationRequested()
            Some { Snapshot = snapshot; PendingSummaries = rows }
        with :? FileNotFoundException | :? DirectoryNotFoundException -> None

    let create folder id parameters resume (token: CancellationToken) : ITemporaryEvolutionSnapshots =
        let destination = path folder id
        let withWriter action =
            Directory.CreateDirectory(Path.GetDirectoryName destination) |> ignore
            // Serializes replacement and retirement across independent terminal processes.
            let lockPath = destination + ".lock"
            if File.Exists lockPath && File.GetAttributes(lockPath).HasFlag FileAttributes.ReparsePoint then
                invalidOp "Temporary snapshot storage does not follow filesystem links."
            let timer = Diagnostics.Stopwatch.StartNew()
            let mutable handle = None
            while handle.IsNone do
                token.ThrowIfCancellationRequested()
                try handle <- Some (new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                with :? IOException when timer.Elapsed < TimeSpan.FromSeconds 30.0 -> token.WaitHandle.WaitOne(25) |> ignore
            use writer = handle.Value
            action ()
        { new ITemporaryEvolutionSnapshots with
            member _.Resume = resume
            member _.SaveTemporary value =
                token.ThrowIfCancellationRequested()
                EvolutionSampling.checkSnapshot parameters value.Snapshot.Generation value.Snapshot
                let snapshot, snapshotLength = DataCodec.encode (sortopiaStorageData.SorterPoolSet value.Snapshot)
                let summaries, summariesLength =
                    if value.PendingSummaries.Length = 0 then None, 0L else
                    let bytes, size = DataCodec.encode (sortopiaStorageData.SorterPoolSummarySet { TestsId = value.Snapshot.TestsId; Rows = value.PendingSummaries; Lattice = value.Snapshot.Lattice })
                    Some bytes, size
                withWriter (fun () ->
                    if tryGeneration folder id token |> Option.forall (fun generation -> generation <= int value.Snapshot.Generation) then
                        let staging = destination + "." + Guid.NewGuid().ToString("N") + ".tmp"
                        try
                            do
                                use stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None)
                                write stream id (int value.Snapshot.Generation) (snapshot, snapshotLength) (summaries, summariesLength) token
                                stream.Flush(true)
                            token.ThrowIfCancellationRequested()
                            File.Move(staging, destination, true)
                        finally
                            if File.Exists staging then File.Delete staging)
            member _.ClearTemporary generation =
                if File.Exists destination then
                    withWriter (fun () ->
                        if tryGeneration folder id token |> Option.exists (fun saved -> saved <= generation) then File.Delete destination) }
