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

module ToroidalDiffuseTests =
    let private guid name = GuidUtils.guidFromObjs [box name]
    let private options = ParallelOptions(MaxDegreeOfParallelism = 1)
    let private tests =
        Array.init 16 (fun mask -> sortableBoolArray.create(Array.init 4 (fun bit -> mask &&& (1 <<< bit) <> 0), 4<channelCount>))
        |> sortableBinaryTests.create (UMX.tag (guid "diffuse-tests")) 4<channelCount> |> sortableTests.Bools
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
            let model = msce.create (UMX.tag (guid $"diffuse-model-{index}")) 4<channelCount> [||] good |> sorterEncodingModel.Msce |> sorterModel.allActive
            let memberValue: sorterPoolMember = {
                Id = UMX.tag (guid $"diffuse-member-{index}"); Model = model
                Evaluation = (StandardSgd.evaluateModels options tests 5<ceIndex> [|model|])[0]
                Birthday = 0<generation>; Lifespan = 0<generation>; MutationIndex = 7<mutationIndex>; MutationMod = 0<mutationMod>; ParentId = None; History = SorterPoolHistory.empty }
            { Id = UMX.tag (guid $"diffuse-pool-{index}"); RawCeLength = 5<ceIndex>; Members = [|memberValue|]; Genealogy = None })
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
    let private diffusion = { RngType = rngType.Smx; GridDiffusionSeed = 123<gridDiffusionSeed> }
    let private run diffuse configuration source =
        StandardSgd.runObservedDiffusingPoolsWithSnapshots diffuse Set.empty ignore options configuration mutator source tests
    let private restore value = value |> SorterPoolSetDto.fromDomain |> MessagePackSetup.serialize
                                     |> MessagePackSetup.deserialize<sorterPoolSetDto> |> SorterPoolSetDto.toDomain

    [<Theory>]
    [<InlineData("LCG")>]
    [<InlineData("Net")>]
    [<InlineData("SplitMix64")>]
    let ``direction uses the selected RNG and seed and supports random access`` kind =
        let diffuse = { diffusion with RngType = RngType.fromString kind }
        let sequence value = Array.init 128 (UMX.tag >> ToroidalDiffuse.direction value)
        let expected = sequence diffuse
        Assert.Equal<Set<int * int<latticeDistance>>>(Set.ofList [0, 1<latticeDistance>; 0, -1<latticeDistance>; 1, 1<latticeDistance>; 1, -1<latticeDistance>], Set.ofArray expected)
        Assert.Equal<(int * int<latticeDistance>)>(expected, sequence diffuse)
        Assert.NotEqual<(int * int<latticeDistance>)>(expected, sequence { diffuse with GridDiffusionSeed = 124<gridDiffusionSeed> })
        for generation in [127; 8; 0; 24] do
            Assert.Equal(expected[generation], ToroidalDiffuse.direction diffuse (UMX.tag generation))
        let last = { diffuse with GridDiffusionSeed = UMX.tag Int32.MaxValue }
        Assert.Contains(ToroidalDiffuse.direction last (UMX.tag Int32.MaxValue), expected)
        Assert.Throws<ArgumentException>(fun () -> ToroidalDiffuse.direction diffuse -1<generation> |> ignore) |> ignore

    [<Fact>]
    let ``changing RNG type changes the seeded sequence`` () =
        let sequence rng = Array.init 64 (UMX.tag >> ToroidalDiffuse.direction { diffusion with RngType = rng })
        Assert.Equal(3, [rngType.Smx; rngType.Lcg; rngType.Net] |> List.map sequence |> List.distinct |> List.length)

    [<Fact>]
    let ``all four directions move starting families one step with wraparound and synchronous updates`` () =
        let original = fixture [|3; 4|]
        let source = { original with Pools = Array.rev original.Pools }
        let before = restore source
        let snapshots = ResizeArray<sorterPoolSet>()
        StandardSgd.runObservedDiffusingPoolsWithSnapshots diffusion Set.empty snapshots.Add options
            (settings source 32<generation> true) mutator source tests |> ignore
        let directions = ResizeArray<_>()
        for generation = 0 to 31 do
            let axis, step = ToroidalDiffuse.direction diffusion (UMX.tag generation)
            directions.Add (axis, step)
            let previous, next = snapshots[generation], snapshots[generation + 1]
            for pool in previous.Pools do
                let point = previous.Lattice.Value.Positions[pool.Id].Coords |> Array.copy
                point[axis] <- point[axis] + step
                let destination = SorterPoolSet.tryGetPoolAt (latticePoint.create point) next |> Option.get
                let child = Assert.Single destination.Members
                Assert.Equal(Some pool.Members[0].Id, child.ParentId)
                Assert.Equal(SorterPoolGenealogy.makeMemberId pool.Members[0].Id pool.Members[0].MutationIndex (SorterModelMutator.getId mutator), child.Id)
                Assert.Equal(UMX.tag<generation> generation, child.Birthday)
            Assert.Equal(source.Lattice, next.Lattice)
        Assert.Equal(4, directions |> Seq.distinct |> Seq.length)
        Assert.Equal(before, source)

    [<Fact>]
    let ``residents compete locally and incoming mutants use the shared CE cutoff`` () =
        let original = fixture [|3; 4|]
        let source = { original with Pools = original.Pools |> Array.mapi (fun index pool -> { pool with RawCeLength = UMX.tag (index % 6) }) }
        let configuration = { settings source 1<generation> false with SortersPerPool = 2<sorterCount>; ParentSorterFraction = 1.0 }
        let value = run diffusion configuration source
        let axis, step = ToroidalDiffuse.direction diffusion 0<generation>
        for pool in source.Pools do
            let point = source.Lattice.Value.Positions[pool.Id].Coords |> Array.copy
            point[axis] <- point[axis] - step
            let incoming = (SorterPoolSet.tryGetPoolAt (latticePoint.create point) source).Value.Members[0]
            let updated = value.Pools |> Array.find (fun updated -> updated.Id = pool.Id)
            Assert.Equal(4<ceIndex>, updated.RawCeLength)
            Assert.Equal(2, updated.Members.Length)
            let resident = updated.Members |> Array.find (fun m -> m.Id = pool.Members[0].Id)
            Assert.Equal(8<mutationIndex>, resident.MutationIndex)
            Assert.Contains(updated.Members, fun m -> m.ParentId = Some incoming.Id)
            for memberValue in updated.Members do
                Assert.Equal((StandardSgd.evaluateModels options tests updated.RawCeLength [|memberValue.Model|])[0], memberValue.Evaluation)

    [<Theory>]
    [<InlineData(false)>]
    [<InlineData(true)>]
    let ``resume and extension preserve directions and cross-pool genealogy`` track =
        let source = fixture [|3; 4|]
        let configuration = settings source 6<generation> track
        let boundaries = set [0<generation>; 3<generation>; 6<generation>; 9<generation>]
        let snapshots = ResizeArray<sorterPoolSet>()
        let final = StandardSgd.runObservedDiffusingPoolsWithSnapshots diffusion boundaries snapshots.Add options configuration mutator source tests
        for generation in 1..5 do
            let continued = StandardSgd.resumeObservedDiffusingWithSnapshots diffusion boundaries ignore options configuration mutator (restore snapshots[generation]) tests
            Assert.Equal(final, continued)
        let extendedSettings = { configuration with Generations = 9<generation> }
        let extended = StandardSgd.resumeObservedDiffusingWithSnapshots diffusion boundaries ignore options extendedSettings mutator (restore final) tests
        let uninterrupted = StandardSgd.runObservedDiffusingPoolsWithSnapshots diffusion boundaries ignore options extendedSettings mutator source tests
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

    [<Theory>]
    [<InlineData(false)>]
    [<InlineData(true)>]
    let ``parallel pools preserve all generations including global hash uniqueness and empty pools`` distinct =
        let original = fixture [|3; 4|]
        let source = { original with Pools = original.Pools |> Array.mapi (fun index pool -> { pool with RawCeLength = UMX.tag (index % 6) }) }
        let configuration = { settings source 6<generation> true with
                                SortersPerPool = 4<sorterCount>; ParentSorterFraction = 1.0; ChildrenPerParent = 3<sorterCount>
                                DistinctSorterHashes = (if distinct then distinctSorterHashes.Global else distinctSorterHashes.None); AdjustCeLengthFrequency = 2<adjustCeLengthFrequency> }
        let mutator = SorterEncodingMutator.getMsceModelMutator rngFactory.SmxFactory (UMX.tag true)
                        (UMX.tag 0.3) (UMX.tag 1.0) (UMX.tag 0.0) (UMX.tag 0.0) mutatorVariant.V1 |> sorterModelMutator.allActive
        let boundaries = set [0<generation>; 2<generation>; 4<generation>; 6<generation>]
        let evolve workers =
            let snapshots = ResizeArray<sorterPoolSet>()
            StandardSgd.runObservedDiffusingPoolsWithSnapshots diffusion boundaries snapshots.Add
                (ParallelOptions(MaxDegreeOfParallelism = workers)) configuration mutator source tests |> ignore
            snapshots.ToArray()
        let expected = evolve 1
        for workers in [2; 8] do
            let actual = evolve workers
            Assert.Equal<sorterPoolSet>(expected, actual)
            let continued = StandardSgd.resumeObservedDiffusingWithSnapshots diffusion boundaries ignore
                                (ParallelOptions(MaxDegreeOfParallelism = workers)) configuration mutator (restore actual[3]) tests
            Assert.Equal(Array.last expected, continued)
        if distinct then
            Assert.Contains(expected[0].Pools, fun pool -> Array.isEmpty pool.Members)
            for snapshot in expected do
                let hashes = snapshot.Pools |> Array.collect _.Members |> Array.map (_.Evaluation >> SorterEval.getSequenceHash)
                Assert.Equal(hashes.Length, hashes |> Array.distinct |> Array.length)
            Assert.Contains(expected[0].Pools, fun pool ->
                Array.isEmpty pool.Members && expected |> Array.exists (fun snapshot ->
                    snapshot.Pools |> Array.exists (fun p -> p.Id = pool.Id && not (Array.isEmpty p.Members))))

    [<Fact>]
    let ``singleton grid behaves as local evolution`` () =
        let source = fixture [|1; 1|]
        let configuration = { settings source 4<generation> false with ChildrenPerParent = 257<sorterCount>; ParentSorterFraction = 1.0 }
        let local = StandardSgd.runObservedPoolsWithSnapshots Set.empty ignore options configuration mutator source tests
        Assert.Equal(local, run diffusion configuration source)

    [<Fact>]
    let ``diffusion requires a full two-dimensional grid and nonnegative seed even at generation zero`` () =
        let source = fixture [|2; 2|]
        let configuration = settings source 0<generation> false
        Assert.Throws<ArgumentException>(fun () -> run { diffusion with GridDiffusionSeed = -1<gridDiffusionSeed> } configuration source |> ignore) |> ignore
        let sparse = source |> SorterPoolSet.withLattice [|3<latticeDistance>; 2<latticeDistance>|] source.Lattice.Value.Positions
        for bad in [sparse; { source with Lattice = None }; fixture [|4|]; fixture [|2; 1; 2|]] do
            Assert.Throws<ArgumentException>(fun () -> run diffusion (settings bad 0<generation> false) bad |> ignore) |> ignore
        use cancellation = new CancellationTokenSource()
        let incoming = ToroidalDiffuse.prepareIncoming cancellation.Token source
        cancellation.Cancel()
        Assert.Throws<OperationCanceledException>(fun () -> incoming 0 -1<latticeDistance> |> ignore) |> ignore
