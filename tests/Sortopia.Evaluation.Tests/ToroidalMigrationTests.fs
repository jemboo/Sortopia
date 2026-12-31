namespace Sortopia.Evaluation.Tests

open System
open System.Threading
open System.Threading.Tasks
open FSharp.UMX
open MessagePack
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

module ToroidalMigrationTests =
    [<MessagePackObject>]
    type LegacyV5 = {
        [<Key(0)>] Version: int
        [<Key(1)>] Generation: int
        [<Key(2)>] TestsId: Guid
        [<Key(3)>] Pools: sorterPoolDto array
        [<Key(4)>] Lattice: sorterPoolLatticeDto option
    }
    [<MessagePackObject>]
    type LegacyV6 = {
        [<Key(0)>] Version: int
        [<Key(1)>] Generation: int
        [<Key(2)>] TestsId: Guid
        [<Key(3)>] Pools: sorterPoolDto array
        [<Key(4)>] Lattice: sorterPoolLatticeDto option
        [<Key(5)>] ObsoleteData: int array
    }
    let private guid name = GuidUtils.guidFromObjs [box name]
    let private options = ParallelOptions(MaxDegreeOfParallelism = 1)
    let private tests =
        Array.init 16 (fun mask -> sortableBoolArray.create(Array.init 4 (fun bit -> mask &&& (1 <<< bit) <> 0), 4<channelCount>))
        |> sortableBinaryTests.create (UMX.tag (guid "migration-tests")) 4<channelCount> |> sortableTests.Bools
    let private mutator =
        SorterEncodingMutator.getMsceModelMutator rngFactory.SmxFactory (UMX.tag true)
            (UMX.tag 0.0) (UMX.tag 1.0) (UMX.tag 0.0) (UMX.tag 0.0) mutatorVariant.V1 |> sorterModelMutator.allActive
    let private fixture lengths coordinates memberCount =
        let good = [|ce.create 0 1; ce.create 2 3; ce.create 0 2; ce.create 1 3; ce.create 1 2|] |> Array.map Ce.toIndex
        let pools: sorterPool array = coordinates |> Array.mapi (fun poolIndex _ ->
            let models = Array.init memberCount (fun memberIndex ->
                msce.create (UMX.tag (guid $"migration-model-{poolIndex}-{memberIndex}")) 4<channelCount> [||]
                    (if poolIndex = 0 then good else [|Ce.toIndex (ce.create 0 1)|])
                |> sorterEncodingModel.Msce |> sorterModel.allActive)
            let evaluations = StandardSgd.evaluateModels options tests 5<ceIndex> models
            let members: sorterPoolMember array = models |> Array.mapi (fun index model -> {
                Id = UMX.tag (guid $"migration-member-{poolIndex}-{index}"); Model = model; Evaluation = evaluations[index]
                Birthday = 0<generation>; Lifespan = 0<generation>; MutationIndex = 0<mutationIndex>; MutationMod = 0<mutationMod>; ParentId = None; History = SorterPoolHistory.empty })
            { Id = UMX.tag (guid $"migration-pool-{poolIndex}"); RawCeLength = 5<ceIndex>; Members = members; Genealogy = None })
        let positions = Array.map2 (fun (pool: sorterPool) point -> pool.Id, latticePoint.create point) pools coordinates |> Map.ofArray
        { Generation = 0<generation>; TestsId = SortableTests.getId tests; Pools = pools; Lattice = None }
        |> SorterPoolSet.withLattice lengths positions
    let private ring members = fixture [|4<latticeDistance>; 1<latticeDistance>|] [|for x in 0..3 -> [|UMX.tag x; 0<latticeDistance>|]|] members
    let private settings (source: sorterPoolSet) generations track = {
        PoolCount = UMX.tag source.Pools.Length; SortersPerPool = UMX.tag source.Pools[0].Members.Length
        InitialSorterModelCount = source.Pools |> Array.sumBy (fun pool -> pool.Members.Length) |> UMX.tag
        InitialSorterSelection = InitialSorterSelection.defaultValue; ParentSorterFraction = 1.0; ChildrenPerParent = 1<sorterCount>
        Generations = generations; MutationMod = 0<mutationMod>; AdjustCeLengthFrequency = 1000<adjustCeLengthFrequency>; SortedFractionForSizeCutoff = 1.0
        PrioritizeNewMutants = UMX.tag false; DistinctSorterHashes = distinctSorterHashes.None; Lifespan = 0<generation>; TrackGenealogy = track
        SelectionMeasure = sorterEvalMeasure.UnsortedCount (unsortedCountMeasure.create false) }
    let private run migration settings source =
        StandardSgd.runObservedMigratingPoolsWithSnapshots migration Set.empty ignore options settings mutator source tests
    let private restore value = value |> SorterPoolSetDto.fromDomain |> MessagePackSetup.serialize
                                     |> MessagePackSetup.deserialize<sorterPoolSetDto> |> SorterPoolSetDto.toDomain
    let private withoutHistory (value: sorterPoolSet) = { value with Pools = value.Pools |> Array.map SorterPoolGenealogy.clear }

    [<Fact>]
    let ``every toroidal mode scores incoming children and residents by destination X even with reversed pool order`` () =
        let baseGrid = ring 4
        // Every pool has one working five-CE sorter and one failing one-CE sorter.
        // The zero-rate mutator supplies a copy of each from the breeding pool.
        let pools =
            baseGrid.Pools |> Array.mapi (fun i pool ->
                { pool with Members = [| baseGrid.Pools[0].Members[i]; baseGrid.Pools[1].Members[i] |] })
        let source = { baseGrid with Pools = Array.rev pools }
        let config = settings source 1<generation> false
        let measures = { Left = sorterEvalMeasure.CeLength (ceLengthMeasure.create true false)
                         Right = sorterEvalMeasure.CeLength (ceLengthMeasure.create false false) }
        let modes = [toroidalMode.Standard { Interval = 1<generation>; Count = 1<sorterCount> }
                     toroidalMode.Scan { DwellTime = 1<generation> }
                     toroidalMode.Diffuse (UMX.tag 123)]
        for mode in modes do
            let run pair =
                StandardSgd.runToroidalWithSnapshots pair mode rngType.Smx false Set.empty ignore options config mutator source tests
            let result = run measures
            for pool in result.Pools do
                let x = source.Lattice.Value.Positions[pool.Id].Coords[0]
                Assert.Equal(2, pool.Members.Length)
                for m in pool.Members do
                    Assert.Equal(int x < 2, SorterEval.getIsSorted m.Evaluation)
            let same = PoolSelectionMeasures.uniform config.SelectionMeasure
            let expected =
                match mode with
                | toroidalMode.Standard migration -> StandardSgd.runObservedMigratingPoolsWithSnapshots migration Set.empty ignore options config mutator source tests
                | toroidalMode.Scan scan -> StandardSgd.runObservedScanningPoolsWithSnapshots scan Set.empty ignore options config mutator source tests
                | toroidalMode.Diffuse seed ->
                    StandardSgd.runObservedDiffusingPoolsWithSnapshots { RngType = rngType.Smx; GridDiffusionSeed = seed } Set.empty ignore options config mutator source tests
            Assert.Equal(expected, run same)

    [<Fact>]
    let ``an odd width places the center column in the right half`` () =
        let measures = { Left = SorterEvalMeasure.stageBiasedFilterUnsorted; Right = SorterEvalMeasure.stageBiased_UnsortedCount }
        let at = PoolSelectionMeasures.byPosition measures id 5
        let columns = [for x in 0..4 -> at (Some (latticePoint.create [|UMX.tag x; 0<latticeDistance>|]))]
        Assert.Equal<sorterEvalMeasure list>([measures.Left; measures.Left; measures.Right; measures.Right; measures.Right], columns)

    [<Fact>]
    let ``migration cannot reset a members lifespan and branch generation zero can choose a new limit`` () =
        let source = ring 1
        let migration = { Interval = 1<generation>; Count = 1<sorterCount> }
        let config = { settings source 3<generation> true with Lifespan = 2<generation> }
        let snapshots = ResizeArray<sorterPoolSet>()
        let final = StandardSgd.runObservedMigratingPoolsWithSnapshots migration Set.empty snapshots.Add options config mutator source tests
        let seed = source.Pools[0].Members[0].Id
        let members (s: sorterPoolSet) = s.Pools |> Array.collect _.Members
        Assert.True((members snapshots[1] |> Array.filter (fun m -> m.Id = seed)).Length > 1)
        Assert.All(members snapshots[2], fun m -> Assert.True(m.ParentId.IsSome))
        let checkpoint = restore snapshots[1]
        Assert.Equal(final, StandardSgd.resumeObservedMigratingWithSnapshots migration Set.empty ignore options config mutator checkpoint tests)
        let branch = run migration { config with Generations = 0<generation>; Lifespan = 5<generation> } checkpoint
        Assert.All(members branch, fun m ->
            Assert.Equal(5<generation>, m.Lifespan)
            Assert.Equal(0<generation>, m.Birthday)
            Assert.True(m.ParentId.IsNone))
        Assert.All(members checkpoint, fun m -> Assert.Equal(2<generation>, m.Lifespan))

    [<Theory>]
    [<InlineData(true)>]
    [<InlineData(false)>]
    let ``scan and diffuse replace residents on their last turn without dropping incoming children`` scan =
        let source = ring 1
        let config = { settings source 4<generation> false with Lifespan = 1<generation> }
        let frames = ResizeArray<sorterPoolSet>()
        let run =
            if scan then StandardSgd.runObservedScanningPoolsWithSnapshots { DwellTime = 1<generation> }
            else StandardSgd.runObservedDiffusingPoolsWithSnapshots { RngType = rngType.Smx; GridDiffusionSeed = 12<gridDiffusionSeed> }
        run Set.empty frames.Add options config mutator source tests |> ignore
        for i = 1 to 4 do
            for pool in frames[i].Pools do
                let m = Assert.Single pool.Members
                Assert.Equal(1<generation>, m.Lifespan)
                Assert.True(m.ParentId.IsSome)
                Assert.Equal(i - 1, int m.Birthday)

    [<Theory>]
    [<InlineData("None", false)>]
    [<InlineData("None", true)>]
    [<InlineData("Local", false)>]
    [<InlineData("Local", true)>]
    [<InlineData("Global", false)>]
    [<InlineData("Global", true)>]
    let ``parallel standard pools preserve every generation and resume with unequal cutoffs`` scope track =
        let original = ring 2
        let source = { original with Pools = original.Pools |> Array.mapi (fun index pool -> { pool with RawCeLength = UMX.tag (index + 2) }) }
        let before = restore source
        let configuration = { settings source 6<generation> track with
                                SortersPerPool = 4<sorterCount>; ChildrenPerParent = 3<sorterCount>
                                AdjustCeLengthFrequency = 2<adjustCeLengthFrequency>; DistinctSorterHashes = DistinctSorterHashes.fromString scope }
        let mutator = SorterEncodingMutator.getMsceModelMutator rngFactory.SmxFactory (UMX.tag true)
                        (UMX.tag 0.3) (UMX.tag 1.) (UMX.tag 0.) (UMX.tag 0.) mutatorVariant.V1 |> sorterModelMutator.allActive
        let migration = { Interval = 2<generation>; Count = 2<sorterCount> }
        let boundaries = set [0<generation>; 2<generation>; 4<generation>; 6<generation>]
        let evolve workers =
            let snapshots = ResizeArray<sorterPoolSet>()
            StandardSgd.runObservedMigratingPoolsWithSnapshots migration boundaries snapshots.Add
                (ParallelOptions(MaxDegreeOfParallelism = workers)) configuration mutator source tests |> ignore
            snapshots.ToArray()
        let expected = evolve 1
        for workers in [2; 8] do
            let actual = evolve workers
            Assert.Equal<sorterPoolSet>(expected, actual)
            for index = 0 to actual.Length - 1 do
                Assert.Equal<sgdPoolStatistics>(EvolutionReports.summarize configuration.SelectionMeasure expected[index],
                                                EvolutionReports.summarize configuration.SelectionMeasure actual[index])
            for generation in [2; 3] do
                let continued = StandardSgd.resumeObservedMigratingWithSnapshots migration boundaries ignore
                                    (ParallelOptions(MaxDegreeOfParallelism = workers)) configuration mutator (restore actual[generation]) tests
                Assert.Equal(Array.last expected, continued)
        Assert.Equal(before, source)

    [<Theory>]
    [<InlineData(0)>]
    [<InlineData(1)>]
    let ``standard pool phases hold one lease and publish after local and migration joins`` (migrationCount: int) =
        let source = ring 2
        let configuration = settings source 3<generation> false
        let migration = { Interval = 1<generation>; Count = UMX.tag migrationCount }
        let requests = ResizeArray<int>()
        let mutable active = false
        let mutable released = 0
        let budget = { new IEvaluationCpuBudget with
                        member _.Acquire(requested, token) =
                            token.ThrowIfCancellationRequested()
                            Assert.False(active, "Inner work must not acquire another CPU lease.")
                            active <- true
                            requests.Add requested
                            { new IEvaluationCpuLease with
                                member _.WorkerCount = 1 + requests.Count % 3
                                member _.Dispose() = active <- false; released <- released + 1 }
                        member _.Dispose() = () }
        let observe (snapshot: sorterPoolSet) =
            Assert.False active
            Assert.Equal(int snapshot.Generation * (if migrationCount > 0 then 2 else 1), released)
        let actual = StandardSgd.runObservedMigratingPoolsWithSnapshots migration Set.empty observe
                        (EvaluationScheduling.options 4 (Some budget) CancellationToken.None) configuration mutator source tests
        Assert.Equal(run migration configuration source, actual)
        Assert.All(requests, fun count -> Assert.Equal(4, count))

    [<Fact>]
    let ``standard retains inner parallelism when there are fewer pools than workers`` () =
        let source = ring 8
        let requests = ResizeArray<int>()
        let budget = { new IEvaluationCpuBudget with
                        member _.Acquire(requested, _) =
                            requests.Add requested
                            { new IEvaluationCpuLease with
                                member _.WorkerCount = requested
                                member _.Dispose() = () }
                        member _.Dispose() = () }
        let migration = { Interval = 1<generation>; Count = 0<sorterCount> }
        let configuration = settings source 1<generation> false
        let actual = StandardSgd.runObservedMigratingPoolsWithSnapshots migration Set.empty ignore
                        (EvaluationScheduling.options 8 (Some budget) CancellationToken.None) configuration mutator source tests
        Assert.Equal(run migration configuration source, actual)
        Assert.Contains(8, requests)

    [<Theory>]
    [<InlineData(1)>]
    [<InlineData(2)>]
    let ``cancelled standard local or migration phase releases its lease before publication`` cancelPhase =
        let source = ring 1
        use cancellation = new CancellationTokenSource()
        let mutable acquired, released = 0, 0
        let budget = { new IEvaluationCpuBudget with
                        member _.Acquire(_, _) =
                            acquired <- acquired + 1
                            if acquired = cancelPhase then cancellation.Cancel()
                            { new IEvaluationCpuLease with
                                member _.WorkerCount = 2
                                member _.Dispose() = released <- released + 1 }
                        member _.Dispose() = () }
        let snapshots = ResizeArray<sorterPoolSet>()
        Assert.ThrowsAny<OperationCanceledException>(fun () ->
            StandardSgd.runObservedMigratingPoolsWithSnapshots { Interval = 1<generation>; Count = 1<sorterCount> } Set.empty snapshots.Add
                (EvaluationScheduling.options 4 (Some budget) cancellation.Token) (settings source 1<generation> false) mutator source tests |> ignore) |> ignore
        Assert.Equal(cancelPhase, released)
        Assert.Equal(0<generation>, (Assert.Single snapshots).Generation)

    [<Fact>]
    let ``migration copies the best member only one edge including across the seam`` () =
        let source = ring 1
        let before = restore source
        let value = run { Interval = 1<generation>; Count = 1<sorterCount> } (settings source 1<generation> false) source
        let best = source.Pools[0].Members[0]
        for index in [0; 1; 3] do Assert.Equal(best.Id, value.Pools[index].Members[0].Id)
        Assert.NotEqual(best.Id, value.Pools[2].Members[0].Id)
        Assert.True(int (SorterEval.getUnsortedCount value.Pools[2].Members[0].Evaluation) > 0)
        Assert.Equal(best.Model, value.Pools[3].Members[0].Model)
        Assert.Equal(source.Lattice, value.Lattice)
        Assert.All(value.Pools, fun pool -> Assert.Single(pool.Members) |> ignore)
        Assert.Equal(before, source)
        Assert.Equal(value, restore value)

    [<Fact>]
    let ``migration count limits exports and source members are retained as candidates`` () =
        let source = ring 2
        let value = run { Interval = 1<generation>; Count = 1<sorterCount> } (settings source 1<generation> false) source
        let exported = source.Pools[0].Members |> Array.minBy _.Id
        Assert.Equal(2, value.Pools[0].Members.Length)
        let incoming = value.Pools[1].Members |> Array.filter (fun m -> source.Pools[0].Members |> Array.exists (fun original -> original.Id = m.Id))
        Assert.Equal(exported.Id, (Assert.Single incoming).Id)
        Assert.Equal(2, value.Pools[1].Members.Length)

    [<Theory>]
    [<InlineData(0, 0)>]
    [<InlineData(1, 0)>]
    [<InlineData(0, 1)>]
    [<InlineData(1, 2)>]
    let ``disabled or not yet scheduled migration matches local evolution`` count interval =
        let source = ring 1
        let configuration = settings source 1<generation> false
        let local = StandardSgd.runObservedPoolsWithSnapshots Set.empty ignore options configuration mutator source tests
        let migrated = run { Interval = interval; Count = count } configuration source
        Assert.Equal(local, migrated)

    [<Fact>]
    let ``neighbor index handles sparse sites diagonals and short axes`` () =
        let source = fixture [|4<latticeDistance>; 4<latticeDistance>|] [|[|0<latticeDistance>; 0<latticeDistance>|]; [|1<latticeDistance>; 0<latticeDistance>|]; [|3<latticeDistance>; 0<latticeDistance>|]; [|0<latticeDistance>; 3<latticeDistance>|]; [|3<latticeDistance>; 3<latticeDistance>|]; [|2<latticeDistance>; 0<latticeDistance>|]|] 1
        Assert.Equal<int>([|1; 2; 3|], ToroidalMigration.neighborIndices source |> Array.head |> Array.sort)
        let short = fixture [|1<latticeDistance>; 2<latticeDistance>|] [|[|0<latticeDistance>; 0<latticeDistance>|]; [|0<latticeDistance>; 1<latticeDistance>|]|] 2
        Assert.Equal<int>([|1|], (ToroidalMigration.neighborIndices short)[0])
        let value = run { Interval = 1<generation>; Count = 1<sorterCount> } (settings short 1<generation> false) short
        Assert.Equal(2, value.Pools[1].Members |> Array.map _.Id |> Array.distinct |> Array.length)
        let singleton = fixture [|1<latticeDistance>; 1<latticeDistance>|] [|[|0<latticeDistance>; 0<latticeDistance>|]|] 1
        Assert.Empty((ToroidalMigration.neighborIndices singleton)[0])

    [<Fact>]
    let ``migration uses the shared comparator limit after adjustment`` () =
        let source = fixture [|2<latticeDistance>; 1<latticeDistance>|] [|[|0<latticeDistance>; 0<latticeDistance>|]; [|1<latticeDistance>; 0<latticeDistance>|]|] 1
        let migrantId = UMX.tag<sorterPoolMemberId> (Guid "00000000-0000-0000-0000-000000000001")
        let pools = Array.copy source.Pools
        pools[0] <- { pools[0] with Members = [|{ pools[0].Members[0] with Id = migrantId }|] }
        pools[1] <- { pools[1] with RawCeLength = 0<ceIndex>;
                                   Members = [|{ pools[1].Members[0] with Id = UMX.tag (Guid "ffffffff-ffff-ffff-ffff-ffffffffffff") }|] }
        let source = { source with Pools = pools }
        let value = run { Interval = 1<generation>; Count = 1<sorterCount> } (settings source 1<generation> false) source
        let migrant = Assert.Single value.Pools[1].Members
        Assert.Equal(migrantId, migrant.Id)
        Assert.All(value.Pools, fun pool -> Assert.Equal(4<ceIndex>, pool.RawCeLength))
        Assert.True(SorterEval.getIsSorted migrant.Evaluation)
        Assert.Equal((StandardSgd.evaluateModels options tests 4<ceIndex> [|migrant.Model|])[0], migrant.Evaluation)

    [<Theory>]
    [<InlineData(false, 0)>]
    [<InlineData(true, 0)>]
    [<InlineData(false, 1)>]
    [<InlineData(true, 1)>]
    [<InlineData(false, 2)>]
    [<InlineData(true, 2)>]
    let ``standard mode resumes at temporary and permanent checkpoints with ancestry matching the migration schedule`` track interval =
        let source = ring 1
        let configuration = { settings source 4<generation> track with ParentSorterFraction = 0.0 }
        let migration = { Interval = interval; Count = 1<sorterCount> }
        let boundaries = set [0<generation>; 2<generation>; 4<generation>]
        let snapshots = ResizeArray<sorterPoolSet>()
        let final = StandardSgd.runObservedMigratingPoolsWithSnapshots migration boundaries snapshots.Add options configuration mutator source tests
        for generation in [1; 2; 3] do
            let checkpoint = restore snapshots[generation]
            let continued = StandardSgd.resumeObservedMigratingWithSnapshots migration boundaries ignore options configuration mutator checkpoint tests
            Assert.Equal(final, continued)
        let extendedSettings = { configuration with Generations = 6<generation> }
        let extendedBoundaries = set [0<generation>; 2<generation>; 4<generation>; 6<generation>]
        let extended = StandardSgd.resumeObservedMigratingWithSnapshots migration extendedBoundaries ignore options extendedSettings mutator (restore final) tests
        let uninterrupted = StandardSgd.runObservedMigratingPoolsWithSnapshots migration extendedBoundaries ignore options extendedSettings mutator source tests
        Assert.Equal(uninterrupted, extended)
        if track then
            let mutable crossesPool = false
            for generation in 1..4 do
                let current = restore snapshots[generation]
                let previous = restore snapshots[int current.Pools[0].Genealogy.Value.BaseGeneration]
                for poolIndex in 0..current.Pools.Length - 1 do
                    let pool = current.Pools[poolIndex]
                    Assert.Equal(2<genealogyVersion>, pool.Genealogy.Value.Version)
                    for memberValue in pool.Members do
                        let lineage = SorterPoolGenealogy.reconstructLineage mutator previous current poolIndex memberValue.Id
                        Assert.Equal(SorterModel.getId memberValue.Model, SorterModel.getId (Array.last lineage).Model)
                        if previous.Pools[poolIndex].Members |> Array.forall (fun m -> m.Id <> lineage[0].Id) then crossesPool <- true
            Assert.Equal(interval > 0<generation>, crossesPool)
            let untracked = StandardSgd.runObservedMigratingPoolsWithSnapshots migration boundaries ignore options { configuration with TrackGenealogy = false } mutator source tests
            Assert.Equal(withoutHistory final, untracked)

    [<Fact>]
    let ``migration occurs after exactly the configured number of completed generations`` () =
        let source = ring 1
        let snapshots = ResizeArray<sorterPoolSet>()
        StandardSgd.runObservedMigratingPoolsWithSnapshots { Interval = 2<generation>; Count = 1<sorterCount> } Set.empty snapshots.Add options
            (settings source 3<generation> false) mutator source tests |> ignore
        let best = source.Pools[0].Members[0].Id
        Assert.NotEqual(best, snapshots[1].Pools[1].Members[0].Id)
        Assert.Equal(best, snapshots[2].Pools[1].Members[0].Id)
        Assert.NotEqual(best, snapshots[3].Pools[2].Members[0].Id)

    [<Theory>]
    [<InlineData(-1, 1)>]
    [<InlineData(0, -1)>]
    [<InlineData(1, -1)>]
    let ``invalid migration parameters are rejected`` interval count =
        let source = ring 1
        Assert.Throws<ArgumentException>(fun () -> run { Interval = interval; Count = count } (settings source 1<generation> false) source |> ignore) |> ignore

    [<Fact>]
    let ``migration requires a lattice and consistent copied identities`` () =
        let source = ring 1
        let migration = { Interval = 1<generation>; Count = 1<sorterCount> }
        Assert.Throws<ArgumentException>(fun () -> run migration (settings source 1<generation> false) { source with Lattice = None } |> ignore) |> ignore
        let pools = Array.copy source.Pools
        pools[1] <- { pools[1] with Members = [|{ pools[0].Members[0] with MutationIndex = 7<mutationIndex> }|] }
        Assert.Throws<ArgumentException>(fun () -> run migration (settings source 1<generation> false) { source with Pools = pools } |> ignore) |> ignore

    [<Fact>]
    let ``duplicate incoming identities coalesce into one survivor`` () =
        let source = ring 1
        let value = run { Interval = 1<generation>; Count = 1<sorterCount> } (settings source 2<generation> false) source
        let best = source.Pools[0].Members[0].Id
        Assert.All(value.Pools, fun pool -> Assert.Equal(best, (Assert.Single pool.Members).Id))

    [<Fact>]
    let ``legacy v5 snapshots remain readable and resumable`` () =
        let source = ring 1
        let migration = { Interval = 1<generation>; Count = 1<sorterCount> }
        let first = run migration (settings source 1<generation> false) source
        let dto = SorterPoolSetDto.fromDomain first
        let legacy: LegacyV5 = { Version = 5; Generation = dto.Generation; TestsId = dto.TestsId; Pools = dto.Pools; Lattice = dto.Lattice }
        let restored = legacy |> MessagePackSetup.serialize |> MessagePackSetup.deserialize<sorterPoolSetDto> |> SorterPoolSetDto.toDomain
        Assert.Equal(first, restored)
        let continued = StandardSgd.resumeObservedMigratingWithSnapshots migration Set.empty ignore options (settings source 2<generation> false) mutator restored tests
        Assert.Equal(8, (SorterPoolSetDto.fromDomain continued).Version)
        Assert.Equal(run migration (settings source 2<generation> false) source, continued)

    [<Fact>]
    let ``legacy v6 snapshot fields are skipped and never written again`` () =
        let source = ring 1
        let value = run { Interval = 1<generation>; Count = 1<sorterCount> } (settings source 1<generation> true) source
        let dto = SorterPoolSetDto.fromDomain value
        let legacy: LegacyV6 = { Version = 6; Generation = dto.Generation; TestsId = dto.TestsId; Pools = dto.Pools; Lattice = dto.Lattice; ObsoleteData = [|1; 2; 3|] }
        let restored = legacy |> MessagePackSetup.serialize |> MessagePackSetup.deserialize<sorterPoolSetDto> |> SorterPoolSetDto.toDomain
        Assert.Equal(value, restored)
        let current = SorterPoolSetDto.fromDomain restored
        Assert.Equal(8, current.Version)
        let bytes = MessagePackSetup.serialize current
        let mutable reader = MessagePackReader(ReadOnlyMemory<byte>(bytes))
        Assert.Equal(5, reader.ReadArrayHeader())
