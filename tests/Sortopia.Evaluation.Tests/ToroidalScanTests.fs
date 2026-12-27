namespace Sortopia.Evaluation.Tests

open System
open System.Threading
open System.Threading.Tasks
open FSharp.UMX
open Xunit
open Sortopia.Core
open Sortopia.Core.Serialization
open Sortopia.Permutations
open Sortopia.Sorting
open Sortopia.Sorting.Inputs
open Sortopia.Sorting.Networks
open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Simple
open Sortopia.Models.Sorting.Simple.Ce
open Sortopia.Evaluation
open Sortopia.Evaluation.Sgd
open Sortopia.Evaluation.Serialization

module ToroidalScanTests =
    let private guid name = GuidUtils.guidFromObjs [box name]
    let private options = ParallelOptions(MaxDegreeOfParallelism = 1)
    let private tests =
        Array.init 16 (fun mask -> sortableBoolArray.create(Array.init 4 (fun bit -> mask &&& (1 <<< bit) <> 0), 4<channelCount>))
        |> sortableBinaryTests.create (UMX.tag (guid "scan-tests")) 4<channelCount> |> sortableTests.Bools
    let private mutator =
        SorterEncodingMutator.getMsceModelMutator rngFactory.SmxFactory (UMX.tag true)
            (UMX.tag 0.0) (UMX.tag 1.0) (UMX.tag 0.0) (UMX.tag 0.0) mutatorVariant.V1 |> sorterModelMutator.allActive
    let private fixture lengths =
        let rec points = function
            | [] -> [|[||]|]
            | length :: rest -> [|for tail in points rest do for x in 0 .. length - 1 -> Array.append [|UMX.tag x|] tail|]
        let coordinates = points (Array.toList lengths)
        let good = [|ce.create 0 1; ce.create 2 3; ce.create 0 2; ce.create 1 3; ce.create 1 2|] |> Array.map Ce.toIndex
        let pools: sorterPool array = coordinates |> Array.mapi (fun index _ ->
            let model = msce.create (UMX.tag (guid $"scan-model-{index}")) 4<channelCount> [||] good |> sorterEncodingModel.Msce |> sorterModel.allActive
            let memberValue: sorterPoolMember = {
                Id = UMX.tag (guid $"scan-member-{index}"); Model = model
                Evaluation = (StandardSgd.evaluateModels options tests 5<ceIndex> [|model|])[0]
                Birthday = 0<generation>; Lifespan = 0<generation>; MutationIndex = 7<mutationIndex>; MutationMod = 0<mutationMod>; ParentId = None; History = SorterPoolHistory.empty }
            { Id = UMX.tag (guid $"scan-pool-{index}"); RawCeLength = 5<ceIndex>; Members = [|memberValue|]; Genealogy = None })
        let positions = Array.map2 (fun (pool: sorterPool) point -> pool.Id, latticePoint.create point) pools coordinates |> Map.ofArray
        { Generation = 0<generation>; TestsId = SortableTests.getId tests; Pools = pools; Lattice = None }
        |> SorterPoolSet.withLattice (lengths |> Array.map UMX.tag) positions
    let private settings (source: sorterPoolSet) generations track = {
        PoolCount = UMX.tag source.Pools.Length; SortersPerPool = 1<sorterCount>
        InitialSorterModelCount = UMX.tag source.Pools.Length
        InitialSorterSelection = InitialSorterSelection.defaultValue; ParentSorterFraction = 0.0; ChildrenPerParent = 1<sorterCount>
        Generations = generations; MutationMod = 0<mutationMod>; AdjustCeLengthFrequency = 1000<adjustCeLengthFrequency>; SortedFractionForSizeCutoff = 1.0
        PrioritizeNewMutants = UMX.tag false; DistinctSorterHashes = distinctSorterHashes.None; Lifespan = 0<generation>; TrackGenealogy = track
        SelectionMeasure = sorterEvalMeasure.UnsortedCount (unsortedCountMeasure.create false) }
    let private run dwell configuration source =
        StandardSgd.runObservedScanningPoolsWithSnapshots { DwellTime = dwell } Set.empty ignore options configuration mutator source tests
    let private restore value = value |> SorterPoolSetDto.fromDomain |> MessagePackSetup.serialize
                                     |> MessagePackSetup.deserialize<sorterPoolSetDto> |> SorterPoolSetDto.toDomain

    [<Fact>]
    let ``scan sends each starting family exactly one step and cycles unequal dimensions`` () =
        let original = fixture [|2; 3; 2|]
        // Pool order must not determine topology or cause within-generation propagation.
        let source = { original with Pools = Array.rev original.Pools }
        let before = restore source
        let snapshots = ResizeArray<sorterPoolSet>()
        StandardSgd.runObservedScanningPoolsWithSnapshots { DwellTime = 2<generation> } Set.empty snapshots.Add options
            (settings source 8<generation> true) mutator source tests |> ignore
        for generation, axis in [|0, 0; 1, 0; 2, 1; 3, 1; 4, 2; 5, 2; 6, 0; 7, 0|] do
            let previous = snapshots[generation]
            let next = snapshots[generation + 1]
            for pool in previous.Pools do
                let point = previous.Lattice.Value.Positions[pool.Id].Coords |> Array.copy
                point[axis] <- (point[axis] + 1<latticeDistance>) % previous.Lattice.Value.Lengths[axis]
                let destination = SorterPoolSet.tryGetPoolAt (latticePoint.create point) next |> Option.get
                let child = Assert.Single destination.Members
                Assert.Equal(Some pool.Members[0].Id, child.ParentId)
                Assert.Equal(SorterPoolGenealogy.makeMemberId pool.Members[0].Id pool.Members[0].MutationIndex (SorterModelMutator.getId mutator), child.Id)
                Assert.Equal(UMX.tag<generation> generation, child.Birthday)
            Assert.Equal(source.Lattice, next.Lattice)
        Assert.Equal(before, source)

    [<Fact>]
    let ``residents compete locally advance their own cursors and use the shared cutoff`` () =
        let source = fixture [|3|]
        let pools = Array.copy source.Pools
        pools[1] <- { pools[1] with RawCeLength = 0<ceIndex> }
        let source = { source with Pools = pools }
        let configuration = { settings source 1<generation> false with SortersPerPool = 2<sorterCount>; ParentSorterFraction = 1.0 }
        let value = run 1<generation> configuration source
        for index = 0 to 2 do
            let local = source.Pools[index].Members[0]
            let incoming = source.Pools[(index + 2) % 3].Members[0]
            let pool = value.Pools[index]
            Assert.Equal(4<ceIndex>, pool.RawCeLength)
            Assert.Equal(2, pool.Members.Length)
            let resident = pool.Members |> Array.find (fun m -> m.Id = local.Id)
            let child = pool.Members |> Array.find (fun m -> m.ParentId.IsSome)
            Assert.Equal(8<mutationIndex>, resident.MutationIndex)
            Assert.Equal(Some incoming.Id, child.ParentId)
            for memberValue in pool.Members do
                Assert.Equal((StandardSgd.evaluateModels options tests pool.RawCeLength [|memberValue.Model|])[0], memberValue.Evaluation)

    [<Theory>]
    [<InlineData(false)>]
    [<InlineData(true)>]
    let ``scan resumes and extends across dwell and snapshot boundaries with cross-pool genealogy`` track =
        let source = fixture [|2; 3|]
        let configuration = settings source 6<generation> track
        let scan = { DwellTime = 2<generation> }
        let boundaries = set [0<generation>; 3<generation>; 6<generation>; 9<generation>]
        let snapshots = ResizeArray<sorterPoolSet>()
        let final = StandardSgd.runObservedScanningPoolsWithSnapshots scan boundaries snapshots.Add options configuration mutator source tests
        for generation in 1..5 do
            let checkpoint = restore snapshots[generation]
            let continued = StandardSgd.resumeObservedScanningWithSnapshots scan boundaries ignore options configuration mutator checkpoint tests
            Assert.Equal(final, continued)
        let extendedSettings = { configuration with Generations = 9<generation> }
        let extended = StandardSgd.resumeObservedScanningWithSnapshots scan boundaries ignore options extendedSettings mutator (restore final) tests
        let uninterrupted = StandardSgd.runObservedScanningPoolsWithSnapshots scan boundaries ignore options extendedSettings mutator source tests
        Assert.Equal(uninterrupted, extended)
        if track then
            for generation in 1..6 do
                let current = restore snapshots[generation]
                let previous = restore snapshots[int current.Pools[0].Genealogy.Value.BaseGeneration]
                for poolIndex in 0..current.Pools.Length - 1 do
                    let pool = current.Pools[poolIndex]
                    Assert.Equal(2<genealogyVersion>, pool.Genealogy.Value.Version)
                    for memberValue in pool.Members do
                        let lineage = SorterPoolGenealogy.reconstructLineage mutator previous current poolIndex memberValue.Id
                        Assert.Equal(SorterModel.getId memberValue.Model, SorterModel.getId (Array.last lineage).Model)

    [<Fact>]
    let ``singleton axis is local evolution even across evaluation batch boundaries`` () =
        let source = fixture [|1; 2|]
        let configuration = { settings source 1<generation> false with ChildrenPerParent = 257<sorterCount>; ParentSorterFraction = 1.0 }
        let local = StandardSgd.runObservedPoolsWithSnapshots Set.empty ignore options configuration mutator source tests
        Assert.Equal(local, run 1<generation> configuration source)
        let parallelOptions = ParallelOptions(MaxDegreeOfParallelism = 2)
        let parallelResult = StandardSgd.runObservedScanningPoolsWithSnapshots { DwellTime = 1<generation> } Set.empty ignore parallelOptions configuration mutator source tests
        Assert.Equal(local, parallelResult)

    [<Theory>]
    [<InlineData(false, false)>]
    [<InlineData(false, true)>]
    [<InlineData(true, false)>]
    [<InlineData(true, true)>]
    let ``parallel pools preserve every synchronous generation and checkpoint with unequal cutoffs`` distinct track =
        let original = fixture [|2; 3|]
        let pools = original.Pools |> Array.mapi (fun index pool -> { pool with RawCeLength = UMX.tag (index % 6) })
        let source = { original with Pools = pools }
        let before = restore source
        let configuration = { settings source 6<generation> track with
                                SortersPerPool = 4<sorterCount>; ParentSorterFraction = 1.0; ChildrenPerParent = 3<sorterCount>
                                DistinctSorterHashes = (if distinct then distinctSorterHashes.Global else distinctSorterHashes.None); AdjustCeLengthFrequency = 2<adjustCeLengthFrequency> }
        let mutator = SorterEncodingMutator.getMsceModelMutator rngFactory.SmxFactory (UMX.tag true)
                        (UMX.tag 0.3) (UMX.tag 1.0) (UMX.tag 0.0) (UMX.tag 0.0) mutatorVariant.V1 |> sorterModelMutator.allActive
        let scan = { DwellTime = 2<generation> }
        let boundaries = set [0<generation>; 2<generation>; 4<generation>; 6<generation>]
        let evolve workers =
            let snapshots = ResizeArray<sorterPoolSet>()
            StandardSgd.runObservedScanningPoolsWithSnapshots scan boundaries snapshots.Add
                (ParallelOptions(MaxDegreeOfParallelism = workers)) configuration mutator source tests |> ignore
            snapshots.ToArray()
        let expected = evolve 1
        for workers in [2; 8] do
            let actual = evolve workers
            Assert.Equal<sorterPoolSet>(expected, actual)
            for index = 0 to actual.Length - 1 do
                Assert.Equal<sgdPoolStatistics>(EvolutionReports.summarize configuration.SelectionMeasure expected[index],
                                                EvolutionReports.summarize configuration.SelectionMeasure actual[index])
            let continued = StandardSgd.resumeObservedScanningWithSnapshots scan boundaries ignore
                                (ParallelOptions(MaxDegreeOfParallelism = workers)) configuration mutator (restore actual[3]) tests
            Assert.Equal(Array.last expected, continued)
        if distinct then Assert.Contains(expected[0].Pools, fun pool -> Array.isEmpty pool.Members)
        if track then
            for current in expected |> Array.skip 1 do
                let anchor = expected[int current.Pools[0].Genealogy.Value.BaseGeneration]
                for poolIndex = 0 to current.Pools.Length - 1 do
                    for memberValue in current.Pools[poolIndex].Members do
                        let lineage = SorterPoolGenealogy.reconstructLineage mutator anchor current poolIndex memberValue.Id
                        Assert.Equal(SorterModel.getId memberValue.Model, SorterModel.getId (Array.last lineage).Model)
        Assert.Equal(before, source)

    [<Fact>]
    let ``parallel scan leases once per generation and releases before publishing`` () =
        let source = fixture [|2; 3|]
        let configuration = settings source 3<generation> false
        let requests = ResizeArray<int>()
        let mutable active = false
        let mutable released = 0
        let budget = { new IEvaluationCpuBudget with
                        member _.Acquire(requested, token) =
                            token.ThrowIfCancellationRequested()
                            Assert.False(active, "Inner work must not acquire another CPU lease.")
                            active <- true
                            requests.Add requested
                            let workers = [|1; 3; 2|][requests.Count - 1]
                            { new IEvaluationCpuLease with
                                member _.WorkerCount = workers
                                member _.Dispose() = active <- false; released <- released + 1 }
                        member _.Dispose() = () }
        let observe (snapshot: sorterPoolSet) =
            Assert.False active
            Assert.Equal(int snapshot.Generation, released)
        let parallelResult =
            StandardSgd.runObservedScanningPoolsWithSnapshots { DwellTime = 1<generation> } Set.empty observe
                (EvaluationScheduling.options 4 (Some budget) CancellationToken.None) configuration mutator source tests
        Assert.Equal(run 1<generation> configuration source, parallelResult)
        Assert.Equal<int>([|4; 4; 4|], requests)

    [<Fact>]
    let ``cancelled pool phase releases its lease without publishing partial generation`` () =
        let source = fixture [|2; 3|]
        let configuration = settings source 1<generation> false
        use cancellation = new CancellationTokenSource()
        let mutable released = false
        let budget = { new IEvaluationCpuBudget with
                        member _.Acquire(_, _) =
                            cancellation.Cancel()
                            { new IEvaluationCpuLease with
                                member _.WorkerCount = 2
                                member _.Dispose() = released <- true }
                        member _.Dispose() = () }
        let snapshots = ResizeArray<sorterPoolSet>()
        Assert.ThrowsAny<OperationCanceledException>(fun () ->
            StandardSgd.runObservedScanningPoolsWithSnapshots { DwellTime = 1<generation> } Set.empty snapshots.Add
                (EvaluationScheduling.options 4 (Some budget) cancellation.Token) configuration mutator source tests |> ignore) |> ignore
        Assert.True released
        Assert.Equal(0<generation>, (Assert.Single snapshots).Generation)

    [<Fact>]
    let ``scan supports existing copies with consistent mutation cursors`` () =
        let source = fixture [|2; 2|]
        let source = { source with Pools = source.Pools |> Array.map (fun pool -> { pool with Members = source.Pools[0].Members }) }
        let configuration = { settings source 3<generation> true with SortersPerPool = 2<sorterCount>; ParentSorterFraction = 1.0 }
        let result = run 1<generation> configuration source
        ToroidalMigration.validateCopies result.Pools
        SorterPoolSet.validate result |> ignore
        let bad = { source with Pools = Array.copy source.Pools }
        bad.Pools[1] <- { bad.Pools[1] with Members = [|{ bad.Pools[1].Members[0] with MutationIndex = 9<mutationIndex> }|] }
        Assert.Throws<ArgumentException>(fun () -> run 1<generation> configuration bad |> ignore) |> ignore

    [<Fact>]
    let ``scan requires complete lattice and positive dwell even for generation zero`` () =
        let source = fixture [|2; 2|]
        let configuration = settings source 0<generation> false
        for dwell in [0<generation>; -1<generation>] do
            Assert.Throws<ArgumentException>(fun () -> run dwell configuration source |> ignore) |> ignore
        Assert.Throws<ArgumentException>(fun () -> run 1<generation> configuration { source with Lattice = None } |> ignore) |> ignore
        let sparse = source |> SorterPoolSet.withLattice [|3<latticeDistance>; 2<latticeDistance>|] source.Lattice.Value.Positions
        Assert.Throws<ArgumentException>(fun () -> run 1<generation> configuration sparse |> ignore) |> ignore

    [<Fact>]
    let ``scan phase avoids cycle length overflow and topology honors cancellation`` () =
        let dwell = { DwellTime = UMX.tag Int32.MaxValue }
        Assert.Equal(0, ToroidalScan.activeDimension dwell 3<latticeDimension> (UMX.tag (Int32.MaxValue - 1)))
        Assert.Equal(1, ToroidalScan.activeDimension dwell 3<latticeDimension> (UMX.tag Int32.MaxValue))
        let source = fixture [|2; 3|]
        use cancellation = new CancellationTokenSource()
        let incoming = ToroidalScan.prepareIncoming cancellation.Token source
        cancellation.Cancel()
        Assert.Throws<OperationCanceledException>(fun () -> incoming 0 |> ignore) |> ignore

    [<Fact>]
    let ``cached directions handle reordered grids short axes and independent public arrays`` () =
        for lengths in [ [|1; 2|]; [|3; 4|]; [|2; 3; 2|] ] do
            let original = fixture lengths
            let source = { original with Pools = Array.rev original.Pools }
            let lattice = source.Lattice.Value
            let incoming = ToroidalScan.prepareIncoming CancellationToken.None source
            let expected axis step = source.Pools |> Array.map (fun pool ->
                let point = Array.copy lattice.Positions[pool.Id].Coords
                point[axis] <- UMX.tag ((int point[axis] - step + lengths[axis]) % lengths[axis])
                source.Pools |> Array.findIndex (fun other -> lattice.Positions[other.Id].Coords = point))
            for axis = 0 to lengths.Length - 1 do
                let first = incoming axis
                Assert.Equal<int>(expected axis 1, first)
                first[0] <- -99
                Assert.Equal<int>(expected axis 1, incoming axis)
            if lengths.Length = 2 then
                let diffuse = ToroidalDiffuse.prepareIncoming CancellationToken.None source
                for axis = 0 to 1 do
                    for step in [-1; 1] do
                        let first = diffuse axis (UMX.tag step)
                        Assert.Equal<int>(expected axis step, first)
                        first[0] <- -99
                        Assert.Equal<int>(expected axis step, diffuse axis (UMX.tag step))
