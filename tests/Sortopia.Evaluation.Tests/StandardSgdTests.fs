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
open Sortopia.Models.Sorting.Serialization
open Sortopia.Evaluation
open Sortopia.Evaluation.Sgd
open Sortopia.Evaluation.Serialization

module StandardSgdTests =
    let private guid name = GuidUtils.guidFromObjs [box name]
    let private prefix = [|ce.create 0 1; ce.create 2 3|]
    let private suffix = [|ce.create 0 2; ce.create 1 3; ce.create 1 2|]
    let private inputs (ces: ce array) =
        let arrays = Array.init 16 (fun mask ->
            let values = Array.init 4 (fun bit -> (mask &&& (1 <<< bit)) <> 0)
            for ce in ces do
                let low, high = int ce.LowChannel, int ce.HighChannel
                if values[low] && not values[high] then values[low] <- false; values[high] <- true
            sortableBoolArray.create(values, 4<channelCount>))
        sortableBinaryTests.create (UMX.tag (guid "sgd-tests")) 4<channelCount> arrays |> sortableTests.Bools
    let private models prefix suffix =
        let models = Array.init 4 (fun index ->
            msce.create (UMX.tag (guid (string index))) 4<channelCount> prefix (suffix |> Array.map Ce.toIndex)
            |> sorterEncodingModel.Msce |> sorterModel.allActive)
        sorterModelSet.create (UMX.tag (guid "sgd-models")) models (UMX.tag suffix.Length)
    let private settings = {
        PoolCount = 1<sorterPoolCount>; SortersPerPool = 4<sorterCount>; InitialSorterModelCount = 1 * 4<sorterCount>; ParentSorterFraction = 1.0; ChildrenPerParent = 1<sorterCount>
        Generations = 3<generation>; MutationMod = 0<mutationMod>; AdjustCeLengthFrequency = 2<adjustCeLengthFrequency>; SortedFractionForSizeCutoff = 0.99
        InitialSorterSelection = (initialSorterSelection.Random (rngType.Smx, 0))
        PrioritizeNewMutants = UMX.tag false; DistinctSorterHashes = distinctSorterHashes.None; Lifespan = 0<generation>; TrackGenealogy = true
        SelectionMeasure = SorterEvalMeasure.stageBiasedFilterUnsorted }
    let private mutator =
        SorterEncodingMutator.getMsceModelMutator (RngFactory.create rngType.Lcg) (UMX.tag true)
            (UMX.tag 0.0) (UMX.tag 1.0) (UMX.tag 0.0) (UMX.tag 0.0) mutatorVariant.V1 |> sorterModelMutator.allActive
    let private run settings models tests = StandardSgd.run (ParallelOptions(MaxDegreeOfParallelism = 1)) settings mutator models tests

    [<Theory>]
    [<InlineData(0)>]
    [<InlineData(1)>]
    [<InlineData(2)>]
    [<InlineData(3)>]
    let ``lifespan counts complete breeding turns for seeds and children and survives resume`` (limit: int) =
        // Equal scores favor residents until their last breeding turn.
        let configuration = { settings with Lifespan = UMX.tag limit; Generations = 6<generation> }
        let options = ParallelOptions(MaxDegreeOfParallelism = 1)
        let tests = inputs prefix
        let frames = ResizeArray<sorterPoolSet>()
        let result = StandardSgd.runObserved frames.Add options configuration mutator (models prefix suffix) tests
        for generation = 0 to 6 do
            let members = frames[generation].Pools[0].Members
            Assert.Equal(4, members.Length)
            let born = if limit = 0 then 0 else generation / limit * limit
            for m in members do
                Assert.Equal(limit, int m.Lifespan)
                Assert.Equal(born, if m.ParentId.IsNone then 0 else int m.Birthday + 1)
                if born > 0 then
                    Assert.True(frames[born-1].Pools[0].Members |> Array.exists (fun parent -> parent.Id = m.ParentId.Value))
        let checkpoint =
            frames[3] |> SorterPoolSetDto.fromDomain |> MessagePackSetup.serialize
            |> MessagePackSetup.deserialize<sorterPoolSetDto> |> SorterPoolSetDto.toDomain
        Assert.Equal(result, StandardSgd.resumeObserved ignore options configuration mutator checkpoint tests)
        Assert.Throws<ArgumentException>(fun () ->
            StandardSgd.resumeObserved ignore options { configuration with Lifespan = configuration.Lifespan + 1<generation> } mutator checkpoint tests |> ignore) |> ignore

    [<Fact>]
    let ``version seven members with no lifespan field still resume without a limit`` () =
        let source, tests = models prefix suffix, inputs prefix
        let checkpoint = run { settings with Generations = 1<generation> } source tests
        let dto = SorterPoolSetDto.fromDomain checkpoint
        // The old wire representation was a seven-element MessagePack array.
        let legacy (m: sorterPoolMemberDto) =
            (m.Id, m.Model, m.MutationIndex, m.MutationMod, m.Birthday, m.ParentId, m.Evaluation)
            |> MessagePackSetup.serialize |> MessagePackSetup.deserialize<sorterPoolMemberDto>
        let restored =
            { dto with Version = 7; Pools = dto.Pools |> Array.map (fun pool -> { pool with Members = Array.map legacy pool.Members }) }
            |> SorterPoolSetDto.toDomain
        Assert.Equal(checkpoint, restored)
        let resumed = StandardSgd.resumeObserved ignore (ParallelOptions()) settings mutator restored tests
        Assert.Equal(run settings source tests, resumed)

    [<Fact>]
    let ``negative lifespan is invalid and age limits precede duplicate filtering`` () =
        Assert.Throws<ArgumentException>(fun () -> StandardSgd.validateSettings { settings with Lifespan = -1<generation> }) |> ignore
        for scope in [distinctSorterHashes.Local; distinctSorterHashes.Global] do
            let configuration = { settings with Lifespan = 1<generation>; DistinctSorterHashes = scope }
            let result = run configuration (models prefix suffix) (inputs prefix)
            let survivor = Assert.Single result.Pools[0].Members
            Assert.True(survivor.ParentId.IsSome)
            Assert.Equal(result.Generation - 1<generation>, survivor.Birthday)

    [<Fact>]
    let ``selection matches oldest and score ordering across recovery ties and hash scopes`` () =
        // Independent reference policy: retain the original sort pipeline.
        let reference configuration (pool: sorterPool) =
            let eligible =
                if %(SorterEvalFunctions.getFilterUnsortedFlag configuration.SelectionMeasure) then
                    pool.Members |> Array.filter (fun m -> SorterEval.getIsSorted m.Evaluation && SorterEval.getLastCeIndex m.Evaluation <= pool.RawCeLength)
                else pool.Members
            let recovering = Array.isEmpty eligible
            let oldest = (if recovering then pool.Members else eligible) |> Array.sortBy (fun m -> m.Birthday, m.Id)
            let distinct =
                if configuration.DistinctSorterHashes = distinctSorterHashes.None then oldest
                else oldest |> Array.distinctBy (fun m -> SorterEval.getSequenceHash m.Evaluation)
            distinct |> Array.sortBy (fun m ->
                (if recovering then int (SorterEval.getUnsortedCount m.Evaluation) else 0),
                float (SorterEvalFunctions.getFunctionForMeasure configuration.SelectionMeasure m.Evaluation),
                (if %configuration.PrioritizeNewMutants then m.MutationIndex else -m.MutationIndex), m.Id)
            |> Array.truncate (int configuration.SortersPerPool)
        let allTests = inputs [||]
        let baseMembers =
            [| [|ce.create 0 0|]; [|ce.create 0 1|]; Array.append prefix suffix;
               Array.append [|ce.create 0 0|] (Array.append prefix suffix) |]
            |> Array.mapi (fun index ces ->
                let model = msce.create (UMX.tag (guid $"ordering-model-{index}")) 4<channelCount> [||] (Array.map Ce.toIndex ces)
                            |> sorterEncodingModel.Msce |> sorterModel.allActive
                { Id = UMX.tag (guid $"ordering-member-{index}"); Model = model
                  Evaluation = (StandardSgd.evaluateModels (ParallelOptions(MaxDegreeOfParallelism = 1)) allTests 20<ceIndex> [|model|])[0]
                  Birthday = 0<generation>; Lifespan = 0<generation>; MutationIndex = 0<mutationIndex>; MutationMod = 0<mutationMod>
                  ParentId = None; History = SorterPoolHistory.empty })
        let random = Random(3427)
        for iteration = 0 to 359 do
            let members = Array.init (1 + random.Next(48)) (fun position ->
                let original = baseMembers[random.Next(baseMembers.Length)]
                // Pool validation requires unique member IDs; birthdays, scores,
                // cursors and sequence hashes deliberately contain many ties.
                { original with Id = UMX.tag (guid $"tie-{iteration}-{position}")
                                Birthday = UMX.tag (random.Next(4)); MutationIndex = UMX.tag (random.Next(5)) })
            let pool: sorterPool = { Id = UMX.tag (guid "ordering-pool"); RawCeLength = UMX.tag (random.Next(9) - 1); Members = members; Genealogy = None }
            let before = Array.copy members
            let configuration = { settings with
                                    SortersPerPool = UMX.tag (1 + random.Next(16))
                                    SelectionMeasure = SorterEvalFunctions.fromCompactString
                                        (if iteration % 2 = 0 then "CeSt(stW=1.1, fUnsorted=true, fRefl=false, stcXW=0)"
                                         else "CeSt(stW=1.1, fUnsorted=false, fRefl=false, stcXW=0)")
                                    PrioritizeNewMutants = UMX.tag (iteration % 4 < 2)
                                    DistinctSorterHashes = [|distinctSorterHashes.None; distinctSorterHashes.Local; distinctSorterHashes.Global|][iteration % 3] }
            Assert.Equal<sorterPoolMember>(reference configuration pool, (StandardSgd.prune configuration pool).Members)
            Assert.Equal<sorterPoolMember>(before, pool.Members)

    [<Theory>]
    [<InlineData(true)>]
    [<InlineData(false)>]
    let ``lattice positions survive observed evolution resume and pool forks without changing results`` trackGenealogy =
        let tests = inputs prefix
        let configuration = { settings with PoolCount = 2<sorterPoolCount>; SortersPerPool = 2<sorterCount>; TrackGenealogy = trackGenealogy }
        let initial = run { configuration with Generations = 0<generation> } (models prefix suffix) tests
        let positions = initial.Pools |> Array.mapi (fun index pool -> pool.Id, latticePoint.create [|-5<latticeDistance>; UMX.tag index|]) |> Map.ofArray
        let mapped = SorterPoolSet.withLattice [|3<latticeDistance>; 5<latticeDistance>|] positions initial
        let options = ParallelOptions(MaxDegreeOfParallelism = 1)
        let snapshots = ResizeArray<sorterPoolSet>()
        let first = StandardSgd.resumeObservedWithSnapshots (set [0<generation>; 1<generation>]) snapshots.Add options { configuration with Generations = 1<generation> } mutator mapped tests
        let restored = first |> SorterPoolSetDto.fromDomain |> MessagePackSetup.serialize |> MessagePackSetup.deserialize<sorterPoolSetDto> |> SorterPoolSetDto.toDomain
        let final = StandardSgd.resumeObserved snapshots.Add options configuration mutator restored tests
        let expected = StandardSgd.resumeObserved ignore options configuration mutator initial tests
        let withoutMetadata (snapshot: sorterPoolSet) =
            { snapshot with Lattice = None; Pools = snapshot.Pools |> Array.map SorterPoolGenealogy.clear }
            |> SorterPoolSetDto.fromDomain |> MessagePackSetup.serialize
        Assert.Equal<byte>(withoutMetadata expected, withoutMetadata final)
        let fork = StandardSgd.runObservedPoolsWithSnapshots (set [0<generation>; 2<generation>]) snapshots.Add options configuration mutator final tests
        let plainFork = StandardSgd.runObservedPoolsWithSnapshots (set [0<generation>; 2<generation>]) ignore options configuration mutator (SorterPoolSet.withoutLattice final) tests
        Assert.Equal<byte>(withoutMetadata plainFork, withoutMetadata fork)
        for snapshot in snapshots do Assert.Equal(mapped.Lattice, snapshot.Lattice)
        Assert.Equal(mapped.Lattice, fork.Lattice)

    [<Fact>]
    let ``pool forks reject incompatible tests capacity and exhausted mutation cursors`` () =
        let tests = inputs prefix
        let initial = run { settings with Generations = 0<generation>; TrackGenealogy = false } (models prefix suffix) tests
        let options = ParallelOptions(MaxDegreeOfParallelism = 1)
        let fork configuration source tests = StandardSgd.runObservedPoolsWithSnapshots Set.empty ignore options configuration mutator source tests |> ignore
        let wrongTests = sortableBinaryTests.create (UMX.tag (guid "different-pool-tests")) 4<channelCount> [||] |> sortableTests.Bools
        Assert.Throws<ArgumentException>(fun () -> fork settings initial wrongTests) |> ignore
        Assert.Throws<ArgumentException>(fun () -> fork { settings with SortersPerPool = 1<sorterCount> } initial tests) |> ignore
        let exhaustedPools =
            initial.Pools |> Array.map (fun pool ->
                { pool with Members = pool.Members |> Array.map (fun memberValue -> { memberValue with MutationIndex = UMX.tag Int32.MaxValue }) })
        let exhausted = { initial with Pools = exhaustedPools }
        let error = Assert.Throws<ArgumentException>(fun () -> fork settings exhausted tests)
        Assert.Contains("mutation cursor", error.Message)
        let resumed = Assert.Throws<ArgumentException>(fun () -> StandardSgd.resumeObserved ignore options settings mutator exhausted tests |> ignore)
        Assert.Contains("mutation cursor", resumed.Message)

    let private samplingSource () =
        Array.init 40 (fun index ->
            msce.create (UMX.tag (guid ("sample-" + string index))) 4<channelCount> prefix (suffix |> Array.map Ce.toIndex)
            |> sorterEncodingModel.Msce |> sorterModel.allActive)
        |> fun models -> sorterModelSet.create (UMX.tag (guid "sampling-source")) models (UMX.tag suffix.Length)

    let private sampledIds (value: sorterPoolSet) =
        value.Pools |> Array.map (fun pool -> pool.Members |> Array.map (fun memberValue -> UMX.untag (SorterModel.getId memberValue.Model)))

    [<Theory>]
    [<InlineData(5, 5, 0.0, 0)>]
    [<InlineData(5, 5, 0.1, 0)>]
    [<InlineData(5, 5, 0.5, 2)>]
    [<InlineData(5, 5, 0.6, 3)>]
    [<InlineData(5, 5, 1.0, 5)>]
    [<InlineData(5, 3, 0.5, 2)>]
    [<InlineData(5, 1, 1.0, 1)>]
    let ``parent fraction limits unchanged parents using capacity and rounds down`` capacity initialCount fraction expectedParents =
        // All networks score equally. Existing parents win ties, so any admitted
        // parent survives and its identity exposes the candidate limit.
        let configuration = { settings with SortersPerPool = capacity; InitialSorterModelCount = initialCount
                                            ParentSorterFraction = fraction; Generations = 1<generation> }
        let snapshots = ResizeArray<sorterPoolSet>()
        let result = StandardSgd.runObserved snapshots.Add (ParallelOptions(MaxDegreeOfParallelism = 1))
                         configuration mutator (samplingSource ()) (inputs prefix)
        let initialIds = snapshots[0].Pools[0].Members |> Array.map _.Id |> Set.ofArray
        let parents = result.Pools[0].Members |> Array.filter (fun memberValue -> initialIds.Contains memberValue.Id)
        Assert.Equal(expectedParents, parents.Length)
        Assert.All(parents, fun parent -> Assert.Equal(1<mutationIndex>, parent.MutationIndex))
        Assert.Equal(min (int capacity) (int initialCount + expectedParents), result.Pools[0].Members.Length)

    [<Theory>]
    [<InlineData(-0.01)>]
    [<InlineData(1.01)>]
    [<InlineData(Double.NaN)>]
    [<InlineData(Double.PositiveInfinity)>]
    [<InlineData(Double.NegativeInfinity)>]
    let ``parent fraction rejects out of range and nonfinite values`` fraction =
        let error = Assert.Throws<ArgumentException>(fun () ->
            StandardSgd.validateSettings { settings with ParentSorterFraction = fraction })
        Assert.Contains("ParentSorterFraction", error.Message)

    [<Theory>]
    [<InlineData("LCG")>]
    [<InlineData("Net")>]
    [<InlineData("SplitMix64")>]
    let ``each selection RNG is reproducible and samples without replacement without evaluation`` rngName =
        let source = samplingSource ()
        let choose seed = InitialSorterSelection.select (initialSorterSelection.Random (RngType.fromString rngName, seed)) 12 source
                            (fun _ -> failwith "Random selection must not evaluate candidates.") |> fst |> Array.map SorterModel.getId
        let first = choose 7
        Assert.Equal<Guid<sorterModelId>>(first, choose 7)
        Assert.Equal(12, first |> Array.distinct |> Array.length)
        Assert.NotEqual<Guid<sorterModelId>>(first, choose 8)

    [<Theory>]
    [<InlineData(false)>]
    [<InlineData(true)>]
    let ``initial model count selects exactly that many seeds and distributes smaller populations round robin`` best =
        for count in [3; 4; 5; 8; 11; 12] do
            let fullSource = samplingSource ()
            let source = sorterModelSet.create fullSource.Id (fullSource.SorterModels |> Array.take (count + 1)) fullSource.RawCeLength
            let initial = { settings with Generations = 0<generation>; PoolCount = 3<sorterPoolCount>; InitialSorterModelCount = UMX.tag count
                                          InitialSorterSelection = if best then (initialSorterSelection.Best (SorterEvalMeasure.stageBiasedFilterUnsorted, false)) else (initialSorterSelection.Random (rngType.Smx, 0)) }
            let flat = run { initial with PoolCount = 1<sorterPoolCount>; SortersPerPool = UMX.tag count; ParentSorterFraction = 1.0 } source (inputs prefix)
                       |> sampledIds |> Array.exactlyOne
            let actual = run initial source (inputs prefix) |> sampledIds
            Assert.Equal(3, actual.Length)
            Assert.Equal(count, actual |> Array.concat |> Array.distinct |> Array.length)
            for poolIndex in 0 .. 2 do
                let expected =
                    if count = 12 then flat[poolIndex * 4 .. poolIndex * 4 + 3]
                    else [| for index in poolIndex .. 3 .. count - 1 -> flat[index] |]
                Assert.Equal<Guid>(expected, actual[poolIndex])
                Assert.InRange(actual[poolIndex].Length, 1, 4)

    [<Theory>]
    [<InlineData(false)>]
    [<InlineData(true)>]
    let ``smaller initial populations grow to capacity and resume from initial and grown snapshots`` best =
        let configuration = { settings with PoolCount = 2<sorterPoolCount>; InitialSorterModelCount = 3<sorterCount>; Generations = 2<generation>
                                            InitialSorterSelection = if best then (initialSorterSelection.Best (SorterEvalMeasure.stageBiasedFilterUnsorted, false)) else (initialSorterSelection.Random (rngType.Smx, 0)) }
        let source, tests = samplingSource (), inputs prefix
        let options = ParallelOptions(MaxDegreeOfParallelism = 2)
        let snapshots = ResizeArray<sorterPoolSet>()
        let serialize value = value |> SorterPoolSetDto.fromDomain |> MessagePackSetup.serialize
        let result = StandardSgd.runObserved snapshots.Add options configuration mutator source tests
        let sizes (snapshot: sorterPoolSet) = snapshot.Pools |> Array.map (fun pool -> pool.Members.Length)
        Assert.Equal<int>([|2; 1|], sizes snapshots[0])
        Assert.Equal<int>([|4; 2|], sizes snapshots[1])
        Assert.Equal<int>([|4; 4|], sizes result)
        for snapshot in snapshots |> Seq.take 2 do
            let restored = serialize snapshot |> MessagePackSetup.deserialize<sorterPoolSetDto> |> SorterPoolSetDto.toDomain
            let resumed = StandardSgd.resumeObserved ignore options configuration mutator restored tests
            Assert.Equal<byte>(serialize result, serialize resumed)
        let changed = { configuration with InitialSorterModelCount = 4<sorterCount> }
        Assert.Throws<ArgumentException>(fun () ->
            StandardSgd.resumeObserved ignore options changed mutator snapshots[0] tests |> ignore) |> ignore
        let prepared = StandardSgd.prepareInitialPopulation options configuration source tests
        Assert.Throws<ArgumentException>(fun () ->
            StandardSgd.runObservedPrepared ignore options changed mutator prepared tests |> ignore) |> ignore

    [<Theory>]
    [<InlineData(0)>]
    [<InlineData(2)>]
    [<InlineData(13)>]
    let ``initial count must fit between pool count and total capacity`` count =
        let error = Assert.Throws<ArgumentException>(fun () ->
            run { settings with PoolCount = 3<sorterPoolCount>; InitialSorterModelCount = count } (samplingSource ()) (inputs prefix) |> ignore)
        Assert.Contains("InitialSorterModelCount", error.Message)

    [<Fact>]
    let ``best selection only requires the requested number of eligible distinct seeds`` () =
        let initial = { settings with Generations = 0<generation>; InitialSorterModelCount = 1<sorterCount>
                                      InitialSorterSelection = (initialSorterSelection.Best (SorterEvalMeasure.stageBiasedFilterUnsorted, true)); DistinctSorterHashes = distinctSorterHashes.Local }
        let result = run initial (samplingSource ()) (inputs prefix)
        Assert.Single(result.Pools[0].Members) |> ignore

    [<Fact>]
    let ``initial pool sampling is stable without replacement and does not change the source`` () =
        let source = samplingSource ()
        let before = source |> SorterModelSetDto.fromDomain |> MessagePackSetup.serialize
        let sampled = run { settings with Generations = 0<generation>; PoolCount = 2<sorterPoolCount>; InitialSorterModelCount = 8<sorterCount> } source (inputs prefix)
        let ids = sampledIds sampled |> Array.concat
        let sourceIds = source.SorterModels |> Array.map (SorterModel.getId >> UMX.untag)
        // Fixed SplitMix64 / partial Fisher-Yates vector protects saved replay identities.
        Assert.Equal<Guid>([|33; 36; 4; 20; 22; 2; 14; 29|] |> Array.map (fun index -> sourceIds[index]), ids)
        Assert.Equal(8, ids |> Array.distinct |> Array.length)
        Assert.Equal<byte>(before, source |> SorterModelSetDto.fromDomain |> MessagePackSetup.serialize)
        let smaller = run { settings with Generations = 0<generation> } source (inputs prefix)
        Assert.Equal<Guid>((sampledIds smaller)[0], (sampledIds sampled)[0])

    [<Fact>]
    let ``initial pool seed is independent of mutation settings source insertion and workers`` () =
        let source = samplingSource ()
        let reversed = sorterModelSet.create source.Id (source.SorterModels |> Array.rev) source.RawCeLength
        let initial = { settings with Generations = 0<generation>; InitialSorterSelection = initialSorterSelection.Random (rngType.Smx, 7) }
        let expected = run initial source (inputs prefix)
        let otherMutator = SorterEncodingMutator.getMsceModelMutator (RngFactory.create rngType.Smx) (UMX.tag true)
                               (UMX.tag 0.1) (UMX.tag 0.8) (UMX.tag 0.1) (UMX.tag 0.1) mutatorVariant.V1 |> sorterModelMutator.allActive
        let actual = StandardSgd.run (ParallelOptions(MaxDegreeOfParallelism = 4)) { initial with MutationMod = 15<mutationMod> }
                         otherMutator reversed (inputs prefix)
        Assert.Equal<Guid>((sampledIds expected)[0], (sampledIds actual)[0])
        Assert.Equal(expected.Pools[0].Id, actual.Pools[0].Id)
        let samples = [|0..8|] |> Array.map (fun seed -> run { initial with InitialSorterSelection = initialSorterSelection.Random (rngType.Smx, seed) } source (inputs prefix))
        Assert.Equal(9, samples |> Array.map (fun value -> (sampledIds value)[0] |> Array.sort) |> Array.distinct |> Array.length)
        Assert.Equal(9, samples |> Array.map (fun value -> value.Pools[0].Id) |> Array.distinct |> Array.length)

    [<Fact>]
    let ``best selection ranks the full source independently of mutation settings`` () =
        let network = Array.append prefix suffix
        let arrays = [| [|ce.create 0 1|]; Array.append [|ce.create 0 3; ce.create 1 2|] network
                        network; network; [|ce.create 0 2; ce.create 1 3; ce.create 0 1; ce.create 2 3; ce.create 1 2|] |]
        let models = arrays |> Array.mapi (fun i ces ->
            msce.create (UMX.tag (Guid(sprintf "00000000-0000-0000-0000-%012d" (i+1)))) 4<channelCount> [||] (ces |> Array.map Ce.toIndex)
            |> sorterEncodingModel.Msce |> sorterModel.allActive)
        let source = sorterModelSet.create (UMX.tag (guid "ranked-source")) models 7<ceLength>
        let baseline = run { settings with Generations = 0<generation>; SortersPerPool = 5<sorterCount>; InitialSorterModelCount = 5<sorterCount>; ParentSorterFraction = 1.0 } source (inputs [||])
        let measure = SorterEvalFunctions.getFunctionForMeasure SorterEvalMeasure.stageBiasedFilterUnsorted
        let expected = baseline.Pools[0].Members |> Array.filter (fun m -> SorterEval.getIsSorted m.Evaluation)
                       |> Array.sortBy (fun m -> float (measure m.Evaluation), SorterModel.getId m.Model)
                       |> Array.distinctBy (fun m -> SorterEval.getSequenceHash m.Evaluation) |> Array.take 2
                       |> Array.map (fun m -> UMX.untag (SorterModel.getId m.Model))
        let best = { settings with Generations = 0<generation>; SortersPerPool = 2<sorterCount>; InitialSorterModelCount = 2<sorterCount>; ParentSorterFraction = 1.0;
                                  InitialSorterSelection = (initialSorterSelection.Best (SorterEvalMeasure.stageBiasedFilterUnsorted, true)); DistinctSorterHashes = distinctSorterHashes.Local }
        let first = run best source (inputs [||])
        let second = run { best with MutationMod = 15<mutationMod> } source (inputs [||])
        Assert.Equal<Guid>(expected, (sampledIds first)[0])
        Assert.Equal<Guid>(expected, (sampledIds second)[0])
        Assert.Equal(first.Pools[0].Id, second.Pools[0].Id)
        Assert.DoesNotContain(first.Pools[0].Members, fun m -> not (SorterEval.getIsSorted m.Evaluation))
        let options = ParallelOptions(MaxDegreeOfParallelism = 4)
        let prepared = StandardSgd.prepareInitialPopulation options best source (inputs [||])
        let replay = StandardSgd.runObservedPrepared ignore options { best with Generations = 2<generation> } mutator prepared (inputs [||])
        let direct = run { best with Generations = 2<generation> } source (inputs [||])
        let bytes value = value |> SorterPoolSetDto.fromDomain |> MessagePackSetup.serialize
        Assert.Equal<byte>(bytes direct, bytes replay)
        Assert.Throws<ArgumentException>(fun () -> StandardSgd.runObservedPrepared ignore options { best with SortersPerPool = 3<sorterCount> } mutator prepared (inputs [||]) |> ignore) |> ignore

    [<Fact>]
    let ``initial ranking filters and scores are independent of evolution and prepared seeds`` () =
        let make name ces =
            msce.create (UMX.tag (guid name)) 4<channelCount> [||] (ces |> Array.map Ce.toIndex)
            |> sorterEncodingModel.Msce |> sorterModel.allActive
        let short = make "short-unsorted-seed" [|ce.create 0 1|]
        let complete = make "complete-seed" (Array.append prefix suffix)
        let source = sorterModelSet.create (UMX.tag (guid "independent-measures")) [|short; complete|] 5<ceLength>
        let tests = inputs [||]
        let shortMeasure = SorterEvalFunctions.fromCompactString "CeLen(fUnsorted=false, fRefl=false)"
        let sortedMeasure = SorterEvalFunctions.fromCompactString "CeLen(fUnsorted=true, fRefl=false)"
        let correctnessMeasure = SorterEvalFunctions.fromCompactString "CeStUc(stW=0, ucW=100, fRefl=false)"
        let initial = { settings with Generations = 0<generation>; SortersPerPool = 1<sorterCount>; InitialSorterModelCount = 1<sorterCount>; ParentSorterFraction = 1.0
                                      InitialSorterSelection = initialSorterSelection.Best (shortMeasure, false); SelectionMeasure = sortedMeasure }
        let id value = (sampledIds value)[0] |> Array.exactlyOne
        let expected = run initial source tests
        Assert.Equal(UMX.untag (SorterModel.getId short), id expected)
        let options = ParallelOptions(MaxDegreeOfParallelism = 1)
        let prepared = StandardSgd.prepareInitialPopulation options initial source tests
        let otherEvolution = { initial with SelectionMeasure = correctnessMeasure }
        let reused = StandardSgd.runObservedPrepared ignore options otherEvolution mutator prepared tests
        Assert.Equal(id expected, id reused)
        Assert.Equal(expected.Pools[0].Id, reused.Pools[0].Id)
        for measure in [sortedMeasure; correctnessMeasure] do
            let differentInitial = { initial with InitialSorterSelection = initialSorterSelection.Best (measure, false); SelectionMeasure = shortMeasure }
            Assert.Equal(UMX.untag (SorterModel.getId complete), id (run differentInitial source tests))
            Assert.Throws<ArgumentException>(fun () ->
                StandardSgd.runObservedPrepared ignore options differentInitial mutator prepared tests |> ignore) |> ignore
        // Evolution's filtering/ranking still uses its own measure on the same candidates.
        let candidates = (run { initial with InitialSorterSelection = (initialSorterSelection.Random (rngType.Smx, 0));
                                            SortersPerPool = 2<sorterCount>; InitialSorterModelCount = 2<sorterCount>; ParentSorterFraction = 1.0 } source tests).Pools[0]
        let selected settings = (StandardSgd.prune settings candidates).Members |> Array.exactlyOne |> _.Model |> SorterModel.getId
        Assert.Equal(SorterModel.getId complete, selected initial)
        Assert.Equal(SorterModel.getId short, selected { initial with InitialSorterSelection = initialSorterSelection.Best (sortedMeasure, false); SelectionMeasure = shortMeasure })

    [<Fact>]
    let ``prepared seed selection is reusable across evolution scoring and hash scopes`` () =
        let source = samplingSource ()
        let tests = inputs prefix
        let initial = { settings with Generations = 0<generation> }
        let options = ParallelOptions(MaxDegreeOfParallelism = 1)
        let prepared = StandardSgd.prepareInitialPopulation options initial source tests
        let changed = { initial with DistinctSorterHashes = distinctSorterHashes.Local
                                     SelectionMeasure = SorterEvalFunctions.fromCompactString "CeLen(fUnsorted=false, fRefl=false)" }
        let expected = run initial source tests
        let actual = StandardSgd.runObservedPrepared ignore options changed mutator prepared tests
        Assert.Equal<Guid>((sampledIds expected)[0], (sampledIds actual)[0])
        Assert.Equal(expected.Pools[0].Id, actual.Pools[0].Id)
        Assert.Equal(expected, StandardSgd.runObservedPrepared ignore options initial mutator prepared tests)

    [<Fact>]
    let ``best selection refuses too few eligible distinct networks`` () =
        Assert.Throws<ArgumentException>(fun () ->
            run { settings with InitialSorterSelection = (initialSorterSelection.Best (SorterEvalMeasure.stageBiasedFilterUnsorted, true)); DistinctSorterHashes = distinctSorterHashes.Local }
                (samplingSource ()) (inputs prefix) |> ignore) |> ignore

    [<Theory>]
    [<InlineData(1)>]
    [<InlineData(2)>]
    [<InlineData(3)>]
    let ``SGD retains boundary networks when a shorter child ends empty-candidate recovery`` versionNumber =
        let version = [|sorterEvalType.V1; sorterEvalType.V2; sorterEvalType.V3|][versionNumber - 1]
        let network = Array.append prefix suffix
        let alternative = [|ce.create 0 2; ce.create 1 3; ce.create 0 1; ce.create 2 3; ce.create 1 2|]
        let memberFor name ces : sorterPoolMember =
            let id = guid name
            let model = msce.create (UMX.tag id) 4<channelCount> [||] (ces |> Array.map Ce.toIndex)
                        |> sorterEncodingModel.Msce |> sorterModel.allActive
            let evaluation =
                SorterSetEval.makeSorterEvals [|sorter.create (UMX.tag id) 4<channelCount> ces|]
                    (inputs [||]) version (UMX.tag false) |> Array.exactlyOne
            { Id = UMX.tag id; Model = model; Evaluation = evaluation
              MutationIndex = 0<mutationIndex>; MutationMod = 0<mutationMod>; Birthday = 0<generation>; Lifespan = 0<generation>; ParentId = None; History = SorterPoolHistory.empty }
        let boundaryA = memberFor "boundary-a" (Array.append [|ce.create 0 0|] network)
        let boundaryB = memberFor "boundary-b" (Array.append [|ce.create 1 1|] alternative)
        let shorter = memberFor "shorter" network
        let tooLong = memberFor "too-long" (Array.append [|ce.create 0 0; ce.create 1 1|] network)
        let unsorted = memberFor "unsorted" [|ce.create 0 1|]
        let pool: sorterPool = { Id = UMX.tag (guid "boundary-pool"); RawCeLength = 20<ceIndex>; Members = [|boundaryA; boundaryB|]; Genealogy = None }
        let limits = { settings with SortersPerPool = 2<sorterCount>; InitialSorterModelCount = int settings.PoolCount * 2<sorterCount>; ParentSorterFraction = 1.0; DistinctSorterHashes = distinctSorterHashes.Local }
        let population =
            { Generation = 0<generation>; TestsId = SortableTests.getId (inputs [||]); Lattice = None; Pools = [|pool|] }
        let adjusted = (StandardSgd.adjustCeLength 1.0 population).Pools[0]
        Assert.Equal(5<ceIndex>, adjusted.RawCeLength)
        Assert.NotEqual(SorterEval.getSequenceHash boundaryA.Evaluation, SorterEval.getSequenceHash boundaryB.Evaluation)
        Assert.All(adjusted.Members, fun m -> Assert.Equal(5, int (SorterEval.getLastCeIndex m.Evaluation)))
        Assert.Equal(4, int (SorterEval.getLastCeIndex shorter.Evaluation))
        Assert.Equal(6, int (SorterEval.getLastCeIndex tooLong.Evaluation))
        Assert.False(SorterEval.getIsSorted unsorted.Evaluation)
        // With no strictly shorter candidate, the old empty-candidate fallback
        // concealed the boundary error. A shorter child must not discard both parents.
        Assert.Equal(2, (StandardSgd.prune limits adjusted).Members.Length)
        let combined = { adjusted with Members = [|boundaryA; boundaryB; shorter; tooLong; unsorted|] }
        let selected = StandardSgd.prune limits combined
        Assert.Equal(2, selected.Members.Length)
        Assert.Contains(selected.Members, fun m -> int (SorterEval.getLastCeIndex m.Evaluation) = 5)
        Assert.All(selected.Members, fun m -> Assert.True(SorterEval.getIsSorted m.Evaluation))
        Assert.DoesNotContain(selected.Members, fun m -> m.Id = tooLong.Id || m.Id = unsorted.Id)
        Assert.Equal(2, selected.Members |> Array.distinctBy (fun m -> SorterEval.getSequenceHash m.Evaluation) |> Array.length)

    [<Fact>]
    let ``standard SGD preserves source models and prefix and advances retained mutation cursors`` () =
        let source = models prefix suffix
        let before = source |> SorterModelSetDto.fromDomain |> MessagePackSetup.serialize
        let result = run settings source (inputs prefix)
        Assert.Equal(3<generation>, result.Generation)
        Assert.Equal<byte>(before, source |> SorterModelSetDto.fromDomain |> MessagePackSetup.serialize)
        for m in result.Pools[0].Members do
            Assert.Equal(3<mutationIndex>, m.MutationIndex)
            Assert.True(SorterEval.getIsSorted m.Evaluation)
            // Fixed prefix CEs count but are not evaluated against the filtered inputs.
            Assert.Equal(5, int (SorterEval.getCeLength m.Evaluation))
            Assert.Equal(3, int (SorterEval.getStageLength m.Evaluation))
            Assert.True((match m.Evaluation with sorterEval.V1 _ -> true | _ -> false))
            let detail = StandardSgd.evaluateMemberDetails (ParallelOptions()) (inputs prefix) result 0 m.Id
            Assert.All(SorterEval.getCeUseArray detail |> Array.take prefix.Length, fun usage -> Assert.Equal(-1, usage.UseCount))
            Assert.Equal<ce>(prefix, SorterModel.getPrefix m.Model)

    [<Fact>]
    let ``replaying the same inputs produces the same complete population`` () =
        let source, tests = models prefix suffix, inputs prefix
        let first = run settings source tests |> SorterPoolSetDto.fromDomain |> MessagePackSetup.serialize
        let second = run settings source tests |> SorterPoolSetDto.fromDomain |> MessagePackSetup.serialize
        Assert.Equal<byte>(first, second)

    [<Fact>]
    let ``observing every generation preserves final bytes and snapshots retain their own state`` () =
        let source, tests = models prefix suffix, inputs prefix
        let expected = run settings source tests |> SorterPoolSetDto.fromDomain |> MessagePackSetup.serialize
        let snapshots = ResizeArray<sorterPoolSet * byte array>()
        let observe snapshot = snapshots.Add(snapshot, snapshot |> SorterPoolSetDto.fromDomain |> MessagePackSetup.serialize)
        let result = StandardSgd.runObserved observe (ParallelOptions(MaxDegreeOfParallelism = 2)) settings mutator source tests
        Assert.Equal<byte>(expected, result |> SorterPoolSetDto.fromDomain |> MessagePackSetup.serialize)
        Assert.Equal<int<generation>>([|0<generation>; 1<generation>; 2<generation>; 3<generation>|], snapshots |> Seq.map (fst >> _.Generation))
        Assert.Equal<byte>(expected, snd snapshots[snapshots.Count - 1])
        for snapshot, bytes in snapshots do
            Assert.Equal<byte>(bytes, snapshot |> SorterPoolSetDto.fromDomain |> MessagePackSetup.serialize)
        Assert.All((fst snapshots[0]).Pools[0].Members, fun m -> Assert.Equal(0<mutationIndex>, m.MutationIndex))

    [<Fact>]
    let ``worker budgets and prepared SIMD inputs preserve complete SGD populations`` () =
        let small = match inputs prefix with sortableTests.Bools value -> value | _ -> failwith "Expected Bools."
        let arrays = Array.init 70 (fun _ -> small.SortableBinaryArrays) |> Array.concat
        let bools = sortableBinaryTests.create small.Id small.ChannelCount arrays |> sortableTests.Bools
        let bits = SortableBitv512Tests.fromBoolArrays small.Id small.ChannelCount arrays |> sortableTests.Bitv512
        let source = models prefix suffix
        let serialize workers tests =
            StandardSgd.run (ParallelOptions(MaxDegreeOfParallelism = workers)) settings mutator source tests
            |> SorterPoolSetDto.fromDomain |> MessagePackSetup.serialize
        let expected = serialize 1 bools
        for workers in [2; 4; 8; 16] do
            Assert.Equal<byte>(expected, serialize workers bools)
            Assert.Equal<byte>(expected, serialize workers bits)

    [<Theory>]
    [<InlineData(false)>]
    [<InlineData(true)>]
    let ``partial batches preserve snapshots across workers and checkpoint resume`` best =
        let source = Array.init 267 (fun index ->
            msce.create (UMX.tag (guid ("batch-" + string index))) 4<channelCount> prefix (suffix |> Array.map Ce.toIndex)
            |> sorterEncodingModel.Msce |> sorterModel.allActive)
                     |> fun models -> sorterModelSet.create (UMX.tag (guid "batch-source")) models (UMX.tag suffix.Length)
        let configuration = { settings with PoolCount = 2<sorterPoolCount>; SortersPerPool = 129<sorterCount>; InitialSorterModelCount = 2 * 129<sorterCount>; ParentSorterFraction = 1.0
                                            ChildrenPerParent = 3<sorterCount>; Generations = 4<generation>
                                            InitialSorterSelection = if best then (initialSorterSelection.Best (SorterEvalMeasure.stageBiasedFilterUnsorted, false)) else (initialSorterSelection.Random (rngType.Smx, 0)) }
        let tests = inputs prefix
        let serialize value = value |> SorterPoolSetDto.fromDomain |> MessagePackSetup.serialize
        let expected = run configuration source tests |> serialize
        let snapshots = ResizeArray<sorterPoolSet * byte array>()
        let result = StandardSgd.runObserved (fun value -> snapshots.Add(value, serialize value))
                         (ParallelOptions(MaxDegreeOfParallelism = 4)) configuration mutator source tests
        Assert.Equal<byte>(expected, serialize result)
        Assert.Equal(5, snapshots.Count)
        for snapshot, bytes in snapshots do
            Assert.Equal<byte>(bytes, serialize snapshot)
            Assert.All(snapshot.Pools, fun pool -> Assert.Equal(129, pool.Members.Length))
        let restored = snd snapshots[2] |> MessagePackSetup.deserialize<sorterPoolSetDto> |> SorterPoolSetDto.toDomain
        let resumed = StandardSgd.resumeObserved ignore (ParallelOptions(MaxDegreeOfParallelism = 2)) configuration mutator restored tests
        Assert.Equal<byte>(expected, serialize resumed)

    [<Fact>]
    let ``SGD final state round trips all models evaluations and mutation cursors`` () =
        let value = run { settings with ParentSorterFraction = 0.0 } (models prefix suffix) (inputs prefix)
        let dto = SorterPoolSetDto.fromDomain value
        Assert.Equal(8, dto.Version)
        for pool, savedPool in Array.zip value.Pools dto.Pools do
            Assert.Equal(%pool.Id, savedPool.Id)
            for memberValue, savedMember in Array.zip pool.Members savedPool.Members do
                Assert.Equal(%memberValue.Id, savedMember.Id)
                Assert.True(memberValue.ParentId.IsSome)
                Assert.Equal(memberValue.ParentId |> Option.map UMX.untag, savedMember.ParentId)
        let bytes = MessagePackSetup.serialize dto
        let restored = bytes |> MessagePackSetup.deserialize<sorterPoolSetDto> |> SorterPoolSetDto.toDomain
        Assert.Equal(value, restored)
        Assert.Equal<byte>(bytes, restored |> SorterPoolSetDto.fromDomain |> MessagePackSetup.serialize)
        Assert.Throws<ArgumentException>(fun () -> { dto with Version = 1 } |> SorterPoolSetDto.toDomain |> ignore) |> ignore
        Assert.Throws<ArgumentException>(fun () -> { restored with Generation = -1<generation> } |> SorterPoolSet.validate |> ignore) |> ignore

    [<Fact>]
    let ``strict pruning recovers rather than losing an all-unsorted pool`` () =
        let bad = models [||] [|ce.create 0 1|]
        let result = run settings bad (inputs [||])
        Assert.NotEmpty(result.Pools[0].Members)
        Assert.All(result.Pools[0].Members, fun m -> Assert.False(SorterEval.getIsSorted m.Evaluation))

    [<Fact>]
    let ``duplicate suppression keeps a live representative and multiple pools remain independent`` () =
        let result = run { settings with PoolCount = 2<sorterPoolCount>; SortersPerPool = 2<sorterCount>; InitialSorterModelCount = 2 * 2<sorterCount>; ParentSorterFraction = 1.0; DistinctSorterHashes = distinctSorterHashes.Local }
                         (models prefix suffix) (inputs prefix)
        Assert.Equal(2, result.Pools.Length)
        Assert.All(result.Pools, fun pool -> Assert.Single(pool.Members) |> ignore)
        Assert.NotEqual(result.Pools[0].Id, result.Pools[1].Id)

    [<Fact>]
    let ``generation zero evaluates the seed and does not mutate it`` () =
        let source = models prefix suffix
        let result = run { settings with Generations = 0<generation> } source (inputs prefix)
        Assert.Equal(0<generation>, result.Generation)
        Assert.All(result.Pools[0].Members, fun m -> Assert.Equal(0<mutationIndex>, m.MutationIndex); Assert.True(m.ParentId.IsNone))
        Assert.Equal<Guid>(source.SorterModels |> Array.map (SorterModel.getId >> UMX.untag) |> Array.sort, result.Pools[0].Members |> Array.map (fun m -> UMX.untag (SorterModel.getId m.Model)) |> Array.sort)

    [<Fact>]
    let ``insufficient seeds and invalid settings fail before evolution`` () =
        let source = models prefix suffix
        Assert.Throws<ArgumentException>(fun () -> run { settings with SortersPerPool = 5<sorterCount>; InitialSorterModelCount = 5<sorterCount> } source (inputs prefix) |> ignore) |> ignore
        Assert.Throws<ArgumentException>(fun () -> run { settings with AdjustCeLengthFrequency = 0<adjustCeLengthFrequency> } source (inputs prefix) |> ignore) |> ignore
        Assert.Throws<ArgumentException>(fun () -> run { settings with SortedFractionForSizeCutoff = Double.NaN } source (inputs prefix) |> ignore) |> ignore
        Assert.Throws<ArgumentException>(fun () -> run { settings with InitialSorterSelection = initialSorterSelection.Random (rngType.Smx, -1) } source (inputs prefix) |> ignore) |> ignore

    [<Theory>]
    [<InlineData(false)>]
    [<InlineData(true)>]
    let ``SGD skips each model prefix without coupling filtered tests to model metadata`` best =
        let filter = [|ce.create 1 2; ce.create 0 1|]
        let tests = inputs filter
        let modelPrefixes = [|filter; [|ce.create 0 1|]; [||]|]
        let source =
            modelPrefixes |> Array.mapi (fun index prefix ->
                msce.create (UMX.tag (guid ("independent-prefix-" + string index))) 4<channelCount> prefix [|Ce.toIndex (ce.create 0 0)|]
                |> sorterEncodingModel.Msce |> sorterModel.allActive)
            |> fun models -> sorterModelSet.create (UMX.tag (guid "independent-prefixes")) models 1<ceLength>
        let configuration = { settings with Generations = 1<generation>; SortersPerPool = 3<sorterCount>; InitialSorterModelCount = 3<sorterCount>; ParentSorterFraction = 1.0
                                            InitialSorterSelection = if best then (initialSorterSelection.Best (SorterEvalMeasure.stageBiased_UnsortedCount, false)) else (initialSorterSelection.Random (rngType.Smx, 0))
                                            SelectionMeasure = SorterEvalMeasure.stageBiased_UnsortedCount }
        let snapshots = ResizeArray<sorterPoolSet>()
        StandardSgd.runObserved snapshots.Add (ParallelOptions(MaxDegreeOfParallelism = 2)) configuration mutator source tests |> ignore
        Assert.Equal(2, snapshots.Count)
        Assert.Equal(3, snapshots[0].Pools[0].Members.Length)
        for snapshot in snapshots do
            for memberValue in snapshot.Pools[0].Members do
                let sorter = SorterModel.makeSorter memberValue.Model None
                let prefixLength = (SorterModel.getPrefix memberValue.Model).Length
                let suffix = Sortopia.Sorting.Networks.sorter.create sorter.SorterId sorter.ChannelCount (sorter.Ces |> Array.skip prefixLength)
                let expected = SorterSetEval.makeSorterEvals [|suffix|] tests sorterEvalType.V2 (UMX.tag false) |> Array.exactlyOne
                Assert.Equal(SorterEval.getUnsortedCount expected, SorterEval.getUnsortedCount memberValue.Evaluation)
                let retained = SorterEval.withModelPrefix memberValue.Model expected
                Assert.Equal(SorterEval.toV1 retained, memberValue.Evaluation)
                let detail = StandardSgd.evaluateMemberDetails (ParallelOptions()) tests snapshot 0 memberValue.Id
                Assert.Equal<ceUse>(SorterEval.getCeUseArray retained, SorterEval.getCeUseArray detail)
                Assert.All(SorterEval.getCeUseArray detail |> Array.take prefixLength,
                    fun usage -> Assert.Equal(-1, usage.UseCount))
                Assert.All(SorterEval.getCeUseArray detail |> Array.skip prefixLength,
                    fun useCount -> Assert.True(useCount.UseCount > 0))

    [<Theory>]
    [<InlineData(false)>]
    [<InlineData(true)>]
    let ``model evaluation marks the skipped prefix and preserves suffix usage indices and pruning`` simd =
        let binary = match inputs prefix with sortableTests.Bools value -> value | _ -> failwith "Expected Bools."
        let tests =
            if simd then SortableBitv512Tests.fromBoolArrays binary.Id binary.ChannelCount binary.SortableBinaryArrays |> sortableTests.Bitv512
            else sortableTests.Bools binary
        let source = models prefix (Array.append suffix [|ce.create 0 1|])
        let model = source.SorterModels[0]
        let options = ParallelOptions(MaxDegreeOfParallelism = 2)
        for version in [sorterEvalType.V1; sorterEvalType.V2; sorterEvalType.V3] do
            let evaluation = SorterSetEval.makeSorterModelEvalsWithOptions options [|model|] (Some 4<ceLength>) tests version (UMX.tag true) |> Array.exactlyOne
            Assert.Equal(0, int (SorterEval.getUnsortedCount evaluation))
            Assert.Equal(5, int (SorterEval.getCeLength evaluation))
            Assert.Equal(3, int (SorterEval.getStageLength evaluation))
            Assert.Equal(4, int (SorterEval.getLastCeIndex evaluation))
            if version <> sorterEvalType.V1 then
                let usage = SorterEval.getCeUseArray evaluation
                Assert.Equal<int>([|0;1;2;3;4|], usage |> Array.map (fun value -> int value.CeIndex))
                Assert.All(usage |> Array.take 2, fun value -> Assert.Equal(-1, value.UseCount))
                Assert.All(usage |> Array.skip 2, fun value -> Assert.True(value.UseCount > 0))
                Assert.Throws<ArgumentException>(fun () -> SorterEval.withModelPrefix model evaluation |> ignore) |> ignore
        // A suffix limit never truncates the fixed prefix, even with no active suffix.
        let prefixOnly = SorterSetEval.makeSorterModelEvalsWithOptions options [|model|] (Some 0<ceLength>) tests sorterEvalType.V2 (UMX.tag false) |> Array.exactlyOne
        Assert.Equal(2, int (SorterEval.getCeLength prefixOnly))
        Assert.Equal(1, int (SorterEval.getStageLength prefixOnly))

    [<Fact>]
    let ``cancelled evolution never publishes a final population`` () =
        let options = ParallelOptions(CancellationToken = CancellationToken(true))
        Assert.Throws<OperationCanceledException>(fun () -> StandardSgd.run options settings mutator (models prefix suffix) (inputs prefix) |> ignore) |> ignore

    [<Theory>]
    [<InlineData(false)>]
    [<InlineData(true)>]
    let ``retained parent reuse matches reevaluation for unchanged shortened and extended cutoffs`` simd =
        let options = ParallelOptions(MaxDegreeOfParallelism = 2)
        for pfx in [|[||]; prefix|] do
            let binary = match inputs pfx with sortableTests.Bools value -> value | _ -> failwith "Bools expected."
            let rows = Array.init 1031 (fun index -> binary.SortableBinaryArrays[index % 16])
            let binary = sortableBinaryTests.create binary.Id binary.ChannelCount rows
            let tests = if simd then SortableBitv512Tests.fromBoolArrays binary.Id binary.ChannelCount rows |> sortableTests.Bitv512 else sortableTests.Bools binary
            let network = Array.concat [|prefix; suffix; prefix; suffix|]
            let model = (models pfx network).SorterModels[0]
            let evaluate tests (limit: int) =
                SorterSetEval.makeSorterModelEvalsWithOptions options [|model|] (Some (UMX.tag limit)) tests sorterEvalType.V1 (UMX.tag false)
                |> Array.exactlyOne
            // Changed sequences must be reevaluated, including an unsorted
            // extension and removal of a used comparator.
            for oldLimit, rawLimit in [0,0; 1,1; 1,8; 8,1; 8,8; 8,5; 5,8] do
                for partial in [false; true] do
                    let saved =
                        if partial then
                            // This subset is already sorted even where the full set is not.
                            let subset = sortableBinaryTests.create binary.Id binary.ChannelCount [|rows[0]|] |> sortableTests.Bools
                            evaluate subset oldLimit |> SorterEval.withSortableTestsSubsetId (UMX.tag "previous-subset")
                        else evaluate tests oldLimit
                    let parent : sorterPoolMember =
                        { Id = UMX.tag (guid "reuse-parent"); Model = model; Evaluation = saved
                          MutationIndex = 0<mutationIndex>; MutationMod = 0<mutationMod>; Birthday = 0<generation>; Lifespan = 0<generation>; ParentId = None; History = SorterPoolHistory.empty }
                    let snapshot: sorterPoolSet =
                        { Generation = 1<generation>; TestsId = SortableTests.getId tests; Lattice = None
                          Pools = [|{ Id = UMX.tag (guid "reuse-pool"); RawCeLength = UMX.tag rawLimit; Members = [|parent|]; Genealogy = None }|] }
                    let configuration = { settings with Generations = 2<generation>; SortersPerPool = 1<sorterCount>; InitialSorterModelCount = 1<sorterCount>; ParentSorterFraction = 1.0
                                                        AdjustCeLengthFrequency = 1<adjustCeLengthFrequency>; DistinctSorterHashes = distinctSorterHashes.Local
                                                        SelectionMeasure = SorterEvalMeasure.stageBiased_UnsortedCount }
                    // A subset result must not set the population boundary.
                    let raw =
                        if not partial && SorterEval.getIsSorted saved then max 0 (int (SorterEval.getLastCeIndex saved))
                        else rawLimit
                    let expected = evaluate tests (max (raw + 1) (int (float raw * 1.1)))
                    let actual = StandardSgd.resumeObserved ignore options configuration mutator snapshot tests
                    Assert.Equal(raw, int actual.Pools[0].RawCeLength)
                    let retained = Assert.Single(actual.Pools[0].Members)
                    Assert.Equal(parent.Id, retained.Id)
                    Assert.Equal(expected, retained.Evaluation)
                    Assert.Equal(saved, snapshot.Pools[0].Members[0].Evaluation)

    [<Theory>]
    [<InlineData(false)>]
    [<InlineData(true)>]
    let ``compact model evaluations preserve all detailed metrics at each cutoff`` simd =
        let small = match inputs prefix with sortableTests.Bools value -> value | _ -> failwith "Bools expected."
        let rows = Array.init 1031 (fun index -> small.SortableBinaryArrays[index % 16])
        let binary = sortableBinaryTests.create small.Id small.ChannelCount rows
        let tests = if simd then SortableBitv512Tests.fromBoolArrays binary.Id binary.ChannelCount rows |> sortableTests.Bitv512 else sortableTests.Bools binary
        let options = ParallelOptions(MaxDegreeOfParallelism = 3)
        for pfx in [|[||]; prefix|] do
            let source = (models pfx (Array.append suffix suffix)).SorterModels
            for cutoff in [0; 1; 2; 3; 4; 6; 9] do
                let eval kind = SorterSetEval.makeSorterModelEvalsWithOptions options source (Some (UMX.tag cutoff)) tests kind (UMX.tag false)
                let detailed = eval sorterEvalType.V2 |> Array.map SorterEval.toV1
                Assert.Equal<sorterEval>(detailed, eval sorterEvalType.V1)

    [<Theory>]
    [<InlineData(false)>]
    [<InlineData(true)>]
    let ``legacy checkpoints compact and selected detail replays independent of current pool cutoff`` hasPrefix =
        let pfx = if hasPrefix then prefix else [||]
        let tests = inputs pfx
        let model = (models pfx (Array.append suffix suffix)).SorterModels[0]
        let options = ParallelOptions(MaxDegreeOfParallelism = 2)
        for cutoff in [0; 1; 3; 6] do
            let expected = SorterSetEval.makeSorterModelEvalsWithOptions options [|model|] (Some (UMX.tag cutoff)) tests sorterEvalType.V2 (UMX.tag false) |> Array.exactlyOne
            let memberValue : sorterPoolMember =
                { Id = UMX.tag (guid "detail-member"); Model = model; Evaluation = SorterEval.toV1 expected
                  MutationIndex = 0<mutationIndex>; MutationMod = 0<mutationMod>; Birthday = 0<generation>; Lifespan = 0<generation>; ParentId = None; History = SorterPoolHistory.empty }
            let compact: sorterPoolSet =
                { Generation = 0<generation>; TestsId = SortableTests.getId tests; Lattice = None
                  Pools = [|{ Id = UMX.tag (guid "detail-pool"); RawCeLength = 0<ceIndex>; Members = [|memberValue|]; Genealogy = None }|] }
            let dto = SorterPoolSetDto.fromDomain compact
            let oldMember = { dto.Pools[0].Members[0] with Evaluation = SorterEvalDto.fromDomain expected }
            let oldDto = { dto with Pools = [|{ dto.Pools[0] with Members = [|oldMember|] }|] }
            let loaded = oldDto |> MessagePackSetup.serialize |> MessagePackSetup.deserialize<sorterPoolSetDto> |> SorterPoolSetDto.toDomain
            Assert.Equal(compact, loaded)
            let actual = StandardSgd.evaluateMemberDetails options tests loaded 0 memberValue.Id
            Assert.Equal(expected, actual)
            Assert.Equal(SorterEval.toV1 expected, loaded.Pools[0].Members[0].Evaluation)
            let legacy = { compact with Pools = [|{ compact.Pools[0] with Members = [|{ memberValue with Evaluation = expected }|] }|] }
            let observed = ResizeArray<sorterPoolSet>()
            let resumed = StandardSgd.resumeObserved observed.Add options { settings with Generations = 0<generation>; InitialSorterModelCount = 1<sorterCount> } mutator legacy tests
            Assert.Equal(compact, resumed)
            Assert.Equal(compact, Assert.Single observed)
            let wrongTests = sortableBinaryTests.create (UMX.tag (guid "wrong-detail-tests")) 4<channelCount> [||] |> sortableTests.Bools
            Assert.Throws<ArgumentException>(fun () -> StandardSgd.evaluateMemberDetails options wrongTests loaded 0 memberValue.Id |> ignore) |> ignore
