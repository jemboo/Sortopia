// Shared by the 32-channel MSUF4 and 20-channel MSUF_K drivers. This must
// also compile against the Release DLLs from before compact model storage.
module Sortopia.ToroidalPacking

open System
open System.Diagnostics
open System.IO
open System.Security.Cryptography
open System.Threading
open System.Threading.Tasks
open FSharp.UMX
open Sortopia.Core
open Sortopia.Core.Serialization
open Sortopia.Sorting
open Sortopia.Sorting.Inputs
open Sortopia.Sorting.Networks
open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Simple
open Sortopia.Models.Sorting.Serialization
open Sortopia.Models.Sorting.Serialization.Simple
open Sortopia.Models.Sorting.Serialization.Simple.Uf4
open Sortopia.Models.Sorting.Serialization.Simple.UfK
open Sortopia.Permutations
open Sortopia.Evaluation
open Sortopia.Evaluation.Sgd
open Sortopia.Evaluation.Serialization
open Sortopia.Runs
open Sortopia.Functions
open Sortopia.FileDb

let guid text = GuidUtils.guidFromObjs [box text]
let sha (data: byte[]) = SHA256.HashData data |> Convert.ToHexString
let inline mib n = float n / 1048576.
let options = ParallelOptions(MaxDegreeOfParallelism = 8)
let boundaries = set [3<generation>; 6<generation>]
let elapsed name fn =
    GC.Collect()
    use proc = Process.GetCurrentProcess()
    let allocated = GC.GetTotalAllocatedBytes true
    let cpu = proc.TotalProcessorTime
    let sw = Stopwatch.StartNew()
    let result = fn ()
    let seconds = sw.Elapsed.TotalSeconds
    let cpuSeconds = (proc.TotalProcessorTime - cpu).TotalSeconds
    let allocatedMiB = mib (GC.GetTotalAllocatedBytes(true) - allocated)
    printfn "TIME %s %.5f %.3f %.3f" name seconds cpuSeconds allocatedMiB
    result

// One cold process per trial. Keep the OS high-water mark for the entire
// resume and sample the evolution window separately from deserialization.
let private measureResume mode path generations output run summaryHash verify =
    if File.Exists output then invalidArg "output" "Use a fresh result path."
    if generations < 1 then invalidArg "generations" "Expected at least one generation."
    use proc = Process.GetCurrentProcess()
    let loading = Stopwatch.StartNew()
    let start = FileInspection.loadPoolSnapshot path CancellationToken.None
    loading.Stop()
    proc.Refresh()
    let loadPeak = proc.PeakWorkingSet64
    let target = start.Generation + UMX.tag<generation> generations
    let counts = ResizeArray<int>()
    let observe (state: sorterPoolSet) =
        if int state.Generation <> int start.Generation + counts.Count then
            invalidOp "Unexpected generation in observer."
        counts.Add(state.Pools |> Array.sumBy (fun p -> p.Members.Length))

    // Remove the temporary wire objects and keep the source population live.
    System.Runtime.GCSettings.LargeObjectHeapCompactionMode <- System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce
    GC.Collect(2, GCCollectionMode.Forced, true, true)
    let live = GC.GetTotalMemory false
    proc.Refresh()
    let mutable working = proc.WorkingSet64
    let mutable committed = proc.PrivateMemorySize64
    use stop = new ManualResetEventSlim(false)
    let sample () =
        proc.Refresh()
        working <- max working proc.WorkingSet64
        committed <- max committed proc.PrivateMemorySize64
    let sampler = Thread(ThreadStart(fun () ->
        while not (stop.Wait 10) do sample ()))
    sampler.IsBackground <- true
    sampler.Start()
    let alloc = GC.GetTotalAllocatedBytes true
    let sw = Stopwatch.StartNew()
    let final =
        try run target observe start
        finally
            sw.Stop()
            stop.Set()
            sampler.Join()
    let allocated = GC.GetTotalAllocatedBytes(true) - alloc
    sample ()
    let overallPeak = proc.PeakWorkingSet64
    GC.KeepAlive start
    if counts.Count <> generations + 1 then invalidOp "Incomplete observations."
    // Count each resident once per transition it starts, including residents
    // removed by selection. The final population does not start another turn.
    let memberTurns = counts |> Seq.take generations |> Seq.sumBy int64
    let us = sw.Elapsed.TotalMicroseconds / float memberTurns
    printfn "%s %A: %.3fs, %.2f us/member, %.1f MiB peak, %.1f MiB including load" mode (counts.ToArray())
        sw.Elapsed.TotalSeconds us (mib working) (mib overallPeak)
    // Expensive validation is deliberately after both peak readings.
    let summary = summaryHash final
    let state = verify final
    let row =
        {| Mode = mode; Generation = int start.Generation; Counts = counts.ToArray()
           MemberTurns = memberTurns; MicrosecondsPerMember = us; Seconds = sw.Elapsed.TotalSeconds
           LoadSeconds = loading.Elapsed.TotalSeconds; LoadPeakBytes = loadPeak; OverallPeakBytes = overallPeak
           EvolutionPeakBytes = working; EvolutionPrivatePeakBytes = committed; LoadedLiveBytes = live
           AllocatedBytes = allocated; Summary = summary; State = state |}
    use stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write)
    System.Text.Json.JsonSerializer.Serialize(stream, row)

let exercise family (settings: standardSgdSettings) mutator tests diffuse makeSource args =
    let migration = { Interval = 2<generation>; Count = 1<sorterCount> }
    let scan = { DwellTime = 2<generation> }
    let modes = [| "Standard"; "Scan"; "Diffuse" |]
    let run mode resume parallelOptions cfg observe start =
        let go f = f boundaries observe parallelOptions cfg mutator start tests
        match mode, resume with
        | "Standard", false -> go (StandardSgd.runObservedMigratingPoolsWithSnapshots migration)
        | "Standard", true -> go (StandardSgd.resumeObservedMigratingWithSnapshots migration)
        | "Scan", false -> go (StandardSgd.runObservedScanningPoolsWithSnapshots scan)
        | "Scan", true -> go (StandardSgd.resumeObservedScanningWithSnapshots scan)
        | "Diffuse", false -> go (StandardSgd.runObservedDiffusingPoolsWithSnapshots diffuse)
        | "Diffuse", true -> go (StandardSgd.resumeObservedDiffusingWithSnapshots diffuse)
        | _ -> invalidArg "mode" mode

    let measure (source: sorterPoolSet) =
        let encoded = SorterPoolSetDto.fromDomain source |> MessagePackSetup.serialize
        let before = GC.GetTotalMemory true
        let graph = MessagePackSetup.deserialize<sorterPoolSetDto> encoded |> SorterPoolSetDto.toDomain
        let extra = GC.GetTotalMemory(true) - before
        printfn "POPULATION loaded MiB=%.3f raw MiB=%.3f" (mib extra) (mib encoded.Length)
        GC.KeepAlive graph
        run "Scan" false options { settings with Generations = 2<generation> } ignore source |> ignore
        for i in 0..2 do
            for j in 0..2 do
                let mode = modes[(i + j) % modes.Length]
                let final = elapsed mode (fun () -> run mode false options settings ignore source)
                let members = final.Pools |> Array.sumBy (fun p -> p.Members.Length)
                printfn "%s n=%d" mode members

    let expanded (s: sorterPoolSet) =
        // Normalize model storage only. Compare all stages (even inactive ones),
        // member and pool state, genealogy, lattice, evaluations and summary rows.
        let dto = SorterPoolSetDto.fromDomain s
        for i = 0 to dto.Pools.Length - 1 do
            let members = dto.Pools[i].Members
            for j = 0 to members.Length - 1 do
                match members[j].Model, s.Pools[i].Members[j].Model with
                | sorterModelDto.Simple (simpleSorterModelDto.Msuf4 _ | simpleSorterModelDto.MsufK _), _ -> ()
                | _, sorterModel.Simple (simpleSorterModel.Msuf4 model) ->
                    let legacy = sorterModelDto.Simple (simpleSorterModelDto.Msuf4 (Msuf4Dto.fromDomain model))
                    members[j] <- { members[j] with Model = legacy }
                | _, sorterModel.Simple (simpleSorterModel.MsufK model) ->
                    let legacy = sorterModelDto.Simple (simpleSorterModelDto.MsufK (MsufKDto.fromDomain model))
                    members[j] <- { members[j] with Model = legacy }
                | _ -> failwith "Unexpected model family"
        dto

    let summaryHash (s: sorterPoolSet) =
        let summary: sorterPoolSummarySet =
            { TestsId = s.TestsId; Lattice = s.Lattice; Rows = EvolutionReports.summarize settings.SelectionMeasure s }
        sha (SorterPoolSummarySetCodec.encode summary)

    let frame (s: sorterPoolSet) =
        sprintf "%d %s %s" (int s.Generation) (sha (MessagePackSetup.serialize (expanded s))) (summaryHash s)

    // A mature grid can have millions of stages. Normalize in batches to
    // avoid allocating one very large expanded MessagePack buffer.
    let stateHash (s: sorterPoolSet) =
        use digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256)
        let lattice = s.Lattice |> Option.map SorterPoolLatticeDto.fromDomain
        digest.AppendData(MessagePackSetup.serialize lattice)
        for pools in Array.chunkBySize 256 s.Pools do
            let chunk = expanded { s with Pools = pools; Lattice = None }
            digest.AppendData(MessagePackSetup.serialize chunk)
        Convert.ToHexString(digest.GetHashAndReset())

    let replay path =
        let saved = FileInspection.loadPoolSnapshot path CancellationToken.None
        let target = saved.Generation + 1<generation>
        let observe (s: sorterPoolSet) =
            printfn "Generation %d members %d state %s summary %s" (int s.Generation)
                (s.Pools |> Array.sumBy (fun pool -> pool.Members.Length))
                (stateHash s) (summaryHash s)
        StandardSgd.resumeObservedDiffusingWithSnapshots diffuse (Set.singleton target) observe options
            { settings with Generations = target } mutator saved tests |> ignore

    let checkpoints mode location interval =
        let path = Path.Combine(location, mode)
        let project = UMX.tag<projectId> (guid (family + "-" + mode))
        let parameters = parameterSet.fromBindings [
            ParameterBinding.create ParamKeys.sorterPoolCountKey (int settings.PoolCount)
            ParameterBinding.create ParamKeys.trackGenealogyKey settings.TrackGenealogy
            ParameterBinding.create ParamKeys.sorterEvalMeasureKey (SorterEvalFunctions.toCompactString settings.SelectionMeasure) ]
        let basis = RunDataOutput.create (sortopiaDataType.SorterPoolSet "") [] parameters []
        let reporting = { SnapshotInterval = interval; SnapshotCount = 2; TempSnapshotInterval = Some 2 }
        let plan = EvolutionSampling.planForRun parameters basis None (Some reporting)
        let outputs = EvolutionSampling.outputs parameters plan |> OutputPlan.bind project "Results" false family "1"
        let marker = TemporarySnapshots.identity outputs[snd plan.Snapshots[0]].Key None
        let store = SortopiaFileDb(path, project)
        let output = snd plan.Snapshots[1]
        let token = CancellationToken.None
        let savePermanent snapshot =
            let db = FileRunDatabase(store, outputs, token) :> IRunDatabase
            db.Save(output, sortopiaStorageData.SorterPoolSet snapshot)
            store.GetPath outputs[output].Key.Reference
        let save snapshot pending =
            let savedPath = savePermanent snapshot
            let temporary = TemporarySnapshots.create path marker parameters None token
            temporary.SaveTemporary pending
            let permanentBytes = FileInfo(savedPath).Length
            let temporaryBytes = FileInfo(TemporarySnapshots.path path marker).Length
            printfn "%s permanent=%d temporary=%d" mode permanentBytes temporaryBytes
        let load () =
            let temp = TemporarySnapshots.load path marker parameters plan token |> Option.get
            match (store :> ISortopiaDb).Load(outputs[output].Key.Reference, token) with
            | Ok { Value = sortopiaStorageData.SorterPoolSet ps } -> ps, temp
            | x -> failwithf "Failed to load permanent checkpoint: %A" x
        save, load, savePermanent

    let verify folder baseline source mode =
        let snapshots = ResizeArray<sorterPoolSet>()
        run mode false options settings snapshots.Add source |> ignore
        let frames = snapshots |> Seq.map frame |> Seq.toArray
        let pending = [|1; 2|] |> Array.collect (fun i -> EvolutionReports.summarize settings.SelectionMeasure snapshots[i])
        let save, load, _ = checkpoints mode folder 3
        elapsed (mode + "-write") (fun () -> save snapshots[3] { Snapshot = snapshots[2]; PendingSummaries = pending })
        let check read =
            let saved, temp = elapsed (mode + "-load") read
            if MessagePackSetup.serialize pending <> MessagePackSetup.serialize temp.PendingSummaries then
                failwithf "Pending summary mismatch for %s" mode
            for state, start, workers in [temp.Snapshot, 2, 4; saved, 3, 1] do
                let actual = ResizeArray<string>()
                let parallelOptions = ParallelOptions(MaxDegreeOfParallelism = workers)
                run mode true parallelOptions settings (frame >> actual.Add) state |> ignore
                if actual.ToArray() <> frames[start..] then failwithf "Resume mismatch for %s at %d" mode start
                printfn "PASS %s resume generation %d, %d workers" mode start workers
        check load
        let name = mode + ".txt"
        File.WriteAllLines(Path.Combine(folder, name), frames)
        baseline |> Option.iter (fun original ->
            if File.ReadAllLines(Path.Combine(original, name)) <> frames then failwithf "Baseline mismatch for %s" mode
            printfn "PASS %s baseline all %d frames" mode frames.Length
            let _, loadOriginal, _ = checkpoints mode original 3
            check loadOriginal)

    match args with
    | [| "measure" |] -> elapsed "make" makeSource |> measure
    | [| "replay-diffuse"; path |] -> replay path
    | [| "encode-snapshot"; path; folder |] ->
        if Directory.Exists folder then invalidArg "folder" "Use a fresh destination."
        let source = FileInspection.loadPoolSnapshot path CancellationToken.None
        let _, _, save = checkpoints "Source" folder (int source.Generation)
        let saved = save source
        printfn "%s" saved
        let restored = FileInspection.loadPoolSnapshot saved CancellationToken.None
        if stateHash source <> stateHash restored then invalidOp "Snapshot round-trip mismatch."
        printfn "Verified generation %d." (int restored.Generation)
    | [| "measure-resume"; mode; path; generations; output |]
    | [| "measure-resume"; mode; path; generations; output; "check" |] ->
        let resume target observe start =
            run mode true options { settings with Generations = target } observe start
        let hash = if args.Length = 6 then stateHash else (fun _ -> "")
        measureResume mode path (int generations) output resume summaryHash hash
    | [| "verify"; folder |]
    | [| "verify"; folder; _ |] ->
        if Directory.Exists folder then invalidArg "folder" "Use a fresh destination."
        Directory.CreateDirectory folder |> ignore
        let source = elapsed "make" makeSource
        modes |> Array.iter (verify folder (Array.tryItem 2 args) source)
    | _ ->
        invalidArg "args"
            "Use measure, replay-diffuse <snapshot>, verify <fresh-folder> [<baseline-folder>], encode-snapshot <snapshot> <fresh-folder>, or measure-resume <mode> <snapshot> <generations> <output.json> [check]."
