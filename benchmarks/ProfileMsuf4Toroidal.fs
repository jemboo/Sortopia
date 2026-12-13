// Benchmark-only driver: current production evolution, evaluator and persistence.
// Usage: fixture|measure|resume|heap <destination> <fixture> [checkpoint]
module Sortopia.ProfileMsuf4Toroidal

open System
open System.IO
open System.Security.Cryptography
open System.Text.Json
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
open Sortopia.Models.Sorting.Simple.Uf4
open Sortopia.Permutations
open Sortopia.Evaluation
open Sortopia.Evaluation.Sgd
open Sortopia.Evaluation.Serialization
open Sortopia.Runs
open Sortopia.Functions
open Sortopia.FileDb
open Sortopia.ProfileBench

let guid text = GuidUtils.guidFromObjs [box text]
let sha bytes = SHA256.HashData(bytes: byte[]) |> Convert.ToHexString
let encode s = s |> SorterPoolSetDto.fromDomain |> MessagePackSetup.serialize
let json path value = File.WriteAllText(path, JsonSerializer.Serialize(value, JsonSerializerOptions(WriteIndented = true)))
let token = CancellationToken.None
let settings: standardSgdSettings = {
    PoolCount = 256<sorterPoolCount>; SortersPerPool = 4<sorterCount>; InitialSorterModelCount = 1024<sorterCount>
    ParentSorterFraction = 1.; ChildrenPerParent = 1<sorterCount>; InitialSorterSelection = InitialSorterSelection.defaultValue
    Generations = 6<generation>; MutationMod = 1<mutationMod>; AdjustCeLengthFrequency = 2<adjustCeLengthFrequency>
    SortedFractionForSizeCutoff = 0.99; PrioritizeNewMutants = UMX.tag true; DistinctSorterHashes = distinctSorterHashes.Global
    Lifespan = 0<generation>; TrackGenealogy = true
    SelectionMeasure = SorterEvalFunctions.fromCompactString "CeSt(stW=1.1000000000000001, fUnsorted=true, fRefl=false, stcXW=0)" }
let options = ParallelOptions(MaxDegreeOfParallelism = 8)
let scan = { DwellTime = 2<generation> }
let boundaries = set [3<generation>; 6<generation>]
let mutator =
    SimpleSorterModelMutator.getMsuf4ModelMutator 32<channelCount> rngFactory.LcgFactory (UMX.tag true)
        (UMX.tag 0.03) (UMX.tag 0.03) (UMX.tag 2.5) (UMX.tag 1.) (UMX.tag 0.05) mutatorVariant.V2
    |> sorterModelMutator.Simple
let inputs () =
    let name = "msrs-inputs-v1-32-4194307-64-3-128"
    let project = UMX.tag<projectId> (guid name)
    let key = DataKey.create project "Results" false "benchmark-msrs-inputs" "1" (sortopiaDataType.SortableTests "filtered") [] (parameterSet.create Map.empty) []
    let db = SortopiaFileDb("artifacts/msrs-inputs-20261127/fixtures/cc-32", project) :> ISortopiaDb
    match db.TryLoad(key, token) with
    | Ok (Some { Value = sortopiaStorageData.SortableTests (sortableTests.Bitv512 packed) }) ->
        if packed.Id <> UMX.tag (guid $"{name}-tests") || int packed.ChannelCount <> 32 || int packed.SortableCount <> 4194307 then
            failwith "Unexpected input fixture."
        sortableTests.Bitv512 packed
    | other -> failwith $"Cannot load packed input fixture: {other}"

[<EntryPoint>]
let main args =
    let mode, destination, fixture = args[0], Path.GetFullPath args[1], Path.GetFullPath args[2]
    if Directory.Exists destination then failwith "Use a fresh destination."
    Directory.CreateDirectory destination |> ignore
    use memory = new MemoryMonitor()
    let tests = inputs()
    if mode = "fixture" then
        use phase = new Interval("InitialPopulation")
        let rates = opsGenRates.create (2.5 / 3.55, 1.0 / 3.55, 0.05 / 3.55)
        let prefix = [|for low in 0 .. 2 .. 30 -> ce.create low (low+1)|]
        let generator = Msuf4RandGen.create rngFactory.LcgFactory 32<channelCount> prefix 128<stageLength> rates [rates; rates; rates]
                        |> simpleSorterModelGen.SmmMsuf4RandGen
        let models = Array.init 1024 (fun index ->
            SimpleSorterModelGen.makeSorterModelFromId (UMX.tag (guid $"msuf4-profile-32-v1-{index}")) generator |> sorterModel.Simple)
        let modelSet = sorterModelSet.create (UMX.tag (guid "msuf4-profile-32-v1-models")) models 2048<ceLength>
        let source = ToroidalPoolSet.create options 16<latticeDistance> 16<latticeDistance> modelSet tests
        phase.Dispose()
        File.WriteAllBytes(Path.Combine(destination, "initial.msgpack"), encode source)
        json (Path.Combine(destination, "fixture.json")) phase.Result
        printfn "FIXTURE %.3fs CPU %.3fs" phase.Result.Seconds phase.Result.CpuSeconds
    else
        let source =
            if mode = "resume" then FileInspection.loadPoolSnapshot args[3] token
            else File.ReadAllBytes(Path.Combine(fixture, "initial.msgpack")) |> MessagePackSetup.deserialize<sorterPoolSetDto> |> SorterPoolSetDto.toDomain
        let resume = mode = "resume"
        let evolve config observe =
            if resume then StandardSgd.resumeObservedScanningWithSnapshots scan boundaries observe options config mutator source tests
            else StandardSgd.runObservedScanningPoolsWithSnapshots scan boundaries observe options config mutator source tests
        memory.Phase <- "Warmup"
        evolve { settings with Generations = source.Generation + 1<generation> } ignore |> ignore
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect()
        let loadedLive = GC.GetTotalMemory true
        let parameters = parameterSet.fromBindings [
            ParameterBinding.create ParamKeys.sorterPoolCountKey 256
            ParameterBinding.create ParamKeys.trackGenealogyKey true
            ParameterBinding.create ParamKeys.sorterEvalMeasureKey (SorterEvalFunctions.toCompactString settings.SelectionMeasure) ]
        let basis = RunDataOutput.create (sortopiaDataType.SorterPoolSet "") [] parameters []
        let sampling = EvolutionSampling.planForRun parameters basis None (Some { SnapshotInterval = 3; SnapshotCount = 2; TempSnapshotInterval = Some 2 })
        let project = UMX.tag<projectId> (guid "msuf4-profile-32-v1")
        let plan = EvolutionSampling.outputs parameters sampling |> OutputPlan.bind project "Results" false "Msuf4Profile" "1"
        let store = SortopiaFileDb(destination, project)
        if resume then
            // Production continuation requires earlier immutable outputs as well
            // as the population. Copy them into the isolated benchmark store.
            let previousFolder = DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath args[3])).Parent.Parent.Parent.FullName
            let previous = SortopiaFileDb(previousFolder, project)
            let completed = Array.append
                                (sampling.Snapshots |> Array.choose (fun (g, output) -> if g <= source.Generation then Some output else None))
                                (sampling.Summaries |> Array.choose (fun (gs, output) -> if Array.max gs <= source.Generation then Some output else None))
            for output in completed do
                let reference = plan[output].Key.Reference
                let target = store.GetPath reference
                Directory.CreateDirectory(Path.GetDirectoryName target) |> ignore
                File.Copy(previous.GetPath reference, target)
        let main = FileRunDatabase(store, plan, token) :> IRunDatabase
        let tempId = TemporarySnapshots.identity plan[snd sampling.Snapshots[0]].Key None
        let temporary = TemporarySnapshots.create destination tempId parameters None token
        let checkpoints = ResizeArray<Measurement>()
        let writes = ResizeArray<_>()
        let measured label generation action =
            memory.Phase <- label
            use phase = new Interval(label)
            let result = action()
            phase.Dispose()
            checkpoints.Add phase.Result
            memory.Phase <- "Evolution"
            printfn "%s generation=%d %.3fs" label generation phase.Result.Seconds
            result
        let count output =
            let path = store.GetPath plan[output].Key.Reference
            writes.Add {| Kind = SortopiaDataType.kindName output.DataType; Path = path; Bytes = FileInfo(path).Length |}
        let db =
            { new IRunDatabase with
                member _.Save(output, value: sortopiaStorageData) =
                    measured "CheckpointPermanent" 0 (fun () -> main.Save(output, value)); count output
                member _.Save(output, factory: unit -> sortopiaStorageData) =
                    measured "CheckpointPermanent" 0 (fun () -> main.Save(output, factory)); count output
                member _.Find(output: runDataOutput) = main.Find output
                member _.Find(kind: sortopiaDataType) = main.Find kind
                member _.Find(project, kind, query) = main.Find(project, kind, query)
                member _.Load reference = main.Load reference
              interface ITemporaryEvolutionSnapshots with
                member _.Resume = None
                member _.SaveTemporary value =
                    measured "CheckpointTemporary" (int value.Snapshot.Generation) (fun () -> temporary.SaveTemporary value)
                    let path = TemporarySnapshots.path destination tempId
                    writes.Add {| Kind = "Temporary"; Path = path; Bytes = FileInfo(path).Length |}
                member _.ClearTemporary generation = temporary.ClearTemporary generation }
        let sampler = EvolutionSampler(parameters, sampling, db, token, ?resumeGeneration = (if resume then Some source.Generation else None), tempSnapshotInterval = 2<generation>)
        let generations = ResizeArray<_>()
        let observe (s: sorterPoolSet) =
            sampler.Observe s
            generations.Add {| Generation = int s.Generation; Members = s.Pools |> Array.sumBy _.Members.Length
                               MinCeCutoff = s.Pools |> Array.map (fun p -> int p.RawCeLength) |> Array.min
                               MaxCeCutoff = s.Pools |> Array.map (fun p -> int p.RawCeLength) |> Array.max |}
            printfn "GENERATION %d" (int s.Generation)
        memory.Phase <- "Evolution"
        memory.Sample()
        use timed = new Interval("Evolution")
        let final = evolve settings observe
        sampler.Complete final
        timed.Dispose()
        memory.Sample()
        memory.Phase <- "Validation"
        // Hashing and round-trip verification are excluded from timing and peak interval.
        let finalBytes = encode final
        let restored = MessagePackSetup.deserialize<sorterPoolSetDto> finalBytes |> SorterPoolSetDto.toDomain
        if encode restored <> finalBytes then failwith "Final roundtrip differs."
        File.WriteAllBytes(Path.Combine(destination, "final.msgpack"), finalBytes)
        let summary = { TestsId = final.TestsId; Lattice = final.Lattice; Rows = EvolutionReports.summarize settings.SelectionMeasure final }
                      |> SorterPoolSummarySetCodec.encode |> sha
        json (Path.Combine(destination, "result.json")) {|
            Mode = mode; Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription
            ServerGc = System.Runtime.GCSettings.IsServerGC; LogicalProcessors = Environment.ProcessorCount; Workers = 8
            Inputs = 4194307; Channels = 32; Grid = [|16;16|]; Capacity = 4; StoredStages = 128
            LoadedLiveBytes = loadedLive; Measurement = timed.Result; Checkpoints = checkpoints.ToArray()
            Writes = writes.ToArray(); Generations = generations.ToArray(); SnapshotHash = sha finalBytes; SummaryHash = summary |}
        printfn "RESULT %.3fs CPU %.3fs %.2f MiB allocated" timed.Result.Seconds timed.Result.CpuSeconds (float timed.Result.AllocatedBytes / 1048576.)
        if mode = "heap" then
            let members = final.Pools |> Array.collect _.Members
            let seeds = source.Pools |> Array.collect _.Members
            Sortopia.RetainedBench.HeapCheckpoint.Pause("final", box final, members |> Array.map (fun m -> box m.Model), members |> Array.map (fun m -> box m.Evaluation), seeds |> Array.map (fun m -> box m.Model), seeds |> Array.map (fun m -> box m.Evaluation))
        GC.KeepAlive tests
        GC.KeepAlive source
    memory.Save(Path.Combine(destination, "memory.json"))
    0
