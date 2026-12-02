namespace Sortopia.FileDb

open System
open System.Diagnostics
open System.IO
open System.Threading
open MessagePack
open FSharp.UMX
open Sortopia.Core.Serialization

[<MessagePackObject>]
type runExecutionTimingDto = {
    [<Key(0)>] Version: int
    [<Key(1)>] ProjectId: Guid
    [<Key(2)>] WorkItemId: Guid
    [<Key(3)>] ElapsedTicks: int64
}

/// Optional timing metadata, independent of output validity and parameter identities.
module RunExecutionTiming =
    let path folder (item: runParameters) =
        Path.Combine(folder, "runParameters", ".timing", string item.Id + ".msgpack")

    let private checkPath (file: string) =
        let directory = Path.GetDirectoryName file
        for entry in [Path.GetDirectoryName directory; directory; file] do
            if (File.Exists entry || Directory.Exists entry) && File.GetAttributes(entry).HasFlag FileAttributes.ReparsePoint then
                raise (IOException "Execution timing does not follow filesystem links.")

    /// Missing or damaged optional timing must not prevent inspection or execution.
    let tryRead folder (item: runParameters) =
        try
            let file = path folder item
            checkPath file
            use stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read ||| FileShare.Delete)
            if stream.Length > 256L then None else
            let bytes = Array.zeroCreate<byte> (int stream.Length)
            stream.ReadExactly bytes
            let value = MessagePackSetup.deserialize<runExecutionTimingDto> bytes
            if obj.ReferenceEquals(value, null) || value.Version <> 1 || value.ProjectId <> UMX.untag item.ProjectId
               || value.WorkItemId <> UMX.untag item.Id || value.ElapsedTicks < 0L then None
            else Some (TimeSpan.FromTicks value.ElapsedTicks)
        with
        | :? IOException | :? UnauthorizedAccessException | :? MessagePackSerializationException -> None

    let private save folder (item: runParameters) elapsed =
        let file = path folder item
        let temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp"
        try
            checkPath file
            Directory.CreateDirectory(Path.GetDirectoryName file) |> ignore
            let value = { Version = 1; ProjectId = UMX.untag item.ProjectId; WorkItemId = UMX.untag item.Id; ElapsedTicks = elapsed }
            File.WriteAllBytes(temporary, MessagePackSetup.serialize value)
            File.Move(temporary, file, true)
        finally
            if File.Exists temporary then File.Delete temporary

    /// Checkpoint once a second so terminals can exit without leaving a running clock.
    /// Resume accumulates active execution time; queueing, preflight and reuse are excluded.
    let start folder (item: runParameters) =
        let previous = tryRead folder item |> Option.defaultValue TimeSpan.Zero
        let clock = Stopwatch.StartNew()
        let gate = obj ()
        let mutable stopped = false
        let publish () =
            try save folder item (previous.Ticks + min clock.Elapsed.Ticks (Int64.MaxValue - previous.Ticks))
            with :? IOException | :? UnauthorizedAccessException | :? MessagePackSerializationException -> ()
        publish ()
        let timer = new Timer((fun _ -> lock gate (fun () -> if not stopped then publish ())), null, 1000, 1000)
        { new IDisposable with
            member _.Dispose() =
                lock gate (fun () ->
                    if not stopped then
                        stopped <- true
                        clock.Stop()
                        timer.Dispose()
                        publish ()) }
