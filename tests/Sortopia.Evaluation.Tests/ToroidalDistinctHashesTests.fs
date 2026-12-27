namespace Sortopia.Evaluation.Tests

open System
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

module ToroidalDistinctHashesTests =
    let private options = ParallelOptions(MaxDegreeOfParallelism = 1)
    let private guid index = Guid(sprintf "00000000-0000-0000-0000-%012d" index)
    let private tests =
        Array.init 16 (fun mask -> sortableBoolArray.create(Array.init 4 (fun bit -> mask &&& (1 <<< bit) <> 0), 4<channelCount>))
        |> sortableBinaryTests.create (UMX.tag (guid 1000)) 4<channelCount> |> sortableTests.Bools
    let private mutator =
        SorterEncodingMutator.getMsceModelMutator rngFactory.SmxFactory (UMX.tag true)
            (UMX.tag 0.0) (UMX.tag 1.0) (UMX.tag 0.0) (UMX.tag 0.0) mutatorVariant.V1 |> sorterModelMutator.allActive
    let private source sequences =
        let pools: sorterPool array = sequences |> Array.mapi (fun index sequence ->
            let model = msce.create (UMX.tag (guid (100 + index))) 4<channelCount> [||] (sequence |> Array.map Ce.toIndex)
                        |> sorterEncodingModel.Msce |> sorterModel.allActive
            let memberValue: sorterPoolMember = {
                Id = UMX.tag (guid (if index = 1 then 1 else 10 + index)); Model = model
                Evaluation = (StandardSgd.evaluateModels options tests 10<ceIndex> [|model|])[0]
                Birthday = 0<generation>; Lifespan = 0<generation>; MutationIndex = 0<mutationIndex>; MutationMod = 0<mutationMod>; ParentId = None; History = SorterPoolHistory.empty }
            { Id = UMX.tag (guid (200 + index)); RawCeLength = 10<ceIndex>; Members = [|memberValue|]; Genealogy = None })
        let positions = pools |> Array.mapi (fun index pool -> pool.Id, latticePoint.create [|UMX.tag index; 0<latticeDistance>|]) |> Map.ofArray
        { Generation = 0<generation>; TestsId = SortableTests.getId tests; Pools = pools; Lattice = None }
        |> SorterPoolSet.withLattice [|UMX.tag pools.Length; 1<latticeDistance>|] positions
    let private duplicates () = source (Array.create 4 [|ce.create 0 1|])
    let private settings (value: sorterPoolSet) generations distinct track = {
        PoolCount = UMX.tag value.Pools.Length; SortersPerPool = 1<sorterCount>; InitialSorterModelCount = UMX.tag value.Pools.Length
        ParentSorterFraction = 0.0; ChildrenPerParent = 1<sorterCount>; InitialSorterSelection = InitialSorterSelection.defaultValue
        Generations = generations; MutationMod = 0<mutationMod>; AdjustCeLengthFrequency = 1000<adjustCeLengthFrequency>
        SortedFractionForSizeCutoff = 1.0; PrioritizeNewMutants = UMX.tag false; DistinctSorterHashes = (if distinct then distinctSorterHashes.Global else distinctSorterHashes.None)
        SelectionMeasure = sorterEvalMeasure.UnsortedCount (unsortedCountMeasure.create false); Lifespan = 0<generation>; TrackGenealogy = track }
    let private scan = { DwellTime = 2<generation> }
    let private migration = { Interval = 1<generation>; Count = 1<sorterCount> }
    let private run scanning boundaries observe configuration value =
        if scanning then StandardSgd.runObservedScanningPoolsWithSnapshots scan boundaries observe options configuration mutator value tests
        else StandardSgd.runObservedMigratingPoolsWithSnapshots migration boundaries observe options configuration mutator value tests
    let private resume scanning boundaries configuration value =
        if scanning then StandardSgd.resumeObservedScanningWithSnapshots scan boundaries ignore options configuration mutator value tests
        else StandardSgd.resumeObservedMigratingWithSnapshots migration boundaries ignore options configuration mutator value tests
    let private restore value = value |> SorterPoolSetDto.fromDomain |> MessagePackSetup.serialize
                                     |> MessagePackSetup.deserialize<sorterPoolSetDto> |> SorterPoolSetDto.toDomain
    let private assertDistinct (value: sorterPoolSet) =
        let hashes = value.Pools |> Array.collect _.Members |> Array.map (fun m -> SorterEval.getSequenceHash m.Evaluation)
        Assert.Equal(hashes.Length, (Array.distinct hashes).Length)
        SorterPoolSet.validate value |> ignore

    let private sorted = [|ce.create 0 1; ce.create 2 3; ce.create 0 2; ce.create 1 3; ce.create 1 2|]
    let private otherSorted = [|ce.create 0 2; ce.create 1 3; ce.create 0 1; ce.create 2 3; ce.create 1 2|]
    let private unsorted = [|ce.create 0 1|]
    let private fallbackSettings value =
        { settings value 2<generation> true false with
            ParentSorterFraction = 1.0
            SelectionMeasure = sorterEvalMeasure.CeLength (ceLengthMeasure.create true false) }

    let private delayed n = Array.append (Array.create n (ce.create 0 0)) sorted

    [<Fact>]
    let ``cutoff is the exact member percentile across unequal pools with ties failures and empty sites`` () =
        let original = source [|sorted; delayed 1; delayed 1; delayed 4; unsorted|]
        let pools = Array.copy original.Pools
        pools[0] <- { pools[0] with Members = [|for i in 0..2 -> pools[i].Members[0]|] }
        pools[1] <- { pools[1] with Members = [||] }
        pools[2] <- { pools[2] with Members = [||] }
        let population = { original with Pools = pools }
        for fraction, expected in [0.01,4; 0.25,4; 0.251,5; 0.75,5; 0.751,8; 1.0,8] do
            let adjusted = StandardSgd.adjustCeLength fraction population
            Assert.All(adjusted.Pools, fun pool -> Assert.Equal(expected, int pool.RawCeLength))
            Array.iter2 (fun (a: sorterPool) (b: sorterPool) -> Assert.Same(a.Members, b.Members)) pools adjusted.Pools
        Assert.All(pools, fun pool -> Assert.Equal(10<ceIndex>, pool.RawCeLength))
        let failures = source [|unsorted; unsorted|]
        Assert.Same(failures, StandardSgd.adjustCeLength 0.99 failures)

    [<Fact>]
    let ``histogram includes zero-use sorters and sparse high indices without allocating through the largest index`` () =
        let value = source [|sorted|]
        let prototype = value.Pools[0].Members[0]
        let members =
            [|-1; 65535; Int32.MaxValue; 65536|]
            |> Array.mapi (fun i index ->
                let evaluation =
                    sorterEvalV1.create (UMX.tag (guid (400+i))) SortableTestsSubsetId.Default 4<channelCount>
                        (UMX.tag 0) (UMX.tag i) (UMX.tag index) (UMX.tag 0) (UMX.tag 0)
                        (UMX.tag false) (UMX.tag 0) (UMX.tag 0) |> sorterEval.V1
                { prototype with Id = UMX.tag (guid (500+i)); Evaluation = evaluation })
        let population = { value with Pools = [|{ value.Pools[0] with Members = members }|] }
        for fraction, expected in [0.25,0; 0.5,65535; 0.75,65536; 1.0,Int32.MaxValue] do
            let adjusted = StandardSgd.adjustCeLength fraction population
            Assert.Equal(expected, int adjusted.Pools[0].RawCeLength)

    [<Theory>]
    [<InlineData("independent")>]
    [<InlineData("migration")>]
    [<InlineData("scan")>]
    [<InlineData("diffuse")>]
    let ``all modes adjust before breeding and retain successful long residents across checkpoint resume`` mode =
        // Idle CEs change the last-used index but not the sequence hash.
        // Give the long resident a distinct successful sequence as well.
        let long = Array.append (Array.create 4 (ce.create 0 0)) otherSorted
        let source = source [|sorted; unsorted; long; unsorted|]
        let population = if mode = "independent" then SorterPoolSet.withoutLattice source else source
        let diffuse = { RngType = rngType.Smx; GridDiffusionSeed = UMX.tag 42 }
        let stationary = { Interval = 0<generation>; Count = 1<sorterCount> }
        let start, resume =
            match mode with
            | "migration" -> StandardSgd.runObservedMigratingPoolsWithSnapshots stationary, StandardSgd.resumeObservedMigratingWithSnapshots stationary
            | "scan" -> StandardSgd.runObservedScanningPoolsWithSnapshots scan, StandardSgd.resumeObservedScanningWithSnapshots scan
            | "diffuse" -> StandardSgd.runObservedDiffusingPoolsWithSnapshots diffuse, StandardSgd.resumeObservedDiffusingWithSnapshots diffuse
            | _ -> StandardSgd.runObservedPoolsWithSnapshots, StandardSgd.resumeObservedWithSnapshots
        let config =
            { fallbackSettings population with
                SortedFractionForSizeCutoff = 0.5; TrackGenealogy = true
                AdjustCeLengthFrequency = 2<adjustCeLengthFrequency>; Generations = 4<generation> }
        let frames = ResizeArray<sorterPoolSet>()
        let boundaries = set [0<generation>; 2<generation>; 4<generation>]
        let final = start boundaries frames.Add options config mutator population tests
        Assert.All(frames[0].Pools, fun p -> Assert.Equal(10<ceIndex>, p.RawCeLength))
        Assert.All(frames[1].Pools, fun p -> Assert.Equal(4<ceIndex>, p.RawCeLength))
        let original = population.Pools[2].Members[0]
        let resident = Assert.Single(frames[1].Pools[2].Members)
        Assert.Equal(original.Id, resident.Id)
        Assert.Equal(original.Evaluation, resident.Evaluation)
        Assert.Equal(8<ceIndex>, SorterEval.getLastCeIndex resident.Evaluation)
        Assert.Equal(1<mutationIndex>, resident.MutationIndex)
        for frame in frames do
            assertDistinct frame
            let parallelOptions = ParallelOptions(MaxDegreeOfParallelism = 4)
            Assert.Equal(final, resume boundaries ignore parallelOptions config mutator (restore frame) tests)

    [<Theory>]
    [<InlineData("scan")>]
    [<InlineData("diffuse")>]
    [<InlineData("migration")>]
    let ``a rejected replacement restores the resident with its advanced cursor and ancestry`` mode =
        let checkpoint = { source [|sorted; unsorted|] with Generation = 1<generation> }
        let before = restore checkpoint
        let configuration = { fallbackSettings checkpoint with TrackGenealogy = true; Generations = 3<generation> }
        let evolve =
            match mode with
            | "migration" -> StandardSgd.resumeObservedMigratingWithSnapshots migration
            | "diffuse" ->
                let diffuse =
                    Seq.initInfinite (fun seed -> { RngType = rngType.Smx; GridDiffusionSeed = UMX.tag seed })
                    |> Seq.find (fun s -> fst (ToroidalDiffuse.direction s checkpoint.Generation) = 0)
                StandardSgd.resumeObservedDiffusingWithSnapshots diffuse
            | _ -> StandardSgd.resumeObservedScanningWithSnapshots scan
        let boundaries = set [1<generation>; 2<generation>; 3<generation>]
        let snapshots = ResizeArray<sorterPoolSet>()
        let final = evolve boundaries snapshots.Add options configuration mutator checkpoint tests
        let next = snapshots[1]
        assertDistinct next
        let resident = Assert.Single snapshots[0].Pools[1].Members
        Assert.Equal({ resident with MutationIndex = 1<mutationIndex> }, Assert.Single next.Pools[1].Members)
        Assert.Equal(checkpoint.Pools[0].Members[0].Id, (Assert.Single next.Pools[0].Members).Id)
        Assert.Equal(before, checkpoint)
        Assert.Equal(final, evolve boundaries ignore (ParallelOptions(MaxDegreeOfParallelism = 4)) configuration mutator (restore next) tests)
        // Local permits the two successful copies and never attempts fallback.
        let local = evolve boundaries ignore options { configuration with DistinctSorterHashes = distinctSorterHashes.Local; Generations = 2<generation> } mutator checkpoint tests
        Assert.True(SorterEval.getIsSorted (Assert.Single local.Pools[1].Members).Evaluation)

    [<Fact>]
    let ``fallback respects expiry and cannot claim a hash that survived elsewhere`` () =
        let value = source [|sorted; unsorted|]
        let pools = value.Pools |> Array.mapi (fun i p ->
            { p with Members = [| { p.Members[0] with Lifespan = 2<generation>; Birthday = if i = 0 then 1<generation> else 0<generation> } |] })
        let checkpoint = { value with Generation = 1<generation>; Pools = pools }
        let expired = resume true Set.empty { fallbackSettings checkpoint with Lifespan = 2<generation> } checkpoint
        Assert.Empty expired.Pools[1].Members
        Assert.Single expired.Pools[0].Members |> ignore
        // The middle resident loses to an incoming duplicate, but its own
        // child has already taken the last pool with the resident's hash.
        let middle = [|ce.create 0 1; ce.create 2 3; ce.create 0 2; ce.create 1 3|]
        let checkpoint = { source [|sorted; middle; unsorted|] with Generation = 1<generation> }
        let result = resume true Set.empty { settings checkpoint 2<generation> true false with ParentSorterFraction = 1.0 } checkpoint
        assertDistinct result
        Assert.Empty result.Pools[1].Members
        Assert.Equal(Some checkpoint.Pools[1].Members[0].Id, (Assert.Single result.Pools[2].Members).ParentId)

    [<Fact>]
    let ``competing fallback claims from an older checkpoint use the existing tie rules`` () =
        let value = source [|sorted; unsorted; otherSorted; unsorted|]
        let checkpoint = { value with Generation = 1<generation> }
        let configuration = fallbackSettings checkpoint
        let result = resume true Set.empty configuration checkpoint
        assertDistinct result
        Assert.Equal(value.Pools[1].Members[0].Id, (Assert.Single result.Pools[1].Members).Id)
        Assert.Empty result.Pools[3].Members
        let reversed = resume true Set.empty configuration { checkpoint with Pools = Array.rev checkpoint.Pools }
        Assert.Equal<sorterPool>(result.Pools, Array.rev reversed.Pools)

    [<Fact>]
    let ``fallback restores multiple vacancies but only from the admitted parent fraction`` () =
        let value = source [|sorted; unsorted|]
        let extra = source [|sorted; unsorted; otherSorted; [|ce.create 0 1; ce.create 2 3|]|]
        let pools = value.Pools |> Array.mapi (fun i p ->
            { p with Members = [|p.Members[0]; extra.Pools[i + 2].Members[0]|] })
        let checkpoint = { value with Generation = 1<generation>; Pools = pools }
        let configuration = { fallbackSettings checkpoint with SortersPerPool = 2<sorterCount> }
        let result = resume true Set.empty configuration checkpoint
        assertDistinct result
        let ids (pool: sorterPool) = pool.Members |> Array.map _.Id |> Set.ofArray
        Assert.True(ids pools[1] = ids result.Pools[1])
        Assert.All(result.Pools[1].Members, fun m -> Assert.Equal(1<mutationIndex>, m.MutationIndex))
        let limited = resume true Set.empty { configuration with ParentSorterFraction = 0.5 }
                          { checkpoint with Pools = [|value.Pools[0]; pools[1]|] }
        assertDistinct limited
        Assert.Equal(pools[1].Members[0].Id, (Assert.Single limited.Pools[1].Members).Id)

    [<Fact>]
    let ``fallback does not undo an explicit CE cutoff adjustment`` () =
        let longResident = Array.append (Array.create 5 (ce.create 0 0)) unsorted
        let value = source [|sorted; longResident|]
        let result = run true Set.empty ignore { fallbackSettings value with Generations = 1<generation> } value
        Assert.Equal(4<ceIndex>, result.Pools[1].RawCeLength)
        Assert.Empty result.Pools[1].Members

    [<Theory>]
    [<InlineData("independent")>]
    [<InlineData("migration")>]
    [<InlineData("scan")>]
    [<InlineData("diffuse")>]
    let ``all pool evolution modes honor every hash scope and replay empty pools`` mode =
        let value = duplicates ()
        let pools = value.Pools |> Array.mapi (fun index pool ->
            { pool with Members = [|pool.Members[0]; { pool.Members[0] with Id = UMX.tag (guid (500 + index)) }|] })
        let value = { value with Pools = pools }
        let value = if mode = "independent" then SorterPoolSet.withoutLattice value else value
        let diffuse = { RngType = rngType.Smx; GridDiffusionSeed = UMX.tag 42 }
        let boundaries = set [0<generation>; 2<generation>; 4<generation>]
        let start, resume =
            match mode with
            | "migration" -> StandardSgd.runObservedMigratingPoolsWithSnapshots migration, StandardSgd.resumeObservedMigratingWithSnapshots migration
            | "scan" -> StandardSgd.runObservedScanningPoolsWithSnapshots scan, StandardSgd.resumeObservedScanningWithSnapshots scan
            | "diffuse" -> StandardSgd.runObservedDiffusingPoolsWithSnapshots diffuse, StandardSgd.resumeObservedDiffusingWithSnapshots diffuse
            | _ -> StandardSgd.runObservedPoolsWithSnapshots, StandardSgd.resumeObservedWithSnapshots
        for scope in DistinctSorterHashes.all do
            let configuration = { settings value 4<generation> false true with
                                    DistinctSorterHashes = scope; SortersPerPool = 3<sorterCount>
                                    InitialSorterModelCount = 8<sorterCount>; ParentSorterFraction = 1.0; ChildrenPerParent = 2<sorterCount> }
            let snapshots = ResizeArray<sorterPoolSet>()
            let final = start boundaries snapshots.Add options configuration mutator value tests
            for current in snapshots do
                match scope with
                | distinctSorterHashes.Global ->
                    assertDistinct current
                    Assert.Single(current.Pools |> Array.collect _.Members) |> ignore
                | distinctSorterHashes.Local -> Assert.All(current.Pools, fun pool -> Assert.Equal((if current.Generation = 0<generation> then 2 else 1), pool.Members.Length))
                | distinctSorterHashes.None -> Assert.All(current.Pools, fun pool -> Assert.Equal((if current.Generation = 0<generation> then 2 else 3), pool.Members.Length))
                Assert.Equal(current, restore current)
                let summary = { TestsId = current.TestsId; Lattice = current.Lattice; Rows = EvolutionReports.summarize configuration.SelectionMeasure current }
                Assert.Equal(summary, summary |> SorterPoolSummarySetCodec.encode |> SorterPoolSummarySetCodec.decode)
                Assert.Equal(final, resume boundaries ignore options configuration mutator (restore current) tests)
            Assert.All(value.Pools, fun pool -> Assert.Equal(2, pool.Members.Length))

    [<Fact>]
    let ``model seeded evolution applies each scope without changing prepared seeds`` () =
        let value = duplicates ()
        let models = value.Pools |> Array.collect _.Members |> Array.map _.Model
        let models = sorterModelSet.create (UMX.tag (guid 2000)) models 10<ceLength>
        let configuration = { settings value 2<generation> false true with PoolCount = 2<sorterPoolCount>; SortersPerPool = 2<sorterCount>; ParentSorterFraction = 1.0 }
        let prepared = StandardSgd.prepareInitialPopulation options configuration models tests
        for scope in DistinctSorterHashes.all do
            let configuration = { configuration with DistinctSorterHashes = scope }
            let snapshots = ResizeArray<sorterPoolSet>()
            let final = StandardSgd.runObservedPreparedWithSnapshots Set.empty snapshots.Add options configuration mutator prepared tests
            for current in snapshots do
                Assert.Equal((match scope with distinctSorterHashes.None -> 4 | distinctSorterHashes.Local -> (if current.Generation = 0<generation> then 4 else 2) | distinctSorterHashes.Global -> 1),
                             current.Pools |> Array.sumBy (fun pool -> pool.Members.Length))
                Assert.Equal(final, StandardSgd.resumeObservedWithSnapshots Set.empty ignore options configuration mutator (restore current) tests)

    [<Theory>]
    [<InlineData(false)>]
    [<InlineData(true)>]
    let ``distinct seeds span the whole grid without changing positions or source`` scanning =
        let value = duplicates ()
        let before = restore value
        let configuration = settings value 0<generation> true true
        let result = run scanning Set.empty ignore configuration value
        assertDistinct result
        Assert.Single(result.Pools |> Array.collect _.Members) |> ignore
        Assert.Equal(value.Pools[1].Members[0].Id, (Assert.Single result.Pools[1].Members).Id)
        Assert.Empty result.Pools[0].Members
        Assert.Equal(value.Lattice, result.Lattice)
        Assert.Equal(before, value)
        Assert.Equal(result, restore result)
        let reordered = run scanning Set.empty ignore configuration { value with Pools = Array.rev value.Pools }
        Assert.Equal<sorterPool>(result.Pools, Array.rev reordered.Pools)
        let unrestricted = run scanning Set.empty ignore { configuration with DistinctSorterHashes = distinctSorterHashes.None } value
        Assert.Equal(4, unrestricted.Pools |> Array.sumBy (fun p -> p.Members.Length))

    [<Fact>]
    let ``local uniqueness permits equal hashes in different unmapped pools`` () =
        let value = duplicates () |> SorterPoolSet.withoutLattice
        let configuration = { settings value 1<generation> true false with DistinctSorterHashes = distinctSorterHashes.Local }
        let result = StandardSgd.runObservedPoolsWithSnapshots Set.empty ignore options configuration mutator value tests
        Assert.All(result.Pools, fun pool -> Assert.Single pool.Members |> ignore)
        let hashes = result.Pools |> Array.collect _.Members |> Array.map (fun m -> SorterEval.getSequenceHash m.Evaluation) |> Array.distinct
        Assert.Single hashes |> ignore

    [<Theory>]
    [<InlineData(false, false)>]
    [<InlineData(false, true)>]
    [<InlineData(true, false)>]
    [<InlineData(true, true)>]
    let ``empty pools refill and distinct populations resume with genealogy and summaries`` scanning track =
        let value = duplicates ()
        let configuration = settings value 6<generation> true track
        let boundaries = set [0<generation>; 2<generation>; 4<generation>; 6<generation>; 8<generation>]
        let snapshots = ResizeArray<sorterPoolSet>()
        let final = run scanning boundaries snapshots.Add configuration value
        Assert.Empty snapshots[0].Pools[if scanning then 2 else 0].Members
        Assert.Single snapshots[1].Pools[if scanning then 2 else 0].Members |> ignore
        for current in snapshots do
            assertDistinct current
            Assert.Equal(current, restore current)
            let summary = { TestsId = current.TestsId; Lattice = current.Lattice; Rows = EvolutionReports.summarize configuration.SelectionMeasure current }
            Assert.Equal(summary, summary |> SorterPoolSummarySetCodec.encode |> SorterPoolSummarySetCodec.decode)
            let emptyRows = summary.Rows |> Array.filter (fun row -> row.MemberCount = 0<sorterCount>)
            Assert.Equal(3, emptyRows.Length)
            for row in emptyRows do
                Assert.Empty row.SuccessfulLengthHistogram.Value
                Assert.Empty row.UnsuccessfulLengthHistogram.Value
                Assert.Equal(Sortopia.Reporting.reportValue.Missing, (EvolutionReports.row row)["MeanScore"])
        for generation in 1..5 do Assert.Equal(final, resume scanning boundaries configuration (restore snapshots[generation]))
        let extended = { configuration with Generations = 8<generation> }
        Assert.Equal(run scanning boundaries ignore extended value, resume scanning boundaries extended (restore final))
        if track then
            for generation in 1..6 do
                let current = snapshots[generation]
                let previous = snapshots[int current.Pools[0].Genealogy.Value.BaseGeneration]
                for poolIndex in 0..current.Pools.Length - 1 do
                    for memberValue in current.Pools[poolIndex].Members do
                        let lineage = SorterPoolGenealogy.reconstructLineage mutator previous current poolIndex memberValue.Id
                        Assert.Equal(SorterModel.getId memberValue.Model, SorterModel.getId (Array.last lineage).Model)

    [<Theory>]
    [<InlineData(false)>]
    [<InlineData(true)>]
    let ``new cross-pool duplicate hashes are removed after destination evaluation`` scanning =
        let value = source [|[|ce.create 0 1; ce.create 0 2|]; [|ce.create 0 1; ce.create 1 2|]; [|ce.create 0 1; ce.create 2 3|]|]
        assertDistinct value
        // Saved full evaluations differ, but every newly evaluated child is
        // truncated to the same first comparator by the receiving pool's cutoff.
        let checkpoint = { value with Generation = 1<generation>; Pools = value.Pools |> Array.map (fun p -> { p with RawCeLength = 0<ceIndex> }) }
        let result = resume scanning Set.empty (settings checkpoint 2<generation> true false) checkpoint
        assertDistinct result
        Assert.Single(result.Pools |> Array.collect _.Members) |> ignore

    [<Fact>]
    let ``enabling global uniqueness on an older checkpoint preserves its ancestry anchors`` () =
        let value = duplicates ()
        let boundaries = set [0<generation>; 2<generation>; 4<generation>]
        let older = ResizeArray<sorterPoolSet>()
        let checkpoint = run true boundaries older.Add (settings value 1<generation> false true) value |> restore
        let continued = ResizeArray<sorterPoolSet>()
        let configuration = settings value 3<generation> true true
        let final = StandardSgd.resumeObservedScanningWithSnapshots scan boundaries continued.Add options configuration mutator checkpoint tests
        // The input checkpoint remains the exact stored anchor; only subsequent
        // generations are newly selected under the global policy.
        Assert.Equal(checkpoint, continued[0])
        for current in continued |> Seq.skip 1 do
            assertDistinct current
            let previous = if current.Pools[0].Genealogy.Value.BaseGeneration = 0<generation> then older[0] else continued[1]
            for poolIndex in 0..current.Pools.Length - 1 do
                for memberValue in current.Pools[poolIndex].Members do
                    let lineage = SorterPoolGenealogy.reconstructLineage mutator previous current poolIndex memberValue.Id
                    Assert.Equal(SorterModel.getId memberValue.Model, SorterModel.getId (Array.last lineage).Model)
        Assert.Equal(final, resume true boundaries configuration (restore continued[1]))

    [<Fact>]
    let ``an entirely empty lattice can be summarized checkpointed and continued`` () =
        let value = duplicates ()
        let value = { value with Pools = value.Pools |> Array.map (fun pool -> { pool with Members = [||] }) }
        let configuration = settings value 2<generation> true true
        let result = run true Set.empty ignore configuration value
        Assert.All(result.Pools, fun pool -> Assert.Empty pool.Members)
        Assert.Equal(result, restore result)
        let summary = { TestsId = result.TestsId; Lattice = result.Lattice; Rows = EvolutionReports.summarize configuration.SelectionMeasure result }
        Assert.Equal(summary, summary |> SorterPoolSummarySetCodec.encode |> SorterPoolSummarySetCodec.decode)
