// Freeze a real project's inputs, then compare identical Release builds in
// separate processes. Verification hashes each generation's compact state and
// full saved-boundary snapshots outside timing runs.
module Sortopia.MeasureToroidalStages

open System
open System.IO
open System.Diagnostics
open System.Security.Cryptography
open System.Text.Json
open System.Threading
open System.Threading.Tasks
open FSharp.UMX
open Sortopia.Core
open Sortopia.Core.Serialization
open Sortopia.Sorting
open Sortopia.Sorting.Inputs
open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Simple
open Sortopia.Evaluation
open Sortopia.Evaluation.Sgd
open Sortopia.Evaluation.Serialization
open Sortopia.Runs
open Sortopia.Functions
open Sortopia.FileDb

let json path value = File.WriteAllText(path, JsonSerializer.Serialize(value, JsonSerializerOptions(WriteIndented = true)))
let sha bytes = SHA256.HashData(bytes: byte[]) |> Convert.ToHexString
let snapshotHash snapshot = snapshot |> SorterPoolSetDto.fromDomain |> MessagePackSetup.serialize |> sha
let stateHash (snapshot: sorterPoolSet) =
    let pools = snapshot.Pools |> Array.map (fun pool ->
        let members = pool.Members |> Array.map (fun m ->
            (UMX.untag m.Id, UMX.untag (SorterModel.getId m.Model), int m.MutationIndex, int m.MutationMod,
             int m.Birthday, (m.ParentId |> Option.map UMX.untag), SorterEvalDto.fromDomain m.Evaluation,
             UMX.untag m.History.RootId, m.History.Steps |> List.map (fun step -> int step.BirthMutationIndex, int step.Birthday)))
        let genealogy = pool.Genealogy |> Option.map (fun g -> int g.Version, int g.BaseGeneration, UMX.untag g.BaseFingerprint, UMX.untag g.MutatorId, int g.MutationMod)
        UMX.untag pool.Id, int pool.RawCeLength, members, genealogy)
    let lattice = snapshot.Lattice |> Option.map (fun lattice ->
        Array.map int lattice.Lengths, lattice.Positions |> Map.toArray |> Array.map (fun (id, point) -> UMX.untag id, Array.map int point.Coords))
    (int snapshot.Generation, UMX.untag snapshot.TestsId, lattice, pools) |> MessagePackSetup.serialize |> sha
let summaryHash measure (snapshot: sorterPoolSet) =
    { TestsId = snapshot.TestsId; Lattice = snapshot.Lattice; Rows = EvolutionReports.summarize measure snapshot }
    |> SorterPoolSummarySetCodec.encode |> sha

let measure mode family fixture workItem (generations: int) (workers: int) output checkpoint =
    if not (List.contains mode ["measure"; "verify"; "resume"]) then invalidArg "mode" "Choose measure, verify or resume."
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath output)) |> ignore
    if File.Exists output then invalidArg "output" "Use a fresh measurement path."
    let item = RunParameterFiles.loadFile (Path.Combine(fixture, "runParameters", workItem + ".msgpack"))
    let preparationTimer = Stopwatch.StartNew()
    printfn "Loaded parameters for %s" workItem
    let p = item.Parameters
    let required key = FunctionParameters.required key p
    let scan =
        match string item.Results.FunctionName, p.TryFind ParamKeys.toroidalModeKey with
        | ("sorter-sgd.toroidal.msuf4.simple" | "sorter-sgd.toroidal-scan.msuf4.simple"), Some (toroidalMode.Scan settings) -> settings
        | "sorter-sgd.toroidal-scan.msuf4.simple", None ->
            // Frozen benchmark inputs predate the compound ToroidalMode parameter.
            { DwellTime = required (ParamKey.integer "DwellTime") |> UMX.tag }
        | _ -> invalidOp "This benchmark expects an MSUF4 toroidal scan."
    let fileStore = SortopiaFileDb(fixture, item.ProjectId)
    let store = fileStore :> ISortopiaDb
    let load kind =
        let reference = item.SetupInputs |> List.find (fun reference -> reference.DataType = kind)
        match store.Load(reference, CancellationToken.None) with
        | Ok value -> value.Value
        | Error error -> invalidOp error
    let mutationMod = required ParamKeys.mutationModKey |> string
    let snapshotPath =
        Directory.GetFiles(Path.Combine(fixture, "data", "results", "SorterPoolSet"), "*.msgpack")
        |> Array.filter (fun path ->
            (FileInspection.readDataQuery path CancellationToken.None).Parameters
            |> List.exists (fun b -> string b.KeyName = "MutationMod" && b.FormattedValue = mutationMod))
        |> Array.exactlyOne
    let source = FileInspection.loadPoolSnapshot snapshotPath CancellationToken.None
    let originalGeneration = source.Generation
    let target = int originalGeneration + generations
    let permanentGeneration = originalGeneration + UMX.tag (generations / 2)
    let temporaryGeneration = permanentGeneration - 1<generation>
    let source =
        match checkpoint with
        | Some path -> File.ReadAllBytes path |> MessagePackSetup.deserialize<sorterPoolSetDto> |> SorterPoolSetDto.toDomain
        | None -> source
    printfn "Loaded %d pools / %d members in %.2fs; CE cutoff range %d..%d" source.Pools.Length (source.Pools |> Array.sumBy (fun pool -> pool.Members.Length)) preparationTimer.Elapsed.TotalSeconds
        (source.Pools |> Array.map (fun pool -> int pool.RawCeLength) |> Array.min) (source.Pools |> Array.map (fun pool -> int pool.RawCeLength) |> Array.max)
    let tests = match load (sortopiaDataType.SortableTests "") with sortopiaStorageData.SortableTests value -> StandardSgd.prepareTests CancellationToken.None value | _ -> failwith "Expected tests."
    let settings: standardSgdSettings = {
        PoolCount = required ParamKeys.sorterPoolCountKey |> UMX.tag
        SortersPerPool = required ParamKeys.sorterCountPerPoolKey |> UMX.tag
        InitialSorterModelCount = source.Pools |> Array.sumBy (fun pool -> pool.Members.Length) |> UMX.tag
        InitialSorterSelection = InitialSorterSelection.defaultValue
        ParentSorterFraction = required ParamKeys.parentSorterFractionKey
        ChildrenPerParent = required ParamKeys.sorterChildCountKey |> UMX.tag
        Generations = UMX.tag target; MutationMod = required ParamKeys.mutationModKey |> UMX.tag
        AdjustCeLengthFrequency = required ParamKeys.adjustCeLengthFrequencyKey |> UMX.tag
        SortedFractionForSizeCutoff = required ParamKeys.sortedFractionForSizeCutoffKey
        PrioritizeNewMutants = required ParamKeys.prioritizeNewMutantsKey |> UMX.tag
        // Historical frozen fixtures retain Boolean metadata; interpret it only in this harness.
        DistinctSorterHashes =
            match p.ParamMap |> Map.toSeq |> Seq.map snd |> Seq.find (fun b -> string b.KeyName = "DistinctSorterHashes") |> _.FormattedValue with
            | "True" -> distinctSorterHashes.Global
            | "False" -> distinctSorterHashes.None
            | value -> DistinctSorterHashes.fromString value
        Lifespan = p.TryFind ParamKeys.lifespanKey |> Option.defaultValue 0 |> UMX.tag
        TrackGenealogy = required ParamKeys.trackGenealogyKey
        SelectionMeasure = required ParamKeys.sorterEvalMeasureKey |> SorterEvalFunctions.fromCompactString }
    let mutator =
        SimpleSorterModelMutator.getMsuf4ModelMutator (SortableTests.getChannelCount tests)
            (required ParamKeys.rngTypeKey |> RngType.fromString |> RngFactory.create) (UMX.tag true)
            (required ParamKeys.seedModificationRateKey |> UMX.tag) (required ParamKeys.modificationRateKey |> UMX.tag)
            (required ParamKeys.orthoRateKey |> UMX.tag) (required ParamKeys.paraRateKey |> UMX.tag)
            (required ParamKeys.selfSymRateKey |> UMX.tag) (required ParamKeys.mutatorVariantKey |> MutatorVariant.fromString)
        |> sorterModelMutator.Simple
    let boundaries = Set.ofList [permanentGeneration; UMX.tag target]
    let migration = { Interval = 5<generation>; Count = 1<sorterCount> }
    let diffuse = { RngType = required ParamKeys.rngTypeKey |> RngType.fromString; GridDiffusionSeed = 42<gridDiffusionSeed> }
    let options = ParallelOptions(MaxDegreeOfParallelism = workers)
    let run settings observe =
        match family with
        | "standard" -> StandardSgd.resumeObservedMigratingWithSnapshots migration boundaries observe options settings mutator source tests
        | "scan" -> StandardSgd.resumeObservedScanningWithSnapshots scan boundaries observe options settings mutator source tests
        | "diffuse" -> StandardSgd.resumeObservedDiffusingWithSnapshots diffuse boundaries observe options settings mutator source tests
        | _ -> invalidArg "family" "Choose standard, scan or diffuse."
    let preparationSeconds = preparationTimer.Elapsed.TotalSeconds
    GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect()
    let loadedLiveBytes = GC.GetTotalMemory true
    // JIT and immutable model caches are warmed identically; fixture I/O and
    // preparing SIMD inputs are excluded from evolution measurements.
    printfn "Prepared inputs in %.2fs; warming one generation" preparationTimer.Elapsed.TotalSeconds
    run { settings with Generations = source.Generation + 1<generation> } (fun snapshot -> printfn "Warmup generation %d" (int snapshot.Generation)) |> ignore
    GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect()
    printfn "Starting %s: %d generations, %d workers" mode generations workers
    let frames = ResizeArray<_>()
    let observe (snapshot: sorterPoolSet) =
        if mode <> "measure" then
            let full =
                if boundaries.Contains snapshot.Generation || snapshot.Generation = temporaryGeneration then
                    let bytes = snapshot |> SorterPoolSetDto.fromDomain |> MessagePackSetup.serialize
                    if mode = "verify" then
                        let label = if snapshot.Generation = temporaryGeneration then "temporary" elif snapshot.Generation = permanentGeneration then "permanent" else "final"
                        File.WriteAllBytes(output + "." + label + ".msgpack", bytes)
                    sha bytes
                else ""
            frames.Add {| Generation = int snapshot.Generation; Snapshot = full; State = stateHash snapshot; Summary = summaryHash settings.SelectionMeasure snapshot |}
            if (int snapshot.Generation - int source.Generation) % 5 = 0 then printfn "Verified generation %d" (int snapshot.Generation)
    use currentProcess = Process.GetCurrentProcess()
    let cpuStart = currentProcess.TotalProcessorTime
    let allocationStart = GC.GetTotalAllocatedBytes true
    let collections = Array.init 3 GC.CollectionCount
    let timer = Stopwatch.StartNew()
    let final = run settings observe
    timer.Stop()
    let allocated = GC.GetTotalAllocatedBytes(true) - allocationStart
    let cpu = (currentProcess.TotalProcessorTime - cpuStart).TotalSeconds
    currentProcess.Refresh()
    let workingSet = currentProcess.PeakWorkingSet64
    let genCollections = Array.init 3 (fun generation -> GC.CollectionCount generation - collections[generation])
    // Final serialization is outside the measured interval and memory sample.
    let result =
        {| Mode = mode; Family = family; PreparationSeconds = preparationSeconds; LoadedLiveBytes = loadedLiveBytes; WorkItem = workItem; StartGeneration = int source.Generation; TargetGeneration = target; Generations = generations; Workers = workers
           LogicalProcessors = Environment.ProcessorCount; Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription
           PoolCount = final.Pools.Length; Capacity = int settings.SortersPerPool
           SourceMembers = int settings.InitialSorterModelCount; FinalMembers = final.Pools |> Array.sumBy (fun pool -> pool.Members.Length)
           DwellTime = int scan.DwellTime; TrackGenealogy = settings.TrackGenealogy
           Seconds = timer.Elapsed.TotalSeconds; CpuSeconds = cpu; AllocatedBytes = allocated
           PeakWorkingSetBytes = workingSet; Collections = genCollections
           Snapshot = snapshotHash final; Summary = summaryHash settings.SelectionMeasure final; Frames = frames.ToArray() |}
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath output)) |> ignore
    json output result
    printfn "%s %s workers=%d: %.3fs, %.1f MiB allocated, %.1f MiB peak working set, %d members" mode workItem workers result.Seconds (float allocated / 1048576.) (float workingSet / 1048576.) result.FinalMembers

[<EntryPoint>]
let main args =
    match args with
    | [|mode; family; fixture; workItem; generations; workers; output|] -> measure mode family fixture workItem (int generations) (int workers) output None; 0
    | [|"resume"; family; fixture; workItem; generations; workers; output; checkpoint|] -> measure "resume" family fixture workItem (int generations) (int workers) output (Some checkpoint); 0
    | _ -> eprintfn "measure/verify/resume <standard|scan|diffuse> <fixture> <work-item-id> <generations> <workers> <output.json>"; 1
