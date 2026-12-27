// Isolate selection and directional lookup from network evaluation and file I/O.
// Run the identical harness with frozen before/after evaluation assemblies.
module Sortopia.MeasureToroidalSelection

open System
open System.Diagnostics
open System.IO
open System.Reflection
open System.Text.Json
open System.Threading
open System.Threading.Tasks
open FSharp.UMX
open Sortopia.Core
open Sortopia.Permutations
open Sortopia.Sorting
open Sortopia.Sorting.Inputs
open Sortopia.Sorting.Networks
open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Simple
open Sortopia.Models.Sorting.Simple.Ce
open Sortopia.Evaluation
open Sortopia.Evaluation.Sgd

let guid text = GuidUtils.guidFromObjs [box text]
let measured name repetitions action =
    for index = 0 to 99 do action index |> ignore
    GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect()
    use currentProcess = Process.GetCurrentProcess()
    let beforeCpu = currentProcess.TotalProcessorTime
    let before = GC.GetAllocatedBytesForCurrentThread()
    let watch = Stopwatch.StartNew()
    let mutable checksum = 0L
    for index = 0 to repetitions - 1 do checksum <- checksum + action index
    watch.Stop()
    {| Name = name; Repetitions = repetitions; Seconds = watch.Elapsed.TotalSeconds
       CpuSeconds = (currentProcess.TotalProcessorTime - beforeCpu).TotalSeconds
       AllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - before; Checksum = checksum |}

[<EntryPoint>]
let main args =
    let output = Path.GetFullPath args[0]
    if File.Exists output then failwith "Use a fresh output path."
    Directory.CreateDirectory(Path.GetDirectoryName output) |> ignore
    let tests = Array.init 16 (fun mask -> sortableBoolArray.create(Array.init 4 (fun bit -> mask &&& (1 <<< bit) <> 0), 4<channelCount>))
                |> sortableBinaryTests.create (UMX.tag (guid "selection-micro-tests")) 4<channelCount> |> sortableTests.Bools
    let good = [|ce.create 0 1; ce.create 2 3; ce.create 0 2; ce.create 1 3; ce.create 1 2|]
    let networks = [| [|ce.create 0 0|]; [|ce.create 0 1|]; good; Array.append [|ce.create 0 0|] good |]
    let bases = networks |> Array.mapi (fun index ces ->
        let model = msce.create (UMX.tag (guid $"selection-micro-model-{index}")) 4<channelCount> [||] (Array.map Ce.toIndex ces)
                    |> sorterEncodingModel.Msce |> sorterModel.allActive
        model, (StandardSgd.evaluateModels (ParallelOptions(MaxDegreeOfParallelism = 1)) tests 20<ceIndex> [|model|])[0])
    let members count = Array.init count (fun index ->
        let model, evaluation = bases[index % bases.Length]
        { Id = UMX.tag (guid $"selection-micro-member-{index}"); Model = model; Evaluation = evaluation
          Birthday = UMX.tag (index % 3); Lifespan = 0<generation>; MutationIndex = UMX.tag (index % 5); MutationMod = 1<mutationMod>
          ParentId = None; History = SorterPoolHistory.empty })
    let config: standardSgdSettings = {
        PoolCount = 1<sorterPoolCount>; SortersPerPool = 4<sorterCount>; InitialSorterModelCount = 4<sorterCount>
        ParentSorterFraction = 1.; ChildrenPerParent = 1<sorterCount>; InitialSorterSelection = InitialSorterSelection.defaultValue
        Generations = 1<generation>; MutationMod = 1<mutationMod>; AdjustCeLengthFrequency = 1<adjustCeLengthFrequency>
        SortedFractionForSizeCutoff = 0.99; PrioritizeNewMutants = UMX.tag true; DistinctSorterHashes = distinctSorterHashes.Local
        Lifespan = 0<generation>; TrackGenealogy = false; SelectionMeasure = SorterEvalMeasure.stageBiasedFilterUnsorted }
    let cases = [|
        "small-local", 8, distinctSorterHashes.Local, 20
        "small-none", 8, distinctSorterHashes.None, 20
        "large-local", 64, distinctSorterHashes.Local, 20
        "small-recovery", 8, distinctSorterHashes.Local, 0 |]
    let outputs = cases |> Array.map (fun (name, count, scope, cutoff) ->
        let pool: sorterPool = { Id = UMX.tag (guid "selection-micro-pool"); RawCeLength = UMX.tag cutoff; Members = members count; Genealogy = None }
        let configuration = { config with DistinctSorterHashes = scope }
        let action _ =
            let selected = StandardSgd.prune configuration pool
            selected.Members |> Array.sumBy (fun m -> int64 ((UMX.untag m.Id).GetHashCode()))
        let row = measured name 100000 action
        let selected = (StandardSgd.prune configuration pool).Members |> Array.map (fun m -> string m.Id)
        {| Measurement = row; Selected = selected |})
    let pools: sorterPool[] = Array.init 4096 (fun index ->
        { Id = UMX.tag (guid $"grid-micro-{index}"); RawCeLength = 0<ceIndex>; Members = [||]; Genealogy = None })
    let positions = pools |> Array.mapi (fun index pool -> pool.Id, latticePoint.create [|UMX.tag (index % 64); UMX.tag (index / 64)|]) |> Map.ofArray
    let grid = { Generation = 0<generation>; TestsId = SortableTests.getId tests; Pools = pools; Lattice = None }
               |> SorterPoolSet.withLattice [|64<latticeDistance>; 64<latticeDistance>|] positions
    // Resolve the engine's private lookup once, outside timing. Public wrappers
    // deliberately return copies and therefore are not the hot-path operation.
    let moduleType = typeof<sorterPoolSet>.Assembly.GetType("Sortopia.Evaluation.Sgd.ToroidalGrid", true)
    let prepare = moduleType.GetMethod("prepareIncoming", BindingFlags.Public ||| BindingFlags.NonPublic ||| BindingFlags.Static)
    // Units of measure are erased in the reflected CLR signature.
    let incoming = prepare.Invoke(null, [|box CancellationToken.None; box grid|]) :?> (int -> int -> int[])
    let lookup = measured "direction-change-64x64" 2000 (fun index ->
        let neighbors = incoming (index % 2) (if index % 4 < 2 then 1 else -1)
        int64 neighbors[index % neighbors.Length])
    File.WriteAllText(output, JsonSerializer.Serialize({| Selection = outputs; DirectionLookup = lookup |}, JsonSerializerOptions(WriteIndented = true)))
    0
