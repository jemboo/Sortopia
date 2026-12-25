namespace Sortopia.Evaluation.Tests

open System
open System.Collections.Generic
open System.Threading.Tasks
open FSharp.UMX
open MessagePack
open Xunit
open Sortopia.Core
open Sortopia.Core.Serialization
open Sortopia.Sorting
open Sortopia.Sorting.Inputs
open Sortopia.Sorting.Networks
open Sortopia.Models.Sorting
open Sortopia.Models.Sorting.Simple
open Sortopia.Models.Sorting.Serialization
open Sortopia.Evaluation
open Sortopia.Evaluation.Sgd
open Sortopia.Evaluation.Serialization

// The actual v2 wire shape: pools had only three fields.
[<MessagePackObject>]
type legacyGenealogyPoolDto = {
    [<Key(0)>] Id: Guid
    [<Key(1)>] RawCeLength: int
    [<Key(2)>] Members: sorterPoolMemberDto array
}
[<MessagePackObject>]
type legacyGenealogySetDto = {
    [<Key(0)>] Version: int
    [<Key(1)>] Generation: int
    [<Key(2)>] TestsId: Guid
    [<Key(3)>] Pools: legacyGenealogyPoolDto array
}

// Pre-optimization v3 birth DTO, retained as a byte-level wire contract oracle.
[<MessagePackObject>]
type referenceGenealogyBirthDto = {
    [<Key(0)>] Id: Guid
    [<Key(1)>] ParentId: Guid
    [<Key(2)>] BirthMutationIndex: int
    [<Key(3)>] Birthday: int
}

module SorterPoolGenealogyTests =
    let private guid name = GuidUtils.guidFromObjs [box name]
    let private settings = {
        PoolCount = 2<sorterPoolCount>; SortersPerPool = 3<sorterCount>; InitialSorterModelCount = 2 * 3<sorterCount>; ParentSorterFraction = 0.0; ChildrenPerParent = 3<sorterCount>
        Generations = 6<generation>; MutationMod = 17<mutationMod>; InitialSorterSelection = (initialSorterSelection.Random (rngType.Smx, 42))
        AdjustCeLengthFrequency = 2<adjustCeLengthFrequency>; SortedFractionForSizeCutoff = 1.0; PrioritizeNewMutants = UMX.tag true; DistinctSorterHashes = distinctSorterHashes.None
        SelectionMeasure = SorterEvalMeasure.stageBiased_UnsortedCount; Lifespan = 0<generation>; TrackGenealogy = true }
    let private fixture kind activation (rate: float) =
        let width = if kind = "Msuf6" then 12 else 8
        let channels = UMX.tag<channelCount> width
        let rng = rngFactory.SmxFactory
        let prefix = [|ce.create 0 1|]
        let gen = SimpleSorterModelGen.makeUniform rng channels prefix 6<stageLength> (SimpleSorterModelType.fromString kind) (UMX.tag true)
        let models = SimpleSorterModelGen.makeSorterModelsFromIndexSpan 0<sorterCount> 6<sorterCount> gen
        let underlying =
            match kind with
            | "Msce" -> SimpleSorterModelMutator.getMsceModelMutator rng (UMX.tag true) (UMX.tag rate) (UMX.tag 1.0) (UMX.tag 0.2) (UMX.tag 0.2) mutatorVariant.V1
            | "Mssi" -> SimpleSorterModelMutator.getMssiModelMutator rng (UMX.tag true) (UMX.tag rate) (UMX.tag 1.0) (UMX.tag 1.0) mutatorVariant.V2
            | "Msrs" -> SimpleSorterModelMutator.getMsrsModelMutator rng (UMX.tag true) (UMX.tag rate) (UMX.tag 1.0) (UMX.tag 1.0) (UMX.tag 1.0) mutatorVariant.V1
            | "Msuf4" -> SimpleSorterModelMutator.getMsuf4ModelMutator channels rng (UMX.tag true) (UMX.tag rate) (UMX.tag rate) (UMX.tag 1.0) (UMX.tag 1.0) (UMX.tag 1.0) mutatorVariant.V2
            | _ -> SimpleSorterModelMutator.getMsuf6ModelMutator channels rng (UMX.tag true) (UMX.tag rate) (UMX.tag rate) (UMX.tag 1.0) (UMX.tag 1.0) (UMX.tag 1.0) mutatorVariant.V1
        let wrap model =
            match activation with
            | "R" -> simpleSorterModelR.create model 2 (Array.create (SimpleSorterModel.getLength model) 1) |> sorterModel.SimpleR
            | "S" -> simpleSorterModelS.create model (Array.create (SimpleSorterModel.getLength model) true) |> sorterModel.SimpleS
            | "MaxPaths" -> simpleSorterModelS.createWithMinPathCount model 28<stagePathCount> |> sorterModel.SimpleS
            | _ -> sorterModel.Simple model
        let mutator =
            match activation with
            | "R" -> simpleSorterModelRMutator.create underlying rate |> sorterModelMutator.SimpleR
            | "S" | "MaxPaths" -> simpleSorterModelSMutator.create underlying rate |> sorterModelMutator.SimpleS
            | _ -> sorterModelMutator.Simple underlying
        let tests =
            Array.init 64 (fun mask -> sortableBoolArray.create(Array.init width (fun bit -> mask &&& (1 <<< bit) <> 0), channels))
            |> fun rows -> sortableBinaryTests.create (UMX.tag (guid kind)) channels rows |> sortableTests.Bools
        sorterModelSet.create (UMX.tag (guid (kind + activation))) (models |> Array.map wrap) 24<ceLength>, tests, mutator

    let private bytes value = value |> SorterPoolSetDto.fromDomain |> MessagePackSetup.serialize
    let private restore value = bytes value |> MessagePackSetup.deserialize<sorterPoolSetDto> |> SorterPoolSetDto.toDomain
    let private modelBytes value = value |> SorterModelDto.fromDomain |> MessagePackSetup.serialize
    let private boundaries = set [0<generation>; 3<generation>; 6<generation>]
    let private run configuration mutator models tests =
        let observed = ResizeArray<sorterPoolSet>()
        StandardSgd.runObservedWithSnapshots boundaries observed.Add (ParallelOptions(MaxDegreeOfParallelism = 2)) configuration mutator models tests |> ignore
        observed.ToArray()

    [<Fact>]
    let ``member ID fast path matches canonical hashing for every byte order and cursor range`` () =
        let rng = Random 7193
        let nextGuid () = let bytes = Array.zeroCreate 16 in rng.NextBytes bytes; Guid bytes
        for index = 0 to 1023 do
            let parent, mutator = nextGuid(), nextGuid()
            let cursor = [|Int32.MinValue; -1; 0; 1; Int32.MaxValue; rng.Next()|][index % 6]
            let expected = GuidUtils.guidFromObjs [box parent; box cursor; box mutator]
            Assert.Equal(expected, UMX.untag (SorterPoolHistory.makeMemberId (UMX.tag parent) (UMX.tag cursor) (UMX.tag mutator)))

    [<Fact>]
    let ``compact birth DTO preserves reference record MessagePack bytes in both directions`` () =
        let births : referenceGenealogyBirthDto array = [|
            { Id = guid "wire-child"; ParentId = guid "wire-parent"; BirthMutationIndex = 0; Birthday = 127 }
            { Id = guid "wire-child-2"; ParentId = guid "wire-parent-2"; BirthMutationIndex = Int32.MaxValue; Birthday = 65536 } |]
        let compact : sorterPoolBirthDto array = births |> Array.map (fun b ->
            { Id = b.Id; ParentId = b.ParentId; BirthMutationIndex = b.BirthMutationIndex; Birthday = b.Birthday })
        let referenceBytes = MessagePackSetup.serialize births
        Assert.Equal<byte>(referenceBytes, MessagePackSetup.serialize compact)
        Assert.Equal<sorterPoolBirthDto>(compact, MessagePackSetup.deserialize<sorterPoolBirthDto array> referenceBytes)
        Assert.Equal<referenceGenealogyBirthDto>(births, MessagePackSetup.deserialize<referenceGenealogyBirthDto array> (MessagePackSetup.serialize compact))

    [<Fact>]
    let ``temporary serialization preserves the permanent anchor and cannot retain extinct branches`` () =
        let models, tests, mutator = fixture "Msrs" "" 0.4
        let observed = ResizeArray<sorterPoolSet>()
        let initial = run {settings with Generations = 0<generation>} mutator models tests |> Array.exactlyOne
        let result = StandardSgd.runObservedWithSnapshots (set [0<generation>; 6<generation>]) observed.Add (ParallelOptions()) settings mutator models tests
        for generation in [2; 4; 6] do
            let checkpoint = restore observed[generation]
            Assert.All(checkpoint.Pools, fun pool -> Assert.Equal(0<generation>, pool.Genealogy.Value.BaseGeneration))
            for poolIndex = 0 to checkpoint.Pools.Length - 1 do
                for memberValue in checkpoint.Pools[poolIndex].Members do
                    Assert.Equal(generation + 1, (SorterPoolGenealogy.reconstructLineage mutator initial checkpoint poolIndex memberValue.Id).Length)
            let resumed = StandardSgd.resumeObservedWithSnapshots (set [0<generation>; 6<generation>]) ignore (ParallelOptions()) settings mutator checkpoint tests
            Assert.Equal<byte>(bytes result, bytes resumed)
        let pool = result.Pools[0]
        // Equivalent unshared tails from callers must serialize exactly once too.
        let copiedMembers = pool.Members |> Array.map (fun m ->
            { m with History = { m.History with Steps = m.History.Steps |> List.map id } })
        let unshared = { pool with Members = copiedMembers }
        Assert.Equal(SorterPoolHistory.flatten pool, SorterPoolHistory.flatten unshared)
        Assert.Equal<byte>(bytes result, bytes { result with Pools = [|unshared; result.Pools[1]|] })
        let survivor = pool.Members[0]
        let pruned = { pool with Members = [|survivor|] }
        Assert.Equal(survivor.History.Steps.Length, (SorterPoolHistory.flatten pruned |> snd).Length)

    let private withoutHistory (snapshot: sorterPoolSet) =
        { snapshot with Pools = snapshot.Pools |> Array.map SorterPoolGenealogy.clear }

    [<Theory>]
    [<InlineData("Msrs")>]
    [<InlineData("Msuf4")>]
    let ``disabling tracking preserves every population and resume while retaining no histories`` kind =
        let models, tests, mutator = fixture kind "" 0.4
        let tracked = run settings mutator models tests
        let disabled = { settings with TrackGenealogy = false }
        let untracked = run disabled mutator models tests
        for generation = 0 to int settings.Generations do
            let snapshot = untracked[generation]
            Assert.Equal<byte>(bytes (withoutHistory tracked[generation]), bytes snapshot)
            for pool in snapshot.Pools do
                Assert.True(pool.Genealogy.IsNone)
                Assert.All(pool.Members, fun m -> Assert.Equal(SorterPoolHistory.empty, m.History))
            Assert.Equal<byte>(bytes snapshot, bytes (restore snapshot))
        for generation in [0; 2; 3; 6] do
            let resumed = StandardSgd.resumeObservedWithSnapshots boundaries ignore (ParallelOptions()) disabled mutator (restore untracked[generation]) tests
            Assert.Equal<byte>(bytes untracked[6], bytes resumed)

    [<Fact>]
    let ``switching tracking on resume discards history or anchors it at the resumed snapshot`` () =
        let models, tests, mutator = fixture "Msrs" "" 0.4
        let tracked = run settings mutator models tests
        let previous = restore tracked[2]
        let before = bytes previous
        let disabled = StandardSgd.resumeObservedWithSnapshots boundaries ignore (ParallelOptions())
                           { settings with TrackGenealogy = false } mutator previous tests
        Assert.Equal<byte>(bytes (withoutHistory tracked[6]), bytes disabled)
        Assert.Equal<byte>(before, bytes previous)
        let noHistory = withoutHistory previous
        let enabled = StandardSgd.resumeObservedWithSnapshots boundaries ignore (ParallelOptions())
                          { settings with Generations = 3<generation> } mutator noHistory tests
        Assert.Equal<byte>(bytes (withoutHistory tracked[3]), bytes (withoutHistory enabled))
        for poolIndex = 0 to enabled.Pools.Length - 1 do
            Assert.Equal(2<generation>, enabled.Pools[poolIndex].Genealogy.Value.BaseGeneration)
            for m in enabled.Pools[poolIndex].Members do
                let ancestors = SorterPoolGenealogy.reconstructLineage mutator noHistory enabled poolIndex m.Id
                Assert.Equal(2, ancestors.Length)
                Assert.Equal(m.Id, (Array.last ancestors).Id)
        Assert.All(noHistory.Pools, fun p -> Assert.True(p.Genealogy.IsNone))

    [<Theory>]
    [<InlineData("Msce")>]
    [<InlineData("Mssi")>]
    [<InlineData("Msrs")>]
    [<InlineData("Msuf4")>]
    [<InlineData("Msuf6")>]
    let ``every model family replays surviving ancestors across permanent snapshots`` kind =
        for activation in [""; "R"; "S"; "MaxPaths"] do
            let models, tests, mutator = fixture kind activation 0.4
            let observed = run settings mutator models tests
            let historical = Dictionary<Guid<sorterPoolMemberId>, sorterPoolMember>()
            for snapshot in observed do
                for pool in snapshot.Pools do
                    for memberValue in pool.Members do historical[memberValue.Id] <- memberValue
            for generation in [3; 6] do
                let previous, current = restore observed[generation - 3], restore observed[generation]
                for poolIndex = 0 to current.Pools.Length - 1 do
                    let pool = current.Pools[poolIndex]
                    let genealogy = pool.Genealogy.Value
                    let roots, births = SorterPoolHistory.flatten pool
                    Assert.Equal(UMX.tag (generation - 3), genealogy.BaseGeneration)
                    Assert.InRange(births.Length, pool.Members.Length, int settings.SortersPerPool * 3)
                    let needed = HashSet<Guid<sorterPoolMemberId>>()
                    for survivor in pool.Members do
                        let lineage = SorterPoolGenealogy.reconstructLineage mutator previous current poolIndex survivor.Id
                        Assert.Equal(4, lineage.Length)
                        Assert.Equal(survivor.Id, (Array.last lineage).Id)
                        for ancestor in lineage do
                            needed.Add ancestor.Id |> ignore
                            let actual = historical[ancestor.Id]
                            // Compare full model payloads, not model equality (which may compare only IDs).
                            Assert.Equal<byte>(modelBytes actual.Model, modelBytes ancestor.Model)
                            Assert.Equal(actual.ParentId, ancestor.ParentId)
                            Assert.Equal(actual.Birthday, ancestor.Birthday)
                        Assert.Equal<sorterPoolAncestor>(lineage |> Array.take 3,
                            SorterPoolGenealogy.reconstructAncestors mutator previous current poolIndex survivor.Id)
                    Assert.Equal(needed.Count, roots.Length + births.Length)
                    Assert.All(births, fun birth -> Assert.True(needed.Contains birth.Id))
            // Later pruning/rebasing cannot mutate an already observed snapshot.
            Assert.Equal<byte>(bytes observed[3], bytes (restore observed[3]))

    [<Fact>]
    let ``permanent and temporary checkpoint resume preserve identical genealogies across workers`` () =
        let models, tests, mutator = fixture "Msce" "R" 0.5
        let observed = run settings mutator models tests
        for generation in [0; 2; 3; 4; 6] do
            let resumed = ResizeArray<sorterPoolSet>()
            let result = StandardSgd.resumeObservedWithSnapshots boundaries resumed.Add (ParallelOptions(MaxDegreeOfParallelism = 1))
                             settings mutator (restore observed[generation]) tests
            Assert.Equal<byte>(bytes observed[6], bytes result)
            for snapshot in resumed do Assert.Equal<byte>(bytes observed[int snapshot.Generation], bytes snapshot)
        // Extending a run from its former final snapshot starts the next interval.
        let first = run { settings with Generations = 3<generation> } mutator models tests |> Array.last
        let continued = StandardSgd.resumeObservedWithSnapshots boundaries ignore (ParallelOptions()) settings mutator (restore first) tests
        Assert.Equal<byte>(bytes observed[6], bytes continued)

    [<Fact>]
    let ``retained parents advance cursors and birth records use the actual cursor`` () =
        let models, tests, mutator = fixture "Msce" "" 0.0
        let keep = { settings with PoolCount = 1<sorterPoolCount>; SortersPerPool = 1<sorterCount>; InitialSorterModelCount = 1 * 1<sorterCount>; ParentSorterFraction = 1.0; Generations = 3<generation>; PrioritizeNewMutants = UMX.tag false }
        let observed = run keep mutator models tests
        let parent = observed[3].Pools[0].Members[0]
        Assert.Equal(9<mutationIndex>, parent.MutationIndex)
        Assert.Empty((SorterPoolHistory.flatten observed[3].Pools[0] |> snd))
        Assert.Empty(SorterPoolGenealogy.reconstructAncestors mutator observed[0] observed[3] 0 parent.Id)
        let childSnapshot = StandardSgd.resumeObservedWithSnapshots boundaries ignore (ParallelOptions())
                                { keep with Generations = 4<generation>; ParentSorterFraction = 0.0 } mutator observed[3] tests
        let child = Assert.Single(childSnapshot.Pools[0].Members)
        let birth = Assert.Single((SorterPoolHistory.flatten childSnapshot.Pools[0] |> snd))
        Assert.InRange(birth.BirthMutationIndex, 9<mutationIndex>, 11<mutationIndex>)
        Assert.Equal(0<mutationIndex>, child.MutationIndex)
        let ancestors = SorterPoolGenealogy.reconstructAncestors mutator observed[3] childSnapshot 0 child.Id
        Assert.Equal(parent.Id, (Assert.Single ancestors).Id)

    [<Fact>]
    let ``shared dead ancestors stay once and extinct branches disappear`` () =
        let models, tests, mutator = fixture "Msce" "" 0.5
        let initial = run { settings with PoolCount = 1<sorterPoolCount>; InitialSorterModelCount = 3<sorterCount>; Generations = 0<generation> } mutator models tests |> Array.exactlyOne
        let rootPool = initial.Pools[0]
        let born generation index (parent: sorterPoolMember) =
            let id = SorterPoolGenealogy.makeMemberId parent.Id index (SorterModelMutator.getId mutator)
            let child = { parent with Id = id; ParentId = Some parent.Id; Birthday = generation; MutationIndex = 0<mutationIndex>
                                      History = SorterPoolHistory.extend index generation parent.History
                                      Model = SorterModelMutator.makeMutantSorterModelFromIndexAndMod mutator parent.Model index parent.MutationMod }
            let birth : sorterPoolBirth = { Id = id; ParentId = parent.Id; Birthday = generation; BirthMutationIndex = index }
            child, birth
        let shared, sharedBirth = born 0<generation> 1<mutationIndex> rootPool.Members[0]
        let extinct, extinctBirth = born 0<generation> 2<mutationIndex> rootPool.Members[1]
        let first = { rootPool with Members = [|shared; extinct|] }
        let left, leftBirth = born 1<generation> 0<mutationIndex> shared
        let right, rightBirth = born 1<generation> 1<mutationIndex> shared
        let second = { first with Members = [|left; right|] }
        Assert.Same(shared.History.Steps, left.History.Steps.Tail)
        Assert.Same(left.History.Steps.Tail, right.History.Steps.Tail)
        Assert.NotSame(left.History.Steps, right.History.Steps)
        let loaded = restore { initial with Generation = 2<generation>; Pools = [|second|] }
        Assert.Same(loaded.Pools[0].Members[0].History.Steps.Tail, loaded.Pools[0].Members[1].History.Steps.Tail)
        let rebased = SorterPoolGenealogy.start 2<generation> initial.TestsId mutator settings.MutationMod second
        Assert.All(rebased.Members, fun m -> Assert.Empty(m.History.Steps); Assert.Equal(m.Id, m.History.RootId))
        Assert.Equal(2, left.History.Steps.Length) // Rebase never mutates a saved snapshot.
        Assert.Equal(3, (SorterPoolHistory.flatten second |> snd).Length)
        Assert.Equal(rootPool.Members[0].Id, Assert.Single (SorterPoolHistory.flatten second |> fst))
        Assert.DoesNotContain((SorterPoolHistory.flatten second |> snd), fun birth -> birth.Id = extinct.Id)
        let last, lastBirth = born 2<generation> 0<mutationIndex> left
        let third = { second with Members = [|last|] }
        let current = { initial with Generation = 3<generation>; Pools = [|third|] } |> SorterPoolSet.validate
        Assert.Equal<Guid<sorterPoolMemberId>>([|shared.Id; left.Id; last.Id|], (SorterPoolHistory.flatten third |> snd) |> Array.map _.Id)
        Assert.Equal<Guid<sorterPoolMemberId>>([|rootPool.Members[0].Id; shared.Id; left.Id|],
            SorterPoolGenealogy.reconstructAncestors mutator initial current 0 last.Id |> Array.map _.Id)

    [<Fact>]
    let ``wrong anchors mutators and malformed ancestry are rejected`` () =
        let models, tests, mutator = fixture "Msce" "" 0.4
        let observed = run settings mutator models tests
        let initial, current = observed[0], observed[3]
        let memberId = current.Pools[0].Members[0].Id
        let reject previous snapshot mutation =
            Assert.Throws<ArgumentException>(fun () -> SorterPoolGenealogy.reconstructLineage mutation previous snapshot 0 memberId |> ignore) |> ignore
        let _, _, different = fixture "Msce" "" 0.6
        reject initial current different
        reject observed[1] current mutator
        reject { initial with TestsId = UMX.tag (guid "other-tests") } current mutator
        let wrongPool = { initial.Pools[0] with Members = initial.Pools[0].Members |> Array.map (fun m -> { m with MutationIndex = m.MutationIndex + 1<mutationIndex> }) }
        reject { initial with Pools = [|wrongPool; initial.Pools[1]|] } current mutator
        let alter change =
            let dto = SorterPoolSetDto.fromDomain current
            let pool = dto.Pools[0]
            { dto with Pools = [|{ pool with Genealogy = Some (change pool.Genealogy.Value) }; dto.Pools[1]|] }
        let changes : (sorterPoolGenealogyDto -> sorterPoolGenealogyDto) list =
                      [ (fun g -> { g with Roots = [||] })
                        (fun g -> { g with Births = g.Births |> Array.skip 1 })
                        (fun g -> { g with Births = Array.append g.Births [|g.Births[0]|] })
                        (fun g -> { g with Births = [|{ g.Births[0] with ParentId = g.Births[0].Id }|] })
                        (fun g -> { g with Roots = Array.append g.Roots [|guid "unreachable"|] })
                        (fun g -> { g with Version = 99 }) ]
        for change in changes do
            Assert.Throws<ArgumentException>(fun () -> alter change |> SorterPoolSetDto.toDomain |> ignore) |> ignore
        let wrongCursor = alter (fun g ->
            let births = g.Births |> Array.map (fun b ->
                if b.Id = %memberId then { b with BirthMutationIndex = b.BirthMutationIndex + 1 } else b)
            { g with Births = births })
        Assert.Throws<ArgumentException>(fun () -> wrongCursor |> SorterPoolSetDto.toDomain |> ignore) |> ignore
        Assert.Throws<ArgumentException>(fun () -> StandardSgd.resumeObserved ignore (ParallelOptions()) settings different current tests |> ignore) |> ignore
        let otherMod = run { settings with MutationMod = 18<mutationMod>; Generations = 0<generation> } mutator models tests |> Array.exactlyOne
        // Member IDs deliberately remain run-scoped, so the mod must also be checked.
        Assert.Equal<Guid<sorterPoolMemberId>>(initial.Pools[0].Members |> Array.map _.Id, otherMod.Pools[0].Members |> Array.map _.Id)
        reject otherMod current mutator

    [<Fact>]
    let ``long survivor chains prune validate serialize and replay without recursion`` () =
        let models, tests, mutator = fixture "Msce" "" 0.0
        let initial = run { settings with PoolCount = 1<sorterPoolCount>; SortersPerPool = 1<sorterCount>; InitialSorterModelCount = 1 * 1<sorterCount>; Generations = 0<generation> } mutator models tests |> Array.exactlyOne
        let rootPool = initial.Pools[0]
        let mutable parent = rootPool.Members[0]
        let count = 10000
        let births = Array.init count (fun generation ->
            let childId = SorterPoolGenealogy.makeMemberId parent.Id 0<mutationIndex> (SorterModelMutator.getId mutator)
            let birth : sorterPoolBirth = { Id = childId; ParentId = parent.Id; BirthMutationIndex = 0<mutationIndex>; Birthday = UMX.tag generation }
            parent <- { parent with Id = childId; ParentId = Some parent.Id; Birthday = UMX.tag generation
                                    History = SorterPoolHistory.extend 0<mutationIndex> (UMX.tag generation) parent.History
                                    Model = SorterModelMutator.makeMutantSorterModelFromIndexAndMod mutator parent.Model 0<mutationIndex> parent.MutationMod }
            birth)
        let pool = { rootPool with Members = [|parent|] }
        let current = { initial with Generation = UMX.tag count; Pools = [|pool|] } |> restore
        let lineage = SorterPoolGenealogy.reconstructLineage mutator initial current 0 parent.Id
        Assert.Equal(count + 1, lineage.Length)
        Assert.Equal<byte>(modelBytes parent.Model, modelBytes (Array.last lineage).Model)

    [<Fact>]
    let ``generation updates share histories and snapshot boundaries release the preceding interval`` () =
        let models, tests, mutator = fixture "Msrs" "" 0.4
        let observed = run settings mutator models tests
        for generation in [2; 3; 5; 6] do
        for poolIndex in 0 .. int settings.PoolCount - 1 do
                for memberValue in observed[generation].Pools[poolIndex].Members do
                    let parent = observed[generation - 1].Pools[poolIndex].Members |> Array.find (fun p -> Some p.Id = memberValue.ParentId)
                    Assert.Same(parent.History.Steps, memberValue.History.Steps.Tail)
        for pool in observed[4].Pools do
            for m in pool.Members do
                Assert.Equal(m.ParentId.Value, m.History.RootId)
                Assert.Single(m.History.Steps) |> ignore
        let loaded = restore observed[3]
        Assert.Equal<byte>(bytes observed[3], bytes loaded)

    [<Fact>]
    let ``malformed runtime histories cannot be saved or replayed`` () =
        let models, tests, mutator = fixture "Msrs" "" 0.4
        let observed = run settings mutator models tests
        let current = observed[3]
        let memberValue = current.Pools[0].Members[0]
        let reject history =
            let pool = { current.Pools[0] with Members = [|{ memberValue with History = history }|] }
            Assert.Throws<ArgumentException>(fun () -> bytes { current with Pools = [|pool|] } |> ignore) |> ignore
        reject SorterPoolHistory.empty
        reject { memberValue.History with RootId = UMX.tag (guid "wrong root") }
        reject { memberValue.History with Steps = { memberValue.History.Steps.Head with BirthMutationIndex = -1<mutationIndex> } :: memberValue.History.Steps.Tail }
        reject { memberValue.History with Steps = memberValue.History.Steps.Head :: memberValue.History.Steps }

    [<Fact>]
    let ``v2 snapshots remain readable and resume starts genealogy at the legacy checkpoint`` () =
        let models, tests, mutator = fixture "Msce" "" 0.4
        let saved = run settings mutator models tests
        let dto = SorterPoolSetDto.fromDomain saved[2]
        let legacy : legacyGenealogySetDto =
            { Version = 2; Generation = dto.Generation; TestsId = dto.TestsId
              Pools = dto.Pools |> Array.map (fun pool -> { Id = pool.Id; RawCeLength = pool.RawCeLength; Members = pool.Members }) }
        let loaded = legacy |> MessagePackSetup.serialize |> MessagePackSetup.deserialize<sorterPoolSetDto> |> SorterPoolSetDto.toDomain
        Assert.All(loaded.Pools, fun pool -> Assert.True(pool.Genealogy.IsNone))
        let result = StandardSgd.resumeObserved ignore (ParallelOptions()) { settings with Generations = 3<generation> } mutator loaded tests
        Assert.Equal(2<generation>, result.Pools[0].Genealogy.Value.BaseGeneration)
        for survivor in result.Pools[0].Members do
            Assert.Equal(2, (SorterPoolGenealogy.reconstructLineage mutator loaded result 0 survivor.Id).Length)
        Assert.Equal<byte>(bytes result, bytes (restore result))
