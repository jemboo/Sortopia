// Current-build on/off comparison, including actual permanent and temporary disk checkpoints.
// dotnet fsi --optimize+ --lib:src/Sortopia.Cli/bin/Release/net10.0 --exec benchmarks/GenealogyTracking.fsx OUTPUT REPS [CASES] [serialization REFERENCE_FOLDER | sweep OPTIONS_JSON]
#r "FSharp.UMX.dll"
#r "Sortopia.Core.dll"
#r "Sortopia.Core.Serialization.dll"
#r "Sortopia.Sorting.dll"
#r "Sortopia.Models.Sorting.dll"
#r "Sortopia.Evaluation.dll"
#r "Sortopia.Evaluation.Serialization.dll"
#r "Sortopia.Runs.dll"
#r "Sortopia.Functions.dll"
#r "Sortopia.FileDb.dll"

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

[<CLIMutable>]
type trackingSweepOptions = {
    TemporaryInterval: int
    Generations: int
    SavedIntervals: int array
    DiskOnly: bool
}

let args = fsi.CommandLineArgs |> Array.skip 1
let destination, repetitions = Path.GetFullPath args[0], int args[1]
let comparison = args.Length > 3 && args[3] = "serialization"
let reference = if comparison then Some (Path.GetFullPath args[4]) else None
let sweep =
    if args.Length > 3 && args[3] = "sweep" then
        let value = JsonSerializer.Deserialize<trackingSweepOptions>(File.ReadAllText args[4])
        if value.TemporaryInterval < 1 || value.Generations < 1 || isNull value.SavedIntervals || value.SavedIntervals.Length = 0
           || value.SavedIntervals |> Array.exists (fun interval -> interval < 1 || value.Generations % interval <> 0) then
            invalidArg "options" "Use positive intervals dividing the fixed generation target."
        Some value
    else None
let tempInterval = sweep |> Option.map _.TemporaryInterval |> Option.defaultValue 10
if Directory.Exists destination then failwith "Use a fresh output directory."
if repetitions < 1 then invalidArg "repetitions" "Use at least one repetition."
Directory.CreateDirectory destination |> ignore
reference |> Option.iter (fun path -> Directory.CreateDirectory path |> ignore)
let id i = Guid(i, 0s, 0s, 0uy, 0uy, 0uy, 0uy, 0uy, 0uy, 0uy, 0uy) |> UMX.tag
let encode s = s |> SorterPoolSetDto.fromDomain |> MessagePackSetup.serialize
let normalized s = encode { s with Pools = s.Pools |> Array.map SorterPoolGenealogy.clear } |> SHA256.HashData |> Convert.ToHexString
let median (values: float array) = let sorted = Array.sort values in (sorted[(sorted.Length-1)/2] + sorted[sorted.Length/2]) / 2.
let workerProcess = Process.GetCurrentProcess()
let token = CancellationToken.None
let results = ResizeArray<_>()
let codecResults = ResizeArray<_>()
let fixtures = [
    "branching-msrs", false, 8, 32, 3, 256, 400, [10; 20; 50; 100; 200; 400]
    "independent-msrs", false, 8, 128, 1, 256, 400, [10; 20; 50; 100; 200; 400]
    "independent-uf4", true, 8, 128, 1, 256, 400, [100]
    "evaluation-heavy", false, 16, 32, 3, 65536, 100, [100] ]
let cases = fixtures |> List.filter (fun (name, _, _, _, _, _, _, _) -> args.Length < 3 || args[2].Split(',') |> Array.contains name)
if cases.IsEmpty then failwith "No matching cases."

for name, uf4, width, size, children, testCount, generations, intervals in cases do
    let generations = sweep |> Option.map _.Generations |> Option.defaultValue generations
    let channels = UMX.tag<channelCount> width
    let stages = if width = 8 then 6 else 12
    let generator = SimpleSorterModelGen.makeUniform rngFactory.SmxFactory channels [||] (UMX.tag stages)
                        (if uf4 then simpleSorterModelType.Msuf4 else simpleSorterModelType.Msrs) (UMX.tag true)
    let models = SimpleSorterModelGen.makeSorterModelsFromIndexSpan 0<sorterCount> (UMX.tag size) generator |> Array.map sorterModel.Simple
    let source = sorterModelSet.create (id 123) models (UMX.tag (stages * width / 2))
    let tests = Array.init testCount (fun mask -> sortableBoolArray.create(Array.init width (fun bit -> mask &&& (1 <<< bit) <> 0), channels))
                |> fun rows -> sortableBinaryTests.create (id 456) channels rows |> sortableTests.Bools
    let mutator =
        (if uf4 then SimpleSorterModelMutator.getMsuf4ModelMutator channels rngFactory.SmxFactory (UMX.tag true) (UMX.tag 0.4) (UMX.tag 0.4) (UMX.tag 1.) (UMX.tag 1.) (UMX.tag 1.) mutatorVariant.V1
         else SimpleSorterModelMutator.getMsrsModelMutator rngFactory.SmxFactory (UMX.tag true) (UMX.tag 0.4) (UMX.tag 1.) (UMX.tag 1.) (UMX.tag 1.) mutatorVariant.V1) |> sorterModelMutator.Simple
    let settings = { PoolCount = 1; SortersPerPool = size; InitialSorterModelCount = 1 * size; ParentSorterFraction = 0.0; ChildrenPerParent = children; Generations = generations
                     MutationMod = 17; InitialSorterSelection = (initialSorterSelection.Random (rngType.Smx, 42)); AdjustCeLengthFrequency = Int32.MaxValue
                     SortedFractionForSizeCutoff = 1.; PrioritizeNewMutants = true; DistinctSorterHashes = distinctSorterHashes.None; SelectionMeasure = SorterEvalMeasure.stageBiased_UnsortedCount; Lifespan = 0; TrackGenealogy = true }
    let options = ParallelOptions(MaxDegreeOfParallelism = 1)
    let preparedTests = StandardSgd.prepareTests token tests
    let prepared = StandardSgd.prepareInitialPopulation options settings source preparedTests
    // Full ordered populations/evaluations/cursors are compared every generation, outside timing.
    let expected = Array.zeroCreate<string> (generations + 1)
    StandardSgd.runObservedPrepared (fun s -> expected[s.Generation] <- normalized s) options {settings with TrackGenealogy = false} mutator prepared preparedTests |> ignore
    let intervals =
        match sweep with
        | Some config -> config.SavedIntervals |> Array.distinct |> Array.sort |> Array.toList
        | None -> if comparison then (if name = "independent-msrs" then [100; 400] else [100]) else intervals
    let modes = if sweep |> Option.exists _.DiskOnly then [true] else [false; true]
    let configurations = [for disk in modes do for interval in (if disk then intervals else [100]) do for tracking in (if comparison then [true] else [false; true]) -> disk, interval, tracking]
    let run verify trial (disk, interval, tracking) =
        let folder = Path.Combine(destination, $"{name}-{disk}-{interval}-{tracking}-{trial}")
        let config = { settings with TrackGenealogy = tracking }
        let boundaries = set [0 .. interval .. generations]
        let parameters = parameterSet.fromBindings [
            ParameterBinding.create ParamKeys.sorterPoolCountKey 1
            ParameterBinding.create ParamKeys.trackGenealogyKey tracking
            ParameterBinding.create ParamKeys.sorterEvalMeasureKey (SorterEvalFunctions.toCompactString settings.SelectionMeasure) ]
        let basis = RunDataOutput.create (sortopiaDataType.SorterPoolSet "") [] parameters []
        let sampling = EvolutionSampling.planForRun parameters basis None (Some { SnapshotInterval = interval; SnapshotCount = generations / interval; TempSnapshotInterval = Some tempInterval })
        let plan = EvolutionSampling.outputs parameters sampling |> OutputPlan.bind (id 789) "Results" false "GenealogyBenchmark" "1"
        let store = SortopiaFileDb(folder, id 789)
        let main = FileRunDatabase(store, plan, token) :> IRunDatabase
        let tempId = TemporarySnapshots.identity plan[snd sampling.Snapshots[0]].Key None
        let temporary = TemporarySnapshots.create folder tempId parameters None token
        let mutable written, temporaryWrites = 0L, 0
        let mutable temporaryResume = None
        let checkFile category generation path =
            if verify then reference |> Option.iter (fun root ->
                let target = Path.Combine(root, $"{name}-{interval}-{tracking}-{category}-{generation}.msgpack")
                let bytes = File.ReadAllBytes path
                if File.Exists target then
                    if bytes <> File.ReadAllBytes target then failwith $"Checkpoint bytes differ: {target}"
                else File.WriteAllBytes(target, bytes))
        let counted = Collections.Generic.HashSet<string>()
        let count (descriptor: runDataOutput) =
            let path = store.GetPath plan[descriptor].Key.Reference
            if counted.Add path then written <- written + FileInfo(path).Length
            checkFile (SortopiaDataType.kindName descriptor.DataType) (FunctionParameters.required ParamKeys.generationCurrentKey descriptor.QueryParameters) path
        let db =
            { new IRunDatabase with
                member _.Save(output, value: sortopiaStorageData) = main.Save(output, value); count output
                member _.Save(output, factory: unit -> sortopiaStorageData) = main.Save(output, factory); count output
                member _.Find(output: runDataOutput) = main.Find output
                member _.Find(kind: sortopiaDataType) = main.Find kind
                member _.Find(project, kind, query) = main.Find(project, kind, query)
                member _.Load reference = main.Load reference
              interface ITemporaryEvolutionSnapshots with
                member _.Resume = None
                member _.SaveTemporary value =
                    temporary.SaveTemporary value
                    temporaryWrites <- temporaryWrites + 1
                    written <- written + FileInfo(TemporarySnapshots.path folder tempId).Length
                    if verify then
                        checkFile "temporary" value.Snapshot.Generation (TemporarySnapshots.path folder tempId)
                        let loaded = (TemporarySnapshots.load folder tempId parameters sampling token).Value
                        if encode loaded.Snapshot <> encode value.Snapshot then failwith "Temporary snapshot roundtrip differs."
                        if MessagePackSetup.serialize loaded.PendingSummaries <> MessagePackSetup.serialize value.PendingSummaries then failwith "Temporary summaries differ."
                        // Keep only the latest temporary checkpoint during untimed verification.
                        temporaryResume <- Some loaded.Snapshot
                member _.ClearTemporary generation = temporary.ClearTemporary generation }
        let sampler = EvolutionSampler(parameters, sampling, db, token, tempSnapshotInterval = tempInterval)
        let observerWatch = Stopwatch()
        let observe s =
            if verify && normalized s <> expected[s.Generation] then failwith $"Population differs: {name}, {interval}, {tracking}, {s.Generation}"
            if verify && tracking then
                let anchor = if s.Generation = 0 then 0 else (s.Generation - 1) / interval * interval
                if s.Pools |> Array.exists (fun p -> p.Genealogy.Value.BaseGeneration <> anchor) then failwith "Temporary checkpoint changed the permanent ancestry anchor."
            if disk then
                observerWatch.Start()
                sampler.Observe s
                observerWatch.Stop()
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect()
        let beforeLive = GC.GetTotalMemory true
        let before = GC.GetTotalAllocatedBytes true
        let pause = GC.GetTotalPauseDuration()
        let cpu = workerProcess.TotalProcessorTime
        let watch = Stopwatch.StartNew()
        let final = StandardSgd.runObservedPreparedWithSnapshots boundaries observe options config mutator prepared preparedTests
        if disk then
            observerWatch.Start()
            sampler.Complete final
            observerWatch.Stop()
        watch.Stop()
        let cpuMs = (workerProcess.TotalProcessorTime - cpu).TotalMilliseconds
        let allocated = GC.GetTotalAllocatedBytes(true) - before
        if allocated < 0L then failwith "Nonmonotonic managed allocation counter; rerun this case in a fresh process."
        let pauseMs = (GC.GetTotalPauseDuration() - pause).TotalMilliseconds
        let retained = GC.GetTotalMemory(true) - beforeLive
        GC.KeepAlive final
        if normalized final <> expected[generations] then failwith "Final population differs."
        let births = if tracking then final.Pools |> Array.sumBy (SorterPoolHistory.flatten >> snd >> Array.length) else 0
        if verify then
            temporaryResume |> Option.iter (fun saved ->
                let resumed = StandardSgd.resumeObservedWithSnapshots boundaries ignore options config mutator saved preparedTests
                if encode resumed <> encode final then failwith "Temporary resume changed final snapshot bytes.")
            if disk then
                for generation, descriptor in sampling.Snapshots do
                    match main.Load(main.Find descriptor) with
                    | sortopiaStorageData.SorterPoolSet s when normalized s = expected[generation] ->
                        // The sweep loads every checkpoint but resumes only the penultimate
                        // one, avoiding quadratic untimed replay for short saved intervals.
                        if sweep.IsNone || generation = generations - interval then
                            let resumed = StandardSgd.resumeObservedWithSnapshots boundaries ignore options config mutator s preparedTests
                            if encode resumed <> encode final then failwith "Saved snapshot resume differs."
                    | _ -> failwith "Saved checkpoint differs."
            let restored = encode final |> MessagePackSetup.deserialize<sorterPoolSetDto> |> SorterPoolSetDto.toDomain
            if encode restored <> encode final then failwith "Final roundtrip differs."
        if comparison && disk && trial = 0 then
            // A fixed already-built population isolates DTO conversion/MessagePack
            // from evolution, compression and file I/O. No earlier snapshots are rooted.
            let iterations = max 20 (min 1000 (1000000 / max 1 births))
            encode final |> GC.KeepAlive
            let samples = Array.init 3 (fun _ ->
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect()
                let allocated = GC.GetTotalAllocatedBytes true
                let cpu = workerProcess.TotalProcessorTime
                let watch = Stopwatch.StartNew()
                for _ = 1 to iterations do encode final |> GC.KeepAlive
                watch.Stop()
                let bytes = GC.GetTotalAllocatedBytes(true) - allocated
                if bytes < 0L then failwith "Nonmonotonic serialization allocation counter; rerun this case in a fresh process."
                {| MillisecondsPerEncode = watch.Elapsed.TotalMilliseconds / float iterations
                   CpuMillisecondsPerEncode = (workerProcess.TotalProcessorTime - cpu).TotalMilliseconds / float iterations
                   AllocatedBytesPerEncode = float bytes / float iterations |})
            codecResults.Add {| Case = name; Interval = interval; Births = births; Iterations = iterations; Samples = samples |}
            File.WriteAllText(Path.Combine(destination, "serialization.json"), JsonSerializer.Serialize(codecResults.ToArray(), JsonSerializerOptions(WriteIndented = true)))
            printfn "Serialization %s interval=%d: %.3f ms, %.3f MB per encode" name interval
                (median (samples |> Array.map _.MillisecondsPerEncode)) (median (samples |> Array.map _.AllocatedBytesPerEncode) / 1e6)
        let expectedTemporaryWrites = [0 .. tempInterval .. generations] |> List.filter (boundaries.Contains >> not) |> List.length
        if disk && temporaryWrites <> expectedTemporaryWrites then failwith "Unexpected temporary checkpoint count."
        {| Case = name; Tracking = tracking; DiskCheckpoints = disk; Interval = interval; TempInterval = tempInterval; Trial = trial
           Generations = generations; Members = size; Children = children; Width = width; TestCount = testCount
           Milliseconds = watch.Elapsed.TotalMilliseconds; CpuMilliseconds = cpuMs; CheckpointMilliseconds = observerWatch.Elapsed.TotalMilliseconds
           AllocatedBytes = allocated; RetainedResultBytes = retained; GcMilliseconds = pauseMs; FinalBirths = births
           FinalPopulationHash = expected[generations]; FinalSnapshotHash = encode final |> SHA256.HashData |> Convert.ToHexString; WrittenBytes = written
           PermanentSnapshots = (if disk then sampling.Snapshots.Length else 0); TemporaryWrites = temporaryWrites |}
    // Warm up each path and verify representative persisted paths. Reverse order on alternate trials.
    for configuration in configurations do
        let disk, interval, tracking = configuration
        run (sweep.IsSome || comparison || interval = 100) 0 configuration |> ignore
        printfn "Warmed %s disk=%b interval=%d tracking=%b" name disk interval tracking
    for trial = 1 to repetitions do
        for configuration in (if trial % 2 = 0 then List.rev configurations else configurations) do
            let row = run false trial configuration
            results.Add row
            File.WriteAllText(Path.Combine(destination, "measurements.json"), JsonSerializer.Serialize(
                {| Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription; ServerGc = System.Runtime.GCSettings.IsServerGC
                   ProcessorCount = Environment.ProcessorCount; GcConfiguration = GC.GetConfigurationVariables()
                   DynamicAdaptationMode = Environment.GetEnvironmentVariable("DOTNET_GCDynamicAdaptationMode")
                   Results = results.ToArray() |}, JsonSerializerOptions(WriteIndented = true)))
            printfn "%s disk=%b interval=%d tracking=%b trial=%d: %.1f ms, %.1f CPU ms, %.1f MB allocated" name row.DiskCheckpoints row.Interval row.Tracking trial row.Milliseconds row.CpuMilliseconds (float row.AllocatedBytes / 1e6)
printfn "All population, checkpoint roundtrip, and permanent resume comparisons passed."
