// Run against preserved Release assemblies with --lib:<directory>.
// Both variants execute their actual StandardSgd and snapshot codec, unmodified.
#r "FSharp.UMX.dll"
#r "Sortopia.Core.dll"
#r "Sortopia.Core.Serialization.dll"
#r "Sortopia.Sorting.dll"
#r "Sortopia.Models.Sorting.dll"
#r "Sortopia.Evaluation.dll"
#r "Sortopia.Evaluation.Serialization.dll"

open System
open System.IO
open System.Diagnostics
open System.Security.Cryptography
open System.Text.Json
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

let args = fsi.CommandLineArgs |> Array.skip 1
let output, referenceFolder, repetitions = Path.GetFullPath args[0], Path.GetFullPath args[1], int args[2]
Directory.CreateDirectory(Path.GetDirectoryName output) |> ignore
Directory.CreateDirectory referenceFolder |> ignore
let id i = Guid(i, 0s, 0s, 0uy, 0uy, 0uy, 0uy, 0uy, 0uy, 0uy, 0uy) |> UMX.tag
let median values =
    let sorted = Array.sort values
    (sorted[(sorted.Length-1)/2] + sorted[sorted.Length/2]) / 2.
let results = ResizeArray<_>()
let fixtures =
    [ "selection", false, 8, 32, 3, 256, 100, 20
      "short-interval", false, 8, 128, 1, 256, 200, 20
      "long-interval", false, 8, 128, 1, 256, 200, 200
      "large-tests", false, 16, 32, 3, 65536, 30, 30
      "uf4-long-interval", true, 8, 128, 1, 256, 200, 200 ]
let cases = fixtures |> List.filter (fun (name, _, _, _, _, _, _, _) ->
    args.Length < 4 || String.IsNullOrWhiteSpace args[3] || (args[3].Split(',') |> Array.contains name))
if cases.IsEmpty then invalidArg "cases" "No matching benchmark cases."
let workerProcess = Process.GetCurrentProcess()
for name, uf4, width, size, children, testCount, generations, interval in cases do
    let channels = UMX.tag<channelCount> width
    let stages = if width = 8 then 6 else 12
    let gen = SimpleSorterModelGen.makeUniform rngFactory.SmxFactory channels [||] (UMX.tag stages)
                  (if uf4 then simpleSorterModelType.Msuf4 else simpleSorterModelType.Msrs) (UMX.tag true)
    let models = SimpleSorterModelGen.makeSorterModelsFromIndexSpan 0<sorterCount> (UMX.tag size) gen |> Array.map sorterModel.Simple
    let source = sorterModelSet.create (id 123) models (UMX.tag (stages * width / 2))
    let tests = Array.init testCount (fun mask -> sortableBoolArray.create(Array.init width (fun bit -> mask &&& (1 <<< bit) <> 0), channels))
                |> fun rows -> sortableBinaryTests.create (id 456) channels rows |> sortableTests.Bools
    let mutator =
        (if uf4 then SimpleSorterModelMutator.getMsuf4ModelMutator channels rngFactory.SmxFactory (UMX.tag true) (UMX.tag 0.4) (UMX.tag 0.4) (UMX.tag 1.) (UMX.tag 1.) (UMX.tag 1.) mutatorVariant.V1
         else SimpleSorterModelMutator.getMsrsModelMutator rngFactory.SmxFactory (UMX.tag true) (UMX.tag 0.4) (UMX.tag 1.) (UMX.tag 1.) (UMX.tag 1.) mutatorVariant.V1) |> sorterModelMutator.Simple
    let settings = { PoolCount = 1; SortersPerPool = size; InitialSorterModelCount = 1 * size; ParentSorterFraction = 0.0; ChildrenPerParent = children; Generations = generations; MutationMod = 17; InitialSorterSelection = (initialSorterSelection.Random (rngType.Smx, 42)); AdjustCeLengthFrequency = Int32.MaxValue; SortedFractionForSizeCutoff = 1.; PrioritizeNewMutants = true; DistinctSorterHashes = distinctSorterHashes.None; SelectionMeasure = SorterEvalMeasure.stageBiased_UnsortedCount }
    let options = ParallelOptions(MaxDegreeOfParallelism = 1)
    let preparedTests = StandardSgd.prepareTests options.CancellationToken tests
    let prepared = StandardSgd.prepareInitialPopulation options settings source preparedTests
    let boundaries = set [0 .. interval .. generations]
    let encode snapshot = SorterPoolSetDto.fromDomain snapshot |> MessagePackSetup.serialize
    let check generation bytes =
        let path = Path.Combine(referenceFolder, $"{name}-{generation}.msgpack")
        if File.Exists path then
            if File.ReadAllBytes path <> bytes then failwith $"Snapshot bytes changed: {path}"
        else File.WriteAllBytes(path, bytes)
    // Untimed cross-build compatibility and resume check for each fixture.
    let verification = StandardSgd.runObservedPreparedWithSnapshots boundaries
                            (fun s -> if boundaries.Contains s.Generation then check s.Generation (encode s)) options settings mutator prepared preparedTests
    let reference = File.ReadAllBytes(Path.Combine(referenceFolder, $"{name}-{generations}.msgpack"))
    let loaded = reference |> MessagePackSetup.deserialize<sorterPoolSetDto> |> SorterPoolSetDto.toDomain
    if encode loaded <> reference then failwith "Snapshot load/save compatibility failed."
    let resumed = StandardSgd.resumeObservedWithSnapshots boundaries ignore options { settings with Generations = generations + 1 } mutator loaded preparedTests
    check (generations + 1) (encode resumed)
    let births = (SorterPoolSetDto.fromDomain verification).Pools |> Array.sumBy (fun p -> p.Genealogy.Value.Births.Length)
    for saveSnapshots in [false; true] do
        let run () =
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect()
            let beforeLive = GC.GetTotalMemory true
            let before = GC.GetTotalAllocatedBytes true
            let pause = GC.GetTotalPauseDuration()
            let cpuBefore = workerProcess.TotalProcessorTime
            let watch = Stopwatch.StartNew()
            let final = StandardSgd.runObservedPreparedWithSnapshots boundaries
                            (fun s -> if saveSnapshots && boundaries.Contains s.Generation then encode s |> GC.KeepAlive)
                            options settings mutator prepared preparedTests
            watch.Stop()
            let cpuMs = (workerProcess.TotalProcessorTime - cpuBefore).TotalMilliseconds
            let allocated = GC.GetTotalAllocatedBytes(true) - before
            let gcMs = (GC.GetTotalPauseDuration() - pause).TotalMilliseconds
            let live = GC.GetTotalMemory(true) - beforeLive
            GC.KeepAlive final
            {| Milliseconds = watch.Elapsed.TotalMilliseconds; CpuMilliseconds = cpuMs; AllocatedBytes = allocated; GcMilliseconds = gcMs; RetainedResultBytes = live |}
        run() |> ignore
        let samples = Array.init repetitions (fun _ -> run())
        let row = {| Case = name; Channels = width; Members = size; Children = children; TestCount = testCount; Generations = generations; Interval = interval
                     SerializeSnapshots = saveSnapshots; FinalBirths = births; Samples = samples |}
        results.Add row
        File.WriteAllText(output, JsonSerializer.Serialize({| Runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription; ServerGc = System.Runtime.GCSettings.IsServerGC; Results = results.ToArray() |}, JsonSerializerOptions(WriteIndented = true)))
        printfn "%s snapshots=%b: %.1f ms; %.2f MB allocated; %.2f MB retained result; births %d; byte compatibility verified"
            name saveSnapshots (median (samples |> Array.map _.Milliseconds))
            (median (samples |> Array.map (fun s -> float s.AllocatedBytes)) / 1e6)
            (median (samples |> Array.map (fun s -> float s.RetainedResultBytes)) / 1e6) births
