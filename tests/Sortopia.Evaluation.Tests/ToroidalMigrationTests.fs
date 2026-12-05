namespace Sortopia.Evaluation.Tests

open System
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
        SimpleSorterModelMutator.getMsceModelMutator rngFactory.SmxFactory (UMX.tag true)
            (UMX.tag 0.0) (UMX.tag 1.0) (UMX.tag 0.0) (UMX.tag 0.0) mutatorVariant.V1 |> sorterModelMutator.Simple
    let private fixture lengths coordinates memberCount =
        let good = [|ce.create 0 1; ce.create 2 3; ce.create 0 2; ce.create 1 3; ce.create 1 2|] |> Array.map Ce.toIndex
        let pools: sorterPool array = coordinates |> Array.mapi (fun poolIndex _ ->
            let models = Array.init memberCount (fun memberIndex ->
                msce.create (UMX.tag (guid $"migration-model-{poolIndex}-{memberIndex}")) 4<channelCount> [||]
                    (if poolIndex = 0 then good else [|Ce.toIndex (ce.create 0 1)|])
                |> simpleSorterModel.Msce |> sorterModel.Simple)
            let evaluations = StandardSgd.evaluateModels options tests 5<ceIndex> models
            let members: sorterPoolMember array = models |> Array.mapi (fun index model -> {
                Id = UMX.tag (guid $"migration-member-{poolIndex}-{index}"); Model = model; Evaluation = evaluations[index]
                Birthday = 0<generation>; MutationIndex = 0<mutationIndex>; MutationMod = 0<mutationMod>; ParentId = None; History = SorterPoolHistory.empty })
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
        PrioritizeNewMutants = UMX.tag false; DistinctSorterHashes = false; TrackGenealogy = track
        SelectionMeasure = sorterEvalMeasure.UnsortedCount (unsortedCountMeasure.create false) }
    let private run migration settings source =
        StandardSgd.runObservedMigratingPoolsWithSnapshots migration Set.empty ignore options settings mutator source tests
    let private restore value = value |> SorterPoolSetDto.fromDomain |> MessagePackSetup.serialize
                                     |> MessagePackSetup.deserialize<sorterPoolSetDto> |> SorterPoolSetDto.toDomain
    let private withoutHistory (value: sorterPoolSet) = { value with Pools = value.Pools |> Array.map SorterPoolGenealogy.clear }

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
    let ``incoming evaluations use the destination comparator limit`` () =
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
        Assert.True(int (SorterEval.getUnsortedCount migrant.Evaluation) > 0)
        Assert.Equal((StandardSgd.evaluateModels options tests 0<ceIndex> [|migrant.Model|])[0], migrant.Evaluation)

    [<Theory>]
    [<InlineData(false, 1)>]
    [<InlineData(true, 1)>]
    [<InlineData(false, 2)>]
    [<InlineData(true, 2)>]
    let ``migration resumes at temporary and permanent checkpoints with cross-pool ancestry`` track interval =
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
            Assert.True(crossesPool)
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
    [<InlineData(0, 1)>]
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
        Assert.Equal(7, (SorterPoolSetDto.fromDomain continued).Version)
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
        Assert.Equal(7, current.Version)
        let bytes = MessagePackSetup.serialize current
        let mutable reader = MessagePackReader(ReadOnlyMemory<byte>(bytes))
        Assert.Equal(5, reader.ReadArrayHeader())
